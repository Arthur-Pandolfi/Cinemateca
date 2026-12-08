using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Cinemateca.Core;

public enum DownloadStatus { Queued, Downloading, Completed, Error, Canceled }

public class DownloadItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null, params string[] also)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        foreach (var a in also) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(a));
    }

    public string Url { get; init; } = "";
    public string? Title { get; init; }
    public string Folder { get; set; } = "";
    public DateTime AddedAt { get; } = DateTime.Now;

    string _fileName = "";
    public string FileName { get => _fileName; set => Set(ref _fileName, value, nameof(FileName), nameof(DisplayName)); }
    public string DisplayName => !string.IsNullOrWhiteSpace(Title) ? Title! : (string.IsNullOrEmpty(FileName) ? ShortUrl : FileName);
    public string ShortUrl => Url.Length > 70 ? Url[..67] + "..." : Url;

    public string? FinalPath { get; set; }
    public string? PartPath { get; set; }

    long _downloaded; public long Downloaded { get => _downloaded; set => Set(ref _downloaded, value, nameof(Downloaded), nameof(SizeText), nameof(Percent), nameof(PercentText)); }
    long? _total; public long? Total { get => _total; set => Set(ref _total, value, nameof(Total), nameof(SizeText), nameof(Percent), nameof(PercentText), nameof(IsIndeterminate)); }
    double _speed; public double Speed { get => _speed; set => Set(ref _speed, value, nameof(Speed), nameof(SpeedText)); }
    DownloadStatus _status; public DownloadStatus Status { get => _status; set => Set(ref _status, value, nameof(Status), nameof(StatusText), nameof(CanCancel), nameof(CanRetry), nameof(IsActive), nameof(SpeedText), nameof(IsIndeterminate)); }
    string? _error; public string? ErrorMessage { get => _error; set => Set(ref _error, value, nameof(ErrorMessage), nameof(HasError)); }
    int _attempt; public int Attempt { get => _attempt; set => Set(ref _attempt, value, nameof(Attempt), nameof(StatusText)); }

    public double Percent => Total > 0 ? Math.Min(100, Downloaded * 100.0 / Total.Value) : (Status == DownloadStatus.Completed ? 100 : 0);
    public string PercentText => Total > 0 || Status == DownloadStatus.Completed ? $"{Percent:0}%" : "";
    public bool IsIndeterminate => Status == DownloadStatus.Downloading && !(Total > 0);
    public string SizeText => $"{Downloaded / 1048576.0:0.0} MB / " + (Total > 0 ? $"{Total.Value / 1048576.0:0.0} MB" : "?");
    public string SpeedText => Status == DownloadStatus.Downloading ? (Speed >= 1048576 ? $"{Speed / 1048576:0.0} MB/s" : $"{Speed / 1024:0} KB/s") : "";
    public string StatusText => Status switch
    {
        DownloadStatus.Queued => Attempt > 0 ? $"Na fila (nova tentativa {Attempt}/3)" : "Na fila",
        DownloadStatus.Downloading => Attempt > 0 ? $"Baixando (tentativa {Attempt + 1})" : "Baixando",
        DownloadStatus.Completed => "Concluído",
        DownloadStatus.Error => "Erro",
        DownloadStatus.Canceled => "Cancelado",
        _ => ""
    };
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool CanCancel => Status is DownloadStatus.Queued or DownloadStatus.Downloading;
    public bool CanRetry => Status is DownloadStatus.Error or DownloadStatus.Canceled;
    public bool IsActive => Status is DownloadStatus.Queued or DownloadStatus.Downloading;

    internal CancellationTokenSource? Cts;
}

/// <summary>Baixador de vídeos por link direto, com downloads paralelos e novas tentativas.</summary>
public class DownloadManager
{
    public const int DefaultRetries = 3;
    /// <summary>Número de novas tentativas após uma falha de conexão (configurável).</summary>
    public Func<int> MaxRetriesProvider { get; set; } = () => DefaultRetries;
    int MaxRetries => Math.Max(0, MaxRetriesProvider());
    readonly HttpClient _http;
    readonly Func<int> _maxParallel;
    readonly object _gate = new();
    readonly Action<Action> _ui;

    public ObservableCollection<DownloadItem> Items { get; } = new();
    /// <summary>Disparado quando um download conclui (thread de fundo).</summary>
    public event Action<DownloadItem>? Completed;
    public event Action<DownloadItem>? Failed;

    /// <param name="maxParallel">0 = sem limite</param>
    /// <param name="ui">executa ações na thread da interface (para mexer na lista)</param>
    public DownloadManager(Func<int> maxParallel, Action<Action>? ui = null)
    {
        _maxParallel = maxParallel;
        _ui = ui ?? (a => a());
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = 64,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AllowAutoRedirect = true,
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Cinemateca/1.0");
    }

    public int ActiveCount { get { lock (_gate) return Items.Count(i => i.Status == DownloadStatus.Downloading); } }
    public bool HasActive { get { lock (_gate) return Items.Any(i => i.IsActive); } }

    static string NormalizeUrl(string u) => u.Trim().TrimEnd('/');

    public static bool IsValidUrl(string s) => Uri.TryCreate(s.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");

    /// <summary>Adiciona um link. Retorna null se for repetido ou inválido.</summary>
    public DownloadItem? Add(string url, string? title, string folder)
    {
        url = url.Trim();
        if (!IsValidUrl(url)) return null;
        DownloadItem item;
        lock (_gate)
        {
            if (Items.Any(i => NormalizeUrl(i.Url) == NormalizeUrl(url))) return null;
            item = new DownloadItem { Url = url, Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(), Folder = folder, Status = DownloadStatus.Queued };
        }
        _ui(() => { lock (_gate) Items.Add(item); });
        Pump();
        return item;
    }

    public void Cancel(DownloadItem item)
    {
        lock (_gate)
        {
            if (!item.CanCancel) return;
            if (item.Status == DownloadStatus.Queued) item.Status = DownloadStatus.Canceled;
            item.Cts?.Cancel();
        }
        Pump();
    }

    public void Retry(DownloadItem item)
    {
        lock (_gate)
        {
            if (!item.CanRetry) return;
            item.ErrorMessage = null; item.Attempt = 0; item.Downloaded = 0; item.Speed = 0;
            item.Status = DownloadStatus.Queued;
        }
        Pump();
    }

    public void ClearFinished()
    {
        _ui(() => { lock (_gate) foreach (var i in Items.Where(i => i.Status == DownloadStatus.Completed).ToList()) Items.Remove(i); });
    }

    public void Remove(DownloadItem item)
    {
        if (item.IsActive) Cancel(item);
        _ui(() => { lock (_gate) Items.Remove(item); });
    }

    /// <summary>Inicia downloads na fila respeitando o limite de paralelismo.</summary>
    public void Pump()
    {
        var toStart = new List<DownloadItem>();
        lock (_gate)
        {
            int max = _maxParallel();
            int running = Items.Count(i => i.Status == DownloadStatus.Downloading);
            foreach (var i in Items.Where(i => i.Status == DownloadStatus.Queued && i.Cts == null).ToList())
            {
                if (max > 0 && running >= max) break;
                i.Status = DownloadStatus.Downloading;
                i.Cts = new CancellationTokenSource();
                running++;
                toStart.Add(i);
            }
        }
        foreach (var i in toStart) _ = Task.Run(() => RunAsync(i));
    }

    async Task RunAsync(DownloadItem item)
    {
        var ct = item.Cts!.Token;
        item.PartPath = null; item.FinalPath = null;
        try
        {
            while (true)
            {
                try
                {
                    await DownloadOnceAsync(item, ct);
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (PermanentDownloadException) { throw; }
                catch (Exception ex) when (item.Attempt < MaxRetries)
                {
                    item.Attempt++;
                    AppPaths.Log($"Download falhou ({ex.Message}); nova tentativa {item.Attempt}: {item.Url}");
                    item.Speed = 0;
                    item.ErrorMessage = $"Falha de conexão, tentando de novo ({item.Attempt}/{MaxRetries})...";
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 2 * item.Attempt)), ct);
                }
            }
            item.ErrorMessage = null;
            item.Speed = 0;
            item.Status = DownloadStatus.Completed;
            Completed?.Invoke(item);
        }
        catch (Exception ex)
        {
            if (item.PartPath != null) TryDelete(item.PartPath);
            item.Speed = 0;
            if (ct.IsCancellationRequested) { item.Status = DownloadStatus.Canceled; item.ErrorMessage = null; }
            else
            {
                item.ErrorMessage = ex is PermanentDownloadException ? ex.Message : $"Falhou após {item.Attempt + 1} tentativa(s): {Friendly(ex)}";
                item.Status = DownloadStatus.Error;
                Failed?.Invoke(item);
            }
        }
        finally
        {
            lock (_gate) item.Cts = null;
            Pump();
        }
    }

    static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException h when h.StatusCode != null => $"o servidor respondeu HTTP {(int)h.StatusCode.Value}",
        HttpRequestException => "não foi possível conectar ao servidor",
        TimeoutException => "o servidor parou de responder",
        IOException => "a conexão caiu",
        _ => ex.Message
    };

    static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }

    async Task DownloadOnceAsync(DownloadItem item, CancellationToken ct)
    {
        string? partPath = item.PartPath;
        long existing = partPath != null && File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
        if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        int code = (int)resp.StatusCode;
        if (code is 401 or 403)
            throw new PermanentDownloadException($"Acesso negado (HTTP {code}). O link pode ter expirado — gere um novo link e adicione de novo.");
        if (code is 404 or 410)
            throw new PermanentDownloadException($"Arquivo não encontrado (HTTP {code}). O link pode ter expirado ou estar errado.");
        if (code == 416 && existing > 0) { TryDelete(partPath!); throw new IOException("Intervalo inválido, reiniciando"); }
        resp.EnsureSuccessStatusCode();
        var ctype = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (ctype.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            throw new PermanentDownloadException("O link abriu uma página da web em vez de um vídeo. Verifique se é um link direto ou se expirou.");

        bool resumed = existing > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
        if (partPath == null || !resumed)
        {
            existing = 0;
            if (partPath == null)
            {
                var name = BuildFileName(item, resp);
                Directory.CreateDirectory(item.Folder);
                var final = UniquePath(Path.Combine(item.Folder, name));
                item.FinalPath = final;
                item.FileName = Path.GetFileName(final);
                partPath = final + ".part";
                item.PartPath = partPath;
            }
        }
        long? len = resp.Content.Headers.ContentLength;
        item.Total = len != null ? len + existing : null;
        item.Downloaded = existing;

        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = new FileStream(partPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, true))
        {
            var buf = new byte[1 << 17];
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long windowBytes = 0; var windowStart = sw.Elapsed;
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                int n;
                try { n = await src.ReadAsync(buf, idle.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Sem dados por 45 s"); }
                if (n == 0) break;
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                item.Downloaded += n;
                windowBytes += n;
                var el = sw.Elapsed - windowStart;
                if (el.TotalMilliseconds >= 700)
                {
                    item.Speed = windowBytes / el.TotalSeconds;
                    windowBytes = 0; windowStart = sw.Elapsed;
                }
            }
        }
        if (item.Total != null && item.Downloaded < item.Total)
            throw new IOException($"Download incompleto ({item.Downloaded} de {item.Total} bytes)");

        // grava título nos metadados e publica o arquivo final
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            var p = TitleParser.Parse(item.Title!, isFileName: false);
            MetadataReader.WriteTitle(partPath, p.IsGeneric ? item.Title! : p.Title, p.Year, MimeFor(item.FinalPath!));
        }
        var finalPath = item.FinalPath!;
        if (File.Exists(finalPath)) { finalPath = UniquePath(finalPath); item.FinalPath = finalPath; item.FileName = Path.GetFileName(finalPath); }
        File.Move(partPath, finalPath);
        item.PartPath = null;
    }

    static string MimeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/avi",
        ".mov" => "video/quicktime",
        ".m4v" => "video/x-m4v",
        _ => "video/mp4"
    };

    static int _counter;
    string BuildFileName(DownloadItem item, HttpResponseMessage resp)
    {
        var ext = ExtensionFrom(item.Url, resp);
        if (!string.IsNullOrWhiteSpace(item.Title)) return TextUtil.SafeFileName(item.Title!) + ext;
        var cd = resp.Content.Headers.ContentDisposition;
        var cdName = (cd?.FileNameStar ?? cd?.FileName)?.Trim('"');
        if (!string.IsNullOrWhiteSpace(cdName) && LibraryService.IsVideo(cdName)) return TextUtil.SafeFileName(Path.GetFileNameWithoutExtension(cdName)) + Path.GetExtension(cdName);
        try
        {
            var seg = Uri.UnescapeDataString(new Uri(item.Url).Segments.LastOrDefault() ?? "");
            if (LibraryService.IsVideo(seg) && !TitleParser.IsGenericName(Path.GetFileNameWithoutExtension(seg)))
                return TextUtil.SafeFileName(Path.GetFileNameWithoutExtension(seg)) + Path.GetExtension(seg);
        }
        catch { }
        int n = Interlocked.Increment(ref _counter);
        return $"video_{DateTime.Now:yyyy-MM-dd_HHmmss}_{n:000}{ext}";
    }

    static string ExtensionFrom(string url, HttpResponseMessage resp)
    {
        try
        {
            var e = Path.GetExtension(new Uri(url).AbsolutePath);
            if (LibraryService.IsVideo(e)) return e.ToLowerInvariant();
        }
        catch { }
        var ct = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        return ct switch
        {
            "video/x-matroska" => ".mkv",
            "video/webm" => ".webm",
            "video/x-msvideo" or "video/avi" => ".avi",
            "video/quicktime" => ".mov",
            "video/mp2t" => ".ts",
            _ => ".mp4"
        };
    }

    static string UniquePath(string path)
    {
        if (!File.Exists(path) && !File.Exists(path + ".part")) return path;
        var dir = Path.GetDirectoryName(path)!; var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p) && !File.Exists(p + ".part")) return p;
        }
    }

    /// <summary>Divide o texto colado: cada linha pode ser "link" ou "Nome | link" ou "link | Nome".</summary>
    public static List<(string Url, string? Title)> ParseInput(string text)
    {
        var list = new List<(string, string?)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var m = Regex.Match(line, @"https?://\S+", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var url = m.Value.TrimEnd(',', ';', '"', '\'', ')');
            var rest = (line[..m.Index] + " " + line[(m.Index + m.Length)..]).Trim().Trim('|', '-', '–', ':', ';', ',', '\t', ' ', '"');
            list.Add((url, rest.Length > 0 ? rest : null));
        }
        return list;
    }
}

public class PermanentDownloadException : Exception { public PermanentDownloadException(string m) : base(m) { } }
