using System.Net.Http.Headers;
using System.Text.Json;

namespace Cinemateca.Core;

/// <summary>Cliente opcional do TMDB (só usado se houver chave nas configurações).</summary>
public class TmdbClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly string _key;
    public TmdbClient(string key) { _key = key.Trim(); }

    public record Result(int Id, string Title, string? OriginalTitle, int? Year, string? Overview, string? PosterUrl, int? CollectionId, string? CollectionName, string? CollectionPosterUrl);

    async Task<JsonDocument?> Get(string path)
    {
        var url = "https://api.themoviedb.org/3" + path;
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (_key.Length > 40) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        else req.RequestUri = new Uri(url + (url.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(_key));
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) { AppPaths.Log($"TMDB {(int)resp.StatusCode} em {path.Split('?')[0]}"); return null; }
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
    }

    public async Task<bool> TestAsync() { using var d = await Get("/configuration"); return d != null; }

    public async Task<Result?> FindAsync(string title, int? year)
    {
        var q = $"/search/movie?language=pt-BR&include_adult=false&query={Uri.EscapeDataString(title)}" + (year != null ? $"&year={year}" : "");
        using var doc = await Get(q);
        if (doc == null) return null;
        var results = doc.RootElement.GetProperty("results");
        if (results.GetArrayLength() == 0)
        {
            if (year == null) return null;
            return await FindAsync(title, null);
        }
        // escolhe o mais parecido
        var nt = TextUtil.Normalize(title);
        JsonElement best = results[0]; double bestScore = -1;
        foreach (var r in results.EnumerateArray().Take(8))
        {
            var t = TextUtil.Normalize(r.GetProperty("title").GetString() ?? "");
            var ot = TextUtil.Normalize(r.TryGetProperty("original_title", out var o) ? o.GetString() ?? "" : "");
            double sc = Math.Max(TextUtil.Similarity(nt, t), TextUtil.Similarity(nt, ot));
            if (year != null && r.TryGetProperty("release_date", out var rd) && rd.GetString() is { Length: >= 4 } ds && ds.StartsWith(year.ToString()!)) sc += 0.3;
            if (sc > bestScore) { bestScore = sc; best = r; }
        }
        int id = best.GetProperty("id").GetInt32();
        using var det = await Get($"/movie/{id}?language=pt-BR");
        var e = det?.RootElement ?? best;
        string? Str(JsonElement el, string n) => el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int? yr = Str(e, "release_date") is { Length: >= 4 } rds && int.TryParse(rds[..4], out var yy) ? yy : null;
        string? poster = Str(e, "poster_path");
        int? cid = null; string? cname = null; string? cposter = null;
        if (e.TryGetProperty("belongs_to_collection", out var bc) && bc.ValueKind == JsonValueKind.Object)
        {
            cid = bc.GetProperty("id").GetInt32(); cname = Str(bc, "name"); cposter = Str(bc, "poster_path");
        }
        string Img(string p) => "https://image.tmdb.org/t/p/w500" + p;
        return new Result(id, Str(e, "title") ?? title, Str(e, "original_title"), yr, Str(e, "overview"),
            poster != null ? Img(poster) : null, cid, cname, cposter != null ? Img(cposter) : null);
    }

    public static async Task<string?> DownloadImageAsync(string url, string fileNoExt)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
            var p = fileNoExt + Path.GetExtension(new Uri(url).AbsolutePath);
            await File.WriteAllBytesAsync(p, bytes);
            return p;
        }
        catch { return null; }
    }
}
