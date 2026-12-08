using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Cinemateca.Core;

namespace Cinemateca.Views;

public partial class SettingsView : UserControl, IRefreshable
{
    bool _loading;

    public SettingsView()
    {
        InitializeComponent();
        ScrollHelper.Attach(Scroller);
        Refresh();
    }

    public void Refresh()
    {
        _loading = true;
        var s = App.Library.Settings;
        FolderList.ItemsSource = s.LibraryFolders.ToList();
        NoFolders.Visibility = s.LibraryFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var movies = App.Library.GetMovies();
        LibInfo.Text = $"{movies.Count} vídeos • {App.Library.GetCollections().Count} coleções • {movies.Count(m => m.Unidentified)} não identificados";
        DlFolderText.Text = s.DownloadFolder ?? (s.LibraryFolders.FirstOrDefault() ?? "(Vídeos\\Cinemateca)");
        foreach (ComboBoxItem it in ParallelBox.Items) if ((string)it.Tag == s.MaxParallelDownloads.ToString()) ParallelBox.SelectedItem = it;
        if (ParallelBox.SelectedItem == null) ParallelBox.SelectedIndex = 2;
        if (string.IsNullOrEmpty(TmdbBox.Password)) TmdbBox.Password = s.TmdbApiKey ?? "";
        TrayCheck.IsChecked = s.MinimizeToTray;
        NextCheck.IsChecked = s.AutoPlayNext;
        _loading = false;
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Escolha uma pasta com filmes", Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        foreach (var f in dlg.FolderNames) App.Library.AddFolder(f);
        Refresh();
    }

    async void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not string f) return;
        if (!await Dialogs.Confirm("Remover pasta", $"Remover \"{f}\" da biblioteca? Os arquivos NÃO serão apagados.", "Remover")) return;
        App.Library.RemoveFolder(f);
        Refresh();
    }

    async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        ((Button)sender).IsEnabled = false;
        try { await App.Library.ScanAsync(); } finally { ((Button)sender).IsEnabled = true; Refresh(); }
    }

    void DlFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta de destino dos downloads" };
        if (dlg.ShowDialog() != true) return;
        App.Library.Settings.DownloadFolder = dlg.FolderName;
        App.Library.SaveSettings();
        Refresh();
    }

    void Parallel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ParallelBox.SelectedItem is not ComboBoxItem it) return;
        App.Library.Settings.MaxParallelDownloads = int.Parse((string)it.Tag);
        App.Library.SaveSettings();
        App.Downloads.Pump();
    }

    void Behavior_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Library.Settings.MinimizeToTray = TrayCheck.IsChecked == true;
        App.Library.Settings.AutoPlayNext = NextCheck.IsChecked == true;
        App.Library.SaveSettings();
    }

    async void Tmdb_Click(object sender, RoutedEventArgs e)
    {
        var key = TmdbBox.Password.Trim();
        App.Library.Settings.TmdbApiKey = key.Length > 0 ? key : null;
        App.Library.SaveSettings();
        if (key.Length == 0) { TmdbStatus.Text = "Chave removida. O app usa apenas dados locais."; return; }
        TmdbSave.IsEnabled = false;
        TmdbStatus.Text = "Testando...";
        bool ok;
        try { ok = await new TmdbClient(key).TestAsync(); } catch { ok = false; }
        TmdbSave.IsEnabled = true;
        if (!ok) { TmdbStatus.Text = "❌ Não foi possível usar a chave (inválida ou sem internet). O app continua funcionando só com dados locais."; return; }
        TmdbStatus.Text = "✔ Chave válida! Buscando informações dos filmes em segundo plano...";
        _ = Task.Run(App.Library.EnrichAllAsync);
    }

    void DataFolder_Click(object sender, RoutedEventArgs e) { try { Process.Start("explorer.exe", AppPaths.DataDir); } catch { } }
}
