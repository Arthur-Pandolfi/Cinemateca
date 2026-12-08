using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Cinemateca.Core;

public static class TextUtil
{
    public static string RemoveAccents(string s)
    {
        var n = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(n.Length);
        foreach (var c in n)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>minúsculas, sem acento, só letras/números separados por espaço.</summary>
    public static string Normalize(string s)
    {
        s = RemoveAccents(s).ToLowerInvariant().Replace("&", " and ");
        s = Regex.Replace(s, @"[^a-z0-9]+", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
    { "e","a","o","as","os","de","da","do","das","dos","em","no","na","nos","nas","para","com","por","um","uma","the","of","and","in","on","at","to","for","a","an","y","el","la","los","las","del" };

    public static string SmartTitleCase(string s)
    {
        if (s.Length == 0) return s;
        bool hasLower = s.Any(char.IsLower), hasUpper = s.Any(char.IsUpper);
        if (hasLower && hasUpper) return s; // já tem capitalização própria
        var words = s.ToLower(CultureInfo.GetCultureInfo("pt-BR")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            var w = words[i];
            if (IsRoman(w)) { words[i] = w.ToUpperInvariant(); continue; }
            if (i > 0 && SmallWords.Contains(w)) continue;
            words[i] = char.ToUpper(w[0], CultureInfo.GetCultureInfo("pt-BR")) + w[1..];
        }
        return string.Join(' ', words);
    }

    public static bool IsRoman(string w) => Regex.IsMatch(w, @"^(ii|iii|iv|vi|vii|viii|ix|xi|xii)$", RegexOptions.IgnoreCase);

    public static int? RomanToInt(string w) => w.ToLowerInvariant() switch
    {
        "i" => 1, "ii" => 2, "iii" => 3, "iv" => 4, "v" => 5, "vi" => 6, "vii" => 7, "viii" => 8, "ix" => 9, "x" => 10, "xi" => 11, "xii" => 12, _ => null
    };

    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name) sb.Append(invalid.Contains(c) ? (c == ':' ? " -" : "") : c);
        var r = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.');
        if (r.Length > 150) r = r[..150].Trim();
        return r.Length == 0 ? "video" : r;
    }

    /// <summary>Similaridade 0..1 (Levenshtein normalizado).</summary>
    public static double Similarity(string a, string b)
    {
        if (a == b) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        var d = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = d[0]; d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return 1.0 - (double)d[b.Length] / Math.Max(a.Length, b.Length);
    }
}
