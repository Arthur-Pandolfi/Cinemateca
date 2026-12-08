using System.Windows;
using System.Windows.Controls;
using Cinemateca.Core;

namespace Cinemateca.Views;

public partial class MovieDetailsView : UserControl, IRefreshable
{
    readonly Movie _m;
    MovieCollection? _col;

    public MovieDetailsView(Movie m)
    {
        InitializeComponent();
        _m = m;
        ScrollHelper.Attach(Scroller);
        for (int i = 1; i <= 5; i++)
        {
            int n = i;
            var star = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Star24, FontSize = 24, Margin = new Thickness(0, 0, 2, 0),
                Cursor = System.Windows.Input.Cursors.Hand, ToolTip = n == 1 ? "1 estrela" : $"{n} estrelas" };
            star.MouseEnter += (_, _) => PaintStars(n);
            star.MouseLeftButtonUp += async (_, _) =>
            {
                var cur = (App.Library.FindById(_m.Id) ?? _m).Rating;
                int value = cur == n ? 0 : n; // clicar na mesma estrela tira a nota
                PaintStars(value);
                RatingNote.Text = "";
                var err = await App.Library.SetRating(App.Library.FindById(_m.Id) ?? _m, value);
                RatingNote.Text = err == null ? "" : "Salva só no app: " + err;
            };
            Stars.Children.Add(star);
        }
        Refresh();
    }

    public void Refresh()
    {
        var m = App.Library.FindById(_m.Id) ?? _m;
        TitleText.Text = m.Title;
        PosterTitle.Text = m.Title;
        OriginalText.Text = m.OriginalTitle != null && m.OriginalTitle != m.Title ? m.OriginalTitle : "";
        OriginalText.Visibility = OriginalText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var info = m.InfoLine;
        if (!string.IsNullOrEmpty(m.AudioCodec)) info += $"  •  Áudio {m.AudioCodec}";
        InfoText.Text = info;
        PaintStars(m.Rating);
        Poster.ImageSource = ImageConverter.Load(m.DisplayImage, 500);
        Backdrop.Source = ImageConverter.Load(m.WideImage, 800);
        SynopsisText.Text = string.IsNullOrWhiteSpace(m.Synopsis) ? "Sem sinopse disponível." : m.Synopsis;
        SynopsisText.Foreground = string.IsNullOrWhiteSpace(m.Synopsis) ? (System.Windows.Media.Brush)FindResource("FaintText") : System.Windows.Media.Brushes.White;
        UnknownBar.IsOpen = m.Unidentified;
        UnknownBar.Visibility = m.Unidentified ? Visibility.Visible : Visibility.Collapsed;
        FileText.Text = $"{m.FilePath}";
        ReviewBar.IsOpen = m.NeedsReview && !m.Unidentified;
        ReviewBar.Visibility = ReviewBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        IdentifyButton.Appearance = m.Unidentified || m.NeedsReview ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        SourceText.Text = m.IdentifyMethod switch
        {
            "manual" => "Identificado por você (TMDB)",
            "tmdb" or "tmdb-id" => "Identificado automaticamente (TMDB)",
            "ia+tmdb" or "ia-escolha" => "Identificado automaticamente com ajuda da IA (TMDB)",
            _ => ""
        };
        SourceText.Visibility = SourceText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Content = m.CanResume ? m.ResumeText : (m.Watched ? "Assistir de novo" : "Assistir");
        RestartButton.Visibility = m.CanResume ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = m.Progress;
        Progress.Visibility = m.CanResume ? Visibility.Visible : Visibility.Collapsed;

        _col = App.Library.CollectionOf(m);
        CollectionLink.Visibility = _col != null ? Visibility.Visible : Visibility.Collapsed;
        if (_col != null)
        {
            int idx = _col.Movies.FindIndex(x => x.Id == m.Id) + 1;
            CollectionText.Text = $"{_col.Name}  •  {idx}º de {_col.Movies.Count}";
            var others = _col.Movies.Where(x => x.Id != m.Id).ToList();
            MoreList.ItemsSource = others;
            MoreTitle.Text = $"Mais de {_col.Name}";
            MoreSection.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else MoreSection.Visibility = Visibility.Collapsed;
    }

    void PaintStars(int n)
    {
        for (int i = 0; i < Stars.Children.Count; i++)
        {
            var s = (Wpf.Ui.Controls.SymbolIcon)Stars.Children[i];
            s.Filled = i < n;
            s.Foreground = i < n ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xC1, 0x07)) : (System.Windows.Media.Brush)FindResource("FaintText");
        }
    }

    void Stars_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => PaintStars((App.Library.FindById(_m.Id) ?? _m).Rating);

    void Play_Click(object sender, RoutedEventArgs e) => App.PlayMovie(_m, _m.CanResume ? _m.PositionSeconds : 0);
    void Restart_Click(object sender, RoutedEventArgs e) => App.PlayMovie(_m, 0);
    void Edit_Click(object sender, RoutedEventArgs e) { App.EditMovie(_m); Refresh(); }
    void Identify_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new IdentifyWindow(_m) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        Refresh();
    }
    void Cover_Click(object sender, RoutedEventArgs e) { App.ChangeMovieCover(_m); Refresh(); }
    void Folder_Click(object sender, RoutedEventArgs e) => App.ShowInFolder(_m.FilePath);
    void Collection_Click(object sender, RoutedEventArgs e) { if (_col != null) App.Shell.OpenCollection(_col); }
    async void Reanalyze_Click(object sender, RoutedEventArgs e) { await App.Library.Reanalyze(_m); Refresh(); }
}
