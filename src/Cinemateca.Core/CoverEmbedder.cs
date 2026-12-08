using System.Diagnostics;

namespace Cinemateca.Core;

/// <summary>
/// Grava a capa dentro do arquivo de vídeo (stream "attached_pic", como o Explorer e outros players mostram).
/// Usa o ffmpeg sem recodificar (-c copy): escreve "x.tmp.mp4" ao lado, confere com o ffprobe e só então
/// substitui o original. Se qualquer passo falhar, o original fica intocado.
/// </summary>
public static class CoverEmbedder
{
    static readonly SemaphoreSlim Gate = new(1);
    static readonly string[] Exts = { ".mp4", ".m4v", ".mov", ".mkv" };

    public static bool Supported(string path) => Exts.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static string? FindTool(string name)
    {
        var exe = name + ".exe";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim('"'), exe); if (File.Exists(p)) return p; } catch { }
        }
        // winget (Gyan.FFmpeg) nem sempre entra no PATH de apps já abertos
        try
        {
            var pk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(pk))
                foreach (var d in Directory.EnumerateDirectories(pk, "*FFmpeg*"))
                {
                    var hit = Directory.EnumerateFiles(d, exe, SearchOption.AllDirectories).FirstOrDefault();
                    if (hit != null) return hit;
                }
        }
        catch { }
        return null;
    }

    /// <summary>Grava a capa no arquivo se ele ainda não tiver uma. Devolve true se gravou.</summary>
    public static async Task<bool> EmbedAsync(string videoPath, string coverJpg)
    {
        if (!Supported(videoPath) || !File.Exists(videoPath) || !File.Exists(coverJpg)) return false;
        var ffmpeg = FindTool("ffmpeg");
        var ffprobe = FindTool("ffprobe");
        if (ffmpeg == null || ffprobe == null) { AppPaths.Log("Capa no arquivo: ffmpeg/ffprobe não encontrados"); return false; }

        await Gate.WaitAsync();
        string tmp = Path.Combine(Path.GetDirectoryName(videoPath)!, Path.GetFileNameWithoutExtension(videoPath) + ".tmp" + Path.GetExtension(videoPath));
        try
        {
            var before = await ProbeAsync(ffprobe, videoPath);
            if (before == null || before.Value.HasCover) return false;

            var mkv = Path.GetExtension(videoPath).Equals(".mkv", StringComparison.OrdinalIgnoreCase);
            var args = mkv
                ? new[] { "-y", "-v", "error", "-i", videoPath, "-map", "0", "-c", "copy", "-map_metadata", "0", "-map_chapters", "0",
                          "-attach", coverJpg, "-metadata:s:t:0", "mimetype=image/jpeg", "-metadata:s:t:0", "filename=cover.jpg", tmp }
                : new[] { "-y", "-v", "error", "-i", videoPath, "-i", coverJpg, "-map", "0", "-map", "1", "-c", "copy", "-ignore_unknown",
                          "-map_metadata", "0", "-map_chapters", "0", $"-disposition:v:{before.Value.VideoStreams}", "attached_pic", tmp };
            var (code, err) = await RunAsync(ffmpeg, args);
            if (code != 0) { AppPaths.Log($"Capa no arquivo falhou ({Path.GetFileName(videoPath)}): {err}"); return false; }

            var after = await ProbeAsync(ffprobe, tmp);
            if (after == null || !after.Value.HasCover || Math.Abs(after.Value.Duration - before.Value.Duration) > 2 || after.Value.Streams < before.Value.Streams)
            { AppPaths.Log($"Capa no arquivo: resultado inválido em {Path.GetFileName(videoPath)}"); return false; }

            File.Move(tmp, videoPath, overwrite: true);
            AppPaths.Log("Capa gravada em " + videoPath);
            return true;
        }
        catch (Exception ex) { AppPaths.Log($"Capa no arquivo ({Path.GetFileName(videoPath)}): {ex.Message}"); return false; }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            Gate.Release();
        }
    }

    record struct Probe(int Streams, int VideoStreams, bool HasCover, double Duration);

    static async Task<Probe?> ProbeAsync(string ffprobe, string file)
    {
        var (code, outp) = await RunAsync(ffprobe, new[] { "-v", "error", "-show_entries", "stream=codec_type:stream_disposition=attached_pic:format=duration", "-of", "compact=p=0:nk=0", file }, stdout: true);
        if (code != 0) return null;
        int streams = 0, video = 0; bool cover = false; double dur = 0;
        foreach (var line in outp.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Contains("codec_type="))
            {
                streams++;
                bool att = line.Contains("attached_pic=1");
                if (line.Contains("codec_type=video")) video++;
                if (line.Contains("codec_type=attachment") && line.Contains("image")) att = true;
                cover |= att;
            }
            var i = line.IndexOf("duration=", StringComparison.Ordinal);
            if (i >= 0 && !line.Contains("codec_type=") && double.TryParse(line[(i + 9)..].Split('|')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) dur = d;
        }
        // mkv: anexos aparecem como codec_type=attachment (sem "image" na saída); conta qualquer anexo mjpeg/png
        if (!cover && file.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) && outp.Contains("codec_type=attachment")) cover = true;
        return new Probe(streams, video, cover, dur);
    }

    static async Task<(int Code, string Output)> RunAsync(string exe, string[] args, bool stdout = false)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, stdout ? await o : (await e).Trim());
    }
}
