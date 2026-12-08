using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Cinemateca;

public static class ScrollHelper
{
    /// <summary>A roda do mouse rola a página mesmo sobre as linhas horizontais (Shift+roda rola a linha).</summary>
    public static void Attach(ScrollViewer outer)
    {
        outer.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift || IsOverHorizontalOnly(e.OriginalSource as DependencyObject, outer, out var inner) && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                if (FindInner(e.OriginalSource as DependencyObject, outer) is { } h)
                {
                    h.ScrollToHorizontalOffset(h.HorizontalOffset - e.Delta);
                    e.Handled = true;
                    return;
                }
            }
            outer.ScrollToVerticalOffset(outer.VerticalOffset - e.Delta * 0.8);
            e.Handled = true;
        };
    }

    static bool IsOverHorizontalOnly(DependencyObject? d, ScrollViewer outer, out ScrollViewer? inner) { inner = FindInner(d, outer); return inner != null; }

    static ScrollViewer? FindInner(DependencyObject? d, ScrollViewer outer)
    {
        while (d != null && d != outer)
        {
            if (d is ScrollViewer sv && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled) return sv;
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}

public static class Dialogs
{
    public static string? Ask(string title, string label, string initial = "")
    {
        var w = new InputWindow(title, label, initial) { Owner = Application.Current.MainWindow };
        return w.ShowDialog() == true ? w.Value : null;
    }

    public static async Task<bool> Confirm(string title, string text, string yes = "Sim", string no = "Cancelar")
    {
        var mb = new Wpf.Ui.Controls.MessageBox { Title = title, Content = text, PrimaryButtonText = yes, CloseButtonText = no };
        return await mb.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    public static void Info(string title, string text)
    {
        var mb = new Wpf.Ui.Controls.MessageBox { Title = title, Content = text, CloseButtonText = "OK" };
        _ = mb.ShowDialogAsync();
    }
}
