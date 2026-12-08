using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Cinemateca.Core;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;
using Wpf.Ui.Controls;

namespace Cinemateca;

public partial class PlayerWindow : Window
{
    Movie _movie;
    double _start;
    VlcPlayer? _mp;
    Media? _media;
    PreviewGrabber? _preview;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    bool _seeking, _fullscreen, _closing, _chromeVisible = true, _ended;
    WindowState _prevState;
    DateTime _lastMouseMove = DateTime.Now;
    int _tick;
    Movie? _next;
    DispatcherTimer? _countdown;
    int _countdownLeft;
    double _lastSavedPos;

    public PlayerWindow(Movie movie, double startSeconds)
    {
        InitializeComponent();
        _movie = movie;
        _start = startSeconds;
        VolumeSlider.Value = Math.Clamp(App.Library.Settings.Volume, 0, 150);
        _timer.Tick += Timer_Tick;
        _previewTimer.Tick += (_, _) => _preview?.Tick();
        Loaded += OnLoaded;
        PreviewKeyDown += AnyKeyDown;
        SourceInitialized += (_, _) => DarkTitleBar();
    }

    void DarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
        }
        catch { }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _mp = new VlcPlayer(Vlc.Lib) { EnableHardwareDecoding = true };
        }
        catch (Exception ex)
        {
            CenterText.Text = "Não foi possível iniciar o reprodutor de vídeo.\n" + ex.Message;
            return;
        }
        Video.MediaPlayer = _mp;
        _mp.Volume = (int)VolumeSlider.Value;
        _mp.LengthChanged += (_, a) => Dispatcher.BeginInvoke(() => { if (a.Length > 0) Seek.Maximum = a.Length; });
        _mp.Playing += (_, _) => Dispatcher.BeginInvoke(() => { PlayIcon.Symbol = SymbolRegular.Pause24; CenterText.Text = ""; });
        _mp.Paused += (_, _) => Dispatcher.BeginInvoke(() => { PlayIcon.Symbol = SymbolRegular.Play24; ShowChrome(); });
        _mp.Stopped += (_, _) => Dispatcher.BeginInvoke(() => PlayIcon.Symbol = SymbolRegular.Play24);
        _mp.EndReached += (_, _) => Dispatcher.BeginInvoke(OnEnded);
        _mp.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() => CenterText.Text = "Não foi possível reproduzir este arquivo.\n" + _movie.FilePath);
        _timer.Start();
        _previewTimer.Start();
        Load(_movie, _start);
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
        Title = m.Title + " — Cinemateca";
        TitleText.Text = m.Title;
        var col = App.Library.CollectionOf(m);
        _next = App.Library.NextInCollection(m);
        SubTitleText.Text = col != null ? $"{col.Name} • {col.Movies.FindIndex(x => x.Id == m.Id) + 1}º de {col.Movies.Count}" : (m.Year?.ToString() ?? "");
        NextButton.Visibility = _next != null ? Visibility.Visible : Visibility.Collapsed;
        Seek.Maximum = m.DurationSeconds > 0 ? m.DurationSeconds * 1000 : 1;
        Seek.Value = start * 1000;
        CenterText.Text = "Carregando...";
        SpeedText.Text = "1x";

        _preview?.Dispose();
        _preview = new PreviewGrabber(m.FilePath, m.Width, m.Height);
        PreviewImage.Source = _preview.Bitmap;

        var old = _media;
        _media = new Media(Vlc.Lib, new Uri(m.FilePath));
        if (start > 1) _media.AddOption($":start-time={start.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        bool first = true;
        foreach (var sub in FindSubtitles(m.FilePath))
        {
            _media.AddSlave(MediaSlaveType.Subtitle, 4, new Uri(sub).AbsoluteUri);
            first = false;
        }
        _ = first;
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
        if (!_seeking && t >= 0) Seek.Value = t;
        double len = _mp.Length > 0 ? _mp.Length : Seek.Maximum;
        TimeText.Text = $"{Format.Time((_seeking ? Seek.Value : t) / 1000.0)} / {Format.Time(len / 1000.0)}";

        if (++_tick % 10 == 0 && _mp.IsPlaying && t > 0 && !_ended)
        {
            _lastSavedPos = t / 1000.0;
            App.Library.UpdatePosition(_movie, _lastSavedPos);
        }

        // esconde controles depois de 3 s sem mexer o mouse
        if (_mp.IsPlaying && _chromeVisible && (DateTime.Now - _lastMouseMove).TotalSeconds > 3 && !BottomBar.IsMouseOver && !NextPanel.IsMouseOver)
            HideChrome();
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
        if (_fullscreen || IsActiveOrOverlay()) Overlay.Cursor = Cursors.None;
    }

    bool IsActiveOrOverlay() => true;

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
        if (e.ClickCount == 2) { ToggleFullscreen(); TogglePlay(); }
        else TogglePlay();
    }

    void Overlay_MouseWheel(object sender, MouseWheelEventArgs e) => ChangeVolume(e.Delta > 0 ? 5 : -5);

    // ---------- teclado ----------

    void AnyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase) return;
        switch (e.Key)
        {
            case Key.Space: case Key.K: case Key.MediaPlayPause: TogglePlay(); break;
            case Key.Left: case Key.J: SeekBy(-10); break;
            case Key.Right: case Key.L: SeekBy(10); break;
            case Key.Up: ChangeVolume(5); break;
            case Key.Down: ChangeVolume(-5); break;
            case Key.F: case Key.F11: ToggleFullscreen(); break;
            case Key.Escape: if (_fullscreen) ToggleFullscreen(); else Close(); break;
            case Key.M: ToggleMute(); break;
            case Key.N: case Key.MediaNextTrack: if (_next != null) PlayNext(); break;
            case Key.Home: SeekTo(0); break;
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
        long len = _mp.Length > 0 ? _mp.Length : (long)Seek.Maximum;
        SeekTo(Math.Clamp(_mp.Time + (long)(seconds * 1000), 0, Math.Max(0, len - 500)));
        Osd(seconds > 0 ? $"+{seconds:0} s" : $"−{-seconds:0} s");
    }

    void SeekTo(double ms)
    {
        if (_mp == null) return;
        if (_ended) { Load(_movie, ms / 1000); return; }
        Seek.Value = ms;
        var mp = _mp; long t = (long)ms;
        ThreadPool.QueueUserWorkItem(_ => mp.Time = t);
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
        if (_mp == null) return;
        _mp.Volume = (int)e.NewValue;
        if (_mp.Mute && e.NewValue > 0) _mp.Mute = false;
        VolIcon.Symbol = e.NewValue == 0 ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224;
        App.Library.Settings.Volume = (int)e.NewValue;
    }

    void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _prevState = WindowState;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            _fullscreen = true;
            FsIcon.Symbol = SymbolRegular.FullScreenMinimize24;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _prevState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            _fullscreen = false;
            FsIcon.Symbol = SymbolRegular.FullScreenMaximize24;
            Overlay.Cursor = null;
        }
        Overlay.Focus();
    }

    void Osd(string text)
    {
        OsdText.Text = text;
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))));
        OsdBorder.BeginAnimation(OpacityProperty, a);
    }

    // ---------- barra de progresso + prévia ----------

    void Seek_Down(object sender, MouseButtonEventArgs e) => _seeking = true;

    void Seek_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        _seeking = false;
        SeekTo(Seek.Value);
    }

    void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_seeking) TimeText.Text = $"{Format.Time(e.NewValue / 1000.0)} / {Format.Time(Seek.Maximum / 1000.0)}";
    }

    void Seek_MouseMove(object sender, MouseEventArgs e)
    {
        double x = e.GetPosition(Seek).X;
        double w = Math.Max(1, Seek.ActualWidth - 14);
        double frac = Math.Clamp((x - 7) / w, 0, 1);
        double ms = frac * Seek.Maximum;
        PreviewTime.Text = Format.Time(ms / 1000.0);
        PreviewBox.Visibility = Visibility.Visible;
        PreviewBox.UpdateLayout();
        double bw = PreviewBox.ActualWidth > 0 ? PreviewBox.ActualWidth : 246;
        Canvas.SetLeft(PreviewBox, Math.Clamp(x - bw / 2, 0, Math.Max(0, PreviewCanvas.ActualWidth - bw)));
        _preview?.Request((long)ms);
    }

    void Seek_MouseLeave(object sender, MouseEventArgs e)
    {
        PreviewBox.Visibility = Visibility.Collapsed;
        _preview?.Pause();
    }

    // ---------- menus ----------

    ContextMenu MakeMenu(FrameworkElement target)
    {
        var cm = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        target.ContextMenu = cm;
        return cm;
    }

    void Speed_Click(object sender, RoutedEventArgs e)
    {
        if (_mp == null) return;
        var cm = MakeMenu(SpeedButton);
        float cur = _mp.Rate;
        foreach (var r in new[] { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f })
        {
            var mi = new System.Windows.Controls.MenuItem { Header = r == 1f ? "Normal (1x)" : $"{r:0.##}x", IsCheckable = true, IsChecked = Math.Abs(cur - r) < 0.01 };
            var rate = r;
            mi.Click += (_, _) => { _mp.SetRate(rate); SpeedText.Text = $"{rate:0.##}x"; Osd($"Velocidade {rate:0.##}x"); };
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }

    void Audio_Click(object sender, RoutedEventArgs e)
    {
        if (_mp == null) return;
        var cm = MakeMenu(AudioButton);
        var tracks = _mp.AudioTrackDescription;
        int cur = _mp.AudioTrack;
        foreach (var t in tracks)
        {
            var name = t.Id == -1 ? "Desativado" : (string.IsNullOrWhiteSpace(t.Name) ? $"Faixa {t.Id}" : t.Name);
            var mi = new System.Windows.Controls.MenuItem { Header = name, IsCheckable = true, IsChecked = t.Id == cur };
            int id = t.Id;
            mi.Click += (_, _) => { _mp.SetAudioTrack(id); Osd("Áudio: " + name); };
            cm.Items.Add(mi);
        }
        if (cm.Items.Count == 0) cm.Items.Add(new System.Windows.Controls.MenuItem { Header = "Nenhuma faixa de áudio", IsEnabled = false });
        cm.IsOpen = true;
    }

    void Subs_Click(object sender, RoutedEventArgs e)
    {
        if (_mp == null) return;
        var cm = MakeMenu(SubsButton);
        var tracks = _mp.SpuDescription;
        int cur = _mp.Spu;
        if (!tracks.Any(t => t.Id == -1))
        {
            var off = new System.Windows.Controls.MenuItem { Header = "Desativadas", IsCheckable = true, IsChecked = cur == -1 };
            off.Click += (_, _) => { _mp.SetSpu(-1); Osd("Legendas desativadas"); };
            cm.Items.Add(off);
        }
        foreach (var t in tracks)
        {
            var name = t.Id == -1 ? "Desativadas" : (string.IsNullOrWhiteSpace(t.Name) ? $"Legenda {t.Id}" : t.Name);
            var mi = new System.Windows.Controls.MenuItem { Header = name, IsCheckable = true, IsChecked = t.Id == cur };
            int id = t.Id;
            mi.Click += (_, _) => { _mp.SetSpu(id); Osd(id == -1 ? "Legendas desativadas" : "Legenda: " + name); };
            cm.Items.Add(mi);
        }
        cm.Items.Add(new Separator());
        var load = new System.Windows.Controls.MenuItem { Header = "Carregar arquivo de legenda..." };
        load.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Legendas|*.srt;*.vtt;*.ass;*.ssa;*.sub|Todos|*.*", InitialDirectory = Path.GetDirectoryName(_movie.FilePath) };
            if (dlg.ShowDialog(this) == true) { _mp.AddSlave(MediaSlaveType.Subtitle, new Uri(dlg.FileName).AbsoluteUri, true); Osd("Legenda carregada"); }
        };
        cm.Items.Add(load);
        cm.IsOpen = true;
    }

    // ---------- fim / próximo ----------

    void OnEnded()
    {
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

    void NextNow_Click(object sender, RoutedEventArgs e) => PlayNext();
    void NextCancel_Click(object sender, RoutedEventArgs e) { HideNext(); if (_ended) CenterText.Text = "Fim"; }
    void Next_Click(object sender, RoutedEventArgs e) => PlayNext();
    void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();
    void Back10_Click(object sender, RoutedEventArgs e) => SeekBy(-10);
    void Fwd10_Click(object sender, RoutedEventArgs e) => SeekBy(10);
    void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();
    void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        _timer.Stop(); _previewTimer.Stop(); _countdown?.Stop();
        if (_mp != null && !_ended)
        {
            long t = _mp.Time;
            if (t > 0) App.Library.UpdatePosition(_movie, t / 1000.0, forceSave: true);
        }
        App.Library.SaveSettings();
        _preview?.Dispose();
        var mp = _mp; var media = _media;
        Video.MediaPlayer = null;
        if (mp != null)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { mp.Stop(); } catch { }
                Vlc.DisposeLater(mp);
                if (media != null) Vlc.DisposeLater(media);
            });
        }
        base.OnClosing(e);
        if (App.Shell.IsVisible) App.Shell.Activate();
    }
}
