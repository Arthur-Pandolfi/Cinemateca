using LibVLCSharp.Shared;

namespace Cinemateca.Core;

public static class Vlc
{
    static LibVLC? _lib;
    static readonly object Gate = new();

    /// <summary>Instância compartilhada do LibVLC (inicializada sob demanda).</summary>
    public static LibVLC Lib
    {
        get
        {
            lock (Gate)
            {
                if (_lib == null)
                {
                    LibVLCSharp.Shared.Core.Initialize();
                    _lib = new LibVLC("--no-video-title-show", "--no-sub-autodetect-file", "--quiet");
                }
                return _lib;
            }
        }
    }

    /// <summary>Libera objetos do LibVLC alguns segundos depois (evita crash por callbacks nativos atrasados).</summary>
    public static void DisposeLater(IDisposable d, Action? after = null)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(15000);
            try { d.Dispose(); } catch { }
            try { after?.Invoke(); } catch { }
        });
    }

    public static string FourCC(uint codec)
    {
        if (codec == 0) return "";
        var s = new string(new[] { (char)(codec & 0xFF), (char)((codec >> 8) & 0xFF), (char)((codec >> 16) & 0xFF), (char)((codec >> 24) & 0xFF) }).Trim().ToLowerInvariant();
        return s switch
        {
            "h264" or "avc1" or "x264" => "H.264",
            "hevc" or "h265" or "hvc1" or "hev1" => "H.265/HEVC",
            "av01" => "AV1",
            "vp90" or "vp09" => "VP9",
            "vp80" or "vp08" => "VP8",
            "mp4v" or "xvid" or "divx" or "dx50" or "fmp4" => "MPEG-4",
            "mpgv" or "mp2v" or "mpg2" => "MPEG-2",
            "mp4a" => "AAC",
            "mpga" or "mp3 " or "mp3" => "MP3",
            "a52 " or "a52" => "AC-3",
            "eac3" => "E-AC-3",
            "dts " or "dts" => "DTS",
            "opus" => "Opus",
            "vorb" => "Vorbis",
            "flac" => "FLAC",
            "wmv3" or "wmv2" or "wmv1" or "wvc1" => "WMV",
            _ => s.ToUpperInvariant()
        };
    }
}
