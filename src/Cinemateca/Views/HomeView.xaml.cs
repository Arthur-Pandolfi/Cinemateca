using System.Windows;
using System.Windows.Controls;
using Cinemateca.Core;

namespace Cinemateca.Views;

public partial class HomeView : UserControl, IRefreshable
{
    Movie? _hero;

    public HomeView()
    {
        InitializeComponent();
        ScrollHelper.Attach(Scroller);
        Refresh();
    }

    public void Refresh()
    {
        var lib = App.Library;
        var movies = lib.GetMovies();
        var cols = lib.GetCollections();
        bool empty = movies.Count == 0;
        Welcome.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            WelcomeText.Text = lib.Settings.LibraryFolders.Count == 0
                ? "Escolha a pasta onde estão seus filmes. O app vai encontrar os vídeos (inclusive em subpastas), identificar os títulos e montar as coleções sozinho."
                : (lib.PendingCount > 0 ? "Analisando seus vídeos..." : "Nenhum vídeo encontrado nas pastas escolhidas ainda. Adicione outra pasta ou baixe vídeos na aba Baixar.");
            return;
        }

        var resume = movies.Where(m => m.CanResume).OrderByDescending(m => m.LastPlayed).ToList();
        ResumeList.ItemsSource = resume;
        ResumeSection.Visibility = resume.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var orderedCols = cols.OrderByDescending(c => c.Movies.Select(m => m.LastPlayed ?? DateTime.MinValue).DefaultIfEmpty().Max())
                              .ThenBy(c => c.Name).ToList();
        CollectionsList.ItemsSource = orderedCols;
        CollectionsSection.Visibility = cols.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var recent = movies.OrderByDescending(m => m.AddedAt).Take(20).ToList();
        RecentList.ItemsSource = recent;

        var all = movies.Where(m => !m.Unidentified).OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        AllList.ItemsSource = all;
        AllTitle.Text = $"Todos os filmes ({all.Count})";

        // destaque: último assistido em andamento, ou um filme com imagem
        _hero = resume.FirstOrDefault() ?? movies.Where(m => !m.Unidentified && m.WideImage != null).OrderByDescending(m => m.AddedAt).FirstOrDefault() ?? movies.First();
        HeroKicker.Text = _hero.CanResume ? "CONTINUE DE ONDE PAROU" : "ADICIONADO RECENTEMENTE";
        HeroTitle.Text = _hero.Title;
        HeroInfo.Text = _hero.InfoLine;
        HeroSynopsis.Text = _hero.Synopsis ?? (lib.CollectionOf(_hero) is { } c ? $"Parte da coleção {c.Name}" : "");
        HeroImage.ImageSource = ImageConverter.Load(_hero.WideImage, 1200);
        HeroPlay.Content = _hero.CanResume ? _hero.ResumeText : "Assistir";
    }

    void HeroPlay_Click(object sender, RoutedEventArgs e) { if (_hero != null) App.PlayMovie(_hero, _hero.CanResume ? _hero.PositionSeconds : 0); }
    void HeroDetails_Click(object sender, RoutedEventArgs e) { if (_hero != null) App.Shell.OpenMovie(_hero); }
    void AllCollections_Click(object sender, RoutedEventArgs e) => App.Shell.SelectNav("collections");
    void Downloads_Click(object sender, RoutedEventArgs e) => App.Shell.SelectNav("downloads");

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Escolha a pasta com seus filmes", Multiselect = true };
        if (dlg.ShowDialog() == true)
        {
            foreach (var f in dlg.FolderNames) App.Library.AddFolder(f);
            Refresh();
        }
    }
}
