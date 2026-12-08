using System.Windows;
using Cinemateca.Core;

namespace Cinemateca;

public partial class EditMovieWindow : Wpf.Ui.Controls.FluentWindow
{
    record Choice(string Name, MovieCollection? Col, int Kind); // 0 = auto, 1 = nenhuma, 2 = coleção, 3 = nova
    readonly Movie _m;

    public EditMovieWindow(Movie m)
    {
        InitializeComponent();
        _m = m;
        FileText.Text = m.FilePath;
        TitleBox.Text = m.Unidentified ? "" : m.Title;
        YearBox.Text = m.Year?.ToString() ?? "";
        SynopsisBox.Text = m.Synopsis ?? "";
        var choices = new List<Choice> { new("Automático", null, 0), new("Nenhuma (filme avulso)", null, 1) };
        choices.AddRange(App.Library.GetCollections().OrderBy(c => c.Name).Select(c => new Choice(c.Name, c, 2)));
        choices.Add(new("+ Nova coleção...", null, 3));
        CollectionBox.ItemsSource = choices;
        CollectionBox.SelectedItem = !m.UserSetCollection ? choices[0]
            : m.CollectionId == null ? choices[1]
            : choices.FirstOrDefault(c => c.Col?.Id == m.CollectionId) ?? choices[0];
        Loaded += (_, _) => TitleBox.Focus();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (title.Length == 0) { TitleBox.Focus(); return; }
        int? year = int.TryParse(YearBox.Text.Trim(), out var y) && y > 1800 && y < 2200 ? y : null;
        var ch = (Choice?)CollectionBox.SelectedItem;
        MovieCollection? target = null;
        if (ch?.Kind == 3)
        {
            var name = Dialogs.Ask("Nova coleção", "Nome da coleção:", title);
            if (name == null) return;
            target = App.Library.CreateCollection(name);
        }
        bool changedInfo = title != _m.Title || year != _m.Year || (SynopsisBox.Text.Trim() != (_m.Synopsis ?? "")) || _m.Unidentified;
        if (changedInfo) App.Library.UpdateMovieInfo(_m, title, year, SynopsisBox.Text);
        switch (ch?.Kind)
        {
            case 0: if (_m.UserSetCollection) App.Library.ResetMovieCollection(_m); break;
            case 1: App.Library.SetMovieCollection(_m, null); break;
            case 2: if (_m.CollectionId != ch.Col!.Id || !_m.UserSetCollection) App.Library.SetMovieCollection(_m, ch.Col); break;
            case 3: App.Library.SetMovieCollection(_m, target); break;
        }
        DialogResult = true;
    }
}
