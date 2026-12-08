using System.Windows;
using System.Windows.Controls;
using Cinemateca.Core;

namespace Cinemateca.Views;

public partial class CollectionDetailsView : UserControl, IRefreshable
{
    public record Row(int Index, Movie Movie)
    {
        public string PlayText => Movie.CanResume ? "Continuar" : "Assistir";
    }

    MovieCollection _c;

    public CollectionDetailsView(MovieCollection c)
    {
        InitializeComponent();
        _c = c;
        ScrollHelper.Attach(Scroller);
        Refresh();
    }

    public void Refresh()
    {
        var c = App.Library.GetCollections().FirstOrDefault(x => x.Id == _c.Id);
        if (c == null) { NameText.Text = _c.Name + " (removida)"; List.ItemsSource = null; return; }
        _c = c;
        NameText.Text = c.Name;
        PosterTitle.Text = c.Name;
        var dur = c.Movies.Sum(m => m.DurationSeconds);
        InfoText.Text = string.Join("  •  ", new[] { c.CountText, c.YearsText, dur > 0 ? Format.Duration(dur) + " no total" : "" }.Where(s => s.Length > 0));
        Poster.ImageSource = ImageConverter.Load(c.DisplayImage, 500);
        Backdrop.Source = ImageConverter.Load(c.Movies.Select(m => m.WideImage).FirstOrDefault(x => x != null), 800);
        List.ItemsSource = c.Movies.Select((m, i) => new Row(i + 1, m)).ToList();
        Empty.Visibility = c.Movies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var next = NextToWatch();
        PlayButton.Content = next == null ? "Assistir coleção" : next.CanResume ? $"Continuar: {next.Title}" : (c.Movies.IndexOf(next) == 0 ? "Assistir coleção" : $"Assistir: {next.Title}");
        PlayButton.IsEnabled = c.Movies.Count > 0;
    }

    Movie? NextToWatch() =>
        _c.Movies.Where(m => m.CanResume).OrderByDescending(m => m.LastPlayed).FirstOrDefault()
        ?? _c.Movies.FirstOrDefault(m => !m.Watched) ?? _c.Movies.FirstOrDefault();

    void Play_Click(object sender, RoutedEventArgs e) { if (NextToWatch() is { } m) App.PlayMovie(m, m.CanResume ? m.PositionSeconds : 0); }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        var n = Dialogs.Ask("Renomear coleção", "Novo nome:", _c.Name);
        if (n != null) { App.Library.RenameCollection(_c, n); Refresh(); }
    }

    void Cover_Click(object sender, RoutedEventArgs e)
    {
        var f = App.PickImage();
        if (f != null) { App.Library.SetCollectionPoster(_c, f); Refresh(); }
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.Confirm("Desfazer coleção", $"Desfazer a coleção \"{_c.Name}\"? Os filmes continuam na biblioteca (nenhum arquivo é apagado).", "Desfazer")) return;
        App.Library.DeleteCollection(_c);
        App.Shell.GoBack();
    }

    void AddMovie_Click(object sender, RoutedEventArgs e)
    {
        var w = new PickMovieWindow(_c) { Owner = Window.GetWindow(this) };
        if (w.ShowDialog() == true && w.Selected != null) { App.Library.SetMovieCollection(w.Selected, _c); Refresh(); }
    }

    static Movie? RowMovie(object sender) =>
        (sender as FrameworkElement)?.DataContext is Row r ? r.Movie
        : (sender as MenuItem)?.Parent is ContextMenu cm && (cm.PlacementTarget as FrameworkElement)?.DataContext is Row r2 ? r2.Movie : null;

    void Row_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) { if (RowMovie(sender) is { } m) App.Shell.OpenMovie(m); }
    void RowPlay_Click(object sender, RoutedEventArgs e) { e.Handled = true; if (RowMovie(sender) is { } m) App.PlayMovie(m, m.CanResume ? m.PositionSeconds : 0); }
    void RowEdit_Click(object sender, RoutedEventArgs e) { if (RowMovie(sender) is { } m) { App.EditMovie(m); Refresh(); } }
    void RowRemove_Click(object sender, RoutedEventArgs e) { if (RowMovie(sender) is { } m) { App.Library.SetMovieCollection(m, null); Refresh(); } }
}
