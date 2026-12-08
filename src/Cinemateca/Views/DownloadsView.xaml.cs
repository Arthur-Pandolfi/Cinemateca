using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cinemateca.Core;

namespace Cinemateca.Views;

public partial class DownloadsView : UserControl, IRefreshable
{
    public class Staged : INotifyPropertyChanged
    {
        public string Url { get; init; } = "";
        string _name = "";
        public string Name { get => _name; set { _name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly List<Staged> _staged = new();
    readonly DispatcherTimer _parseTimer;

    public DownloadsView()
    {
        InitializeComponent();
        ScrollHelper.Attach(Scroller);
        List.ItemsSource = App.Downloads.Items;
        App.Downloads.Items.CollectionChanged += (_, _) => UpdateEmpty();
        _parseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _parseTimer.Tick += (_, _) => { _parseTimer.Stop(); ParseLinks(); };
        Refresh();
    }

    public void Refresh()
    {
        FolderText.Text = DestFolder();
        UpdateEmpty();
    }

    void UpdateEmpty()
    {
        Empty.Visibility = App.Downloads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListTitle.Text = App.Downloads.Items.Count > 0 ? $"Downloads ({App.Downloads.Items.Count})" : "Downloads";
    }

    static string DestFolder()
    {
        var s = App.Library.Settings;
        if (!string.IsNullOrEmpty(s.DownloadFolder)) return s.DownloadFolder!;
        if (s.LibraryFolders.Count > 0) return s.LibraryFolders[0];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Cinemateca");
    }

    void Links_TextChanged(object sender, TextChangedEventArgs e) { _parseTimer.Stop(); _parseTimer.Start(); }

    void ParseLinks()
    {
        var parsed = DownloadManager.ParseInput(LinksBox.Text ?? "");
        // mantém nomes já digitados
        var old = _staged.ToDictionary(s => s.Url, s => s.Name);
        _staged.Clear();
        foreach (var (url, title) in parsed)
        {
            if (_staged.Any(s => s.Url == url)) continue;
            _staged.Add(new Staged { Url = url, Name = old.TryGetValue(url, out var n) && n.Length > 0 ? n : title ?? "" });
        }
        StagingList.ItemsSource = null;
        StagingList.ItemsSource = _staged;
        StagingPanel.Visibility = _staged.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.IsEnabled = _staged.Count > 0;
        DownloadButton.Content = _staged.Count > 1 ? $"Baixar {_staged.Count} vídeos" : "Baixar";
    }

    void Download_Click(object sender, RoutedEventArgs e)
    {
        ParseLinks();
        var folder = DestFolder();
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) { Dialogs.Info("Pasta inválida", ex.Message); return; }
        var s = App.Library.Settings;
        if (string.IsNullOrEmpty(s.DownloadFolder)) { s.DownloadFolder = folder; App.Library.SaveSettings(); }
        // a pasta de downloads entra na biblioteca automaticamente
        if (!s.LibraryFolders.Any(f => folder.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || string.Equals(f.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            App.Library.AddFolder(folder);

        int added = 0, dup = 0;
        foreach (var st in _staged)
        {
            if (App.Downloads.Add(st.Url, st.Name, folder) != null) added++; else dup++;
        }
        LinksBox.Text = "";
        _staged.Clear();
        ParseLinks();
        AddInfo.Text = $"{added} download(s) adicionado(s)" + (dup > 0 ? $" • {dup} link(s) repetido(s) ignorado(s)" : "");
        AddInfo.Visibility = Visibility.Visible;
        FolderText.Text = folder;
    }

    void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta de destino dos downloads", InitialDirectory = Directory.Exists(DestFolder()) ? DestFolder() : null };
        if (dlg.ShowDialog() != true) return;
        App.Library.Settings.DownloadFolder = dlg.FolderName;
        App.Library.SaveSettings();
        FolderText.Text = dlg.FolderName;
    }

    static DownloadItem? Item(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;
    void Cancel_Click(object sender, RoutedEventArgs e) { if (Item(sender) is { } i) App.Downloads.Cancel(i); }
    void Retry_Click(object sender, RoutedEventArgs e) { if (Item(sender) is { } i) App.Downloads.Retry(i); }
    void Remove_Click(object sender, RoutedEventArgs e) { if (Item(sender) is { } i) App.Downloads.Remove(i); }
    void Clear_Click(object sender, RoutedEventArgs e) => App.Downloads.ClearFinished();
    void Folder_Click(object sender, RoutedEventArgs e) { if (Item(sender)?.FinalPath is { } p) App.ShowInFolder(p); }
    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender)?.FinalPath is not { } p) return;
        var m = App.Library.FindByPath(p);
        if (m != null) App.PlayMovie(m, 0);
    }
}
