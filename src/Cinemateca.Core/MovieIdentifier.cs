using System.Text.Json;

namespace Cinemateca.Core;

/// <summary>Resultado de uma tentativa de identificação.</summary>
public record IdentifyResult(TmdbClient.Result? Match, double Confidence, string Method, List<TmdbClient.Candidate> Candidates, string? Note = null);

/// <summary>
/// Descobre qual filme é cada arquivo: busca no TMDB com o título/ano conhecidos,
/// dá uma nota a cada candidato (título, ano, número da sequência, duração) e só aceita
/// sozinho quando há um vencedor claro. A IA (opcional) reinterpreta nomes bagunçados
/// e desempata candidatos parecidos.
/// </summary>
public class MovieIdentifier
{
    readonly TmdbClient _tmdb;
    readonly AiClient? _ai;
    public MovieIdentifier(TmdbClient tmdb, AiClient? ai) { _tmdb = tmdb; _ai = ai; }

    record Query(string Title, int? Year);
    class Scored { public TmdbClient.Candidate C = null!; public double Score; public TmdbClient.Result? Details; }

    /// <param name="libraryRoots">Pastas da biblioteca (o nome delas não ajuda a identificar).</param>
    public async Task<IdentifyResult> IdentifyAsync(Movie m, IEnumerable<string> libraryRoots)
    {
        // 0) o arquivo já diz qual é o filme no TMDB (gravado pelo próprio app)
        if (m.TmdbId != null)
        {
            var d = await _tmdb.DetailsAsync(m.TmdbId.Value);
            if (d != null) return new IdentifyResult(d, 2, "tmdb-id", new());
        }

        var queries = BaseQueries(m, libraryRoots);
        var scored = new List<Scored>();
        if (queries.Count > 0) scored = await SearchAndScore(queries, m);
        var (accepted, conf) = Decide(scored);
        if (accepted != null) return new IdentifyResult(await DetailsOf(accepted), conf, "tmdb", Top(scored));

        if (_ai == null)
            return new IdentifyResult(null, conf, "", Top(scored), scored.Count == 0 ? "Nenhum resultado no TMDB." : "Resultado incerto.");

        // 1) IA reinterpreta o nome (só quando há algum texto útil)
        var guess = await AskAiForTitle(m, libraryRoots);
        if (guess != null && !queries.Any(q => TextUtil.Normalize(q.Title) == TextUtil.Normalize(guess.Title) && q.Year == guess.Year))
        {
            queries.Add(guess);
            scored = await SearchAndScore(queries, m);
            (accepted, conf) = Decide(scored);
            if (accepted != null) return new IdentifyResult(await DetailsOf(accepted), conf, "ia+tmdb", Top(scored));
        }

        // 2) IA desempata entre os melhores candidatos
        if (scored.Count > 0)
        {
            var pick = await AskAiToPick(m, scored.OrderByDescending(s => s.Score).Take(6).ToList());
            if (pick != null) return new IdentifyResult(await DetailsOf(pick), pick.Score, "ia-escolha", Top(scored));
        }
        return new IdentifyResult(null, conf, "", Top(scored), scored.Count == 0 ? "Nenhum resultado no TMDB." : "Resultado incerto.");
    }

    static List<TmdbClient.Candidate> Top(List<Scored> s) => s.OrderByDescending(x => x.Score).Take(10).Select(x => x.C).ToList();

    async Task<TmdbClient.Result?> DetailsOf(Scored s) => s.Details ?? await _tmdb.DetailsAsync(s.C.Id);

    List<Query> BaseQueries(Movie m, IEnumerable<string> roots)
    {
        var list = new List<Query>();
        void Add(string? t, int? y) { if (!string.IsNullOrWhiteSpace(t) && t.Trim().Length >= 2 && !list.Any(q => TextUtil.Normalize(q.Title) == TextUtil.Normalize(t) && q.Year == y)) list.Add(new Query(t.Trim(), y)); }
        if (!m.Unidentified) { Add(m.Title, m.Year); Add(m.OriginalTitle, m.Year); }
        // nome da pasta ajuda quando o arquivo tem nome genérico (ex.: "Matrix (1999)\video.mp4")
        var folder = FolderHint(m.FilePath, roots);
        if (folder != null && (m.Unidentified || list.Count == 0)) Add(folder.Value.Title, folder.Value.Year ?? m.Year);
        return list;
    }

    static (string Title, int? Year)? FolderHint(string path, IEnumerable<string> roots)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir == null) return null;
        if (roots.Any(r => string.Equals(r.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return null;
        var p = TitleParser.Parse(Path.GetFileName(dir), isFileName: false);
        if (p.IsGeneric || p.Title.Length < 2) return null;
        // pastas de organização não são títulos
        if (TextUtil.Normalize(p.Title) is "downloads" or "filmes" or "videos" or "movies" or "novos" or "sagas" or "colecoes") return null;
        return (p.Title, p.Year);
    }

    async Task<List<Scored>> SearchAndScore(List<Query> queries, Movie m)
    {
        var all = new Dictionary<int, Scored>();
        foreach (var q in queries)
        {
            List<TmdbClient.Candidate> found;
            try { found = await _tmdb.SearchAsync(q.Title, q.Year); } catch (Exception ex) { AppPaths.Log("TMDB busca: " + ex.Message); continue; }
            foreach (var c in found)
            {
                double s = TmdbClient.ScoreTitle(c, q.Title, q.Year);
                // número da sequência precisa bater ("Shrek" não é "Shrek 2")
                int qs = TitleParser.SequenceOf(q.Title) ?? 1, cs = TitleParser.SequenceOf(c.Title) ?? 1;
                int cso = c.OriginalTitle != null ? TitleParser.SequenceOf(c.OriginalTitle) ?? 1 : cs;
                if (qs != cs && qs != cso) s -= 0.3;
                s += Math.Min(0.04, Math.Log10(c.Popularity + 1) / 80); // desempate leve
                if (!all.TryGetValue(c.Id, out var e) || e.Score < s) all[c.Id] = new Scored { C = c, Score = s };
            }
        }
        var list = all.Values.OrderByDescending(x => x.Score).ToList();
        // duração do arquivo x duração do filme (só faz sentido para vídeos longos)
        if (m.DurationSeconds >= 40 * 60)
        {
            foreach (var s in list.Take(4))
            {
                s.Details = await _tmdb.DetailsAsync(s.C.Id);
                if (s.Details is not { Runtime: > 0 }) continue;
                double diff = Math.Abs(m.DurationSeconds / 60 - s.Details.Runtime) / s.Details.Runtime;
                s.Score += diff <= 0.08 ? 0.12 : diff <= 0.2 ? 0.04 : diff > 0.4 ? -0.25 : 0;
            }
            list = list.OrderByDescending(x => x.Score).ToList();
        }
        return list;
    }

    /// <summary>Aceita sozinho só quando há um vencedor claro.</summary>
    static (Scored? Accepted, double Confidence) Decide(List<Scored> list)
    {
        if (list.Count == 0) return (null, 0);
        var best = list[0];
        double second = list.Count > 1 ? list[1].Score : 0;
        double margin = best.Score - second;
        bool ok = (best.Score >= 1.05 && margin >= 0.1) || (best.Score >= 0.92 && margin >= 0.25);
        return (ok ? best : null, best.Score);
    }

    const string SystemPrompt =
        "Você é especialista em identificar filmes a partir de nomes de arquivos de vídeo, pastas e metadados. " +
        "Conhece títulos brasileiros e originais. Responda SOMENTE com um objeto JSON, sem explicações.";

    async Task<Query?> AskAiForTitle(Movie m, IEnumerable<string> roots)
    {
        var file = Path.GetFileNameWithoutExtension(m.FilePath);
        var dir = Path.GetFileName(Path.GetDirectoryName(m.FilePath) ?? "");
        bool fileGeneric = TitleParser.IsGenericName(file);
        bool folderUseful = FolderHint(m.FilePath, roots) != null;
        bool hasTitle = !m.Unidentified;
        if (fileGeneric && !folderUseful && !hasTitle) return null; // nada para interpretar: a IA só chutaria

        var user =
            $"Arquivo: \"{Path.GetFileName(m.FilePath)}\"\n" +
            $"Pasta: \"{dir}\"\n" +
            (hasTitle ? $"Título detectado: \"{m.Title}\"" + (m.Year != null ? $" ({m.Year})" : "") + "\n" : "") +
            (m.DurationSeconds > 60 ? $"Duração: {Math.Round(m.DurationSeconds / 60)} minutos\n" : "") +
            "Qual filme é este? Responda no formato:\n" +
            "{\"titulo\": \"título como lançado no Brasil (ou original se não souber)\", \"titulo_original\": \"título original\", \"ano\": 2001, \"confianca\": 0.0 a 1.0, \"eh_filme\": true}\n" +
            "Use null no que não souber. Se não for possível saber, use confianca 0.";
        var j = await _ai!.AskJsonAsync(SystemPrompt, user);
        if (j is not { } o) return null;
        double conf = Num(o, "confianca") ?? 0;
        if (o.TryGetProperty("eh_filme", out var f) && f.ValueKind == JsonValueKind.False) return null;
        if (conf < 0.4) return null;
        var title = Text(o, "titulo") ?? Text(o, "titulo_original");
        if (string.IsNullOrWhiteSpace(title)) return null;
        int? year = Num(o, "ano") is double y && y > 1880 && y < 2100 ? (int)y : null;
        AppPaths.Log($"IA interpretou \"{Path.GetFileName(m.FilePath)}\" como \"{title}\" ({year}) conf={conf:0.00}");
        return new Query(title.Trim(), year);
    }

    async Task<Scored?> AskAiToPick(Movie m, List<Scored> cands)
    {
        // detalhes (duração e sinopse) ajudam a IA a escolher
        foreach (var c in cands) c.Details ??= await _tmdb.DetailsAsync(c.C.Id);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Arquivo: \"{Path.GetFileName(m.FilePath)}\"");
        sb.AppendLine($"Pasta: \"{Path.GetFileName(Path.GetDirectoryName(m.FilePath) ?? "")}\"");
        if (!m.Unidentified) sb.AppendLine($"Título detectado: \"{m.Title}\"" + (m.Year != null ? $" ({m.Year})" : ""));
        if (m.DurationSeconds > 60) sb.AppendLine($"Duração do arquivo: {Math.Round(m.DurationSeconds / 60)} minutos");
        if (!string.IsNullOrWhiteSpace(m.Synopsis)) sb.AppendLine($"Sinopse nos metadados: \"{Cut(m.Synopsis, 200)}\"");
        sb.AppendLine("Candidatos do TMDB:");
        for (int i = 0; i < cands.Count; i++)
        {
            var c = cands[i]; var d = c.Details;
            sb.AppendLine($"{i + 1}. \"{c.C.Title}\" (original: \"{c.C.OriginalTitle}\", ano: {c.C.Year?.ToString() ?? "?"}" +
                          (d?.Runtime > 0 ? $", {d.Runtime} min" : "") + $") — {Cut(d?.Overview ?? c.C.Overview, 140)}");
        }
        sb.AppendLine("Qual candidato é o arquivo? Responda {\"escolha\": número do candidato ou 0 se nenhum, \"confianca\": 0.0 a 1.0}.");
        var j = await _ai!.AskJsonAsync(SystemPrompt, sb.ToString());
        if (j is not { } o) return null;
        int n = (int)(Num(o, "escolha") ?? 0);
        double conf = Num(o, "confianca") ?? 0;
        if (n < 1 || n > cands.Count || conf < 0.6) return null;
        var pick = cands[n - 1];
        if (pick.Score < 0.55) return null; // a IA não pode escolher algo que nem parece com o nome
        AppPaths.Log($"IA escolheu \"{pick.C.Label}\" para \"{Path.GetFileName(m.FilePath)}\" conf={conf:0.00}");
        return pick;
    }

    static string Cut(string? s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "…").Replace("\n", " ").Replace("\"", "'");
    static string? Text(JsonElement o, string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Num(JsonElement o, string n)
    {
        if (!o.TryGetProperty(n, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }
}
