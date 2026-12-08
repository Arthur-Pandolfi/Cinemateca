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
    public static bool Exiting { get; private set; }
    public static MainWindow Shell => (MainWindow)Current.MainWindow;
    public static TrayIcon? Tray { get; private set; }
    static Mutex? _mutex;
    static EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // instância única (por pasta de dados): a segunda abertura só traz a janela para frente
        AppPaths.Init(null);
        var custom = Environment.GetEnvironmentVariable("CINEMATECA_DATA");
        var suffix = string.IsNullOrEmpty(custom) ? "" : "_" + StableHash(Path.GetFullPath(custom).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant());
        _mutex = new Mutex(true, "Cinemateca_Instancia_Unica" + suffix, out bool first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Cinemateca_Mostrar" + suffix);
        var fileArg = e.Args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a) && LibraryService.IsVideo(a));
        if (!first)
        {
            // "Abrir com": entrega o arquivo para a instância que já está aberta
            if (fileArg != null) try { File.WriteAllText(OpenRequestFile, Path.GetFullPath(fileArg)); } catch { }
            _showEvent.Set(); Shutdown(); return;
        }
        new Thread(() => { while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(() => { Shell?.ShowFromTray(); HandleOpenRequest(); }); }) { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, ex) =>
        {
            AppPaths.Log("Erro na interface: " + ex.Exception);
            ex.Handled = true;
            System.Windows.MessageBox.Show("Ocorreu um erro inesperado:\n\n" + ex.Exception.Message, "Cinemateca", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => AppPaths.Log("Erro fatal: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) => { AppPaths.Log("Tarefa: " + ex.Exception); ex.SetObserved(); };

        Library = new LibraryService();
        Library.Load();
        Downloads = new DownloadManager(() => Library.Settings.MaxParallelDownloads, a => Dispatcher.Invoke(a));
        Downloads.MaxRetriesProvider = () => Library.Settings.DownloadRetries;
        Downloads.Completed += OnDownloadCompleted;
        Downloads.Failed += it => Tray?.Notify("Falha no download", $"{it.DisplayName}\n{it.ErrorMessage}", true);

        try { Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(0xE5, 0x48, 0x4D), Wpf.Ui.Appearance.ApplicationTheme.Dark); } catch { }
        var win = new MainWindow();
        MainWindow = win;
        Tray = new TrayIcon();
        bool startHidden = e.Args.Contains("--bandeja");
        if (!startHidden) win.Show();
        if (fileArg != null) Dispatcher.BeginInvoke(() => PlayFile(fileArg), DispatcherPriority.ApplicationIdle);

        // inicializa o LibVLC em segundo plano e varre as pastas
        Task.Run(() => { try { _ = Vlc.Lib; } catch (Exception ex) { AppPaths.Log("LibVLC: " + ex); } });
        Library.StartWatching();
        // servidor web para assistir na TV (mesma rede)
        Dispatcher.BeginInvoke(async () =>
        {
            await TvServer.ApplySettingsAsync();
            if (win.IsVisible) await TvServer.FirstRunFirewallNoticeAsync();
        }, DispatcherPriority.ApplicationIdle);
        _ = Task.Run(async () =>
        {
            await Library.ScanAsync();
            await Library.RefreshArtworkAsync(); // sempre busca as capas de novo ao abrir
        });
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
        Exiting = true;
        Shell?.ClosePlayer();
        Library.StopWatching();
        try { TvServer.StopAsync().Wait(3000); } catch { }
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

    static string StableHash(string s)
    {
        uint h = 2166136261;
        foreach (var c in s) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }

    static string OpenRequestFile => Path.Combine(AppPaths.DataDir, "abrir.txt");

    static void HandleOpenRequest()
    {
        try
        {
            if (!File.Exists(OpenRequestFile)) return;
            var path = File.ReadAllText(OpenRequestFile).Trim();
            File.Delete(OpenRequestFile);
            if (File.Exists(path)) PlayFile(path);
        }
        catch (Exception ex) { AppPaths.Log("Abrir arquivo: " + ex.Message); }
    }

    /// <summary>Toca um arquivo passado pelo Windows ("Abrir com"), esteja ou não na biblioteca.</summary>
    public static void PlayFile(string path)
    {
        var m = Library.FindByPath(path);
        if (m != null) { _ = PlayWithResumePrompt(m); return; }
        var p = TitleParser.Parse(path);
        PlayMovie(new Movie { FilePath = path, Title = p.IsGeneric ? Path.GetFileNameWithoutExtension(path) : p.Title, Year = p.Year }, 0);
    }

    public static void PlayMovie(Movie m, double startSeconds)
    {
        if (!File.Exists(m.FilePath))
        {
            System.Windows.MessageBox.Show("O arquivo não foi encontrado:\n" + m.FilePath, "Cinemateca", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (Shell == null) return;
        if (!Shell.IsVisible || Shell.WindowState == WindowState.Minimized) Shell.ShowFromTray();
        Shell.ShowPlayer(m, startSeconds);
        Shell.Activate();
    }

    public static DispatcherOperation Ui(Action a) => Current.Dispatcher.BeginInvoke(a);
}
