using System.Text.RegularExpressions;

namespace Cinemateca.Core;

public record ParsedName(string Title, int? Year, int? Sequence, bool IsGeneric);

public static class TitleParser
{
    static readonly string[] JunkTokens =
    {
        "2160p","1080p","1080i","720p","576p","480p","360p","4k","uhd","fhd","hd","sd","bluray","blu ray","bdrip","brrip","bdremux","remux","webrip","web dl","webdl","web",
        "hdrip","dvdrip","dvdscr","dvd","hdtv","hdcam","cam","ts","x264","x265","h264","h 264","h265","h 265","hevc","avc","xvid","divx","aac","ac3","eac3","dts","ddp5","dd5","atmos",
        "10bit","8bit","hdr","hdr10","dv","sdr","dual","dual audio","dublado","dub","legendado","leg","nacional","multi","proper","repack","extended","unrated","directors cut",
        "remastered","imax","amzn","nf","dsnp","hmax","yts","yify","rarbg","torrent","mkv","mp4","avi","completo","full","pt br","ptbr","pt","eng","ingles","portugues"
    };

    static readonly Regex JunkRegex = new(@"\b(" + string.Join("|", JunkTokens.Select(t => Regex.Escape(t).Replace("\\ ", "\\s"))) + @")\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "video","videos","vid","movie","movies","filme","filmes","clip","clipe","download","downloads","file","arquivo","img","mov","dsc","mvi","vlc","record","recording",
        "gravacao","screen","screencast","captura","tmp","temp","untitled","sem","titulo","novo","new","output","final","teste","test","sample","whatsapp","wa","pxl","gopr",
        "gp","trim","export","edit","render","vauth","stream","media","play","watch","part","parte","copy","copia","de","do","da","x"
    };

    public static ParsedName Parse(string fileNameOrTitle, bool isFileName = true)
    {
        string raw = isFileName ? Path.GetFileNameWithoutExtension(fileNameOrTitle) : fileNameOrTitle;
        if (IsGenericName(raw)) return new ParsedName(raw, null, null, true);

        string s = raw;
        // remove [grupos] e {tags}
        s = Regex.Replace(s, @"\[[^\]]*\]|\{[^}]*\}", " ");
        // separadores
        if (isFileName || !s.Contains(' '))
        {
            s = Regex.Replace(s, @"(?<=\p{L})\.(?=\p{L}\.)", " "); // a.b.c
            s = s.Replace('_', ' ').Replace('.', ' ');
        }
        s = Regex.Replace(s, @"\s+", " ").Trim();

        int? year = null;
        string title = s;
        // ano: primeira ocorrência de 19xx/20xx que não está no início
        var ym = Regex.Matches(s, @"(?<![\d])(?:\(|\[)?((?:19|20)\d{2})(?:\)|\])?(?![\d])");
        foreach (Match m in ym)
        {
            if (m.Index == 0) continue;
            int y = int.Parse(m.Groups[1].Value);
            if (y < 1900 || y > DateTime.Now.Year + 2) continue;
            var before = s[..m.Index].Trim(' ', '-', '(', '[');
            if (before.Length == 0) continue;
            year = y;
            title = before;
            break;
        }
        // remove lixo técnico
        var jm = JunkRegex.Match(title);
        if (jm.Success && jm.Index > 0) title = title[..jm.Index];
        title = Regex.Replace(title, @"\([^)]*\)", " ");
        title = Regex.Replace(title, @"\s+", " ").Trim(' ', '-', '–', ',', '(', ')', '[', ']', '+');
        // " - " como separador de subtítulo => ":" é mais bonito
        title = Regex.Replace(title, @"\s+-\s+", " - ");
        if (title.Length == 0) return new ParsedName(raw, year, null, true);
        title = TextUtil.SmartTitleCase(title);
        return new ParsedName(title, year, SequenceOf(title), false);
    }

    /// <summary>Nome genérico, como "video_2026-12-07_001" ou "VID20261207".</summary>
    public static bool IsGenericName(string name)
    {
        var n = TextUtil.Normalize(name);
        if (n.Length == 0) return true;
        // guid/hash
        if (Regex.IsMatch(name, @"^[0-9a-fA-F\-]{16,}$")) return true;
        var words = Regex.Split(n, @"[^a-z]+").Where(w => w.Length > 0).ToList();
        var meaningful = words.Where(w => !GenericWords.Contains(w) && w.Length > 1).ToList();
        if (meaningful.Count == 0) return true;
        // muitas sequências de dígitos e só 1 palavra curta (ex.: "img 2026 12 07 abc")
        int letters = n.Count(char.IsLetter), digits = n.Count(char.IsDigit);
        if (meaningful.Sum(w => w.Length) <= 2 && digits > letters) return true;
        return false;
    }

    /// <summary>Número da sequência (ex: "Toy Story 3" = 3, "Rocky II" = 2, "Episódio IV" = 4).</summary>
    public static int? SequenceOf(string title)
    {
        var n = TextUtil.Normalize(title);
        var m = Regex.Match(n, @"\b(?:episodio|episode|parte|part|capitulo|chapter|volume|vol)\s+(\d{1,2}|[ivx]{1,4})\b");
        if (m.Success) return ToNum(m.Groups[1].Value);
        // número antes de subtítulo ou no fim: "velozes e furiosos 7", "toy story 3", "rocky ii"
        string main = Regex.Split(title, @"\s*[:–]\s*|\s+-\s+")[0];
        var mn = TextUtil.Normalize(main);
        m = Regex.Match(mn, @"\s(\d{1,2}|ii|iii|iv|v|vi|vii|viii|ix|x)$");
        if (m.Success) return ToNum(m.Groups[1].Value);
        m = Regex.Match(n, @"^(\d{1,2})\s");
        return null;
    }

    static int? ToNum(string v) => int.TryParse(v, out var i) ? i : TextUtil.RomanToInt(v);

    /// <summary>Título-base para agrupar sequências: sem subtítulo e sem número final.</summary>
    public static string BaseKey(string title)
    {
        string main = Regex.Split(title, @"\s*[:–]\s*|\s+-\s+")[0];
        var n = TextUtil.Normalize(main);
        n = Regex.Replace(n, @"\s(\d{1,2}|ii|iii|iv|v|vi|vii|viii|ix|x)$", "");
        n = Regex.Replace(n, @"\s(parte|part|capitulo|chapter|episodio|episode|vol|volume)$", "");
        n = Regex.Replace(n, @"^(o|a|os|as|the)\s", "");
        return n.Trim();
    }

    /// <summary>Verifica se um título vindo dos metadados é aproveitável.</summary>
    public static bool IsGoodMetadataTitle(string? t, string filePath)
    {
        if (string.IsNullOrWhiteSpace(t)) return false;
        t = t.Trim();
        if (t.Length < 2) return false;
        var fn = Path.GetFileNameWithoutExtension(filePath);
        if (string.Equals(t, fn, StringComparison.OrdinalIgnoreCase) || string.Equals(t, Path.GetFileName(filePath), StringComparison.OrdinalIgnoreCase))
            return !IsGenericName(t) && !LooksLikeReleaseName(t);
        if (IsGenericName(t)) return false;
        if (LooksLikeReleaseName(t)) return false;
        if (Regex.IsMatch(t, @"(www\.|https?://|\.com\b|\.net\b|\.org\b|\.to\b)", RegexOptions.IgnoreCase)) return false;
        if (Regex.IsMatch(t, @"^(title|untitled|sem t[ií]tulo|video|movie|filme|unknown|desconhecido)$", RegexOptions.IgnoreCase)) return false;
        return true;
    }

    public static bool LooksLikeReleaseName(string t) =>
        (t.Count(c => c == '.') >= 3 || t.Count(c => c == '_') >= 3) && !t.Contains(' ') || JunkRegex.Matches(t).Count >= 2;
}
