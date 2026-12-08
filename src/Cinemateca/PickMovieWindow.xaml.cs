using System.Windows;
using Cinemateca.Core;

namespace Cinemateca;

public partial class PickMovieWindow : Wpf.Ui.Controls.FluentWindow
{
    record Item(Movie M) { public string Label => M.Title + (M.Year != null ? $" ({M.Year})" : "") + (M.Unidentified ? "  — não identificado" : ""); }
    readonly List<Item> _all;
    public Movie? Selected { get; private set; }

    public PickMovieWindow(MovieCollection c)
    {
        InitializeComponent();
        _all = App.Library.GetMovies().Where(m => m.CollectionId != c.Id).OrderBy(m => m.Title).Select(m => new Item(m)).ToList();
        List.ItemsSource = _all;
    }

    void Filter_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var q = TextUtil.Normalize(Filter.Text ?? "");
        List.ItemsSource = _all.Where(i => TextUtil.Normalize(i.Label).Contains(q)).ToList();
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is Item i) { Selected = i.M; DialogResult = true; }
    }
}
