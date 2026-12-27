using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Les pages : bibliothèque, listes, journal, découvrir, et la fiche d'un jeu par-dessus.</summary>
public partial class MainWindow
{
    enum Page { Library, Lists, Journal, Discover, Sheet }

    Page _page = Page.Library;
    Page _behind = Page.Library; // d'où l'on a ouvert la fiche

    bool OnLibrary => _page == Page.Library;

    public Library Library => _library;

    void OnNav(object sender, RoutedEventArgs e) => GoTo(sender == NavLists ? Page.Lists : sender == NavJournal ? Page.Journal : sender == NavDiscover ? Page.Discover : Page.Library);

    void GoTo(Page page, bool keep = false)
    {
        if (_page == Page.Sheet) SheetPanel.SaveNote();
        _page = page;
        if (page == Page.Lists) ListsPanel.Open(this, keep);
        else if (page == Page.Journal && !keep) JournalPanel.Open(this);
        else if (page == Page.Journal) JournalPanel.Refresh();
        else if (page == Page.Discover) DiscoverPanel.Open(this, keep);
        ShowPage();
    }

    public void OpenSheet(GameView view)
    {
        if (_page != Page.Sheet) _behind = _page;
        SheetPanel.Open(this, view);
        GoTo(Page.Sheet);
        SheetPanel.BackButton.Focus();
    }

    public void CloseSheet() => GoTo(_behind, keep: true);

    void ShowPage()
    {
        var shown = _page == Page.Sheet ? _behind : _page;
        (shown == Page.Lists ? NavLists : shown == Page.Journal ? NavJournal : shown == Page.Discover ? NavDiscover : NavLibrary).IsChecked = true;
        ListsPanel.Visibility = If(_page == Page.Lists);
        JournalPanel.Visibility = If(_page == Page.Journal);
        DiscoverPanel.Visibility = If(_page == Page.Discover);
        SheetPanel.Visibility = If(_page == Page.Sheet);
        HeroArt.Visibility = HeroFront.Visibility = Games.Visibility = If(OnLibrary);
        Arrange();
    }

    /// <summary>Après un changement venu d'ailleurs : autre PC, partie en cours, design.</summary>
    void RefreshPage()
    {
        if (_page == Page.Lists) ListsPanel.Refresh();
        else if (_page == Page.Journal) JournalPanel.Refresh();
        else if (_page == Page.Discover) DiscoverPanel.Refresh();
        else if (_page == Page.Sheet) SheetPanel.Refresh();
    }

    /// <summary>Échap ferme la fiche, ou remonte d'un cran dans les listes.</summary>
    bool Back()
    {
        if (_page == Page.Sheet) CloseSheet();
        else return _page == Page.Lists && ListsPanel.Back() || _page == Page.Discover && DiscoverPanel.Back();
        return true;
    }

    public SuggestionView SuggestionOf(Suggestion s) => DiscoverPanel.ViewOf(this, s);

    public void OpenWishes()
    {
        GoTo(Page.Discover);
        DiscoverPanel.ShowWishes();
    }

    /// <summary>La page d'un jeu dans le magasin : dans Steam s'il est installé, sinon sur Internet. Rien ne s'achète d'ici.</summary>
    public void OpenStore(int app)
    {
        using var steam = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"steam\shell\open\command");
        Open(steam is null ? $"https://store.steampowered.com/app/{app}/" : $"steam://store/{app}", null, Sources.Steam);
    }

    // ---------- Avis et listes ----------

    public void SetProgress(GameView view, string? status)
    {
        view.Game.SetProgress(status);
        view.Refresh();
        TrySave();
        Rebuild();
    }

    public void SetRating(GameView view, int stars)
    {
        view.Game.SetRating(stars);
        TrySave();
        UpdateInfo();
        RefreshPage();
    }

    /// <summary>Demande un nom et une couleur. Null si l'utilisateur renonce.</summary>
    public GameGroup? NewList()
    {
        var used = GameGroup.Visible(_library.Data);
        var dialog = new ListWindow(null, used.Count % GameGroup.Colors) { Owner = this };
        if (dialog.ShowDialog() != true) return null;
        var group = GameGroup.Create(_library.Data, dialog.ListName, dialog.ListColor);
        TrySave();
        return group;
    }

    void OnState(object sender, RoutedEventArgs e)
    {
        if (_current is not { } view) return;
        var menu = OpenMenu(StateButton, Progress.All.Select(p => (p.Label, (Action)(() => SetProgress(view, view.Game.Progress == p.Key ? null : p.Key)))));
        for (var i = 0; i < Progress.All.Length; i++) ((MenuItem)menu.Items[i]).IsChecked = Progress.All[i].Key == view.Game.Progress;
    }

    void OnSheet(object sender, RoutedEventArgs e) { if (_current is not null) OpenSheet(_current); }

    // ---------- Textes communs à la bibliothèque et à la fiche ----------

    public static string Describe(Game g) =>
        $"{(g.Source == Sources.Manual ? "Autre jeu" : g.Source)}, {GameView.FormatTime(g.TotalMinutes)} de jeu, {GameView.FormatLast(g.LastPlayed)}" + (g.Installed ? "" : ", non installé");

    public static string PlayLabel(GameView view) => view.Running ? "En jeu"
        : view.Game.Installed ? Candy ? "On joue !" : "Jouer"
        : view.Game.Source == Sources.Manual ? "Retrouver le jeu"
        : view.Game.InstallUri is not null ? "Installer" : "Ouvrir " + view.Game.Source;

    public async Task<ImageSource?> HeroAsync(GameView view)
    {
        if (_images.Find(view.Game, ImageKind.Hero) is null) await Task.Run(() => _images.EnsureAsync(view.Game));
        return await Task.Run(() => ImageService.Load(_images.Find(view.Game, ImageKind.Hero), 0, false));
    }

    /// <summary>Les images presque carrées ont leur sujet en haut : on garde le haut plutôt que le milieu.</summary>
    public static AlignmentY HeroAlignment(ImageSource? hero) => hero is not null && hero.Width / hero.Height < 2.2 ? AlignmentY.Top : AlignmentY.Center;
}
