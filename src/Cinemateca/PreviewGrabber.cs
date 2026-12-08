using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cinemateca.Core;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Cinemateca;

/// <summary>Segundo player (sem som, em memória) que fornece a prévia da barra de progresso.</summary>
public sealed class PreviewGrabber : IDisposable
{
    readonly string _path;
    readonly int _w, _h, _pitch;
    readonly IntPtr _buf;
    readonly byte[] _frame;
    readonly object _gate = new();
    readonly VlcPlayer.LibVLCVideoLockCb _lock;
    readonly VlcPlayer.LibVLCVideoDisplayCb _display;
    VlcPlayer? _mp; Media? _media;
    volatile bool _dirty, _paused;
    long _pending = -1;
    DateTime _lastSeek;
    bool _disposed;

    public WriteableBitmap Bitmap { get; }

    public PreviewGrabber(string path, int srcW, int srcH)
    {
        _path = path;
        _w = 240;
        _h = srcW > 0 && srcH > 0 ? (int)Math.Round(_w * (double)srcH / srcW) : 136;
        _h += _h % 2;
        _pitch = _w * 4;
        _buf = Marshal.AllocHGlobal(_pitch * (_h + 64) + 4096);
        _frame = new byte[_pitch * _h];
        Bitmap = new WriteableBitmap(_w, _h, 96, 96, PixelFormats.Bgr32, null);
        _lock = (o, planes) => { Marshal.WriteIntPtr(planes, _buf); return IntPtr.Zero; };
        _display = (o, pic) => { lock (_gate) Marshal.Copy(_buf, _frame, 0, _frame.Length); _dirty = true; };
    }

    public void Request(long ms)
    {
        if (_disposed) return;
        Interlocked.Exchange(ref _pending, Math.Max(0, ms));
        if (_mp == null)
        {
            _media = new Media(Vlc.Lib, new Uri(_path));
            _media.AddOption(":no-audio");
            _media.AddOption(":no-spu");
            _mp = new VlcPlayer(_media) { EnableHardwareDecoding = false, Mute = true };
            _mp.SetVideoFormat("RV32", (uint)_w, (uint)_h, (uint)_pitch);
            _mp.SetVideoCallbacks(_lock, null, _display);
            var mp = _mp;
            ThreadPool.QueueUserWorkItem(_ => mp.Play());
        }
        else if (_paused)
        {
            _paused = false;
            var mp = _mp;
            ThreadPool.QueueUserWorkItem(_ => mp.SetPause(false));
        }
    }

    public void Pause()
    {
        if (_mp == null || _paused) return;
        _paused = true;
        var mp = _mp;
        ThreadPool.QueueUserWorkItem(_ => mp.SetPause(true));
    }

    /// <summary>Chamado periodicamente na thread da interface.</summary>
    public void Tick()
    {
        if (_disposed || _mp == null) return;
        var p = Interlocked.Read(ref _pending);
        if (p >= 0 && _mp.IsPlaying && (DateTime.Now - _lastSeek).TotalMilliseconds > 120)
        {
            Interlocked.Exchange(ref _pending, -1);
            _lastSeek = DateTime.Now;
            var mp = _mp;
            ThreadPool.QueueUserWorkItem(_ => mp.Time = p);
        }
        if (_dirty)
        {
            _dirty = false;
            lock (_gate) Bitmap.WritePixels(new Int32Rect(0, 0, _w, _h), _frame, _pitch, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var mp = _mp; var media = _media; var buf = _buf; var keep = new object[] { _lock, _display };
        if (mp == null) { Marshal.FreeHGlobal(buf); return; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { mp.Stop(); } catch { }
            Vlc.DisposeLater(mp, () => { GC.KeepAlive(keep); Marshal.FreeHGlobal(buf); });
            if (media != null) Vlc.DisposeLater(media);
        });
    }
}
