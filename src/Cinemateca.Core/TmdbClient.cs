using System.Net.Http.Headers;
using System.Text.Json;

namespace Cinemateca.Core;

/// <summary>Cliente do TMDB (só usado se houver chave nas configurações).</summary>
public class TmdbClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    /// <summary>Endereços da API (trocados nos testes).</summary>
    public static string ApiBase = Environment.GetEnvironmentVariable("CINEMATECA_TMDB_API") ?? "https://api.themoviedb.org/3";
    public static string ImageBase = Environment.GetEnvironmentVariable("CINEMATECA_TMDB_IMG") ?? "https://image.tmdb.org/t/p/";

    readonly string _key;
    public TmdbClient(string key) { _key = key.Trim(); }

    /// <summary>Resultado da busca (leve, sem detalhes).</summary>
    public record Candidate(int Id, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterPath, double Popularity)
    {
        public string? PosterUrl => PosterPath != null ? ImageBase + "w342" + PosterPath : null;
        public string Label => Title + (Year != null ? $" ({Year})" : "");
    }

    /// <summary>Detalhes completos de um filme.</summary>
    public record Result(int Id, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterUrl,
                         int? CollectionId, string? CollectionName, string? CollectionPosterUrl, int Runtime, List<string> Genres)
    {
        public string? BackdropUrl { get; init; }
    }

    async Task<JsonDocument?> Get(string path)
    {
        var url = ApiBase + path;
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (_key.Length > 40) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        else req.RequestUri = new Uri(url + (url.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(_key));
        for (int attempt = 0; ; attempt++)
        {
            using var resp = await Http.SendAsync(Clone(req));
            // limite de requisições: espera e tenta de novo
            if ((int)resp.StatusCode == 429 && attempt < 3)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * (attempt + 1));
                await Task.Delay(wait);
                continue;
            }
            if (!resp.IsSuccessStatusCode) { AppPaths.Log($"TMDB {(int)resp.StatusCode} em {path.Split('?')[0]}"); return null; }
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        }
    }

    static HttpRequestMessage Clone(HttpRequestMessage r)
    {
        var c = new HttpRequestMessage(r.Method, r.RequestUri);
        foreach (var h in r.Headers) c.Headers.TryAddWithoutValidation(h.Key, h.Value);
        return c;
    }

    static string? Str(JsonElement el, string n) => el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int? YearOf(string? date) => date is { Length: >= 4 } && int.TryParse(date[..4], out var y) ? y : null;

    public async Task<bool> TestAsync() { using var d = await Get("/configuration"); return d != null; }

    /// <summary>Busca candidatos pelo título (com e sem ano).</summary>
    public async Task<List<Candidate>> SearchAsync(string title, int? year)
    {
        var list = new List<Candidate>();
        if (string.IsNullOrWhiteSpace(title)) return list;
        async Task Run(int? y)
        {
            var q = $"/search/movie?language=pt-BR&include_adult=false&query={Uri.EscapeDataString(title.Trim())}" + (y != null ? $"&year={y}" : "");
            using var doc = await Get(q);
            if (doc == null || !doc.RootElement.TryGetProperty("results", out var results)) return;
            foreach (var r in results.EnumerateArray().Take(10))
            {
                int id = r.GetProperty("id").GetInt32();
                if (list.Any(c => c.Id == id)) continue;
                list.Add(new Candidate(id, Str(r, "title") ?? "", Str(r, "original_title"), YearOf(Str(r, "release_date")), Str(r, "overview"),
                    Str(r, "poster_path"), r.TryGetProperty("popularity", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0));
            }
        }
        if (year != null) await Run(year);
        // sem ano também: o ano do arquivo pode estar errado (ano do lançamento no Brasil, do DVD...)
        if (list.Count < 3) await Run(null);
        return list;
    }

    public async Task<Result?> DetailsAsync(int id)
    {
        using var det = await Get($"/movie/{id}?language=pt-BR");
        if (det == null) return null;
        var e = det.RootElement;
        string? poster = Str(e, "poster_path");
        string? backdrop = Str(e, "backdrop_path");
        int? cid = null; string? cname = null; string? cposter = null;
        if (e.TryGetProperty("belongs_to_collection", out var bc) && bc.ValueKind == JsonValueKind.Object)
        {
            cid = bc.GetProperty("id").GetInt32(); cname = Str(bc, "name"); cposter = Str(bc, "poster_path");
        }
        var genres = new List<string>();
        if (e.TryGetProperty("genres", out var gs) && gs.ValueKind == JsonValueKind.Array)
            foreach (var g in gs.EnumerateArray()) if (Str(g, "name") is { } gn) genres.Add(gn);
        int runtime = e.TryGetProperty("runtime", out var rt) && rt.ValueKind == JsonValueKind.Number ? rt.GetInt32() : 0;
        var overview = Str(e, "overview");
        // sem sinopse em português: tenta em inglês
        if (string.IsNullOrWhiteSpace(overview))
        {
            using var en = await Get($"/movie/{id}?language=en-US");
            if (en != null) overview = Str(en.RootElement, "overview");
        }
        return new Result(id, Str(e, "title") ?? "", Str(e, "original_title"), YearOf(Str(e, "release_date")), overview,
            poster != null ? ImageBase + "w500" + poster : null, cid, cname, cposter != null ? ImageBase + "w500" + cposter : null, runtime, genres)
        { BackdropUrl = backdrop != null ? ImageBase + "w1280" + backdrop : null };
    }

    /// <summary>Converte um id do IMDb (tt1234567) no id do filme no TMDB.</summary>
    public async Task<int?> FindByImdbAsync(string imdbId)
    {
        using var d = await Get($"/find/{Uri.EscapeDataString(imdbId)}?external_source=imdb_id");
        if (d == null || !d.RootElement.TryGetProperty("movie_results", out var r) || r.GetArrayLength() == 0) return null;
        return r[0].GetProperty("id").GetInt32();
    }

    /// <summary>Só os endereços da capa (em pé) e da imagem de fundo (deitada) de um filme.</summary>
    public async Task<(string? Poster, string? Backdrop)?> ImagesAsync(int id)
    {
        using var d = await Get($"/movie/{id}?language=pt-BR");
        if (d == null) return null;
        var p = Str(d.RootElement, "poster_path");
        var b = Str(d.RootElement, "backdrop_path");
        return (p != null ? ImageBase + "w500" + p : null, b != null ? ImageBase + "w1280" + b : null);
    }

    /// <summary>Baixa uma imagem para um caminho fixo, substituindo a anterior só se o download der certo.</summary>
    public static async Task<string?> DownloadImageToAsync(string url, string file)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
            if (bytes.Length < 100) return null;
            var tmp = file + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes);
            File.Move(tmp, file, overwrite: true);
            return file;
        }
        catch (Exception ex) { AppPaths.Log("Imagem: " + ex.Message); return null; }
    }

    /// <summary>Compatibilidade: melhor resultado direto.</summary>
    public async Task<Result?> FindAsync(string title, int? year)
    {
        var c = await SearchAsync(title, year);
        if (c.Count == 0) return null;
        var best = c.OrderByDescending(x => ScoreTitle(x, title, year)).First();
        return await DetailsAsync(best.Id);
    }

    /// <summary>Nota de 0 a ~1,3 de quanto o candidato combina com o título/ano procurados.</summary>
    public static double ScoreTitle(Candidate c, string title, int? year)
    {
        var nt = Norm(title);
        double sim = Math.Max(TextUtil.Similarity(nt, Norm(c.Title)), TextUtil.Similarity(nt, Norm(c.OriginalTitle ?? "")));
        // "Shrek" x "Shrek 2": título contido não é o mesmo filme, a não ser que só falte subtítulo
        if (year != null && c.Year != null)
        {
            int d = Math.Abs(year.Value - c.Year.Value);
            sim += d == 0 ? 0.25 : d == 1 ? 0.12 : d <= 3 ? -0.05 : -0.3;
        }
        return sim;
    }

    static string Norm(string s) => TextUtil.Normalize(s.Replace(":", " ").Replace("-", " "));

    public static async Task<string?> DownloadImageAsync(string url, string fileNoExt)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
            if (bytes.Length < 100) return null;
            var p = fileNoExt + Path.GetExtension(new Uri(url).AbsolutePath);
            await File.WriteAllBytesAsync(p, bytes);
            return p;
        }
        catch { return null; }
    }
}
