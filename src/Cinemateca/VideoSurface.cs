using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Cinemateca;

/// <summary>
/// Recebe os quadros do LibVLC em memória e os desenha num <see cref="WriteableBitmap"/> comum do WPF.
/// Substitui o VideoView do LibVLCSharp.WPF, que desenha o vídeo numa janela nativa e coloca os
/// controles numa segunda janela transparente por cima (o que quebrava cores, foco e o layout).
/// </summary>
public sealed class VideoSurface : IDisposable
{
    readonly object _gate = new();
    readonly VlcPlayer.LibVLCVideoFormatCb _format;
    readonly VlcPlayer.LibVLCVideoCleanupCb _cleanup;
    readonly VlcPlayer.LibVLCVideoLockCb _lock;
    readonly VlcPlayer.LibVLCVideoDisplayCb _display;
    IntPtr _buf;
    int _w, _h, _pitch;
    byte[]? _frame;
    volatile bool _dirty, _resized;
    bool _disposed;

    public WriteableBitmap? Bitmap { get; private set; }
    /// <summary>Disparado na thread da interface quando muda o tamanho do vídeo (novo bitmap).</summary>
    public event Action<WriteableBitmap?>? BitmapChanged;
    public int VideoWidth => _w;
    public int VideoHeight => _h;

    public VideoSurface()
    {
        _format = Format;
        _cleanup = Cleanup;
        _lock = (o, planes) => { Marshal.WriteIntPtr(planes, _buf); return IntPtr.Zero; };
        _display = (o, pic) =>
        {
            lock (_gate) { if (_frame != null && _buf != IntPtr.Zero) Marshal.Copy(_buf, _frame, 0, _frame.Length); }
            _dirty = true;
        };
        CompositionTarget.Rendering += OnRendering;
    }

    public void Attach(VlcPlayer mp)
    {
        mp.SetVideoFormatCallbacks(_format, _cleanup);
        mp.SetVideoCallbacks(_lock, null, _display);
    }

    uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        Marshal.Copy(new[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
        int w = (int)width, h = (int)height;
        lock (_gate)
        {
            if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
            _w = w; _h = h; _pitch = w * 4;
            // folga extra: alguns decodificadores escrevem um pouco além da última linha
            _buf = Marshal.AllocHGlobal(_pitch * (h + 16) + 4096);
            _frame = new byte[_pitch * h];
        }
        pitches = (uint)_pitch;
        lines = (uint)h;
        _resized = true;
        return 1;
    }

    void Cleanup(ref IntPtr opaque) { }

    void OnRendering(object? sender, EventArgs e)
    {
        if (_resized)
        {
            _resized = false;
            lock (_gate) Bitmap = _w > 0 && _h > 0 ? new WriteableBitmap(_w, _h, 96, 96, PixelFormats.Bgr32, null) : null;
            BitmapChanged?.Invoke(Bitmap);
        }
        if (!_dirty || Bitmap == null) return;
        _dirty = false;
        lock (_gate)
        {
            if (_frame == null || Bitmap.PixelWidth != _w || Bitmap.PixelHeight != _h) return;
            Bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, _w, _h), _frame, _pitch, 0);
        }
    }

    /// <summary>Para de desenhar. O buffer nativo é liberado depois, quando o player já parou.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CompositionTarget.Rendering -= OnRendering;
    }

    /// <summary>Libera a memória nativa (chamar só depois que o MediaPlayer parou).</summary>
    public void FreeNative()
    {
        lock (_gate)
        {
            if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
            _buf = IntPtr.Zero;
            _frame = null;
        }
    }
}
