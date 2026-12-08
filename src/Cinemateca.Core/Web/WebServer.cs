using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Cinemateca.Core.Web;

/// <summary>
/// Ponto de extensão para transcodificação (ex.: ffmpeg) no futuro. Se devolver true, a resposta já foi escrita;
/// se devolver false (padrão), o arquivo original é enviado como está.
/// </summary>
public interface IStreamTranscoder
{
    Task<bool> TryServeAsync(HttpContext ctx, Movie movie, CancellationToken ct);
}

/// <summary>
/// Servidor web embutido (Kestrel) que expõe a biblioteca em JSON somente leitura e uma interface para TV.
/// Os arquivos de vídeo são abertos só para leitura (FileAccess.Read, FileShare.ReadWrite|Delete) e
/// resolvidos apenas pelo id do catálogo: nenhum caminho vindo do cliente é aceito.
/// </summary>
public sealed class WebServer : IAsyncDisposable
{
    readonly LibraryService _lib;
    WebApplication? _app;

    public IStreamTranscoder? Transcoder { get; set; }
    public int Port { get; private set; }
    public bool IsRunning => _app != null;
    public string? LastError { get; private set; }

    public WebServer(LibraryService lib) => _lib = lib;

    public static readonly Dictionary<string, string> VideoMime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".mov"] = "video/quicktime", [".mkv"] = "video/x-matroska",
        [".webm"] = "video/webm", [".avi"] = "video/x-msvideo", [".wmv"] = "video/x-ms-wmv", [".ts"] = "video/mp2t",
        [".m2ts"] = "video/mp2t", [".mts"] = "video/mp2t", [".mpg"] = "video/mpeg", [".mpeg"] = "video/mpeg",
        [".flv"] = "video/x-flv", [".3gp"] = "video/3gpp", [".ogv"] = "video/ogg",
    };
    static readonly Dictionary<string, string> StaticMime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "application/javascript; charset=utf-8",
        [".png"] = "image/png", [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon",
    };
    static string ImageMime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".webp" => "image/webp", ".bmp" => "image/bmp", ".gif" => "image/gif", _ => "image/jpeg",
    };

    public async Task StartAsync(int port)
    {
        await StopAsync();
        LastError = null;
        try
        {
            var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Any, port));
            var app = b.Build();
            Map(app);
            await app.StartAsync();
            _app = app; Port = port;
            AppPaths.Log($"Servidor web ativo na porta {port}");
        }
        catch (Exception ex)
        {
            LastError = ex is IOException ? $"A porta {port} já está em uso." : ex.Message;
            AppPaths.Log("Servidor web: " + ex);
        }
    }

    public async Task StopAsync()
    {
        var app = _app; _app = null;
        if (app == null) return;
        try { using var cts = new CancellationTokenSource(2000); await app.StopAsync(cts.Token); await app.DisposeAsync(); } catch (Exception ex) { AppPaths.Log("Parar servidor web: " + ex.Message); }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    // ---------------- rotas ----------------

    void Map(WebApplication app)
    {
        app.MapGet("/api/movies", () => Results.Json(_lib.GetMovies().OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase).Select(Summary)));
        app.MapGet("/api/movies/{id}", (string id) => _lib.FindById(id) is { } m ? Results.Json(Details(m)) : Results.NotFound());
        app.MapGet("/api/collections", () => Results.Json(Collections().Select(c => CollectionSummary(c))));
        app.MapGet("/api/collections/{id}", (string id) =>
        {
            var c = Collections().FirstOrDefault(x => x.Id == id);
            if (c == null) return Results.NotFound();
            return Results.Json(new
            {
                c.Id, c.Name, c.Overview, years = c.YearsText, count = c.Movies.Count,
                posterUrl = c.DisplayImage != null ? $"/api/collections/{c.Id}/poster" : null,
                movies = c.Movies.Select(Summary),
            });
        });
        app.MapGet("/api/movies/{id}/poster", (string id, HttpContext ctx) => ServeImage(ctx, _lib.FindById(id)?.DisplayImage));
        app.MapGet("/api/movies/{id}/backdrop", (string id, HttpContext ctx) => ServeImage(ctx, _lib.FindById(id)?.WideImage));
        app.MapGet("/api/collections/{id}/poster", (string id, HttpContext ctx) => ServeImage(ctx, Collections().FirstOrDefault(x => x.Id == id)?.DisplayImage));
        app.MapGet("/api/movies/{id}/stream", StreamAsync);
        app.MapMethods("/api/movies/{id}/stream", new[] { "HEAD" }, StreamAsync);

        app.MapGet("/", (HttpContext ctx) => ServeStatic(ctx, "index.html"));
        app.MapGet("/{file}", (string file, HttpContext ctx) => ServeStatic(ctx, file));
    }

    /// <summary>Coleções com os filmes, na mesma ordem do app (CollectionBuilder já os ordena).</summary>
    List<MovieCollection> Collections() => _lib.GetCollections().Where(c => c.Movies.Count > 0)
        .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    static object Summary(Movie m) => new
    {
        id = m.Id, title = m.Title, originalTitle = m.OriginalTitle, year = m.Year, rating = m.Rating, collectionId = m.CollectionId,
        durationSeconds = m.DurationSeconds, positionSeconds = m.PositionSeconds, canResume = m.CanResume, progress = m.Progress,
        watched = m.Watched, unidentified = m.Unidentified, needsReview = m.NeedsReview, addedAt = m.AddedAt, lastPlayed = m.LastPlayed,
        posterUrl = m.DisplayImage != null ? $"/api/movies/{m.Id}/poster" : null,
        backdropUrl = m.WideImage != null ? $"/api/movies/{m.Id}/backdrop" : null,
    };

    object Details(Movie m) => new
    {
        id = m.Id, title = m.Title, originalTitle = m.OriginalTitle, year = m.Year, rating = m.Rating,
        synopsis = m.Synopsis, genre = m.Genre, durationSeconds = m.DurationSeconds, positionSeconds = m.PositionSeconds,
        canResume = m.CanResume, watched = m.Watched, infoLine = m.InfoLine, unidentified = m.Unidentified, resolution = m.ResolutionText, videoCodec = m.VideoCodec, audioCodec = m.AudioCodec,
        container = Path.GetExtension(m.FilePath).TrimStart('.').ToLowerInvariant(),
        collectionId = m.CollectionId, collectionName = _lib.CollectionOf(m)?.Name,
        posterUrl = m.DisplayImage != null ? $"/api/movies/{m.Id}/poster" : null,
        backdropUrl = m.WideImage != null ? $"/api/movies/{m.Id}/backdrop" : null,
        streamUrl = $"/api/movies/{m.Id}/stream",
        mimeType = VideoMime.GetValueOrDefault(Path.GetExtension(m.FilePath), "application/octet-stream"),
    };

    static object CollectionSummary(MovieCollection c) => new
    {
        id = c.Id, name = c.Name, years = c.YearsText, count = c.Movies.Count,
        lastPlayed = c.Movies.Select(m => m.LastPlayed).Max(),
        posterUrl = c.DisplayImage != null ? $"/api/collections/{c.Id}/poster" : null,
    };

    static IResult ServeImage(HttpContext ctx, string? path)
    {
        if (path == null || !File.Exists(path)) return Results.NotFound();
        var fi = new FileInfo(path);
        var etag = new EntityTagHeaderValue($"\"{fi.Length:x}-{fi.LastWriteTimeUtc.Ticks:x}\"");
        ctx.Response.Headers.CacheControl = "public, max-age=86400";
        return Results.File(path, ImageMime(path), lastModified: fi.LastWriteTimeUtc, entityTag: etag);
    }

    static IResult ServeStatic(HttpContext ctx, string file)
    {
        if (!StaticMime.TryGetValue(Path.GetExtension(file), out var mime)) return Results.NotFound();
        var s = typeof(WebServer).Assembly.GetManifestResourceStream("wwwroot/" + file);
        if (s == null) return Results.NotFound();
        ctx.Response.Headers.CacheControl = "no-cache";
        return Results.Stream(s, mime);
    }

    async Task StreamAsync(string id, HttpContext ctx)
    {
        var m = _lib.FindById(id);
        if (m == null || string.IsNullOrEmpty(m.FilePath) || !File.Exists(m.FilePath)) { ctx.Response.StatusCode = 404; return; }
        if (Transcoder != null && await Transcoder.TryServeAsync(ctx, m, ctx.RequestAborted)) return;
        await SendFileAsync(ctx, m.FilePath, VideoMime.GetValueOrDefault(Path.GetExtension(m.FilePath), "application/octet-stream"));
    }

    /// <summary>Envia o arquivo inteiro (200) ou um trecho (206) conforme o cabeçalho Range. Só leitura.</summary>
    public static async Task SendFileAsync(HttpContext ctx, string path, string mime)
    {
        var res = ctx.Response;
        FileStream fs;
        try { fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan); }
        catch (Exception ex) { AppPaths.Log("Stream: " + ex.Message); res.StatusCode = 404; return; }
        await using var _ = fs;
        long len = fs.Length, start = 0, end = len - 1;
        res.Headers.AcceptRanges = "bytes";
        res.ContentType = mime;
        res.Headers.CacheControl = "no-cache";

        var range = ctx.Request.Headers.Range.ToString();
        if (!string.IsNullOrEmpty(range))
        {
            if (!TryParseRange(range, len, out start, out end))
            {
                res.StatusCode = 416;
                res.Headers.ContentRange = $"bytes */{len}";
                return;
            }
            res.StatusCode = 206;
            res.Headers.ContentRange = $"bytes {start}-{end}/{len}";
        }
        else res.StatusCode = 200;

        long count = len == 0 ? 0 : end - start + 1;
        res.ContentLength = count;
        if (HttpMethods.IsHead(ctx.Request.Method) || count == 0) return;

        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[256 * 1024];
        var ct = ctx.RequestAborted;
        try
        {
            while (count > 0)
            {
                int n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, count)), ct);
                if (n <= 0) break;
                await res.Body.WriteAsync(buf.AsMemory(0, n), ct);
                count -= n;
            }
        }
        catch (OperationCanceledException) { } // a TV fechou a conexão (pulou para outro ponto)
        catch (IOException) { }
    }

    /// <summary>Aceita um único intervalo: "bytes=a-b", "bytes=a-" ou "bytes=-n".</summary>
    public static bool TryParseRange(string header, long len, out long start, out long end)
    {
        start = 0; end = len - 1;
        if (len <= 0 || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var spec = header[6..].Split(',')[0].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0) return false;
        var a = spec[..dash].Trim(); var b = spec[(dash + 1)..].Trim();
        if (a.Length == 0)
        {
            if (!long.TryParse(b, out var suffix) || suffix <= 0) return false;
            start = Math.Max(0, len - suffix);
            return true;
        }
        if (!long.TryParse(a, out start) || start < 0 || start >= len) return false;
        if (b.Length > 0)
        {
            if (!long.TryParse(b, out end) || end < start) return false;
            end = Math.Min(end, len - 1);
        }
        return true;
    }

    // ---------------- endereço na rede ----------------

    /// <summary>IPv4 da rede local (prefere a interface com gateway, ignorando virtuais/loopback).</summary>
    public static string? LanAddress()
    {
        try
        {
            var best = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => (n, p: n.GetIPProperties()))
                .Where(x => x.p.UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                .OrderByDescending(x => x.p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .ThenBy(x => IsVirtual(x.n) ? 1 : 0)
                .FirstOrDefault();
            return best.p?.UnicastAddresses.First(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Address.ToString();
        }
        catch { return null; }
    }

    static bool IsVirtual(NetworkInterface n)
    {
        var d = (n.Description + " " + n.Name).ToLowerInvariant();
        return d.Contains("virtual") || d.Contains("vmware") || d.Contains("hyper-v") || d.Contains("vethernet") || d.Contains("wsl") || d.Contains("vpn") || d.Contains("tap");
    }
}
