using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cinemateca.Core;
using Cinemateca.Views;

namespace Cinemateca;

public partial class App : Application
{
    public static LibraryService Library { get; private set; } = null!;
    public static DownloadManager Downloads { get; private set; } = null!;
    public static MainWindow Shell => (MainWindow)Current.MainWindow;
    public static TrayIcon? Tray { get; private set; }
    static Mutex? _mutex;
    static EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // instância única: a segunda abertura só traz a janela para frente
        _mutex = new Mutex(true, "Cinemateca_Instancia_Unica", out bool first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Cinemateca_Mostrar");
        if (!first) { _showEvent.Set(); Shutdown(); return; }
        new Thread(() => { while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(() => Shell?.ShowFromTray()); }) { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, ex) =>
        {
            AppPaths.Log("Erro na interface: " + ex.Exception);
            ex.Handled = true;
            System.Windows.MessageBox.Show("Ocorreu um erro inesperado:\n\n" + ex.Exception.Message, "Cinemateca", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => AppPaths.Log("Erro fatal: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) => { AppPaths.Log("Tarefa: " + ex.Exception); ex.SetObserved(); };

        AppPaths.Init(null);
        Library = new LibraryService();
        Library.Load();
        Downloads = new DownloadManager(() => Library.Settings.MaxParallelDownloads, a => Dispatcher.Invoke(a));
        Downloads.Completed += OnDownloadCompleted;
        Downloads.Failed += it => Tray?.Notify("Falha no download", $"{it.DisplayName}\n{it.ErrorMessage}", true);

        try { Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(0xE5, 0x48, 0x4D), Wpf.Ui.Appearance.ApplicationTheme.Dark); } catch { }
        var win = new MainWindow();
        MainWindow = win;
        Tray = new TrayIcon();
        bool startHidden = e.Args.Contains("--bandeja");
        if (!startHidden) win.Show();

        // inicializa o LibVLC em segundo plano e varre as pastas
        Task.Run(() => { try { _ = Vlc.Lib; } catch (Exception ex) { AppPaths.Log("LibVLC: " + ex); } });
        Library.StartWatching();
        _ = Library.ScanAsync();
    }

    void OnDownloadCompleted(DownloadItem it)
    {
        var path = it.FinalPath!;
        if (it.Title != null) Library.SetTitleHint(path, it.Title);
        _ = Task.Run(async () =>
        {
            var m = await Library.EnqueueFile(path, it.Title);
            var col = m != null ? Library.CollectionOf(m) : null;
            Tray?.Notify("Download concluído", (m?.Title ?? it.DisplayName) + (col != null ? $"\nAdicionado à coleção {col.Name}" : "\nAdicionado à biblioteca"));
        });
    }

    public static void ExitApp()
    {
        if (Downloads.HasActive)
        {
            var r = System.Windows.MessageBox.Show("Há downloads em andamento. Sair mesmo assim? Os downloads serão cancelados.", "Cinemateca", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            foreach (var d in Downloads.Items.ToList()) Downloads.Cancel(d);
        }
        foreach (Window w in Current.Windows) if (w is PlayerWindow p) p.Close();
        Library.StopWatching();
        Library.Save();
        Tray?.Dispose();
        Current.Shutdown();
    }

    // ---------- ações compartilhadas pelos cards ----------

    static T? Ctx<T>(object sender) where T : class
    {
        if (sender is FrameworkElement fe)
        {
            if (fe.DataContext is T t) return t;
            if (fe.Parent is ContextMenu cm && cm.PlacementTarget is FrameworkElement pt && pt.DataContext is T t2) return t2;
        }
        return null;
    }

    void MovieCard_Click(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) Shell.OpenMovie(m); }
    void ResumeCard_Click(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) PlayMovie(m, m.CanResume ? m.PositionSeconds : 0); }
    void CollectionCard_Click(object sender, RoutedEventArgs e) { if (Ctx<MovieCollection>(sender) is { } c) Shell.OpenCollection(c); }
    void Ctx_Play(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) _ = PlayWithResumePrompt(m); }
    void Ctx_Details(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) Shell.OpenMovie(m); }
    void Ctx_Edit(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) EditMovie(m); }
    void Ctx_Cover(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) ChangeMovieCover(m); }
    void Ctx_Open(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) ShowInFolder(m.FilePath); }
    void Ctx_ClearProgress(object sender, RoutedEventArgs e) { if (Ctx<Movie>(sender) is { } m) Library.ClearProgress(m); }

    public static void EditMovie(Movie m)
    {
        var dlg = new EditMovieWindow(m) { Owner = Current.MainWindow };
        dlg.ShowDialog();
    }

    public static void ChangeMovieCover(Movie m)
    {
        var f = PickImage();
        if (f != null) Library.SetMoviePoster(m, f);
    }

    public static string? PickImage()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Escolha uma imagem para a capa", Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Todos os arquivos|*.*" };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public static void ShowInFolder(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    public static async Task PlayWithResumePrompt(Movie m)
    {
        double start = 0;
        if (m.CanResume)
        {
            var mb = new Wpf.Ui.Controls.MessageBox
            {
                Title = m.Title,
                Content = $"Você parou em {Format.Time(m.PositionSeconds)}. Deseja continuar de onde parou?",
                PrimaryButtonText = "Continuar de onde parou",
                SecondaryButtonText = "Assistir do início",
                CloseButtonText = "Cancelar",
            };
            var r = await mb.ShowDialogAsync();
            if (r == Wpf.Ui.Controls.MessageBoxResult.None) return;
            start = r == Wpf.Ui.Controls.MessageBoxResult.Primary ? m.PositionSeconds : 0;
        }
        PlayMovie(m, start);
    }

    public static void PlayMovie(Movie m, double startSeconds)
    {
        if (!File.Exists(m.FilePath))
        {
            System.Windows.MessageBox.Show("O arquivo não foi encontrado:\n" + m.FilePath, "Cinemateca", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        foreach (Window w in Current.Windows) if (w is PlayerWindow old) old.Close();
        var p = new PlayerWindow(m, startSeconds);
        p.Show();
        p.Activate();
    }

    public static DispatcherOperation Ui(Action a) => Current.Dispatcher.BeginInvoke(a);
}
