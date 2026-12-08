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
        TvServer.StateChanged += OnTvState;
        Unloaded += (_, _) => TvServer.StateChanged -= OnTvState;
    }

    public void Refresh()
    {
        _loading = true;
        var s = App.Library.Settings;
        UpdateCacheInfo();
        FolderList.ItemsSource = s.LibraryFolders.ToList();
        NoFolders.Visibility = s.LibraryFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var movies = App.Library.GetMovies();
        LibInfo.Text = $"{movies.Count} vídeos • {App.Library.GetCollections().Count} coleções • {movies.Count(m => m.Unidentified)} não identificados";
        DlFolderText.Text = s.DownloadFolder ?? (s.LibraryFolders.FirstOrDefault() ?? "(Vídeos\\Cinemateca)");
        foreach (ComboBoxItem it in ParallelBox.Items) if ((string)it.Tag == s.MaxParallelDownloads.ToString()) ParallelBox.SelectedItem = it;
        RetriesBox.SelectedItem = RetriesBox.Items.Cast<ComboBoxItem>().LastOrDefault(it => int.Parse((string)it.Tag) <= s.DownloadRetries) ?? RetriesBox.Items[0];
        if (ParallelBox.SelectedItem == null) ParallelBox.SelectedIndex = 2;
        if (string.IsNullOrEmpty(TmdbBox.Password)) TmdbBox.Password = s.TmdbApiKey ?? "";
        TrayCheck.IsChecked = s.MinimizeToTray;
        NextCheck.IsChecked = s.AutoPlayNext;
        AiCheck.IsChecked = s.AiEnabled;
        if (string.IsNullOrEmpty(AiUrlBox.Text)) AiUrlBox.Text = s.AiBaseUrl ?? AiClient.DefaultBaseUrl;
        if (string.IsNullOrEmpty(AiKeyBox.Password)) AiKeyBox.Password = s.AiApiKey ?? "";
        if (string.IsNullOrEmpty(AiModelBox.Text)) AiModelBox.Text = s.AiModel ?? "";
        bool hasKey = !string.IsNullOrWhiteSpace(s.TmdbApiKey);
        IdentifyAllButton.IsEnabled = ReidentifyAllButton.IsEnabled = hasKey;
        WebCheck.IsChecked = s.WebServerEnabled;
        PortBox.Text = s.WebServerPort.ToString();
        UpdateTv();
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

    void Retries_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RetriesBox.SelectedItem is not ComboBoxItem it) return;
        App.Library.Settings.DownloadRetries = int.Parse((string)it.Tag);
        App.Library.SaveSettings();
    }

    async void Reread_Click(object sender, RoutedEventArgs e)
    {
        ((Button)sender).IsEnabled = false;
        OrganizeInfo.Text = "Relendo metadados...";
        try
        {
            var n = await App.Library.RereadAllAsync();
            OrganizeInfo.Text = $"Metadados relidos de {n} arquivo(s).";
        }
        finally { ((Button)sender).IsEnabled = true; Refresh(); }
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
        _ = Task.Run(() => App.Library.EnrichAllAsync(onlyMissing: true));
        IdentifyAllButton.IsEnabled = ReidentifyAllButton.IsEnabled = true;
    }

    void IdentifyMissing_Click(object sender, RoutedEventArgs e)
    {
        TmdbStatus.Text = "Identificando em segundo plano (acompanhe na barra inferior)...";
        _ = Task.Run(() => App.Library.EnrichAllAsync(onlyMissing: true));
    }

    async void IdentifyAll_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.Confirm("Identificar todos de novo", "Buscar de novo as informações de todos os filmes? Os que você identificou manualmente não serão alterados.", "Identificar")) return;
        TmdbStatus.Text = "Identificando em segundo plano (acompanhe na barra inferior)...";
        _ = Task.Run(() => App.Library.EnrichAllAsync(onlyMissing: false));
    }

    void SaveAi()
    {
        var s = App.Library.Settings;
        s.AiEnabled = AiCheck.IsChecked == true;
        s.AiBaseUrl = string.IsNullOrWhiteSpace(AiUrlBox.Text) ? null : AiUrlBox.Text.Trim();
        s.AiApiKey = string.IsNullOrWhiteSpace(AiKeyBox.Password) ? null : AiKeyBox.Password.Trim();
        s.AiModel = string.IsNullOrWhiteSpace(AiModelBox.Text) ? null : AiModelBox.Text.Trim();
        App.Library.SaveSettings();
    }

    void AiCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveAi();
        AiStatus.Text = AiCheck.IsChecked == true ? (string.IsNullOrWhiteSpace(AiModelBox.Text) ? "Escolha um modelo e clique em \"Salvar e testar\"." : "IA ativada.") : "IA desativada.";
    }

    async void AiModels_Click(object sender, RoutedEventArgs e)
    {
        AiModelsButton.IsEnabled = false;
        AiStatus.Text = "Carregando modelos...";
        try
        {
            var models = await new AiClient(AiUrlBox.Text, AiKeyBox.Password, "x").ListModelsAsync();
            var cur = AiModelBox.Text;
            AiModelBox.Items.Clear();
            foreach (var m in models)
            {
                var item = new ComboBoxItem { Content = m.Free ? $"{m.Id}   (grátis)" : m.Id, Tag = m.Id };
                TextSearch.SetText(item, m.Id);
                AiModelBox.Items.Add(item);
            }
            // sem modelo escolhido: sugere o primeiro gratuito
            AiModelBox.Text = !string.IsNullOrWhiteSpace(cur) ? cur : models.FirstOrDefault(m => m.Free)?.Id ?? "";
            int nFree = models.Count(m => m.Free);
            AiStatus.Text = models.Count == 0 ? "O serviço não informou a lista de modelos. Digite o nome do modelo."
                : $"{models.Count} modelos ({nFree} grátis, no topo da lista). Escolha um e clique em \"Salvar e testar\".";
            if (models.Count > 0) AiModelBox.IsDropDownOpen = true;
        }
        finally { AiModelsButton.IsEnabled = true; }
    }

    async void AiSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AiModelBox.Text)) { AiStatus.Text = "Informe o modelo (use \"Carregar modelos\")."; return; }
        _loading = true; AiCheck.IsChecked = true; _loading = false;
        SaveAi();
        AiSaveButton.IsEnabled = false;
        AiStatus.Text = "Testando...";
        try
        {
            var err = await new AiClient(AiUrlBox.Text, AiKeyBox.Password, AiModelBox.Text).TestAsync();
            AiStatus.Text = err == null
                ? "✔ IA funcionando! Ela será usada quando o TMDB não tiver certeza." + (string.IsNullOrWhiteSpace(App.Library.Settings.TmdbApiKey) ? " (Coloque também a chave do TMDB acima — a IA trabalha junto com ele.)" : "")
                : "❌ " + err;
        }
        finally { AiSaveButton.IsEnabled = true; }
    }

    void DataFolder_Click(object sender, RoutedEventArgs e) { try { Process.Start("explorer.exe", AppPaths.DataDir); } catch { } }

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name }) return;
        foreach (var sec in new FrameworkElement?[] { SecLibrary, SecDownloads, SecTmdb, SecAi, SecTv, SecGeneral })
            if (sec != null) sec.Visibility = sec.Name == name ? Visibility.Visible : Visibility.Collapsed;
        Scroller?.ScrollToTop();
    }

    void UpdateCacheInfo() => CacheInfo.Text = "Ocupando " + Format.Size(LibraryService.ImageCacheSize());

    async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.Confirm("Apagar cache de imagens", "Apagar as capas e imagens de fundo baixadas? Elas serão baixadas de novo em seguida.", "Apagar")) return;
        ClearCacheButton.IsEnabled = false;
        try
        {
            ImageConverter.ClearCache();
            await Task.Run(() => App.Library.ClearImageCache());
            UpdateCacheInfo();
            _ = Task.Run(async () => { await App.Library.RefreshArtworkAsync(); Dispatcher.Invoke(UpdateCacheInfo); });
        }
        finally { ClearCacheButton.IsEnabled = true; }
    }

    void OnTvState() => Dispatcher.BeginInvoke(UpdateTv);

    void UpdateTv()
    {
        var srv = TvServer.Server;
        var url = TvServer.Url;
        WebUrl.Text = url ?? (App.Library.Settings.WebServerEnabled ? "Servidor parado" : "Servidor desativado");
        WebStatus.Text = srv?.LastError != null ? "Erro: " + srv.LastError
            : url != null ? "Digite este endereço no navegador da TV ou aponte a câmera do celular para o QR code."
            : srv is { IsRunning: true } ? "Não encontrei o IP da rede local. Confira se o PC está conectado ao Wi-Fi/cabo." : "";
        QrImage.Source = url != null ? TvServer.QrCode(url) : null;
        QrBorder.Visibility = url != null ? Visibility.Visible : Visibility.Collapsed;
    }

    async void Web_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Library.Settings.WebServerEnabled = WebCheck.IsChecked == true;
        App.Library.SaveSettings();
        await TvServer.ApplySettingsAsync();
        await TvServer.FirstRunFirewallNoticeAsync();
    }

    async void Port_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port < 1024 || port > 65535)
        {
            Dialogs.Info("Porta inválida", "Use um número entre 1024 e 65535 (padrão: 8080).");
            PortBox.Text = App.Library.Settings.WebServerPort.ToString();
            return;
        }
        bool changed = port != App.Library.Settings.WebServerPort;
        App.Library.Settings.WebServerPort = port;
        App.Library.SaveSettings();
        await TvServer.ApplySettingsAsync();
        if (changed && App.Library.Settings.WebFirewallNoticeShown
            && await Dialogs.Confirm("Firewall", $"A porta mudou para {port}. Atualizar a regra do firewall (somente rede privada)?", "Atualizar"))
            TvServer.AddFirewallRule(port);
    }

    void Firewall_Click(object sender, RoutedEventArgs e)
    {
        if (TvServer.AddFirewallRule(App.Library.Settings.WebServerPort)) Dialogs.Info("Firewall", "Regra criada: a porta está liberada só para redes privadas.");
        else Dialogs.Info("Firewall", "A regra não foi criada (a permissão de administrador foi negada?).");
    }
}
