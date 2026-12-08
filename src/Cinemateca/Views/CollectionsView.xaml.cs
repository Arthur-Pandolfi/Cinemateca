using System.Windows;
using System.Windows.Controls;

namespace Cinemateca.Views;

public partial class CollectionsView : UserControl, IRefreshable
{
    public CollectionsView() { InitializeComponent(); ScrollHelper.Attach(Scroller); Refresh(); }

    public void Refresh()
    {
        var cols = App.Library.GetCollections().OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        List.ItemsSource = cols;
        Sub.Text = cols.Count == 1 ? "1 coleção" : $"{cols.Count} coleções";
        Empty.Visibility = cols.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void New_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Ask("Nova coleção", "Nome da coleção:");
        if (name == null) return;
        var c = App.Library.CreateCollection(name);
        App.Shell.OpenCollection(c);
    }
}
