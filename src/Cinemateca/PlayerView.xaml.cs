using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Cinemateca.Core;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Cinemateca;

public partial class PlayerView : UserControl
{
    /// <summary>Disparado quando o player é fechado (botão voltar, Esc, fim do filme).</summary>
    public event Action? CloseRequested;
    static Window W => App.Shell;
    VideoSurface? _surface;
    Movie _movie;
    double _start;
    VlcPlayer? _mp;
    Media? _media;
    PreviewGrabber? _preview;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer _clickTimer = new() { Interval = TimeSpan.FromMilliseconds(230) };
    bool _seeking, _fullscreen, _closing, _chromeVisible = true, _ended, _showRemaining, _loop, _mini, _menuOpen;
    WindowState _prevState;
    Rect _normalBounds;
    WindowState _miniPrevState;
    DateTime _lastMouseMove = DateTime.Now;
    DateTime _lastScrub, _seekHoldUntil;
    double _seekTarget;
    int _tick;
    Movie? _next, _prev;
    DispatcherTimer? _countdown;
    int _countdownLeft;
    double _lastSavedPos;
    int _aspectIndex;
    long _spuDelayMs, _audioDelayMs;

    static readonly (string Label, string? Value)[] Aspects =
    {
        ("Automático", null), ("16:9", "16:9"), ("4:3", "4:3"), ("21:9", "21:9"), ("2,35:1 (cinema)", "235:100"),
        ("Preencher a tela (corta as bordas)", "fill"), ("Esticar para a janela", "stretch"),
    };
    static readonly float[] Rates = { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f, 3f };

    public PlayerView(Movie movie, double startSeconds)
    {
        InitializeComponent();
        _movie = movie;
        _start = startSeconds;
        VolumeSlider.Value = Math.Clamp(App.Library.Settings.Volume, 0, 150);
        VolText.Text = $"{VolumeSlider.Value:0}%";
        _timer.Tick += Timer_Tick;
        _previewTimer.Tick += (_, _) => _preview?.Tick();
        _clickTimer.Tick += (_, _) => { _clickTimer.Stop(); TogglePlay(); };
        Loaded += OnLoaded;
        SizeChanged += (_, _) => { ApplyAspect(false); UpdateCompact(); };
        BarClickDrag(Seek, v => { _seeking = true; UpdateTimeText(v); MovePreview(v); Scrub(v); }, v => { _seeking = false; SeekTo(v); });
        BarClickDrag(VolumeSlider, null, null);
        BuildHelp();
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

    bool _started;
    void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_started) { Overlay.Focus(); return; }
        _started = true;
        try
        {
            _mp = new VlcPlayer(Vlc.Lib) { EnableHardwareDecoding = true };
        }
        catch (Exception ex)
        {
            CenterText.Text = "Não foi possível iniciar o reprodutor de vídeo.\n" + ex.Message;
            return;
        }
        _surface = new VideoSurface();
        _surface.BitmapChanged += b => { VideoImage.Source = b; ApplyAspect(false); };
        _surface.Attach(_mp);
        _mp.Volume = (int)VolumeSlider.Value;
        _mp.LengthChanged += (_, a) => Dispatcher.BeginInvoke(() => { if (a.Length > 0) { Seek.Maximum = a.Length; } });
        _mp.Playing += (_, _) => Dispatcher.BeginInvoke(() => { PlayIcon.Symbol = SymbolRegular.Pause24; CenterText.Text = ""; ApplyAspect(false); });
        _mp.Paused += (_, _) => Dispatcher.BeginInvoke(() => { PlayIcon.Symbol = SymbolRegular.Play24; ShowChrome(); });
        _mp.Stopped += (_, _) => Dispatcher.BeginInvoke(() => PlayIcon.Symbol = SymbolRegular.Play24);
        _mp.EndReached += (_, _) => Dispatcher.BeginInvoke(OnEnded);
        _mp.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() => CenterText.Text = "Não foi possível reproduzir este arquivo.\n" + _movie.FilePath);
        _timer.Start();
        _previewTimer.Start();
        Load(_movie, _start);
        UpdateCompact();
        Overlay.Focus();
    }

    // ---------- carregamento ----------

    static IEnumerable<string> FindSubtitles(string videoPath)
    {
        var dir = Path.GetDirectoryName(videoPath)!;
        var name = Path.GetFileNameWithoutExtension(videoPath);
        string[] exts = { ".srt", ".vtt", ".ass", ".ssa", ".sub" };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, name + "*").ToList(); } catch { yield break; }
        foreach (var f in files.Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                               .OrderBy(f => Path.GetFileNameWithoutExtension(f).Length))
        {
            var fn = Path.GetFileNameWithoutExtension(f);
            if (fn.Equals(name, StringComparison.OrdinalIgnoreCase) || fn.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
                yield return f;
        }
    }

    void Load(Movie m, double start)
    {
        _movie = m;
        _ended = false;
        HideNext();
        W.Title = m.Title + " — Cinemateca";
        TitleText.Text = m.Title;
        var col = App.Library.CollectionOf(m);
        _next = App.Library.NextInCollection(m);
        _prev = null;
        if (col != null)
        {
            int i = col.Movies.FindIndex(x => x.Id == m.Id);
            if (i > 0) _prev = col.Movies[i - 1];
        }
        SubTitleText.Text = col != null ? $"{col.Name} • {col.Movies.FindIndex(x => x.Id == m.Id) + 1}º de {col.Movies.Count}" : (m.Year?.ToString() ?? "");
        NextButton.Visibility = _next != null ? Visibility.Visible : Visibility.Collapsed;
        PrevButton.Visibility = _prev != null ? Visibility.Visible : Visibility.Collapsed;
        Seek.Maximum = m.DurationSeconds > 0 ? m.DurationSeconds * 1000 : 1;
        Seek.Value = start * 1000;
        CenterText.Text = "Carregando...";
        SpeedText.Text = "1x";
        _spuDelayMs = _audioDelayMs = 0;

        _preview?.Dispose();
        _preview = new PreviewGrabber(m.FilePath, m.Width, m.Height);
        PreviewImage.Source = _preview.Bitmap;

        var old = _media;
        _media = new Media(Vlc.Lib, new Uri(m.FilePath));
        if (start > 1) _media.AddOption($":start-time={start.ToString(CultureInfo.InvariantCulture)}");
        foreach (var sub in FindSubtitles(m.FilePath))
            _media.AddSlave(MediaSlaveType.Subtitle, 4, new Uri(sub).AbsoluteUri);
        var mp = _mp!; var media = _media;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            mp.Play(media);
            mp.SetRate(1f);
            if (old != null) Vlc.DisposeLater(old);
        });
        _lastSavedPos = start;
        App.Library.UpdatePosition(m, start, forceSave: true);
        if (start > 1) Osd($"Continuando de {Format.Time(start)}");
    }

    // ---------- timer ----------

    void Timer_Tick(object? sender, EventArgs e)
    {
        if (_mp == null) return;
        long t = _mp.Time;
        // logo após um clique, segura a barra no ponto clicado até o vídeo chegar lá
        bool hold = DateTime.Now < _seekHoldUntil && Math.Abs(t - _seekTarget) > 1500;
        if (!_seeking && !hold && t >= 0) Seek.Value = t;
        UpdateTimeText(_seeking || hold ? Seek.Value : t);

        if (++_tick % 10 == 0 && _mp.IsPlaying && t > 0 && !_ended)
        {
            _lastSavedPos = t / 1000.0;
            App.Library.UpdatePosition(_movie, _lastSavedPos);
        }

        // esconde controles depois de 3 s sem mexer o mouse
        if (_mp.IsPlaying && _chromeVisible && !_menuOpen && !_seeking && (DateTime.Now - _lastMouseMove).TotalSeconds > 3
            && !BottomBar.IsMouseOver && !TopBar.IsMouseOver && !NextPanel.IsMouseOver && HelpPanel.Visibility != Visibility.Visible)
            HideChrome();
    }

    double LengthMs => _mp != null && _mp.Length > 0 ? _mp.Length : Seek.Maximum;

    void UpdateTimeText(double posMs)
    {
        double len = LengthMs;
        TimeText.Text = _showRemaining
            ? $"−{Format.Time(Math.Max(0, len - posMs) / 1000.0)} / {Format.Time(len / 1000.0)}"
            : $"{Format.Time(posMs / 1000.0)} / {Format.Time(len / 1000.0)}";
        float rate = _mp?.Rate > 0 ? _mp.Rate : 1f;
        if (len > 1000 && !_ended)
        {
            var ends = DateTime.Now.AddMilliseconds(Math.Max(0, len - posMs) / rate);
            EndsText.Text = "Termina às " + ends.ToString("HH:mm");
        }
        else EndsText.Text = "";
    }

    void ShowChrome()
    {
        _lastMouseMove = DateTime.Now;
        if (_chromeVisible) return;
        _chromeVisible = true;
        Chrome.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        Chrome.IsHitTestVisible = true;
        Overlay.Cursor = null;
    }

    void HideChrome()
    {
        _chromeVisible = false;
        Chrome.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(400)));
        Chrome.IsHitTestVisible = false;
        PreviewBox.Visibility = Visibility.Collapsed;
        Overlay.Cursor = Cursors.None;
    }

    Point _lastPos;
    void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Overlay);
        if (Math.Abs(p.X - _lastPos.X) + Math.Abs(p.Y - _lastPos.Y) < 2) return;
        _lastPos = p;
        ShowChrome();
    }

    void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Overlay.Focus();
        if (e.OriginalSource != Overlay) return; // só no fundo do vídeo
        if (HelpPanel.Visibility == Visibility.Visible) { HelpPanel.Visibility = Visibility.Collapsed; return; }
        if (e.ClickCount == 2)
        {
            _clickTimer.Stop();
            if (_mini) ToggleMini(); else ToggleFullscreen();
            return;
        }
        if (_mini)
        {
            // no miniplayer, arrastar o vídeo move a janela
            var hwnd = new WindowInteropHelper(W).Handle;
            var start = Mouse.GetPosition(Overlay);
            _clickTimer.Stop();
            ReleaseCapture();
            SendMessage(hwnd, 0xA1 /*WM_NCLBUTTONDOWN*/, (IntPtr)2 /*HTCAPTION*/, IntPtr.Zero);
            var end = Mouse.GetPosition(Overlay);
            if ((start - end).Length < 3) _clickTimer.Start();
            return;
        }
        _clickTimer.Start(); // espera para ver se é clique duplo
    }

    void Overlay_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && IsInside(d, BottomBar)) return;
        var cm = new ContextMenu { Placement = PlacementMode.MousePoint };
        FillMainMenu(cm, full: true);
        Open(cm, Overlay);
        e.Handled = true;
    }

    static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (var x = d; x != null; x = x is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x == parent) return true;
        return false;
    }

    void Overlay_MouseWheel(object sender, MouseWheelEventArgs e) => ChangeVolume(e.Delta > 0 ? 5 : -5);

    // ---------- barras clicáveis ----------

    /// <summary>Clicar em qualquer ponto da barra pula direto para lá; arrastar continua funcionando.</summary>
    static void BarClickDrag(Slider s, Action<double>? onDrag, Action<double>? onCommit)
    {
        bool dragging = false;
        double ValueAt(MouseEventArgs e)
        {
            // posição pura na barra (não depende de onde o marcador está desenhado)
            return s.Minimum + BarFraction(s, e) * (s.Maximum - s.Minimum);
        }
        void Finish()
        {
            if (!dragging) return;
            dragging = false;
            if (s.IsMouseCaptured) s.ReleaseMouseCapture();
            onCommit?.Invoke(s.Value);
        }
        s.PreviewMouseLeftButtonDown += (_, e) =>
        {
            dragging = true;
            s.Value = ValueAt(e);
            s.CaptureMouse();
            onDrag?.Invoke(s.Value);
            e.Handled = true;
        };
        s.PreviewMouseMove += (_, e) =>
        {
            if (!dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed) { Finish(); return; }
            s.Value = ValueAt(e);
            onDrag?.Invoke(s.Value);
        };
        s.PreviewMouseLeftButtonUp += (_, e) => { Finish(); e.Handled = true; };
        s.LostMouseCapture += (_, _) => Finish();
    }

    /// <summary>Fração 0..1 do ponto do mouse ao longo da barra (o trilho tem 7 px de margem de cada lado).</summary>
    static double BarFraction(Slider s, MouseEventArgs e) =>
        Math.Clamp((e.GetPosition(s).X - 7) / Math.Max(1, s.ActualWidth - 14), 0, 1);

    /// <summary>Durante o arraste, mostra o quadro na tela a cada ~250 ms.</summary>
    void Scrub(double ms)
    {
        if (_mp == null || _ended || (DateTime.Now - _lastScrub).TotalMilliseconds < 250) return;
        _lastScrub = DateTime.Now;
        var mp = _mp; long t = (long)ms;
        ThreadPool.QueueUserWorkItem(_ => mp.Time = t);
    }

    // ---------- teclado ----------

    void AnyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBoxBase) return;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Space: case Key.K: case Key.MediaPlayPause: case Key.Play: case Key.Pause: TogglePlay(); break;
            case Key.Left: case Key.J: SeekBy(shift ? -60 : -10); break;
            case Key.Right: case Key.L: SeekBy(shift ? 60 : 10); break;
            case Key.Up: ChangeVolume(5); break;
            case Key.Down: ChangeVolume(-5); break;
            case Key.F: case Key.F11: if (_mini) ToggleMini(); ToggleFullscreen(); break;
            case Key.Escape:
                if (HelpPanel.Visibility == Visibility.Visible) HelpPanel.Visibility = Visibility.Collapsed;
                else if (_fullscreen) ToggleFullscreen();
                else if (_mini) ToggleMini();
                else Close();
                break;
            case Key.M: case Key.VolumeMute: ToggleMute(); break;
            case Key.N: case Key.MediaNextTrack: if (_next != null) PlayNext(); break;
            case Key.P: case Key.MediaPreviousTrack: if (_prev != null) PlayPrev(); break;
            case Key.Home: SeekTo(0); Osd("Início"); break;
            case Key.End: SeekTo(Math.Max(0, LengthMs - 5000)); break;
            case >= Key.D0 and <= Key.D9 when !shift: JumpPercent(key - Key.D0); break;
            case >= Key.NumPad0 and <= Key.NumPad9: JumpPercent(key - Key.NumPad0); break;
            case Key.OemPeriod: FrameStep(); break;
            case Key.OemMinus: case Key.Subtract: StepRate(-1); break;
            case Key.OemPlus: case Key.Add: StepRate(+1); break;
            case Key.Back: SetRate(1f); break;
            case Key.C: CycleSubtitle(); break;
            case Key.A: CycleAudio(); break;
            case Key.G: ChangeSpuDelay(-100); break;
            case Key.H: ChangeSpuDelay(+100); break;
            case Key.Z: CycleAspect(); break;
            case Key.S: Snapshot(); break;
            case Key.I: ToggleMini(); break;
            case Key.T: ToggleTopmost(); break;
            case Key.R: ToggleLoop(); break;
            case Key.F1: ToggleHelp(); break;
            default: return;
        }
        ShowChrome();
        e.Handled = true;
    }

    // ---------- ações ----------

    void TogglePlay()
    {
        if (_mp == null) return;
        if (_ended) { Load(_movie, 0); return; }
        bool playing = _mp.IsPlaying;
        var mp = _mp;
        ThreadPool.QueueUserWorkItem(_ => { if (playing) mp.SetPause(true); else mp.Play(); });
        FlashIcon.Symbol = playing ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        Flash.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(600)));
        if (playing) { _lastSavedPos = _mp.Time / 1000.0; App.Library.UpdatePosition(_movie, _lastSavedPos, forceSave: true); }
    }

    void SeekBy(double seconds)
    {
        if (_mp == null) return;
        long len = (long)LengthMs;
        long target = Math.Clamp(_mp.Time + (long)(seconds * 1000), 0, Math.Max(0, len - 500));
        SeekTo(target);
        var amount = Math.Abs(seconds) >= 60 ? $"{Math.Abs(seconds) / 60:0} min" : $"{Math.Abs(seconds):0} s";
        Osd($"{(seconds > 0 ? "+" : "−")}{amount}   {Format.Time(target / 1000.0)}");
    }

    void SeekTo(double ms)
    {
        if (_mp == null) return;
        if (_ended) { Load(_movie, ms / 1000); return; }
        Seek.Value = ms;
        _seekTarget = ms; _seekHoldUntil = DateTime.Now.AddMilliseconds(1500);
        var mp = _mp; long t = (long)ms;
        ThreadPool.QueueUserWorkItem(_ => mp.Time = t);
    }

    void JumpPercent(int tenth)
    {
        double ms = LengthMs * tenth / 10.0;
        SeekTo(ms);
        Osd($"{tenth * 10}%   {Format.Time(ms / 1000.0)}");
    }

    void FrameStep()
    {
        if (_mp == null) return;
        var mp = _mp;
        ThreadPool.QueueUserWorkItem(_ => mp.NextFrame());
        Osd("Próximo quadro");
    }

    void ChangeVolume(int delta) { VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + delta, 0, 150); Osd($"Volume {VolumeSlider.Value:0}%"); }

    void ToggleMute()
    {
        if (_mp == null) return;
        _mp.Mute = !_mp.Mute;
        VolIcon.Symbol = _mp.Mute ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224;
        Osd(_mp.Mute ? "Mudo" : $"Volume {VolumeSlider.Value:0}%");
    }

    void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolText != null) VolText.Text = $"{e.NewValue:0}%";
        if (_mp == null) return;
        _mp.Volume = (int)e.NewValue;
        if (_mp.Mute && e.NewValue > 0) _mp.Mute = false;
        VolIcon.Symbol = e.NewValue == 0 ? SymbolRegular.SpeakerMute24 : e.NewValue < 50 ? SymbolRegular.Speaker124 : SymbolRegular.Speaker224;
        App.Library.Settings.Volume = (int)e.NewValue;
    }

    void SetRate(float r)
    {
        if (_mp == null) return;
        var mp = _mp;
        ThreadPool.QueueUserWorkItem(_ => mp.SetRate(r));
        SpeedText.Text = $"{r:0.##}x";
        Osd(r == 1f ? "Velocidade normal" : $"Velocidade {r:0.##}x");
    }

    void StepRate(int dir)
    {
        if (_mp == null) return;
        float cur = _mp.Rate;
        int i = Array.FindIndex(Rates, r => Math.Abs(r - cur) < 0.01f);
        if (i < 0) i = Array.IndexOf(Rates, 1f);
        SetRate(Rates[Math.Clamp(i + dir, 0, Rates.Length - 1)]);
    }

    Rect _fsBounds;
    void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _prevState = W.WindowState;
            _fsBounds = W.WindowState == WindowState.Normal ? new Rect(W.Left, W.Top, W.Width, W.Height) : W.RestoreBounds;
            _fullscreen = true;
            App.Shell.SetPlayerChrome(false);
            if (W.WindowState != WindowState.Normal) W.WindowState = WindowState.Normal;
            var m = MonitorBounds();
            W.Left = m.Left; W.Top = m.Top; W.Width = m.Width; W.Height = m.Height;
            W.Topmost = true;
            FsIcon.Symbol = SymbolRegular.FullScreenMinimize24;
        }
        else
        {
            _fullscreen = false;
            W.Topmost = _pinned;
            W.Left = _fsBounds.Left; W.Top = _fsBounds.Top; W.Width = _fsBounds.Width; W.Height = _fsBounds.Height;
            if (_prevState == WindowState.Maximized) W.WindowState = WindowState.Maximized;
            App.Shell.SetPlayerChrome(true);
            FsIcon.Symbol = SymbolRegular.FullScreenMaximize24;
            Overlay.Cursor = null;
        }
        Overlay.Focus();
    }

    /// <summary>Área total (em unidades WPF) do monitor onde a janela está.</summary>
    Rect MonitorBounds()
    {
        var hwnd = new WindowInteropHelper(W).Handle;
        var mon = MonitorFromWindow(hwnd, 2);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi))
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        var src = PresentationSource.FromVisual(W);
        var t = src?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var tl = t.Transform(new Point(mi.rcMonitor.Left, mi.rcMonitor.Top));
        var br = t.Transform(new Point(mi.rcMonitor.Right, mi.rcMonitor.Bottom));
        return new Rect(tl, br);
    }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);

    void ToggleMini()
    {
        if (!_mini)
        {
            if (_fullscreen) ToggleFullscreen();
            _miniPrevState = W.WindowState;
            if (W.WindowState != WindowState.Normal) W.WindowState = WindowState.Normal;
            _normalBounds = new Rect(W.Left, W.Top, W.Width, W.Height);
            _mini = true;
            App.Shell.SetPlayerChrome(false);
            W.Topmost = true;
            double w = 480, h = _movie.Width > 0 && _movie.Height > 0 ? Math.Round(w * _movie.Height / _movie.Width) : 270;
            var wa = SystemParameters.WorkArea;
            W.MinWidth = 320; W.MinHeight = 180;
            W.Width = w; W.Height = Math.Clamp(h, 200, 400);
            W.Left = wa.Right - W.Width - 20; W.Top = wa.Bottom - W.Height - 20;
            MiniIcon.Symbol = SymbolRegular.ArrowMaximize24;
            Osd("Miniplayer — arraste o vídeo para mover, clique duplo para voltar");
        }
        else
        {
            _mini = false;
            W.Topmost = _pinned;
            W.Left = _normalBounds.Left; W.Top = _normalBounds.Top; W.Width = _normalBounds.Width; W.Height = _normalBounds.Height;
            App.Shell.SetPlayerChrome(true);
            if (_miniPrevState == WindowState.Maximized) W.WindowState = WindowState.Maximized;
            MiniIcon.Symbol = SymbolRegular.PictureInPicture24;
        }
        UpdateCompact();
        Overlay.Focus();
    }

    bool _pinned;
    void ToggleTopmost()
    {
        _pinned = !_pinned;
        if (!_mini && !_fullscreen) W.Topmost = _pinned;
        PinIcon.Symbol = _pinned ? SymbolRegular.PinOff24 : SymbolRegular.Pin24;
        PinIcon.Filled = _pinned;
        Osd(_pinned ? "Sempre no topo: ligado" : "Sempre no topo: desligado");
    }

    void ToggleLoop()
    {
        _loop = !_loop;
        Osd(_loop ? "Repetir este filme: ligado" : "Repetir: desligado");
    }

    /// <summary>Em janelas pequenas (miniplayer) esconde os controles menos usados.</summary>
    void UpdateCompact()
    {
        double w = ActualWidth > 0 ? ActualWidth : W.ActualWidth;
        var vis = w >= 820 ? Visibility.Visible : Visibility.Collapsed;
        var vis2 = w >= 620 ? Visibility.Visible : Visibility.Collapsed;
        EndsText.Visibility = vis;
        VolText.Visibility = vis;
        VolumeSlider.Visibility = vis2;
        SpeedButton.Visibility = vis2;
        AudioButton.Visibility = vis2;
        SubsButton.Visibility = vis2;
        SubTitleText.Visibility = vis2;
        TitleText.FontSize = w >= 620 ? 18 : 14;
        BottomBar.Margin = w >= 620 ? new Thickness(20, 0, 20, 12) : new Thickness(8, 0, 8, 4);
    }

    void Osd(string text)
    {
        OsdText.Text = text;
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500))));
        OsdBorder.BeginAnimation(OpacityProperty, a);
    }

    // ---------- imagem / áudio / legendas ----------

    void ApplyAspect(bool announce)
    {
        var (label, value) = Aspects[_aspectIndex];
        double cw = Video.ActualWidth, ch = Video.ActualHeight;
        VideoImage.Width = double.NaN; VideoImage.Height = double.NaN;
        switch (value)
        {
            case null: VideoImage.Stretch = System.Windows.Media.Stretch.Uniform; break;
            case "fill": VideoImage.Stretch = System.Windows.Media.Stretch.UniformToFill; break;
            case "stretch": VideoImage.Stretch = System.Windows.Media.Stretch.Fill; break;
            default:
            {
                var parts = value.Split(':');
                double ratio = double.Parse(parts[0], CultureInfo.InvariantCulture) / double.Parse(parts[1], CultureInfo.InvariantCulture);
                VideoImage.Stretch = System.Windows.Media.Stretch.Fill;
                if (cw > 0 && ch > 0)
                {
                    if (cw / ch > ratio) { VideoImage.Height = ch; VideoImage.Width = ch * ratio; }
                    else { VideoImage.Width = cw; VideoImage.Height = cw / ratio; }
                }
                break;
            }
        }
        if (announce) Osd("Imagem: " + label);
    }

    void CycleAspect() { _aspectIndex = (_aspectIndex + 1) % Aspects.Length; ApplyAspect(true); }

    void ChangeSpuDelay(long deltaMs)
    {
        if (_mp == null) return;
        _spuDelayMs = deltaMs == 0 ? 0 : _spuDelayMs + deltaMs;
        _mp.SetSpuDelay(_spuDelayMs * 1000);
        Osd($"Atraso da legenda: {_spuDelayMs / 1000.0:+0.0;−0.0;0} s");
    }

    void ChangeAudioDelay(long deltaMs)
    {
        if (_mp == null) return;
        _audioDelayMs = deltaMs == 0 ? 0 : _audioDelayMs + deltaMs;
        _mp.SetAudioDelay(_audioDelayMs * 1000);
        Osd($"Atraso do áudio: {_audioDelayMs / 1000.0:+0.0;−0.0;0} s");
    }

    void CycleSubtitle()
    {
        if (_mp == null) return;
        var tracks = _mp.SpuDescription.Select(t => (t.Id, t.Name)).ToList();
        if (!tracks.Any(t => t.Id == -1)) tracks.Insert(0, (-1, "Desativadas"));
        if (tracks.Count <= 1) { Osd("Sem legendas — use \"Carregar arquivo de legenda\""); return; }
        int i = tracks.FindIndex(t => t.Id == _mp.Spu);
        var n = tracks[(i + 1) % tracks.Count];
        _mp.SetSpu(n.Id);
        Osd(n.Id == -1 ? "Legendas desativadas" : "Legenda: " + TrackName(n.Name, n.Id, "Legenda"));
    }

    void CycleAudio()
    {
        if (_mp == null) return;
        var tracks = _mp.AudioTrackDescription.Where(t => t.Id != -1).Select(t => (t.Id, t.Name)).ToList();
        if (tracks.Count <= 1) { Osd(tracks.Count == 1 ? "Só há uma faixa de áudio" : "Sem áudio"); return; }
        int i = tracks.FindIndex(t => t.Id == _mp.AudioTrack);
        var n = tracks[(i + 1) % tracks.Count];
        _mp.SetAudioTrack(n.Id);
        Osd("Áudio: " + TrackName(n.Name, n.Id, "Faixa"));
    }

    static string TrackName(string? name, int id, string prefix) => string.IsNullOrWhiteSpace(name) ? $"{prefix} {id}" : name!;

    void LoadSubtitleFile()
    {
        if (_mp == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Legendas|*.srt;*.vtt;*.ass;*.ssa;*.sub|Todos|*.*", InitialDirectory = Path.GetDirectoryName(_movie.FilePath) };
        if (dlg.ShowDialog(W) == true) { _mp.AddSlave(MediaSlaveType.Subtitle, new Uri(dlg.FileName).AbsoluteUri, true); Osd("Legenda carregada"); }
    }

    void Snapshot()
    {
        if (_mp == null) return;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Cinemateca");
            Directory.CreateDirectory(dir);
            var t = TimeSpan.FromMilliseconds(Math.Max(0, _mp.Time));
            var file = Path.Combine(dir, $"{TextUtil.SafeFileName(_movie.Title)} {t:hh\\-mm\\-ss}.png");
            var mp = _mp;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = mp.TakeSnapshot(0, file, 0, 0);
                Dispatcher.BeginInvoke(() => Osd(ok ? "Quadro salvo em Imagens\\Cinemateca" : "Não foi possível capturar o quadro"));
            });
        }
        catch (Exception ex) { Osd("Erro ao capturar: " + ex.Message); }
    }

    // ---------- barra de progresso + prévia ----------

    void Seek_MouseMove(object sender, MouseEventArgs e)
    {
        if (_seeking) return; // durante o arraste quem atualiza é o BarClickDrag
        MovePreview(BarFraction(Seek, e) * Seek.Maximum);
    }

    void MovePreview(double ms)
    {
        double frac = Seek.Maximum > 0 ? ms / Seek.Maximum : 0;
        double barW = Math.Max(1, Seek.ActualWidth - 14);
        double x = 7 + frac * barW;
        if (Seek.Template.FindName("PART_Hover", Seek) is Border hover) hover.Width = Math.Max(0, frac * barW);
        PreviewTime.Text = Format.Time(ms / 1000.0);
        PreviewBox.Visibility = Visibility.Visible;
        PreviewBox.UpdateLayout();
        double bw = PreviewBox.ActualWidth > 0 ? PreviewBox.ActualWidth : 246;
        Canvas.SetLeft(PreviewBox, Math.Clamp(x - bw / 2, 0, Math.Max(0, PreviewCanvas.ActualWidth - bw)));
        _preview?.Request((long)ms);
    }

    void Seek_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_seeking) return;
        PreviewBox.Visibility = Visibility.Collapsed;
        if (Seek.Template.FindName("PART_Hover", Seek) is Border hover) hover.Width = 0;
        _preview?.Pause();
    }

    void Time_Click(object sender, MouseButtonEventArgs e)
    {
        _showRemaining = !_showRemaining;
        UpdateTimeText(Seek.Value);
        e.Handled = true;
    }

    // ---------- menus ----------

    void Open(ContextMenu cm, FrameworkElement target)
    {
        cm.PlacementTarget = target;
        cm.Opened += (_, _) => _menuOpen = true;
        cm.Closed += (_, _) => { _menuOpen = false; _lastMouseMove = DateTime.Now; Overlay.Focus(); };
        cm.IsOpen = true;
    }

    ContextMenu MenuAbove() => new() { Placement = PlacementMode.Top };

    static MenuItem Item(string header, Action click, bool? check = null, string? gesture = null, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
        if (check != null) { mi.IsCheckable = true; mi.IsChecked = check.Value; }
        mi.Click += (_, _) => click();
        return mi;
    }

    static MenuItem Sub(string header, IEnumerable<object> items)
    {
        var mi = new MenuItem { Header = header };
        foreach (var i in items) mi.Items.Add(i);
        return mi;
    }

    IEnumerable<object> SpeedItems()
    {
        float cur = _mp?.Rate ?? 1f;
        foreach (var r in Rates)
        {
            var rate = r;
            yield return Item(r == 1f ? "Normal (1x)" : $"{r:0.##}x", () => SetRate(rate), Math.Abs(cur - r) < 0.01f);
        }
    }

    IEnumerable<object> AudioItems()
    {
        if (_mp == null) yield break;
        var tracks = _mp.AudioTrackDescription;
        int cur = _mp.AudioTrack;
        bool any = false;
        foreach (var t in tracks)
        {
            any = true;
            var name = t.Id == -1 ? "Desativado" : TrackName(t.Name, t.Id, "Faixa");
            int id = t.Id;
            yield return Item(name, () => { _mp.SetAudioTrack(id); Osd("Áudio: " + name); }, t.Id == cur);
        }
        if (!any) yield return Item("Nenhuma faixa de áudio", () => { }, enabled: false);
        yield return new Separator();
        yield return Item($"Atrasar áudio 0,1 s  (atual {_audioDelayMs / 1000.0:+0.0;−0.0;0} s)", () => ChangeAudioDelay(+100));
        yield return Item("Adiantar áudio 0,1 s", () => ChangeAudioDelay(-100));
        yield return Item("Zerar atraso do áudio", () => ChangeAudioDelay(0), enabled: _audioDelayMs != 0);
    }

    IEnumerable<object> SubtitleItems()
    {
        if (_mp == null) yield break;
        var tracks = _mp.SpuDescription;
        int cur = _mp.Spu;
        if (!tracks.Any(t => t.Id == -1))
            yield return Item("Desativadas", () => { _mp.SetSpu(-1); Osd("Legendas desativadas"); }, cur == -1);
        foreach (var t in tracks)
        {
            var name = t.Id == -1 ? "Desativadas" : TrackName(t.Name, t.Id, "Legenda");
            int id = t.Id;
            yield return Item(name, () => { _mp.SetSpu(id); Osd(id == -1 ? "Legendas desativadas" : "Legenda: " + name); }, t.Id == cur);
        }
        yield return new Separator();
        yield return Item("Carregar arquivo de legenda...", LoadSubtitleFile);
        yield return new Separator();
        yield return Item($"Atrasar legenda 0,1 s  (atual {_spuDelayMs / 1000.0:+0.0;−0.0;0} s)", () => ChangeSpuDelay(+100), gesture: "H");
        yield return Item("Adiantar legenda 0,1 s", () => ChangeSpuDelay(-100), gesture: "G");
        yield return Item("Zerar atraso da legenda", () => ChangeSpuDelay(0), enabled: _spuDelayMs != 0);
    }

    IEnumerable<object> AspectItems()
    {
        for (int i = 0; i < Aspects.Length; i++)
        {
            int idx = i;
            yield return Item(Aspects[i].Label, () => { _aspectIndex = idx; ApplyAspect(true); }, _aspectIndex == i);
        }
    }

    void FillMainMenu(ContextMenu cm, bool full)
    {
        if (full)
        {
            bool playing = _mp?.IsPlaying == true;
            cm.Items.Add(Item(playing ? "Pausar" : "Reproduzir", TogglePlay, gesture: "Espaço"));
            cm.Items.Add(Item("Voltar 10 s", () => SeekBy(-10), gesture: "←"));
            cm.Items.Add(Item("Avançar 10 s", () => SeekBy(10), gesture: "→"));
            if (_prev != null) cm.Items.Add(Item("Anterior da coleção: " + _prev.Title, PlayPrev, gesture: "P"));
            if (_next != null) cm.Items.Add(Item("Próximo da coleção: " + _next.Title, PlayNext, gesture: "N"));
            cm.Items.Add(new Separator());
            cm.Items.Add(Sub("Velocidade", SpeedItems()));
            cm.Items.Add(Sub("Áudio", AudioItems()));
            cm.Items.Add(Sub("Legendas", SubtitleItems()));
        }
        cm.Items.Add(Sub("Proporção da imagem", AspectItems()));
        if (!full)
        {
            cm.Items.Add(Sub("Atraso do áudio", AudioItems().SkipWhile(o => o is not Separator).Skip(1)));
            cm.Items.Add(Sub("Atraso da legenda", SubtitleItems().SkipWhile(o => o is not Separator).Skip(1).SkipWhile(o => o is not Separator).Skip(1)));
        }
        cm.Items.Add(new Separator());
        cm.Items.Add(Item("Repetir este filme", ToggleLoop, _loop, "R"));
        cm.Items.Add(Item("Sempre no topo", ToggleTopmost, _pinned, "T"));
        cm.Items.Add(Item(_mini ? "Sair do miniplayer" : "Miniplayer", ToggleMini, gesture: "I"));
        cm.Items.Add(Item(_fullscreen ? "Sair da tela cheia" : "Tela cheia", () => { if (_mini) ToggleMini(); ToggleFullscreen(); }, gesture: "F"));
        cm.Items.Add(new Separator());
        cm.Items.Add(Item("Capturar quadro (salva em Imagens)", Snapshot, gesture: "S"));
        cm.Items.Add(Item("Mostrar arquivo na pasta", () => App.ShowInFolder(_movie.FilePath)));
        cm.Items.Add(Item("Atalhos do teclado", ToggleHelp, gesture: "F1"));
    }

    void Speed_Click(object sender, RoutedEventArgs e)
    {
        var cm = MenuAbove();
        foreach (var i in SpeedItems()) cm.Items.Add(i);
        Open(cm, SpeedButton);
    }

    void Audio_Click(object sender, RoutedEventArgs e)
    {
        var cm = MenuAbove();
        foreach (var i in AudioItems()) cm.Items.Add(i);
        Open(cm, AudioButton);
    }

    void Subs_Click(object sender, RoutedEventArgs e)
    {
        var cm = MenuAbove();
        foreach (var i in SubtitleItems()) cm.Items.Add(i);
        Open(cm, SubsButton);
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var cm = MenuAbove();
        FillMainMenu(cm, full: false);
        Open(cm, SettingsButton);
    }

    // ---------- ajuda ----------

    void BuildHelp()
    {
        (string Key, string What)[] items =
        {
            ("Espaço / K", "Reproduzir / pausar"), ("Clique na barra", "Pular para aquele ponto"),
            ("← / →", "Voltar / avançar 10 s"), ("Shift + ← / →", "Voltar / avançar 1 min"),
            ("0 … 9", "Ir para 0% … 90% do filme"), ("Home / End", "Início / fim"),
            ("↑ / ↓  ou roda", "Volume"), ("M", "Mudo"),
            ("− / +", "Diminuir / aumentar velocidade"), ("Backspace", "Velocidade normal"),
            (".", "Próximo quadro (pausado)"), ("F / clique duplo", "Tela cheia"),
            ("I", "Miniplayer"), ("T", "Sempre no topo"),
            ("C", "Trocar legenda"), ("G / H", "Adiantar / atrasar legenda"),
            ("A", "Trocar faixa de áudio"), ("Z", "Proporção da imagem"),
            ("N / P", "Próximo / anterior da coleção"), ("R", "Repetir este filme"),
            ("S", "Capturar quadro"), ("Botão direito", "Todas as opções"),
            ("Esc", "Sair da tela cheia / fechar"), ("F1", "Esta ajuda"),
        };
        int half = (items.Length + 1) / 2;
        for (int c = 0; c < 5; c++) HelpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 2 ? new GridLength(28) : GridLength.Auto });
        for (int r = 0; r < half; r++) HelpGrid.RowDefinitions.Add(new RowDefinition());
        for (int i = 0; i < items.Length; i++)
        {
            int row = i % half, col = i < half ? 0 : 3;
            var cap = new Border { Style = (Style)FindResource("KeyCap"), Child = new TextBlock { Text = items[i].Key, FontWeight = FontWeights.SemiBold } };
            Grid.SetRow(cap, row); Grid.SetColumn(cap, col);
            var lbl = new TextBlock { Text = items[i].What, VerticalAlignment = VerticalAlignment.Center, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xDD, 255, 255, 255)) };
            Grid.SetRow(lbl, row); Grid.SetColumn(lbl, col + 1);
            HelpGrid.Children.Add(cap); HelpGrid.Children.Add(lbl);
        }
    }

    void ToggleHelp() => HelpPanel.Visibility = HelpPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    void Help_Click(object sender, RoutedEventArgs e) => ToggleHelp();
    void HelpPanel_Click(object sender, MouseButtonEventArgs e) { HelpPanel.Visibility = Visibility.Collapsed; e.Handled = true; }

    // ---------- fim / próximo ----------

    void OnEnded()
    {
        if (_loop) { Load(_movie, 0); return; }
        _ended = true;
        App.Library.UpdatePosition(_movie, 0, ended: true);
        PlayIcon.Symbol = SymbolRegular.Play24;
        ShowChrome();
        _next = App.Library.NextInCollection(_movie);
        if (_next == null)
        {
            CenterText.Text = "Fim";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (_, _) => { t.Stop(); if (_ended && !_closing) Close(); };
            t.Start();
            return;
        }
        ShowNext(_next, App.Library.Settings.AutoPlayNext);
    }

    void ShowNext(Movie next, bool countdown)
    {
        NextTitle.Text = next.Title + (next.Year != null ? $" ({next.Year})" : "");
        NextImage.ImageSource = ImageConverter.Load(next.WideImage, 300);
        NextPanel.Visibility = Visibility.Visible;
        _countdown?.Stop();
        if (!countdown) { NextCountdown.Text = "Fim do filme"; return; }
        _countdownLeft = 10;
        NextCountdown.Text = $"Começa em {_countdownLeft} s";
        _countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) =>
        {
            _countdownLeft--;
            NextCountdown.Text = $"Começa em {_countdownLeft} s";
            if (_countdownLeft <= 0) PlayNext();
        };
        _countdown.Start();
    }

    void HideNext() { _countdown?.Stop(); NextPanel.Visibility = Visibility.Collapsed; }

    void PlayNext()
    {
        var n = _next;
        HideNext();
        if (n == null) return;
        if (!_ended && _mp != null) App.Library.UpdatePosition(_movie, _mp.Time / 1000.0, forceSave: true);
        Load(n, n.CanResume ? n.PositionSeconds : 0);
    }

    void PlayPrev()
    {
        var p = _prev;
        if (p == null) return;
        if (!_ended && _mp != null) App.Library.UpdatePosition(_movie, _mp.Time / 1000.0, forceSave: true);
        Load(p, p.CanResume ? p.PositionSeconds : 0);
    }

    void NextNow_Click(object sender, RoutedEventArgs e) => PlayNext();
    void NextCancel_Click(object sender, RoutedEventArgs e) { HideNext(); if (_ended) CenterText.Text = "Fim"; }
    void Next_Click(object sender, RoutedEventArgs e) => PlayNext();
    void Prev_Click(object sender, RoutedEventArgs e) => PlayPrev();
    void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();
    void Back10_Click(object sender, RoutedEventArgs e) => SeekBy(-10);
    void Fwd10_Click(object sender, RoutedEventArgs e) => SeekBy(10);
    void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();
    void Fullscreen_Click(object sender, RoutedEventArgs e) { if (_mini) ToggleMini(); ToggleFullscreen(); }
    void Mini_Click(object sender, RoutedEventArgs e) => ToggleMini();
    void Pin_Click(object sender, RoutedEventArgs e) => ToggleTopmost();
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Fecha o player: salva a posição, libera o LibVLC e devolve a janela ao estado normal.</summary>
    public void Close()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop(); _previewTimer.Stop(); _countdown?.Stop(); _clickTimer.Stop();
        if (_mp != null && !_ended)
        {
            long t = _mp.Time;
            if (t > 0) App.Library.UpdatePosition(_movie, t / 1000.0, forceSave: true);
        }
        App.Library.SaveSettings();
        _preview?.Dispose();
        if (_fullscreen) ToggleFullscreen();
        if (_mini) ToggleMini();
        if (_pinned) W.Topmost = false;
        W.Title = "Cinemateca";
        var mp = _mp; var media = _media; var surface = _surface;
        surface?.Dispose();
        VideoImage.Source = null;
        if (mp != null)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { mp.Stop(); } catch { }
                Vlc.DisposeLater(mp, () => surface?.FreeNative());
                if (media != null) Vlc.DisposeLater(media);
            });
        }
        CloseRequested?.Invoke();
    }

    /// <summary>Troca o filme sem recriar o player.</summary>
    public void Play(Movie m, double start)
    {
        if (_mp == null) { _movie = m; _start = start; return; }
        if (!_ended && _mp.Time > 0) App.Library.UpdatePosition(_movie, _mp.Time / 1000.0, forceSave: true);
        Load(m, start);
        Overlay.Focus();
    }

    /// <summary>Teclado vindo da janela principal enquanto o player está aberto.</summary>
    public void HandleKey(KeyEventArgs e) => AnyKeyDown(this, e);
}
