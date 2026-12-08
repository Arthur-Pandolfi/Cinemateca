using System.Windows;

namespace Cinemateca;

public partial class InputWindow : Wpf.Ui.Controls.FluentWindow
{
    public string Value => Input.Text.Trim();
    public InputWindow(string title, string label, string initial)
    {
        InitializeComponent();
        Title = title; Bar.Title = title; Label.Text = label; Input.Text = initial;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }
    void Ok_Click(object sender, RoutedEventArgs e) { if (Value.Length > 0) DialogResult = true; }
}
