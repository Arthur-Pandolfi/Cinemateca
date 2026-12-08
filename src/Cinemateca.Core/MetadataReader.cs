using LibVLCSharp.Shared;

namespace Cinemateca.Core;

public class FileMetadata
{
    public string? Title;
    public int? Year;
    public string? Description;
    public double Duration;
    public int Width, Height;
    public string? VideoCodec, AudioCodec;
    public byte[]? Cover;
    public int AudioTracks, SubtitleTracks;
    /// <summary>Candidatos a coleção em ordem de prioridade (tag collection, série, agrupamento, álbum).</summary>
    public List<string> CollectionCandidates = new();
    public string? Album;
    /// <summary>Verdadeiro quando o único candidato veio do campo álbum (sinal mais fraco).</summary>
    public bool CollectionFromAlbum => CollectionCandidates.Count > 0 && Album != null && TextUtil.Normalize(CollectionCandidates[0]) == TextUtil.Normalize(Album);
    public int? Sequence;
    public string? Genre;
    public int? TmdbId, TmdbCollectionId;
    public string? ImdbId;
    public string? TmdbCollectionName;
    /// <summary>Estrelas (1–5) da "Classificação" do Windows; null quando não há.</summary>
    public int? Rating;
}

public static class MetadataReader
{
    public static async Task<FileMetadata> ReadAsync(string path)
    {
        var md = new FileMetadata();
        // 1) TagLib# (título, ano, sinopse, capa embutida)
        try
        {
            using var f = TagLib.File.Create(path);
            var tag = f.Tag;
            md.Title = tag.Title?.Trim();
            if (tag.Year > 1800) md.Year = (int)tag.Year;
            md.Description = FirstNonEmpty(tag.Description, tag.Comment);
            if (tag.Pictures?.Length > 0)
            {
                var pic = tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? tag.Pictures[0];
                if (pic.Data?.Count > 100) md.Cover = pic.Data.Data;
            }
            // tags personalizadas (----:com.apple.iTunes:collection etc.) e série de TV (tvsh)
            if (f.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            {
                foreach (var name in new[] { "collection", "COLLECTION", "Collection", "saga", "SAGA", "franchise", "FRANCHISE" })
                    AddCandidate(md, SafeGet(() => apple.GetDashBox("com.apple.iTunes", name)));
                AddCandidate(md, SafeGet(() => apple.GetText(TagLib.ByteVector.FromString("tvsh", TagLib.StringType.Latin1))?.FirstOrDefault()));
                // identificação gravada pelo próprio app
                if (int.TryParse(SafeGet(() => apple.GetDashBox("com.cinemateca", "tmdb_id")), out var tid) && tid > 0) md.TmdbId = tid;
                if (int.TryParse(SafeGet(() => apple.GetDashBox("com.cinemateca", "tmdb_collection_id")), out var tcid) && tcid > 0) md.TmdbCollectionId = tcid;
                md.TmdbCollectionName = SafeGet(() => apple.GetDashBox("com.cinemateca", "tmdb_collection"));
                var ep = SafeGet(() => apple.DataBoxes(TagLib.ByteVector.FromString("tves", TagLib.StringType.Latin1)).FirstOrDefault()?.Data);
                if (ep is { Count: >= 1 }) { var n = 0; foreach (var b in ep) n = (n << 8) | b; if (n > 0 && n < 1000) md.Sequence ??= n; }
            }
            AddCandidate(md, tag.Grouping);
            md.Album = tag.Album?.Trim();
            if (tag.Track > 0 && tag.Track < 1000) md.Sequence ??= (int)tag.Track;
            if (tag.Genres?.Length > 0) md.Genre = string.Join(", ", tag.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct());
            var p = f.Properties;
            if (p != null)
            {
                md.Duration = p.Duration.TotalSeconds;
                md.Width = p.VideoWidth; md.Height = p.VideoHeight;
                foreach (var c in p.Codecs)
                {
                    if (c == null) continue;
                    if (c.MediaTypes.HasFlag(TagLib.MediaTypes.Video) && md.VideoCodec == null) md.VideoCodec = c.Description;
                    if (c.MediaTypes.HasFlag(TagLib.MediaTypes.Audio) && md.AudioCodec == null) md.AudioCodec = c.Description;
                }
            }
        }
        catch (Exception ex) { AppPaths.Log($"TagLib falhou em {path}: {ex.Message}"); }

        // 2) LibVLC (duração, resolução e codecs confiáveis para qualquer formato)
        try
        {
            var media = new Media(Vlc.Lib, new Uri(path));
            Vlc.DisposeLater(media);
            var st = await media.Parse(MediaParseOptions.ParseLocal, 8000);
            if (st == MediaParsedStatus.Done)
            {
                if (media.Duration > 0) md.Duration = media.Duration / 1000.0;
                foreach (var t in media.Tracks)
                {
                    if (t.TrackType == TrackType.Video && t.Data.Video.Width > 0) { md.Width = (int)t.Data.Video.Width; md.Height = (int)t.Data.Video.Height; md.VideoCodec = Vlc.FourCC(t.Codec); }
                    if (t.TrackType == TrackType.Audio) { md.AudioTracks++; if (md.AudioCodec == null || md.AudioTracks == 1) md.AudioCodec = Vlc.FourCC(t.Codec); }
                    if (t.TrackType == TrackType.Text) md.SubtitleTracks++;
                }
                var vt = media.Meta(MetadataType.Title);
                // o VLC devolve o nome do arquivo quando não há título
                if (string.IsNullOrWhiteSpace(md.Title) && !string.IsNullOrWhiteSpace(vt) &&
                    !string.Equals(vt, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(vt, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase))
                    md.Title = vt.Trim();
                if (md.Year == null)
                {
                    var d = media.Meta(MetadataType.Date);
                    if (!string.IsNullOrEmpty(d) && d.Length >= 4 && int.TryParse(d[..4], out var y) && y > 1800) md.Year = y;
                }
                md.Description ??= FirstNonEmpty(media.Meta(MetadataType.Description));
                AddCandidate(md, media.Meta(MetadataType.ShowName));
                md.Album ??= FirstNonEmpty(media.Meta(MetadataType.Album));
                md.Genre ??= FirstNonEmpty(media.Meta(MetadataType.Genre));
                if (md.Sequence == null && int.TryParse(media.Meta(MetadataType.Episode), out var epn) && epn > 0 && epn < 1000) md.Sequence = epn;
                if (md.Sequence == null && int.TryParse((media.Meta(MetadataType.TrackNumber) ?? "").Split('/')[0], out var trk) && trk > 0 && trk < 1000) md.Sequence = trk;
                if (md.Cover == null)
                {
                    var art = media.Meta(MetadataType.ArtworkURL);
                    if (!string.IsNullOrEmpty(art) && Uri.TryCreate(art, UriKind.Absolute, out var u) && u.IsFile && File.Exists(u.LocalPath))
                        md.Cover = await File.ReadAllBytesAsync(u.LocalPath);
                }
            }
        }
        catch (Exception ex) { AppPaths.Log($"LibVLC parse falhou em {path}: {ex.Message}"); }
        // 3) propriedades do Windows (as mesmas que o Explorer mostra em Propriedades → Detalhes)
        ApplyShellProperties(md, path);

        // o álbum só vale como coleção se for diferente do próprio título
        if (!string.IsNullOrWhiteSpace(md.Album) && !SameText(md.Album, md.Title) && !SameText(md.Album, Path.GetFileNameWithoutExtension(path)))
            AddCandidate(md, md.Album);
        md.CollectionCandidates.RemoveAll(c => SameText(c, md.Title) || !TitleParser.IsGoodMetadataTitle(c, "x.mp4") || int.TryParse(c, out _));
        return md;
    }

    static readonly System.Text.RegularExpressions.Regex TmdbRx = new(@"\btmdb(?:id)?\s*[:#=\-]?\s*(\d{1,8})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex ImdbRx = new(@"\b(tt\d{7,8})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex SagaRx = new(@"^\s*(?<saga>[^#\-–|]+?)\s*#\s*(?<n>\d{1,3})b");

    /// <summary>
    /// Completa os metadados com as propriedades do Windows (título, ano, álbum, gênero, comentários,
    /// palavras-chave, faixa e os campos da seção "Arquivo"). Também procura ids do TMDB/IMDb
    /// e "Saga #N" escritos em comentários/descrição por outros programas.
    /// </summary>
    static void ApplyShellProperties(FileMetadata md, string path)
    {
        var props = ShellProperties.Read(path, "System.Title", "System.Media.Year", "System.Music.AlbumTitle", "System.Music.Genre",
            "System.Comment", "System.Keywords", "System.Music.TrackNumber", "System.Media.SubTitle", "System.Media.SeriesName",
            "System.Media.EpisodeNumber", "System.Rating", "System.ItemNameDisplay", "System.ItemFolderNameDisplay");
        string? P(string k) => props.TryGetValue(k, out var v) ? v : null;

        md.Title ??= FirstNonEmpty(P("System.Title"));
        if (md.Year == null && int.TryParse(P("System.Media.Year"), out var y) && y > 1800 && y < 2200) md.Year = y;
        md.Album ??= FirstNonEmpty(P("System.Music.AlbumTitle"));
        md.Genre ??= FirstNonEmpty(P("System.Music.Genre"));
        AddCandidate(md, P("System.Media.SeriesName"));
        if (md.Sequence == null && int.TryParse(P("System.Music.TrackNumber"), out var t) && t > 0 && t < 1000) md.Sequence = t;
        if (md.Sequence == null && int.TryParse(P("System.Media.EpisodeNumber"), out var e) && e > 0 && e < 1000) md.Sequence = e;
        if (uint.TryParse(P("System.Rating"), out var r) && r > 0) md.Rating = ShellProperties.RatingToStars(r);
        var comment = FirstNonEmpty(P("System.Comment"));
        md.Description ??= comment != null && !TmdbRx.IsMatch(comment) && comment.Length > 40 ? comment : null;

        // textos onde outros programas costumam deixar ids: comentários, descrição, palavras-chave, subtítulo, título e nome do arquivo/pasta
        var texts = new[] { comment, md.Description, P("System.Keywords"), P("System.Media.SubTitle"), md.Title,
                            P("System.ItemNameDisplay") ?? Path.GetFileName(path), P("System.ItemFolderNameDisplay") ?? Path.GetFileName(Path.GetDirectoryName(path)) };
        foreach (var s in texts)
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            if (md.TmdbId == null && TmdbRx.Match(s) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var id) && id > 0) md.TmdbId = id;
            if (md.ImdbId == null && ImdbRx.Match(s) is { Success: true } im) md.ImdbId = im.Groups[1].Value.ToLowerInvariant();
        }
        // "Harry Potter #1 - TMDB 671": coleção e número na sequência
        if (comment != null && SagaRx.Match(comment) is { Success: true } sm)
        {
            AddCandidate(md, sm.Groups["saga"].Value);
            if (md.Sequence == null && int.TryParse(sm.Groups["n"].Value, out var n) && n > 0) md.Sequence = n;
        }
    }

    static void AddCandidate(FileMetadata md, string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return;
        v = v.Trim();
        if (!md.CollectionCandidates.Any(c => SameText(c, v))) md.CollectionCandidates.Add(v);
    }

    static bool SameText(string? a, string? b) => a != null && b != null && TextUtil.Normalize(a) == TextUtil.Normalize(b);

    static T? SafeGet<T>(Func<T?> f) { try { return f(); } catch { return default; } }

    static string? FirstNonEmpty(params string?[] s) => s.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();

    public static bool CanWriteTags(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov";

    /// <summary>Grava as informações identificadas dentro do arquivo (MP4/M4V/MOV).</summary>
    public static bool WriteMovieTags(Movie m, string? coverPath)
    {
        if (!CanWriteTags(m.FilePath) || !File.Exists(m.FilePath)) return false;
        try
        {
            using var f = TagLib.File.Create(m.FilePath);
            var tag = f.Tag;
            tag.Title = m.Title;
            if (m.Year != null) tag.Year = (uint)m.Year.Value;
            if (!string.IsNullOrWhiteSpace(m.Synopsis)) { tag.Description = m.Synopsis; tag.Comment = m.Synopsis; }
            if (!string.IsNullOrWhiteSpace(m.Genre)) tag.Genres = m.Genre!.Split(',').Select(g => g.Trim()).Where(g => g.Length > 0).ToArray();
            if (coverPath != null && File.Exists(coverPath))
            {
                var bytes = File.ReadAllBytes(coverPath);
                var mime = coverPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                tag.Pictures = new TagLib.IPicture[] { new TagLib.Picture(new TagLib.ByteVector(bytes)) { Type = TagLib.PictureType.FrontCover, MimeType = mime } };
            }
            if (f.GetTag(TagLib.TagTypes.Apple, true) is TagLib.Mpeg4.AppleTag apple)
            {
                if (m.TmdbId != null) apple.SetDashBox("com.cinemateca", "tmdb_id", m.TmdbId.Value.ToString());
                apple.SetDashBox("com.cinemateca", "tmdb_collection_id", m.TmdbCollectionId?.ToString() ?? "");
                apple.SetDashBox("com.cinemateca", "tmdb_collection", m.TmdbCollectionName ?? "");
            }
            f.Save();
            return true;
        }
        catch (Exception ex) { AppPaths.Log($"Não foi possível gravar informações em {m.FilePath}: {ex.Message}"); return false; }
    }

    /// <summary>Grava título/ano no arquivo (usado pelo baixador).</summary>
    public static bool WriteTitle(string path, string title, int? year, string? mime = null)
    {
        try
        {
            using var f = mime != null ? TagLib.File.Create(path, mime, TagLib.ReadStyle.Average) : TagLib.File.Create(path);
            f.Tag.Title = title;
            if (year != null) f.Tag.Year = (uint)year.Value;
            f.Save();
            return true;
        }
        catch (Exception ex) { AppPaths.Log($"Não foi possível gravar título em {path}: {ex.Message}"); return false; }
    }
}
