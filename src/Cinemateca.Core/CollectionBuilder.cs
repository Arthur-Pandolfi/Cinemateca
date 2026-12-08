using System.Text.RegularExpressions;

namespace Cinemateca.Core;

/// <summary>Agrupa filmes em coleções (sagas/trilogias) automaticamente.</summary>
public static class CollectionBuilder
{
    public static void Rebuild(LibraryData data)
    {
        var movies = data.Movies;
        // 1) chave candidata de cada filme (não travado pelo usuário)
        var keyOf = new Dictionary<Movie, (string Key, string Name)>();
        foreach (var m in movies)
        {
            if (m.UserSetCollection || m.Unidentified) continue;
            // 0) coleção escrita nos metadados do arquivo tem prioridade
            if (!string.IsNullOrWhiteSpace(m.MetaCollection))
            {
                var mc = CleanCollectionName(m.MetaCollection!);
                if (mc.Length == 0) mc = m.MetaCollection!.Trim();
                var frm = FranchiseCatalog.Match(mc);
                keyOf[m] = frm != null ? ("fr:" + TextUtil.Normalize(frm), frm)
                    : ("meta:" + TextUtil.Normalize(mc), mc);
                continue;
            }
            var fr = FranchiseCatalog.Match(m.Title, m.OriginalTitle, m.TmdbCollectionName, Path.GetFileNameWithoutExtension(m.FilePath));
            if (fr != null) { keyOf[m] = ("fr:" + TextUtil.Normalize(fr), fr); continue; }
            if (m.TmdbCollectionId != null && !string.IsNullOrEmpty(m.TmdbCollectionName))
            { keyOf[m] = ("tmdb:" + m.TmdbCollectionId, CleanCollectionName(m.TmdbCollectionName!)); continue; }
        }

        // 1b) filmes sem tag cujo título começa pelo nome de uma coleção dos metadados entram nela
        var metaGroups = keyOf.Values.Where(v => v.Key.StartsWith("meta:")).Distinct()
            .Select(v => (v.Key, v.Name, Norm: TextUtil.Normalize(v.Name))).Where(v => v.Norm.Length >= 4).OrderByDescending(v => v.Norm.Length).ToList();
        foreach (var m in movies.Where(m => !m.UserSetCollection && !m.Unidentified && !keyOf.ContainsKey(m)).ToList())
        {
            var nt = TextUtil.Normalize(m.Title);
            foreach (var g in metaGroups)
                if (nt == g.Norm || nt.StartsWith(g.Norm + " ")) { keyOf[m] = (g.Key, g.Name); break; }
        }

        // 2) similaridade de títulos para os restantes (sequências com mesmo título-base)
        var rest = movies.Where(m => !m.UserSetCollection && !m.Unidentified && !keyOf.ContainsKey(m)).ToList();
        var baseOf = rest.ToDictionary(m => m, m => TitleParser.BaseKey(m.Title));
        var normOf = rest.ToDictionary(m => m, m => TextUtil.Normalize(m.Title));
        var parent = rest.ToDictionary(m => m, m => m);
        Movie Find(Movie x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Union(Movie a, Movie b) { var ra = Find(a); var rb = Find(b); if (ra != rb) parent[ra] = rb; }
        for (int i = 0; i < rest.Count; i++)
            for (int j = i + 1; j < rest.Count; j++)
            {
                var a = rest[i]; var b = rest[j];
                string ba = baseOf[a], bb = baseOf[b];
                if (ba.Length < 3 || bb.Length < 3) continue;
                bool same = ba == bb && (ba.Length >= 4 || a.SequenceNumber != null || b.SequenceNumber != null);
                // "shrek" é prefixo (palavra inteira) de "shrek terceiro"
                bool prefix = (ba.Length >= 4 && normOf[b].StartsWith(ba + " ")) || (bb.Length >= 4 && normOf[a].StartsWith(bb + " "));
                bool similar = ba.Length >= 6 && bb.Length >= 6 && TextUtil.Similarity(ba, bb) >= 0.88;
                if (same || prefix || similar) Union(a, b);
            }
        foreach (var g in rest.GroupBy(Find).Where(g => g.Count() >= 2))
        {
            var first = g.OrderBy(m => m.Year ?? 9999).ThenBy(m => m.SequenceNumber ?? 0).First();
            var shortest = g.Select(m => baseOf[m]).OrderBy(b => b.Length).First();
            var name = DisplayBase(first.Title);
            foreach (var m in g) keyOf[m] = ("base:" + shortest, name);
        }

        // 3) monta/reaproveita coleções
        var byKey = data.Collections.Where(c => c.Key != null).ToDictionary(c => c.Key!, c => c);
        var groups = keyOf.GroupBy(kv => kv.Value.Key).ToList();
        var usedKeys = new HashSet<string>();
        foreach (var g in groups)
        {
            var list = g.Select(kv => kv.Key).ToList();
            // coleção automática só com 2+ filmes, a não ser que já exista
            bool strongMeta = g.Key.StartsWith("meta:") && list.Any(m => !string.IsNullOrEmpty(m.MetaCollection) && !m.MetaCollectionIsAlbum);
            if (list.Count < 2 && !byKey.ContainsKey(g.Key) && !strongMeta) { foreach (var m in list) m.CollectionId = null; continue; }
            if (!byKey.TryGetValue(g.Key, out var col))
            {
                col = new MovieCollection { Key = g.Key, Name = g.First().Value.Name };
                data.Collections.Add(col); byKey[g.Key] = col;
            }
            else if (!col.UserRenamed) col.Name = g.First().Value.Name;
            usedKeys.Add(g.Key);
            foreach (var m in list) m.CollectionId = col.Id;
        }
        // filmes sem chave e sem travamento saem das coleções automáticas
        foreach (var m in movies.Where(m => !m.UserSetCollection && !keyOf.ContainsKey(m))) m.CollectionId = null;

        // 4) remove coleções automáticas vazias/com 1 filme e liga Movies
        foreach (var c in data.Collections) c.Movies = movies.Where(m => m.CollectionId == c.Id).ToList();
        data.Collections.RemoveAll(c => !c.UserCreated && (c.Movies.Count == 0 || (c.Movies.Count == 1 && c.Movies[0].UserSetCollection == false && !(c.Key?.StartsWith("meta:") == true && !c.Movies[0].MetaCollectionIsAlbum && !string.IsNullOrEmpty(c.Movies[0].MetaCollection)))));
        foreach (var m in movies) if (m.CollectionId != null && data.Collections.All(c => c.Id != m.CollectionId)) m.CollectionId = null;
        foreach (var c in data.Collections) c.Movies = Order(c.Movies);
    }

    public static List<Movie> Order(IEnumerable<Movie> movies)
    {
        var list = movies.ToList();
        bool allYears = list.All(m => m.Year != null);
        // quando a ordem vem dos metadados (faixa/episódio), quem não tem número vai para o fim
        bool metaSeq = list.Any(m => m.MetaSequence != null);
        int Seq(Movie m) => m.SequenceNumber ?? (metaSeq ? 999 : 1);
        if (allYears)
            return list.OrderBy(m => m.Year).ThenBy(Seq).ThenBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        return list.OrderBy(Seq).ThenBy(m => m.Year ?? 9999).ThenBy(m => m.Title.Length)
                   .ThenBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string CleanCollectionName(string n)
    {
        n = Regex.Replace(n, @"\s*[-–:]?\s*(Cole[cç][aã]o|Collection|Saga|Trilogia|Trilogy)\s*$", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"^\s*(Cole[cç][aã]o|Collection)\s*(de|do|da)?\s*", "", RegexOptions.IgnoreCase);
        return n.Trim();
    }

    static string DisplayBase(string title)
    {
        var main = Regex.Split(title, @"\s*[:–]\s*|\s+-\s+")[0].Trim();
        main = Regex.Replace(main, @"\s+(\d{1,2}|II|III|IV|V|VI|VII|VIII|IX|X)$", "", RegexOptions.IgnoreCase).Trim();
        return main.Length > 0 ? main : title;
    }
}
