using System.Text.Json.Serialization;

namespace Cinemateca.Core;

public class Movie
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string? OriginalTitle { get; set; }
    public int? Year { get; set; }
    public string? Synopsis { get; set; }
    public double DurationSeconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public long FileSize { get; set; }
    public DateTime FileModifiedUtc { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;

    /// <summary>Capa (embutida, TMDB ou escolhida pelo usuário).</summary>
    public string? PosterPath { get; set; }
    /// <summary>Imagem deitada (fundo do TMDB), guardada no cache de imagens.</summary>
    public string? BackdropPath { get; set; }
    /// <summary>Miniatura gerada a partir de um quadro do vídeo.</summary>
    public string? ThumbnailPath { get; set; }

    public string? CollectionId { get; set; }
    public int? SequenceNumber { get; set; }
    public bool Unidentified { get; set; }
    /// <summary>metadata | filename | user | download | tmdb</summary>
    public string TitleSource { get; set; } = "filename";

    public bool UserEditedInfo { get; set; }
    public bool UserSetCollection { get; set; }
    public bool UserSetPoster { get; set; }

    public double PositionSeconds { get; set; }
    public DateTime? LastPlayed { get; set; }
    public bool Watched { get; set; }

    public int? TmdbId { get; set; }
    public int? TmdbCollectionId { get; set; }
    public string? TmdbCollectionName { get; set; }
    public bool TmdbChecked { get; set; }
    /// <summary>Escolhido manualmente pelo usuário em "Identificar": a busca automática não mexe mais.</summary>
    public bool TmdbLocked { get; set; }
    /// <summary>Busca automática achou candidatos, mas nenhum com certeza suficiente.</summary>
    public bool NeedsReview { get; set; }
    /// <summary>tmdb | ia+tmdb | ia-escolha | tmdb-id | manual</summary>
    public string? IdentifyMethod { get; set; }
    /// <summary>Id do TMDB cujas informações já foram gravadas no arquivo.</summary>
    public int? TagsWrittenFor { get; set; }

    /// <summary>Coleção/saga lida dos metadados do arquivo (álbum, série, agrupamento ou tag "collection").</summary>
    public string? MetaCollection { get; set; }
    /// <summary>Número na sequência lido dos metadados (faixa/episódio).</summary>
    public bool MetaCollectionIsAlbum { get; set; }
    public int? MetaSequence { get; set; }
    public string? Genre { get; set; }
    /// <summary>Avaliação de 0 (sem nota) a 5 estrelas; sincronizada com a "Classificação" do Windows (System.Rating).</summary>
    public int Rating { get; set; }
    /// <summary>Versão da leitura de metadados aplicada (para reler arquivos antigos após atualizações).</summary>
    public int MetaVersion { get; set; }
    public const int CurrentMetaVersion = 5;

    [JsonIgnore] public string? DisplayImage => FirstExisting(PosterPath, ThumbnailPath);
    [JsonIgnore] public string? WideImage => FirstExisting(BackdropPath, ThumbnailPath, PosterPath);
    [JsonIgnore] public string FileName => Path.GetFileName(FilePath);
    [JsonIgnore] public double Progress => DurationSeconds > 0 ? Math.Clamp(PositionSeconds / DurationSeconds, 0, 1) : 0;
    [JsonIgnore] public bool CanResume => PositionSeconds > 15 && (DurationSeconds <= 0 || PositionSeconds < DurationSeconds * 0.95);
    [JsonIgnore] public string YearText => Year?.ToString() ?? "";
    [JsonIgnore] public string DurationText => Format.Duration(DurationSeconds);
    [JsonIgnore] public string ResolutionText => Format.Resolution(Width, Height);
    [JsonIgnore]
    public string InfoLine
    {
        get
        {
            var parts = new List<string>();
            if (Year != null) parts.Add(Year.ToString()!);
            if (!string.IsNullOrEmpty(Genre)) parts.Add(Genre!);
            if (DurationSeconds > 0) parts.Add(DurationText);
            if (Width > 0) parts.Add(ResolutionText);
            if (!string.IsNullOrEmpty(VideoCodec)) parts.Add(VideoCodec!);
            if (FileSize > 0) parts.Add(Format.Size(FileSize));
            return string.Join("  •  ", parts);
        }
    }
    [JsonIgnore] public string ResumeText => $"Continuar de {Format.Time(PositionSeconds)}";
    [JsonIgnore] public string RemainingText => DurationSeconds > 0 ? $"Faltam {Format.Duration(Math.Max(0, DurationSeconds - PositionSeconds))}" : "";

    static string? FirstExisting(params string?[] p) => p.FirstOrDefault(x => !string.IsNullOrEmpty(x) && File.Exists(x));
}

public class MovieCollection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Chave automática (fr:..., tmdb:..., base:...). Nula para coleções do usuário.</summary>
    public string? Key { get; set; }
    public bool UserCreated { get; set; }
    public bool UserRenamed { get; set; }
    public string? PosterPath { get; set; }
    public bool UserSetPoster { get; set; }
    public string? Overview { get; set; }

    [JsonIgnore] public List<Movie> Movies { get; set; } = new();
    [JsonIgnore] public string CountText => Movies.Count == 1 ? "1 filme" : $"{Movies.Count} filmes";
    [JsonIgnore]
    public string? DisplayImage => (PosterPath != null && File.Exists(PosterPath)) ? PosterPath
        : Movies.Select(m => m.DisplayImage).FirstOrDefault(x => x != null);
    [JsonIgnore]
    public string YearsText
    {
        get
        {
            var y = Movies.Where(m => m.Year != null).Select(m => m.Year!.Value).ToList();
            if (y.Count == 0) return "";
            return y.Min() == y.Max() ? y.Min().ToString() : $"{y.Min()} – {y.Max()}";
        }
    }
}

public class LibraryData
{
    public int Version { get; set; } = 1;
    public List<Movie> Movies { get; set; } = new();
    public List<MovieCollection> Collections { get; set; } = new();
}

public class AppSettings
{
    public List<string> LibraryFolders { get; set; } = new();
    public string? DownloadFolder { get; set; }
    /// <summary>0 = sem limite.</summary>
    public int MaxParallelDownloads { get; set; } = 3;
    /// <summary>Quantas novas tentativas fazer quando um download falha por erro de conexão.</summary>
    public int DownloadRetries { get; set; } = 3;
    public string? TmdbApiKey { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public int Volume { get; set; } = 100;
    public bool AutoPlayNext { get; set; } = true;
    public bool TrayHintShown { get; set; }
    /// <summary>Move os arquivos para uma subpasta com o nome da coleção.</summary>
    public bool OrganizeFiles { get; set; }
    /// <summary>Grava título, ano, sinopse, gênero, capa e id do TMDB dentro do MP4 depois de identificar.</summary>
    public bool WriteTagsToFile { get; set; } = true;
    public bool AiEnabled { get; set; }
    public string? AiBaseUrl { get; set; }
    public string? AiApiKey { get; set; }
    public string? AiModel { get; set; }
}

public static class Format
{
    public static string Time(double s)
    {
        if (s < 0 || double.IsNaN(s)) s = 0;
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
    public static string Duration(double s)
    {
        if (s <= 0) return "";
        var t = TimeSpan.FromSeconds(s);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}min";
        return $"{t.Seconds}s";
    }
    public static string Resolution(int w, int h)
    {
        if (w <= 0 || h <= 0) return "";
        if (w >= 3800 || h >= 2100) return "4K";
        if (w >= 2500 || h >= 1400) return "1440p";
        if (w >= 1900 || h >= 1060) return "1080p";
        if (w >= 1250 || h >= 700) return "720p";
        if (h >= 470) return "480p";
        return $"{w}×{h}";
    }
    public static string Size(double bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.0} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0} KB";
        return $"{bytes:0} B";
    }
}

public static class AppPaths
{
    public static string DataDir { get; private set; } = Init(null);

    public static string Init(string? overrideDir)
    {
        DataDir = overrideDir ?? Environment.GetEnvironmentVariable("CINEMATECA_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cinemateca");
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(PostersDir);
        Directory.CreateDirectory(ThumbsDir);
        Directory.CreateDirectory(ImageCacheDir);
        return DataDir;
    }
    public static string LibraryFile => Path.Combine(DataDir, "biblioteca.json");
    public static string SettingsFile => Path.Combine(DataDir, "configuracoes.json");
    public static string PostersDir => Path.Combine(DataDir, "capas");
    public static string ThumbsDir => Path.Combine(DataDir, "miniaturas");
    /// <summary>Capas e imagens de fundo baixadas da internet (pode ser apagado: é baixado de novo).</summary>
    public static string ImageCacheDir => Path.Combine(DataDir, "cache", "imagens");
    public static string LogFile => Path.Combine(DataDir, "log.txt");

    public static void Log(string msg)
    {
        try { lock (typeof(AppPaths)) File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}"); } catch { }
    }
}
