using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cinemateca.Core;

namespace Cinemateca;

/// <summary>Busca no TMDB e deixa o usuário escolher qual filme é o arquivo.</summary>
public partial class IdentifyWindow : Wpf.Ui.Controls.FluentWindow
{
    public class Item
    {
        public TmdbClient.Candidate C { get; init; } = null!;
        public string Header => C.Label;
        public string Original => !string.IsNullOrWhiteSpace(C.OriginalTitle) && C.OriginalTitle != C.Title ? "Título original: " + C.OriginalTitle : "";
        public string Overview => string.IsNullOrWhiteSpace(C.Overview) ? "Sem sinopse." : C.Overview!;
        public ImageSource? Poster
        {
            get
            {
                if (C.PosterUrl == null) return null;
                try
                {
                    var b = new BitmapImage();
                    b.BeginInit(); b.UriSource = new Uri(C.PosterUrl); b.DecodePixelWidth = 140; b.CacheOption = BitmapCacheOption.OnLoad; b.EndInit();
                    return b;
                }
                catch { return null; }
            }
        }
    }

    readonly Movie _m;
    public bool Changed { get; private set; }

    public IdentifyWindow(Movie m)
    {
        InitializeComponent();
        _m = m;
        FileText.Text = m.FilePath;
        bool hasKey = App.Library.Tmdb != null;
        NoKeyBar.IsOpen = !hasKey;
        NoKeyBar.Visibility = hasKey ? Visibility.Collapsed : Visibility.Visible;
        SearchButton.IsEnabled = hasKey;
        // ponto de partida: título atual, ou o nome do arquivo/pasta limpo
        var start = m.Unidentified ? TitleParser.Parse(m.FilePath) : new ParsedName(m.Title, m.Year, null, false);
        if (m.Unidentified && start.IsGeneric)
        {
            var dir = Path.GetFileName(Path.GetDirectoryName(m.FilePath) ?? "");
            var pd = TitleParser.Parse(dir, isFileName: false);
            start = pd.IsGeneric ? new ParsedName("", null, null, true) : pd;
        }
        QueryBox.Text = start.IsGeneric ? "" : start.Title;
        YearBox.Text = start.Year?.ToString() ?? "";
        StatusText.Text = hasKey ? "Digite o título e clique em Buscar. Depois escolha o filme certo na lista." : "";
        Loaded += (_, _) => { QueryBox.Focus(); if (hasKey && QueryBox.Text.Length > 0) Search(); };
    }

    void Search_Click(object sender, RoutedEventArgs e) => Search();

    async void Search()
    {
        var q = QueryBox.Text.Trim();
        if (q.Length < 2) { StatusText.Text = "Digite pelo menos 2 letras do título."; return; }
        int? year = int.TryParse(YearBox.Text.Trim(), out var y) && y > 1880 && y < 2100 ? y : null;
        SearchButton.IsEnabled = false;
        StatusText.Text = "Buscando...";
        try
        {
            var list = await App.Library.SearchTmdbAsync(q, year);
            Results.ItemsSource = list.Select(c => new Item { C = c }).ToList();
            StatusText.Text = list.Count == 0 ? "Nada encontrado. Tente o título original (em inglês) ou sem o ano." : $"{list.Count} resultado(s). Escolha o filme certo:";
            if (list.Count > 0) Results.SelectedIndex = 0;
        }
        catch (Exception ex) { StatusText.Text = "Erro ao buscar: " + ex.Message; }
        finally { SearchButton.IsEnabled = true; }
    }

    void Results_SelectionChanged(object sender, SelectionChangedEventArgs e) => ChooseButton.IsEnabled = Results.SelectedItem != null;

    void Results_DoubleClick(object sender, MouseButtonEventArgs e) { if (Results.SelectedItem != null) Choose(); }
    void Choose_Click(object sender, RoutedEventArgs e) => Choose();

    async void Choose()
    {
        if (Results.SelectedItem is not Item it) return;
        ChooseButton.IsEnabled = false; SearchButton.IsEnabled = false;
        StatusText.Text = "Aplicando informações" + (App.Library.Settings.WriteTagsToFile && MetadataReader.CanWriteTags(_m.FilePath) ? " e gravando no arquivo..." : "...");
        try
        {
            if (await App.Library.IdentifyManuallyAsync(_m, it.C.Id)) { Changed = true; DialogResult = true; return; }
            StatusText.Text = "Não foi possível obter os detalhes desse filme. Tente de novo.";
        }
        catch (Exception ex) { StatusText.Text = "Erro: " + ex.Message; }
        ChooseButton.IsEnabled = true; SearchButton.IsEnabled = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
