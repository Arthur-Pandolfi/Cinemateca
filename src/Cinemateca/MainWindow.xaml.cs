using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Cinemateca.Core;
using Cinemateca.Views;

namespace Cinemateca;

public interface IRefreshable { void Refresh(); }

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    readonly Stack<FrameworkElement> _history = new();
    readonly DispatcherTimer _refreshTimer;
    readonly DispatcherTimer _searchTimer;
    FrameworkElement? _beforeSearch;
    bool _navigatingFromCode;

    public MainWindow()
    {
        InitializeComponent();
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RefreshAll(); };
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); DoSearch(); };

        App.Library.Changed += () => Dispatcher.BeginInvoke(() => { _refreshTimer.Stop(); _refreshTimer.Start(); });
        App.Library.Status += s => Dispatcher.BeginInvoke(() => StatusText.Text = s ?? "");
        App.Downloads.Items.CollectionChanged += (_, _) => UpdateDownloadBadge();
        var badgeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        badgeTimer.Tick += (_, _) => UpdateDownloadBadge();
        badgeTimer.Start();

        PreviewMouseDown += (_, e) => { if (Player != null) return; if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; } };
        PreviewKeyDown += (_, e) =>
        {
            if (Player != null) return;
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); e.Handled = true; }
            if (e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) { GoBack(); e.Handled = true; }
        };
        Loaded += (_, _) => { NavHome.IsChecked = true; UpdateUnknownCount(); };
    }

    // ---------- navegação ----------

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_navigatingFromCode) return;
        _history.Clear();
        SearchBox.Text = "";
        Show(CreatePage((string)((FrameworkElement)sender).Tag), false);
    }

    FrameworkElement CreatePage(string tag) => tag switch
    {
        "collections" => new CollectionsView(),
        "all" => new MovieGridView(MovieGridView.Mode.All),
        "unknown" => new MovieGridView(MovieGridView.Mode.Unidentified),
        "downloads" => new DownloadsView(),
        "settings" => new SettingsView(),
        _ => new HomeView(),
    };

    public void SelectNav(string tag)
    {
        var rb = tag switch { "collections" => NavCollections, "all" => NavAll, "unknown" => NavUnknown, "downloads" => NavDownloads, "settings" => NavSettings, _ => NavHome };
        if (rb.IsChecked == true) { _history.Clear(); Show(CreatePage(tag), false); }
        else rb.IsChecked = true;
    }

    void Show(FrameworkElement page, bool push)
    {
        if (push && Host.Content is FrameworkElement cur) _history.Push(cur);
        Host.Content = page;
        BackButton.Visibility = _history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Navigate(FrameworkElement page) => Show(page, true);

    public void GoBack()
    {
        if (_history.Count == 0) return;
        var p = _history.Pop();
        Host.Content = p;
        (p as IRefreshable)?.Refresh();
        BackButton.Visibility = _history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    public void OpenMovie(Movie m) => Navigate(new MovieDetailsView(m));
    public void OpenCollection(MovieCollection c) => Navigate(new CollectionDetailsView(c));
    public void ShowDownloads() => SelectNav("downloads");

    void RefreshAll()
    {
        (Host.Content as IRefreshable)?.Refresh();
        foreach (var p in _history) (p as IRefreshable)?.Refresh();
        UpdateUnknownCount();
    }

    void UpdateUnknownCount()
    {
        int n = App.Library.GetMovies().Count(m => m.Unidentified || m.NeedsReview);
        UnknownNavText.Text = n > 0 ? $"Não identificados ({n})" : "Não identificados";
    }

    void UpdateDownloadBadge()
    {
        var items = App.Downloads.Items.ToList();
        int active = items.Count(i => i.Status == DownloadStatus.Downloading), queued = items.Count(i => i.Status == DownloadStatus.Queued);
        if (active + queued == 0) { DownloadBadge.Visibility = Visibility.Collapsed; return; }
        double speed = items.Where(i => i.Status == DownloadStatus.Downloading).Sum(i => i.Speed);
        DownloadBadgeText.Text = $"Baixando {active}" + (queued > 0 ? $" • {queued} na fila" : "") + $"\n{(speed / 1048576):0.0} MB/s";
        DownloadBadge.Visibility = Visibility.Visible;
    }

    void DownloadBadge_Click(object sender, MouseButtonEventArgs e) => ShowDownloads();

    // ---------- player ----------

    public PlayerView? Player => PlayerHost.Content as PlayerView;

    public void ShowPlayer(Movie m, double start)
    {
        if (Player is { } existing) { existing.Play(m, start); return; }
        var p = new PlayerView(m, start);
        p.CloseRequested += () =>
        {
            PlayerHost.Content = null;
            PlayerHost.Visibility = Visibility.Collapsed;
            MinWidth = 900; MinHeight = 600;
            (Host.Content as IRefreshable)?.Refresh();
        };
        MinWidth = 320; MinHeight = 200;
        PlayerHost.Content = p;
        PlayerHost.Visibility = Visibility.Visible;
        SetPlayerChrome(true);
    }

    public void ClosePlayer() => Player?.Close();

    /// <summary>Com a barra de título (janela normal) ou sem ela (tela cheia / miniplayer).</summary>
    public void SetPlayerChrome(bool titleBar)
    {
        AppTitleBar.Visibility = titleBar ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(PlayerHost, titleBar ? 1 : 0);
        Grid.SetRowSpan(PlayerHost, titleBar ? 1 : 2);
    }

    // ---------- busca ----------

    void Search_TextChanged(object sender, TextChangedEventArgs e) { _searchTimer.Stop(); _searchTimer.Start(); }

    void DoSearch()
    {
        var q = SearchBox.Text?.Trim() ?? "";
        if (q.Length == 0)
        {
            if (Host.Content is MovieGridView { IsSearch: true } && _beforeSearch != null) { Host.Content = _beforeSearch; (_beforeSearch as IRefreshable)?.Refresh(); }
            _beforeSearch = null;
            return;
        }
        if (Host.Content is MovieGridView { IsSearch: true } g) { g.SetQuery(q); return; }
        _beforeSearch = Host.Content as FrameworkElement;
        var v = new MovieGridView(MovieGridView.Mode.Search);
        v.SetQuery(q);
        Host.Content = v;
    }

    // ---------- bandeja ----------

    protected override void OnClosing(CancelEventArgs e)
    {
        if (App.Library.Settings.MinimizeToTray || App.Downloads.HasActive)
        {
            e.Cancel = true;
            Hide();
            if (!App.Library.Settings.TrayHintShown || App.Downloads.HasActive)
            {
                App.Tray?.Notify("Cinemateca continua aberta", App.Downloads.HasActive
                    ? "Os downloads continuam em segundo plano. Clique no ícone da bandeja para voltar."
                    : "O app está na bandeja do sistema. Use o menu do ícone para sair.");
                App.Library.Settings.TrayHintShown = true;
                App.Library.SaveSettings();
            }
            return;
        }
        base.OnClosing(e);
        App.ExitApp();
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
    }
}
