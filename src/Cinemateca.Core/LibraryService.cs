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
        lock (Sync) gone = Data.Movies.Where(m => !File.Exists(m.FilePath) && DriveAvailable(m.FilePath)).ToList();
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
                    if (fi.Length == existing.FileSize && fi.LastWriteTimeUtc == existing.FileModifiedUtc && (existing.ThumbnailPath == null || File.Exists(existing.ThumbnailPath) || existing.PosterPath != null))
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
            && (existing.DisplayImage != null)) return existing;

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

        if (!movie.TmdbChecked && !movie.Unidentified && !string.IsNullOrWhiteSpace(Settings.TmdbApiKey))
            await EnrichFromTmdbAsync(movie);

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
        return movie;
    }

    public async Task EnrichFromTmdbAsync(Movie movie)
    {
        try
        {
            var client = new TmdbClient(Settings.TmdbApiKey!);
            var r = await client.FindAsync(movie.Title, movie.Year);
            movie.TmdbChecked = true;
            if (r == null) return;
            movie.TmdbId = r.Id;
            movie.TmdbCollectionId = r.CollectionId;
            movie.TmdbCollectionName = r.CollectionName;
            movie.OriginalTitle = r.OriginalTitle;
            if (!movie.UserEditedInfo)
            {
                if (movie.TitleSource == "filename") { movie.Title = r.Title; movie.SequenceNumber = TitleParser.SequenceOf(r.Title) ?? movie.SequenceNumber; }
                movie.Year ??= r.Year;
                if (string.IsNullOrWhiteSpace(movie.Synopsis)) movie.Synopsis = r.Overview;
            }
            if (!movie.UserSetPoster && (movie.PosterPath == null || !File.Exists(movie.PosterPath)) && r.PosterUrl != null)
                movie.PosterPath = await TmdbClient.DownloadImageAsync(r.PosterUrl, Path.Combine(AppPaths.PostersDir, movie.Id + "_tmdb")) ?? movie.PosterPath;
        }
        catch (Exception ex) { AppPaths.Log("TMDB: " + ex.Message); }
    }

    /// <summary>Busca dados no TMDB para todos os filmes (após inserir a chave).</summary>
    public async Task EnrichAllAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.TmdbApiKey)) return;
        foreach (var m in GetMovies().Where(m => !m.Unidentified))
        {
            Status?.Invoke($"Buscando informações de {m.Title}...");
            m.TmdbChecked = false;
            await EnrichFromTmdbAsync(m);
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
            removed = Data.Movies.RemoveAll(m => (string.Equals(m.FilePath, path, StringComparison.OrdinalIgnoreCase) || m.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) && !File.Exists(m.FilePath)) > 0;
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
}
