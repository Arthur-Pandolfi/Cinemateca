using System.Windows;
using System.Windows.Controls;
using Cinemateca.Core;

namespace Cinemateca.Views;

public partial class MovieGridView : UserControl, IRefreshable
{
    public enum Mode { All, Unidentified, Search }
    readonly Mode _mode;
    string _query = "";
    public bool IsSearch => _mode == Mode.Search;

    public MovieGridView(Mode mode)
    {
        InitializeComponent();
        _mode = mode;
        ScrollHelper.Attach(Scroller);
        Refresh();
    }

    public void SetQuery(string q) { _query = q; Refresh(); }

    void Sort_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) Refresh(); }

    public void Refresh()
    {
        var movies = App.Library.GetMovies();
        IEnumerable<Movie> list = movies;
        ColSection.Visibility = Visibility.Collapsed;
        switch (_mode)
        {
            case Mode.All:
                Header.Text = "Todos os filmes";
                list = movies.Where(m => !m.Unidentified);
                break;
            case Mode.Unidentified:
                Header.Text = "Não identificados";
                list = movies.Where(m => m.Unidentified || m.NeedsReview);
                Sub.Text = "Vídeos sem título reconhecido e filmes cuja identificação automática ficou em dúvida. Abra o filme e clique em \"Identificar\" para escolher o certo, ou em \"Editar informações\" para digitar.";
                break;
            case Mode.Search:
                Header.Text = $"Resultados para \"{_query}\"";
                var nq = TextUtil.Normalize(_query);
                var words = nq.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool Match(string? s) { var n = TextUtil.Normalize(s ?? ""); return words.All(w => n.Contains(w)); }
                list = movies.Where(m => Match(m.Title) || Match(m.OriginalTitle) || Match(Path.GetFileNameWithoutExtension(m.FilePath)) || Match(m.Year?.ToString()));
                var cols = App.Library.GetCollections().Where(c => Match(c.Name)).ToList();
                ColList.ItemsSource = cols;
                ColSection.Visibility = cols.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
        }
        var arr = (SortBox.SelectedIndex switch
        {
            1 => list.OrderBy(m => m.Year ?? 9999).ThenBy(m => m.Title),
            2 => list.OrderByDescending(m => m.AddedAt),
            _ => list.OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase)
        }).ToList();
        List.ItemsSource = arr;
        if (_mode != Mode.Unidentified) Sub.Text = arr.Count == 1 ? "1 filme" : $"{arr.Count} filmes";
        AutoIdButton.Visibility = _mode == Mode.Unidentified && arr.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = arr.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = _mode switch
        {
            Mode.Unidentified => "Tudo certo! Nenhum vídeo sem identificação.",
            Mode.Search => "Nada encontrado.",
            _ => "Nenhum filme ainda. Adicione uma pasta em Configurações ou baixe vídeos na aba Baixar."
        };
    }

    async void AutoId_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(App.Library.Settings.TmdbApiKey))
        {
            if (await Dialogs.Confirm("Identificação automática", "Para identificar automaticamente é preciso uma chave gratuita do TMDB. Abrir as configurações agora?", "Abrir configurações"))
                App.Shell.SelectNav("settings");
            return;
        }
        AutoIdButton.IsEnabled = false;
        AutoIdButton.Content = "Identificando...";
        try { await Task.Run(() => App.Library.EnrichUnidentifiedAsync()); }
        finally
        {
            AutoIdButton.IsEnabled = true;
            AutoIdButton.Content = "Identificar automaticamente";
            Refresh();
        }
    }
}
