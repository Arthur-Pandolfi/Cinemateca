using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Cinemateca.Core;

/// <summary>Gera miniaturas a partir de um quadro do vídeo usando LibVLC (memória de vídeo).</summary>
public static class ThumbnailService
{
    static readonly SemaphoreSlim Gate = new(2);

    public static async Task<string?> CreateAsync(string videoPath, string outJpg, double duration, int srcW, int srcH)
    {
        await Gate.WaitAsync();
        try
        {
            double[] fractions = duration > 0 ? new[] { 0.12, 0.3, 0.5, 0.05 } : new[] { 0.0 };
            foreach (var fr in fractions)
            {
                double t = duration > 0 ? Math.Max(0.2, Math.Min(duration * fr, duration - 0.5)) : 0;
                var frame = await GrabAsync(videoPath, t, srcW, srcH);
                if (frame == null) continue;
                var (pixels, w, h, bright) = frame.Value;
                if (bright < 18 && fr != fractions[^1]) { if (fr == fractions[0]) { Save(pixels, w, h, outJpg); } continue; }
                Save(pixels, w, h, outJpg);
                return outJpg;
            }
            return File.Exists(outJpg) ? outJpg : null;
        }
        finally { Gate.Release(); }
    }

    static void Save(byte[] px, int w, int h, string outJpg)
    {
        Exception? err = null;
        var th = new Thread(() => { try { SaveCore(px, w, h, outJpg); } catch (Exception e) { err = e; } });
        th.SetApartmentState(ApartmentState.STA);
        th.IsBackground = true;
        th.Start(); th.Join();
        if (err != null) throw err;
    }

    static void SaveCore(byte[] px, int w, int h, string outJpg)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
                var enc = new JpegBitmapEncoder { QualityLevel = 88 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var tmp = outJpg + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, outJpg, true);
    }

    public static async Task<(byte[] Pixels, int W, int H, double Brightness)?> GrabAsync(string path, double seconds, int srcW, int srcH, int width = 640, int timeoutMs = 10000)
    {
        int w = width;
        int h = srcW > 0 && srcH > 0 ? (int)Math.Round(w * (double)srcH / srcW) : w * 9 / 16;
        h = Math.Max(2, h + (h % 2));
        int pitch = w * 4;
        IntPtr buffer = Marshal.AllocHGlobal(pitch * (h + 64) + 4096);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int frames = 0;
        MediaPlayer.LibVLCVideoLockCb lockCb = (IntPtr opaque, IntPtr planes) => { Marshal.WriteIntPtr(planes, buffer); return IntPtr.Zero; };
        MediaPlayer.LibVLCVideoDisplayCb displayCb = (IntPtr opaque, IntPtr picture) => { if (Interlocked.Increment(ref frames) >= 2) tcs.TrySetResult(true); };
        Media? media = null; MediaPlayer? mp = null;
        try
        {
            media = new Media(Vlc.Lib, new Uri(path));
            media.AddOption(":no-audio");
            media.AddOption(":no-spu");
            if (seconds > 0) media.AddOption($":start-time={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            mp = new MediaPlayer(media) { EnableHardwareDecoding = false };
            mp.SetVideoFormat("RV32", (uint)w, (uint)h, (uint)pitch);
            mp.SetVideoCallbacks(lockCb, null, displayCb);
            mp.EndReached += (_, _) => tcs.TrySetResult(frames > 0);
            mp.EncounteredError += (_, _) => tcs.TrySetResult(false);
            mp.Play();             var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            bool ok = done == tcs.Task && tcs.Task.Result || frames > 0;
            byte[]? px = null;
            if (ok)
            {
                px = new byte[pitch * h];
                Marshal.Copy(buffer, px, 0, px.Length);
            }
            var p = mp;
            await Task.Run(() => p.Stop());
            if (px == null) return null;
            long sum = 0; int n = 0;
            for (int i = 0; i < px.Length; i += 4 * 37) { sum += (px[i] + px[i + 1] + px[i + 2]) / 3; n++; }
            return (px, w, h, n > 0 ? (double)sum / n : 0);
        }
        catch (Exception ex) { AppPaths.Log($"Miniatura falhou em {path}: {ex.Message}"); return null; }
        finally
        {
            // liberar o LibVLC imediatamente pode travar threads nativas: libera depois
            var keep = new object[] { lockCb, displayCb };
            var b = buffer;
            if (mp != null) Vlc.DisposeLater(mp, () => { GC.KeepAlive(keep); Marshal.FreeHGlobal(b); });
            else Marshal.FreeHGlobal(b);
            if (media != null) Vlc.DisposeLater(media);
        }
    }

    public static string? SaveCover(byte[] data, string id)
    {
        try
        {
            var ext = data.Length > 4 && data[0] == 0x89 && data[1] == 0x50 ? ".png" : ".jpg";
            var p = Path.Combine(AppPaths.PostersDir, id + "_capa" + ext);
            File.WriteAllBytes(p, data);
            return p;
        }
        catch { return null; }
    }
}
