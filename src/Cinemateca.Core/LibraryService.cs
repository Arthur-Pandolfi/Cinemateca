using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace Cinemateca.Core;

public class LibraryService
{
    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".mp4",".mkv",".avi",".mov",".wmv",".m4v",".webm",".flv",".mpg",".mpeg",".ts",".m2ts",".mts",".3gp",".ogv",".vob",".divx",".rmvb",".asf",".f4v" };

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public LibraryData Data { get; private set; } = new();
    public AppSettings Settings { get; private set; } = new();
    public readonly object Sync = new();

    /// <summary>Disparado (em thread de fundo) sempre que a biblioteca muda.</summary>
    public event Action? Changed;
    /// <summary>Texto de status ("Analisando ...").</summary>
    public event Action<string?>? Status;

    record WorkItem(string Path, string? TitleHint, bool Force, TaskCompletionSource<Movie?> Tcs);
    readonly Channel<WorkItem> _queue = Channel.CreateUnbounded<WorkItem>();
    readonly ConcurrentDictionary<string, string> _titleHints = new(StringComparer.OrdinalIgnoreCase);
    readonly List<FileSystemWatcher> _watchers = new();
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    int _pending;
    readonly SemaphoreSlim _orgLock = new(1, 1);
    /// <summary>Arquivos sendo movidos pela organização (não remover da biblioteca enquanto isso).</summary>
    readonly ConcurrentDictionary<string, byte> _moving = new(StringComparer.OrdinalIgnoreCase);

    public int PendingCount => _pending;

    public void Load()
    {
        try { if (File.Exists(AppPaths.SettingsFile)) Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new(); }
        catch (Exception ex) { AppPaths.Log("Configurações inválidas: " + ex.Message); }
        try { if (File.Exists(AppPaths.LibraryFile)) Data = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(AppPaths.LibraryFile)) ?? new(); }
        catch (Exception ex) { AppPaths.Log("Biblioteca inválida: " + ex.Message); try { File.Copy(AppPaths.LibraryFile, AppPaths.LibraryFile + ".bak", true); } catch { } }
        lock (Sync) CollectionBuilder.Rebuild(Data);
        _ = Task.Run(WorkerAsync);
    }

    public void Save()
    {
        lock (Sync)
        {
            try
            {
                var tmp = AppPaths.LibraryFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, JsonOpts));
                File.Move(tmp, AppPaths.LibraryFile, true);
            }
            catch (Exception ex) { AppPaths.Log("Falha ao salvar biblioteca: " + ex.Message); }
        }
    }

    public void SaveSettings()
    {
        lock (Sync)
        {
            try { File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(Settings, JsonOpts)); }
            catch (Exception ex) { AppPaths.Log("Falha ao salvar configurações: " + ex.Message); }
        }
    }

    void RaiseChanged() { try { Changed?.Invoke(); } catch (Exception ex) { AppPaths.Log("Changed: " + ex); } }

    public List<Movie> GetMovies() { lock (Sync) return Data.Movies.ToList(); }
    public List<MovieCollection> GetCollections() { lock (Sync) return Data.Collections.ToList(); }
    public MovieCollection? CollectionOf(Movie m) { lock (Sync) return m.CollectionId == null ? null : Data.Collections.FirstOrDefault(c => c.Id == m.CollectionId); }
    public Movie? FindByPath(string path) { lock (Sync) return Data.Movies.FirstOrDefault(m => string.Equals(m.FilePath, path, StringComparison.OrdinalIgnoreCase)); }
    public Movie? FindById(string id) { lock (Sync) return Data.Movies.FirstOrDefault(m => m.Id == id); }

    public Movie? NextInCollection(Movie m)
    {
        var c = CollectionOf(m);
        if (c == null) return null;
        int i = c.Movies.FindIndex(x => x.Id == m.Id);
        return i >= 0 && i + 1 < c.Movies.Count ? c.Movies[i + 1] : null;
    }

    // ---------------- varredura ----------------

    public async Task<int> ScanAsync()
    {
        var folders = Settings.LibraryFolders.ToList();
        Status?.Invoke("Procurando vídeos...");
        // remove filmes cujo arquivo sumiu
        List<Movie> gone;
        lock (Sync) gone = Data.Movies.Where(m => !File.Exists(m.FilePath) && !_moving.ContainsKey(m.FilePath) && DriveAvailable(m.FilePath)).ToList();
        if (gone.Count > 0) { lock (Sync) { foreach (var g in gone) Data.Movies.Remove(g); CollectionBuilder.Rebuild(Data); } Save(); RaiseChanged(); }

        var tasks = new List<Task<Movie?>>();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", opts).Where(IsVideo).ToList(); } catch { continue; }
            foreach (var f in files)
            {
                var existing = FindByPath(f);
                if (existing != null)
                {
                    var fi = new FileInfo(f);
                    if (fi.Length == existing.FileSize && fi.LastWriteTimeUtc == existing.FileModifiedUtc && existing.MetaVersion >= Movie.CurrentMetaVersion && (existing.ThumbnailPath == null || File.Exists(existing.ThumbnailPath) || existing.PosterPath != null))
                        continue;
                }
                tasks.Add(EnqueueFile(f));
            }
        }
        var results = await Task.WhenAll(tasks);
        Status?.Invoke(null);
        return results.Count(r => r != null);
    }

    static bool DriveAvailable(string path)
    {
        try { var root = Path.GetPathRoot(path); return root != null && Directory.Exists(root); } catch { return false; }
    }

    /// <summary>Define um título para um arquivo que vai aparecer (usado pelo baixador).</summary>
    public void SetTitleHint(string path, string title) => _titleHints[path] = title;

    public Task<Movie?> EnqueueFile(string path, string? titleHint = null, bool force = false)
    {
        var tcs = new TaskCompletionSource<Movie?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _pending);
        _queue.Writer.TryWrite(new WorkItem(path, titleHint, force, tcs));
        return tcs.Task;
    }

    async Task WorkerAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync())
        {
            try
            {
                Status?.Invoke($"Analisando {Path.GetFileName(item.Path)}...");
                var m = await ProcessAsync(item.Path, item.TitleHint, item.Force);
                item.Tcs.TrySetResult(m);
            }
            catch (Exception ex)
            {
                AppPaths.Log($"Erro ao processar {item.Path}: {ex}");
                item.Tcs.TrySetResult(null);
            }
            finally
            {
                if (Interlocked.Decrement(ref _pending) == 0) Status?.Invoke(null);
            }
        }
    }

    async Task<Movie?> ProcessAsync(string path, string? titleHint, bool force)
    {
        if (!File.Exists(path) || !IsVideo(path)) return null;
        var fi = new FileInfo(path);
        if (fi.Length == 0) return null;
        var existing = FindByPath(path);
        if (titleHint == null && _titleHints.TryRemove(path, out var h)) titleHint = h;
        if (existing != null && !force && titleHint == null && fi.Length == existing.FileSize && fi.LastWriteTimeUtc == existing.FileModifiedUtc
            && existing.MetaVersion >= Movie.CurrentMetaVersion && (existing.DisplayImage != null)) return existing;

        var md = await MetadataReader.ReadAsync(path);
        var movie = existing ?? new Movie { FilePath = path, AddedAt = DateTime.Now };
        bool fileChanged = existing == null || existing.FileSize != fi.Length || existing.FileModifiedUtc != fi.LastWriteTimeUtc;
        movie.FileSize = fi.Length;
        movie.FileModifiedUtc = fi.LastWriteTimeUtc;
        if (md.Duration > 0) movie.DurationSeconds = md.Duration;
        if (md.Width > 0) { movie.Width = md.Width; movie.Height = md.Height; }
        movie.VideoCodec = md.VideoCodec ?? movie.VideoCodec;
        movie.AudioCodec = md.AudioCodec ?? movie.AudioCodec;
        movie.MetaCollection = md.CollectionCandidates.FirstOrDefault();
        movie.MetaCollectionIsAlbum = md.CollectionFromAlbum;
        movie.MetaSequence = md.Sequence;
        movie.Genre = md.Genre ?? movie.Genre;
        if (md.Rating != null) movie.Rating = md.Rating.Value;
        movie.MetaVersion = Movie.CurrentMetaVersion;
        // id do IMDb (ex.: "tt0241527" nos comentários): converte para o id do TMDB
        if (md.TmdbId == null && md.ImdbId != null && movie.TmdbId == null && Tmdb is { } tm)
        {
            try { md.TmdbId = await tm.FindByImdbAsync(md.ImdbId); } catch (Exception ex) { AppPaths.Log("IMDb: " + ex.Message); }
        }
        // identificação gravada no arquivo (por este app ou outro programa, ex.: "TMDB 671" nos comentários)
        if (md.TmdbId != null && movie.TmdbId == null)
        {
            movie.TmdbId = md.TmdbId; movie.TagsWrittenFor = md.TmdbId;
            movie.TmdbCollectionId ??= md.TmdbCollectionId;
            if (!string.IsNullOrWhiteSpace(md.TmdbCollectionName)) movie.TmdbCollectionName ??= md.TmdbCollectionName;
        }

        if (!movie.UserEditedInfo)
        {
            var fromFile = TitleParser.Parse(path);
            if (!string.IsNullOrWhiteSpace(titleHint))
            {
                var p = TitleParser.Parse(titleHint, isFileName: false);
                movie.Title = p.IsGeneric ? titleHint.Trim() : p.Title;
                movie.Year = p.Year ?? md.Year ?? fromFile.Year;
                movie.TitleSource = "download"; movie.Unidentified = false;
            }
            else if (TitleParser.IsGoodMetadataTitle(md.Title, path))
            {
                var p = TitleParser.Parse(md.Title!, isFileName: false);
                movie.Title = p.IsGeneric ? md.Title!.Trim() : p.Title;
                movie.Year = md.Year ?? p.Year ?? fromFile.Year;
                movie.TitleSource = "metadata"; movie.Unidentified = false;
            }
            else if (!fromFile.IsGeneric)
            {
                movie.Title = fromFile.Title;
                movie.Year = fromFile.Year ?? md.Year;
                movie.TitleSource = "filename"; movie.Unidentified = false;
            }
            else
            {
                movie.Title = Path.GetFileNameWithoutExtension(path);
                movie.Year = md.Year;
                movie.TitleSource = "none"; movie.Unidentified = true;
            }
            movie.SequenceNumber = TitleParser.SequenceOf(movie.Title) ?? movie.MetaSequence;
            if (string.IsNullOrWhiteSpace(movie.Synopsis)) movie.Synopsis = md.Description;
            if (titleHint != null || fileChanged) movie.TmdbChecked = false;
        }

        if (!movie.UserSetPoster && md.Cover != null)
            movie.PosterPath = ThumbnailService.SaveCover(md.Cover, movie.Id) ?? movie.PosterPath;

        if (fileChanged || movie.ThumbnailPath == null || !File.Exists(movie.ThumbnailPath))
        {
            var thumb = Path.Combine(AppPaths.ThumbsDir, movie.Id + ".jpg");
            movie.ThumbnailPath = await ThumbnailService.CreateAsync(path, thumb, movie.DurationSeconds, movie.Width, movie.Height) ?? movie.ThumbnailPath;
        }

        if (!movie.TmdbChecked && !movie.TmdbLocked && !string.IsNullOrWhiteSpace(Settings.TmdbApiKey))
            await EnrichFromTmdbAsync(movie);
        else if (movie.TmdbId != null && Tmdb is { } tmdb)
        {
            // filme novo (ou arquivo alterado) já identificado: busca as capas de novo
            try
            {
                var urls = await tmdb.ImagesAsync(movie.TmdbId.Value);
                if (urls != null)
                {
                    var (p, b) = await DownloadArtworkAsync(movie, urls.Value.Poster, urls.Value.Backdrop);
                    if (p != null) movie.PosterPath = p;
                    if (b != null) movie.BackdropPath = b;
                }
            }
            catch (Exception ex) { AppPaths.Log("Capas: " + ex.Message); }
        }
        await WriteTagsIfNeededAsync(movie);

        lock (Sync)
        {
            if (!Data.Movies.Contains(movie))
            {
                // pode ter sido adicionado em paralelo
                var dup = Data.Movies.FirstOrDefault(m => string.Equals(m.FilePath, path, StringComparison.OrdinalIgnoreCase));
                if (dup != null) Data.Movies.Remove(dup);
                Data.Movies.Add(movie);
            }
            CollectionBuilder.Rebuild(Data);
        }
        Save();
        RaiseChanged();
        if (Settings.OrganizeFiles) _ = OrganizeFilesAsync();
        return movie;
    }

    public TmdbClient? Tmdb => string.IsNullOrWhiteSpace(Settings.TmdbApiKey) ? null : new TmdbClient(Settings.TmdbApiKey!);

    /// <summary>Identificação automática (TMDB + IA opcional). Só aplica quando há certeza.</summary>
    public async Task EnrichFromTmdbAsync(Movie movie)
    {
        var tmdb = Tmdb;
        if (tmdb == null || movie.TmdbLocked) return;
        try
        {
            var idf = new MovieIdentifier(tmdb, AiClient.FromSettings(Settings));
            var r = await idf.IdentifyAsync(movie, Settings.LibraryFolders);
            movie.TmdbChecked = true;
            if (r.Match == null)
            {
                // achou candidatos mas sem certeza: pede para o usuário conferir
                movie.NeedsReview = r.Candidates.Count > 0 && movie.TmdbId == null && !movie.UserEditedInfo;
                return;
            }
            await ApplyMatchAsync(movie, r.Match, byUser: false, method: r.Method);
        }
        catch (Exception ex) { AppPaths.Log("TMDB: " + ex.Message); }
    }

    /// <summary>Aplica os dados de um filme do TMDB (automático ou escolhido em "Identificar").</summary>
    public async Task ApplyMatchAsync(Movie movie, TmdbClient.Result r, bool byUser, string method)
    {
        var (poster, backdrop) = await DownloadArtworkAsync(movie, r.PosterUrl, r.BackdropUrl);
        lock (Sync)
        {
            movie.TmdbId = r.Id;
            movie.TmdbCollectionId = r.CollectionId;
            movie.TmdbCollectionName = r.CollectionName;
            movie.OriginalTitle = r.OriginalTitle;
            movie.IdentifyMethod = byUser ? "manual" : method;
            movie.NeedsReview = false;
            movie.TmdbChecked = true;
            if (r.Genres.Count > 0 && (byUser || string.IsNullOrWhiteSpace(movie.Genre))) movie.Genre = string.Join(", ", r.Genres.Take(3));
            // título digitado pelo usuário (na edição ou no download) só muda se ele mesmo escolher
            bool keepTitle = !byUser && (movie.UserEditedInfo || movie.TitleSource is "download" or "user");
            if (!keepTitle && !string.IsNullOrWhiteSpace(r.Title))
            {
                movie.Title = r.Title;
                movie.TitleSource = "tmdb";
                movie.SequenceNumber = TitleParser.SequenceOf(r.Title) ?? movie.MetaSequence;
            }
            if (byUser || !movie.UserEditedInfo)
            {
                if (r.Year != null && (byUser || movie.Year == null || movie.TitleSource == "tmdb")) movie.Year = r.Year;
                if (!string.IsNullOrWhiteSpace(r.Overview) && (byUser || string.IsNullOrWhiteSpace(movie.Synopsis))) movie.Synopsis = r.Overview;
            }
            movie.Unidentified = false;
            if (byUser) { movie.TmdbLocked = true; movie.UserEditedInfo = true; }
            if (poster != null) movie.PosterPath = poster;
            if (backdrop != null) movie.BackdropPath = backdrop;
        }
        if (byUser)
        {
            await WriteTagsIfNeededAsync(movie);
            Commit();
        }
    }

    // ---------------- capas (cache de imagens) ----------------

    static string CachePoster(Movie m) => Path.Combine(AppPaths.ImageCacheDir, m.Id + "_capa.jpg");
    static string CacheBackdrop(Movie m) => Path.Combine(AppPaths.ImageCacheDir, m.Id + "_fundo.jpg");

    /// <summary>Baixa a capa (em pé) e o fundo (deitado) para o cache. A capa escolhida pelo usuário não é trocada.</summary>
    async Task<(string? Poster, string? Backdrop)> DownloadArtworkAsync(Movie movie, string? posterUrl, string? backdropUrl)
    {
        Directory.CreateDirectory(AppPaths.ImageCacheDir);
        string? poster = null, backdrop = null;
        if (!movie.UserSetPoster && posterUrl != null) poster = await TmdbClient.DownloadImageToAsync(posterUrl, CachePoster(movie));
        if (backdropUrl != null) backdrop = await TmdbClient.DownloadImageToAsync(backdropUrl, CacheBackdrop(movie));
        return (poster, backdrop);
    }

    int _artworkRunning;
    /// <summary>Busca de novo as capas de todos os filmes identificados no TMDB (ao abrir o app e após limpar o cache).</summary>
    public async Task RefreshArtworkAsync()
    {
        var tmdb = Tmdb;
        if (tmdb == null || Interlocked.Exchange(ref _artworkRunning, 1) == 1) return;
        try
        {
            var list = GetMovies().Where(m => m.TmdbId != null).ToList();
            int done = 0, changed = 0;
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(list.Select(async m =>
            {
                await gate.WaitAsync();
                try
                {
                    var urls = await tmdb.ImagesAsync(m.TmdbId!.Value);
                    if (urls == null) return;
                    var (p, b) = await DownloadArtworkAsync(m, urls.Value.Poster, urls.Value.Backdrop);
                    lock (Sync)
                    {
                        if (p != null) m.PosterPath = p;
                        if (b != null) m.BackdropPath = b;
                    }
                    if (p != null || b != null) Interlocked.Increment(ref changed);
                }
                catch (Exception ex) { AppPaths.Log("Capas: " + ex.Message); }
                finally
                {
                    gate.Release();
                    Status?.Invoke($"Atualizando capas {Interlocked.Increment(ref done)}/{list.Count}...");
                }
            }));
            if (changed > 0) { Save(); RaiseChanged(); }
        }
        finally { Status?.Invoke(null); Interlocked.Exchange(ref _artworkRunning, 0); }
    }

    /// <summary>Tamanho do cache de imagens baixadas, em bytes.</summary>
    public static long ImageCacheSize()
    {
        try { return new DirectoryInfo(AppPaths.ImageCacheDir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch { return 0; }
    }

    /// <summary>Apaga as imagens baixadas (cache) e as capas antigas do TMDB. As capas escolhidas por você são mantidas.</summary>
    public void ClearImageCache()
    {
        lock (Sync)
        {
            foreach (var m in Data.Movies)
            {
                if (!m.UserSetPoster && m.PosterPath != null && IsDownloaded(m.PosterPath)) m.PosterPath = null;
                if (m.BackdropPath != null) m.BackdropPath = null;
            }
        }
        try { if (Directory.Exists(AppPaths.ImageCacheDir)) Directory.Delete(AppPaths.ImageCacheDir, true); } catch (Exception ex) { AppPaths.Log("Limpar cache: " + ex.Message); }
        try { foreach (var f in Directory.EnumerateFiles(AppPaths.PostersDir, "*_tmdb*")) File.Delete(f); } catch { }
        Directory.CreateDirectory(AppPaths.ImageCacheDir);
        Save(); RaiseChanged();
    }

    static bool IsDownloaded(string path) =>
        path.StartsWith(AppPaths.ImageCacheDir, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Contains("_tmdb");

    /// <summary>Busca candidatos para a janela "Identificar".</summary>
    public async Task<List<TmdbClient.Candidate>> SearchTmdbAsync(string title, int? year)
    {
        var tmdb = Tmdb;
        if (tmdb == null) return new();
        var list = await tmdb.SearchAsync(title, year);
        return list.OrderByDescending(c => TmdbClient.ScoreTitle(c, title, year) + Math.Min(0.04, Math.Log10(c.Popularity + 1) / 80)).ToList();
    }

    /// <summary>Usuário escolheu um candidato na janela "Identificar".</summary>
    public async Task<bool> IdentifyManuallyAsync(Movie movie, int tmdbId)
    {
        var tmdb = Tmdb;
        if (tmdb == null) return false;
        var r = await tmdb.DetailsAsync(tmdbId);
        if (r == null) return false;
        await ApplyMatchAsync(movie, r, byUser: true, method: "manual");
        return true;
    }

    /// <summary>Grava no MP4 as informações do TMDB (uma vez por identificação).</summary>
    async Task WriteTagsIfNeededAsync(Movie movie)
    {
        if (!Settings.WriteTagsToFile || movie.TmdbId == null || movie.TagsWrittenFor == movie.TmdbId) return;
        if (!MetadataReader.CanWriteTags(movie.FilePath)) return;
        var path = movie.FilePath;
        var ok = await Task.Run(() =>
        {
            // arquivo tocando ou sendo copiado: tenta de novo na próxima varredura
            try { using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); } catch { return false; }
            return MetadataReader.WriteMovieTags(movie, movie.PosterPath);
        });
        if (!ok) return;
        var fi = new FileInfo(path);
        lock (Sync)
        {
            movie.TagsWrittenFor = movie.TmdbId;
            // o arquivo mudou por nossa causa: não reprocessar
            movie.FileSize = fi.Length;
            movie.FileModifiedUtc = fi.LastWriteTimeUtc;
        }
    }

    /// <summary>Identifica (de novo) todos os filmes ainda não escolhidos manualmente.</summary>
    public Task EnrichAllAsync(bool onlyMissing = false) =>
        EnrichAsync(m => !onlyMissing || m.TmdbId == null);

    /// <summary>Roda a identificação automática só nos filmes sem identificação ou marcados para conferir.</summary>
    public Task EnrichUnidentifiedAsync() => EnrichAsync(m => m.Unidentified || m.NeedsReview);

    bool _enriching;
    public bool IsEnriching => _enriching;

    async Task EnrichAsync(Func<Movie, bool> filter)
    {
        if (string.IsNullOrWhiteSpace(Settings.TmdbApiKey) || _enriching) return;
        _enriching = true;
        try { await EnrichListAsync(GetMovies().Where(m => !m.TmdbLocked && filter(m)).ToList()); }
        finally { _enriching = false; RaiseChanged(); }
    }

    async Task EnrichListAsync(List<Movie> list)
    {
        int i = 0;
        foreach (var m in list)
        {
            Status?.Invoke($"Identificando {++i}/{list.Count}: {m.Title}...");
            m.TmdbChecked = false;
            await EnrichFromTmdbAsync(m);
            await WriteTagsIfNeededAsync(m);
            if (i % 10 == 0) { lock (Sync) CollectionBuilder.Rebuild(Data); Save(); RaiseChanged(); }
        }
        lock (Sync) CollectionBuilder.Rebuild(Data);
        Save(); RaiseChanged(); Status?.Invoke(null);
    }

    // ---------------- observação de pastas ----------------

    public void StartWatching()
    {
        StopWatching();
        foreach (var folder in Settings.LibraryFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                var w = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    InternalBufferSize = 64 * 1024
                };
                w.Created += (_, e) => OnFileAppeared(e.FullPath);
                w.Changed += (_, e) => { if (IsVideo(e.FullPath) && FindByPath(e.FullPath) == null) OnFileAppeared(e.FullPath); };
                w.Renamed += (_, e) => { OnFileGone(e.OldFullPath); OnFileAppeared(e.FullPath); };
                w.Deleted += (_, e) => OnFileGone(e.FullPath);
                w.Error += (_, e) => { AppPaths.Log("Watcher: " + e.GetException().Message); _ = Task.Run(async () => { await Task.Delay(3000); StartWatching(); _ = ScanAsync(); }); };
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { AppPaths.Log("Não foi possível observar " + folder + ": " + ex.Message); }
        }
    }

    public void StopWatching()
    {
        foreach (var w in _watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
        _watchers.Clear();
    }

    readonly ConcurrentDictionary<string, byte> _appearing = new(StringComparer.OrdinalIgnoreCase);

    void OnFileAppeared(string path)
    {
        if (Directory.Exists(path)) { _ = Task.Run(async () => { await Task.Delay(1500); await ScanAsync(); }); return; }
        if (!IsVideo(path)) return;
        if (!_appearing.TryAdd(path, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500);
                // espera a cópia terminar (arquivo destravado)
                var until = DateTime.Now.AddHours(3);
                while (DateTime.Now < until)
                {
                    if (!File.Exists(path)) return;
                    try { using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); break; }
                    catch (IOException) { await Task.Delay(2000); }
                    catch (UnauthorizedAccessException) { await Task.Delay(2000); }
                }
                await EnqueueFile(path);
            }
            finally { _appearing.TryRemove(path, out _); }
        });
    }

    void OnFileGone(string path)
    {
        bool removed = false;
        lock (Sync)
        {
            var prefix = path.TrimEnd('\\') + "\\";
            removed = Data.Movies.RemoveAll(m => (string.Equals(m.FilePath, path, StringComparison.OrdinalIgnoreCase) || m.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) && !File.Exists(m.FilePath) && !_moving.ContainsKey(m.FilePath)) > 0;
            if (removed) CollectionBuilder.Rebuild(Data);
        }
        if (removed) { Save(); RaiseChanged(); }
    }

    // ---------------- pastas ----------------

    public void AddFolder(string folder)
    {
        folder = Path.GetFullPath(folder);
        lock (Sync)
        {
            if (Settings.LibraryFolders.Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) return;
            Settings.LibraryFolders.Add(folder);
            Settings.DownloadFolder ??= folder;
        }
        SaveSettings();
        StartWatching();
        _ = ScanAsync();
    }

    public void RemoveFolder(string folder)
    {
        lock (Sync)
        {
            Settings.LibraryFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
            var prefix = folder.TrimEnd('\\') + "\\";
            var dl = Settings.DownloadFolder?.TrimEnd('\\') + "\\";
            Data.Movies.RemoveAll(m => m.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && !Settings.LibraryFolders.Any(f => m.FilePath.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                && !(dl != null && m.FilePath.StartsWith(dl, StringComparison.OrdinalIgnoreCase)));
            CollectionBuilder.Rebuild(Data);
        }
        SaveSettings(); Save(); StartWatching(); RaiseChanged();
    }

    // ---------------- edições do usuário ----------------

    void Commit(bool rebuild = true)
    {
        if (rebuild) lock (Sync) CollectionBuilder.Rebuild(Data);
        Save(); RaiseChanged();
        if (Settings.OrganizeFiles) _ = OrganizeFilesAsync();
    }

    // ---------------- organização dos arquivos em pastas ----------------

    static readonly string[] SidecarExt = { ".srt", ".vtt", ".ass", ".ssa", ".sub", ".idx", ".nfo" };

    /// <summary>
    /// Move cada filme que pertence a uma coleção para "&lt;pasta da biblioteca&gt;\&lt;nome da coleção&gt;\",
    /// levando junto legendas com o mesmo nome. Filmes sem coleção ficam onde estão.
    /// </summary>
    public async Task<int> OrganizeFilesAsync()
    {
        await _orgLock.WaitAsync();
        try
        {
            var plan = new List<(Movie Movie, string Root, string Dir)>();
            lock (Sync)
            {
                foreach (var c in Data.Collections)
                {
                    var folder = TextUtil.SafeFileName(c.Name);
                    if (string.IsNullOrWhiteSpace(folder)) continue;
                    foreach (var m in c.Movies)
                    {
                        var root = RootOf(m.FilePath);
                        if (root == null) continue;
                        var dir = Path.Combine(root, folder);
                        if (!string.Equals(Path.GetDirectoryName(m.FilePath), dir, StringComparison.OrdinalIgnoreCase))
                            plan.Add((m, root, dir));
                    }
                }
            }
            int moved = 0;
            foreach (var (m, root, dir) in plan)
                if (await Task.Run(() => MoveMovie(m, root, dir))) moved++;
            if (moved > 0)
            {
                Save(); RaiseChanged();
                AppPaths.Log($"Organização: {moved} arquivo(s) movido(s).");
            }
            return moved;
        }
        finally { _orgLock.Release(); }
    }

    string? RootOf(string path) =>
        Settings.LibraryFolders
            .Select(f => f.TrimEnd('\\'))
            .Where(f => path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Length).FirstOrDefault();

    bool MoveMovie(Movie m, string root, string dir)
    {
        var src = m.FilePath;
        if (!File.Exists(src)) return false;
        // arquivo em uso (tocando ou ainda copiando): tenta de novo numa próxima vez
        try { using var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.None); }
        catch { return false; }
        var srcBase = Path.GetFileNameWithoutExtension(src);
        var srcDir = Path.GetDirectoryName(src)!;
        List<string> sidecars;
        try
        {
            sidecars = Directory.EnumerateFiles(srcDir, srcBase + ".*")
                .Where(f => SidecarExt.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
        }
        catch { sidecars = new(); }
        try { Directory.CreateDirectory(dir); } catch (Exception ex) { AppPaths.Log($"Não foi possível criar {dir}: {ex.Message}"); return false; }

        var dest = Path.Combine(dir, Path.GetFileName(src));
        for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(dir, $"{srcBase} ({i}){Path.GetExtension(src)}");
        var destBase = Path.GetFileNameWithoutExtension(dest);

        _moving[dest] = 0;
        lock (Sync) m.FilePath = dest;
        try { File.Move(src, dest); }
        catch (Exception ex)
        {
            lock (Sync) m.FilePath = src;
            _moving.TryRemove(dest, out _);
            AppPaths.Log($"Não foi possível mover {src}: {ex.Message}");
            return false;
        }
        foreach (var sc in sidecars)
        {
            try
            {
                var rest = Path.GetFileName(sc)[srcBase.Length..]; // ".pt.srt", ".srt"...
                var to = Path.Combine(dir, destBase + rest);
                if (!File.Exists(to)) File.Move(sc, to);
            }
            catch (Exception ex) { AppPaths.Log($"Legenda não movida {sc}: {ex.Message}"); }
        }
        TryDeleteEmptyDirs(srcDir, root);
        _ = Task.Delay(15000).ContinueWith(_ => _moving.TryRemove(dest, out byte _));
        return true;
    }

    static void TryDeleteEmptyDirs(string dir, string root)
    {
        try
        {
            while (dir.Length > root.Length && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir)!;
            }
        }
        catch { }
    }

    public void UpdateMovieInfo(Movie m, string title, int? year, string? synopsis)
    {
        lock (Sync)
        {
            m.Title = title.Trim(); m.Year = year; m.Synopsis = string.IsNullOrWhiteSpace(synopsis) ? null : synopsis.Trim();
            m.UserEditedInfo = true; m.Unidentified = false; m.TitleSource = "user";
            m.SequenceNumber = TitleParser.SequenceOf(m.Title) ?? m.MetaSequence;
            m.TmdbChecked = false;
        }
        Commit();
        if (!string.IsNullOrWhiteSpace(Settings.TmdbApiKey))
            _ = Task.Run(async () => { await EnrichFromTmdbAsync(m); Commit(); });
    }

    public void SetMovieCollection(Movie m, MovieCollection? c)
    {
        lock (Sync) { m.CollectionId = c?.Id; m.UserSetCollection = true; }
        Commit();
    }

    public void ResetMovieCollection(Movie m)
    {
        lock (Sync) { m.UserSetCollection = false; }
        Commit();
    }

    public MovieCollection CreateCollection(string name)
    {
        var c = new MovieCollection { Name = name.Trim(), UserCreated = true, UserRenamed = true };
        lock (Sync) Data.Collections.Add(c);
        Commit();
        return c;
    }

    public void RenameCollection(MovieCollection c, string name)
    {
        lock (Sync) { c.Name = name.Trim(); c.UserRenamed = true; }
        Commit();
    }

    public void DeleteCollection(MovieCollection c)
    {
        lock (Sync)
        {
            foreach (var m in Data.Movies.Where(m => m.CollectionId == c.Id)) { m.CollectionId = null; m.UserSetCollection = true; }
            Data.Collections.Remove(c);
        }
        Commit();
    }

    /// <summary>Define a avaliação (0 = sem nota) e grava no arquivo, para o Explorer mostrar a mesma classificação.</summary>
    public async Task<string?> SetRating(Movie m, int stars)
    {
        stars = Math.Clamp(stars, 0, 5);
        lock (Sync) m.Rating = stars;
        Commit(false);
        var err = await Task.Run(() => ShellProperties.WriteRating(m.FilePath, stars));
        if (err != null) { AppPaths.Log($"Avaliação não gravada em {m.FilePath}: {err}"); return err; }
        // o arquivo mudou só por causa da avaliação: atualiza tamanho/data para não reanalisar
        try { var fi = new FileInfo(m.FilePath); lock (Sync) { m.FileSize = fi.Length; m.FileModifiedUtc = fi.LastWriteTimeUtc; } Save(); } catch { }
        return null;
    }

    public void SetMoviePoster(Movie m, string imageFile)
    {
        var dest = Path.Combine(AppPaths.PostersDir, $"{m.Id}_user_{DateTime.Now.Ticks}{Path.GetExtension(imageFile)}");
        File.Copy(imageFile, dest, true);
        lock (Sync) { m.PosterPath = dest; m.UserSetPoster = true; }
        Commit(false);
    }

    public void SetCollectionPoster(MovieCollection c, string imageFile)
    {
        var dest = Path.Combine(AppPaths.PostersDir, $"col_{c.Id}_{DateTime.Now.Ticks}{Path.GetExtension(imageFile)}");
        File.Copy(imageFile, dest, true);
        lock (Sync) { c.PosterPath = dest; c.UserSetPoster = true; }
        Commit(false);
    }

    DateTime _lastPosSave;
    public void UpdatePosition(Movie m, double seconds, bool ended = false, bool forceSave = false)
    {
        lock (Sync)
        {
            if (ended) { m.PositionSeconds = 0; m.Watched = true; }
            else
            {
                m.PositionSeconds = seconds;
                if (m.DurationSeconds > 0 && seconds >= m.DurationSeconds * 0.95) { m.Watched = true; m.PositionSeconds = 0; }
            }
            m.LastPlayed = DateTime.Now;
        }
        if (forceSave || ended || (DateTime.Now - _lastPosSave).TotalSeconds > 10)
        {
            _lastPosSave = DateTime.Now;
            Save(); RaiseChanged();
        }
    }

    public void ClearProgress(Movie m)
    {
        lock (Sync) { m.PositionSeconds = 0; m.LastPlayed = null; }
        Save(); RaiseChanged();
    }

    public Task<Movie?> Reanalyze(Movie m) => EnqueueFile(m.FilePath, null, true);

    /// <summary>Relê os metadados de todos os arquivos (mantém o que o usuário editou).</summary>
    public async Task<int> RereadAllAsync()
    {
        List<string> paths;
        lock (Sync) paths = Data.Movies.Select(m => m.FilePath).ToList();
        var results = await Task.WhenAll(paths.Select(p => EnqueueFile(p, null, true)));
        return results.Count(r => r != null);
    }
}
