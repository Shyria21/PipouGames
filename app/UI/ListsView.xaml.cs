using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>« Mes listes » : toutes les listes, puis une liste ouverte, puis le choix de ses jeux.</summary>
public partial class ListsView : UserControl
{
    /// <summary>Un jeu à cocher. La coche est enregistrée tout de suite.</summary>
    public sealed class Choice(GameView view, GameGroup group, Action changed)
    {
        public GameView View => view;
        public bool In
        {
            get => group.Has(view.Game.Id);
            set
            {
                if (In == value) return;
                group.Put(view.Game.Id, value);
                changed();
            }
        }
    }

    /// <summary>Mêmes couleurs dans tous les designs : lisibles sur clair comme sur foncé.</summary>
    public static readonly Brush[] Colors = new[] { "#E24D8B", "#338CED", "#00A888", "#D28E05", "#9887EF", "#E76624" }.Select(c => { var b = (Brush)new BrushConverter().ConvertFromString(c)!; b.Freeze(); return b; }).ToArray();
    public static readonly string[] ColorNames = { "Rose", "Bleu", "Vert", "Jaune", "Violet", "Orange" };

    MainWindow _host = null!;
    GameGroup? _open;
    bool _picking;

    public ListsView() => InitializeComponent();

    public void Open(MainWindow host, bool keep = false)
    {
        _host = host;
        if (!keep) (_open, _picking) = (null, false);
        Refresh();
    }

    /// <summary>Remonte d'un cran. Faux s'il n'y a rien à fermer.</summary>
    public bool Back()
    {
        if (_picking) StopPicking();
        else if (_open is not null) _open = null;
        else return false;
        Refresh();
        return true;
    }

    List<GameView> GamesOf(GameGroup group) => _host.Library.Data.Games.Where(g => g.Shown && group.Has(g.Id))
        .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(_host.ViewOf).ToList();

    static string Count(int games) => games == 0 ? "Aucun jeu" : games == 1 ? "1 jeu" : $"{games} jeux";

    public void Refresh()
    {
        var groups = GameGroup.Visible(_host.Library.Data);
        if (_open is not null && !groups.Contains(_open)) (_open, _picking) = (null, false); // supprimée depuis un autre PC
        AllPanel.Visibility = _open is null ? Visibility.Visible : Visibility.Collapsed;
        OnePanel.Visibility = _open is null ? Visibility.Collapsed : Visibility.Visible;
        if (_open is null)
        {
            Cards.Children.Clear();
            foreach (var group in groups)
            {
                var inside = GamesOf(group);
                // Les jeux les plus joués d'abord : ce sont les plus reconnaissables
                Cards.Children.Add(Card(group.Name, Colors[group.Color], inside.Count, inside.OrderByDescending(v => v.Game.TotalMinutes), () => { _open = group; Refresh(); }));
            }
            var wishes = Wish.Kept(_host.Library.Data);
            if (wishes.Count > 0) Cards.Children.Add(Card("Mes envies", Colors[3], wishes.Count, wishes.Select(_host.SuggestionOf), _host.OpenWishes));
            HintText.Visibility = groups.Count < 3 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        var games = GamesOf(_open);
        OneDot.Fill = Colors[_open.Color];
        OneName.Text = _open.Name;
        OneCount.Text = Count(games.Count);
        EditButton.Visibility = _open.IsFavorites || _picking ? Visibility.Collapsed : Visibility.Visible;
        PickButton.Content = _picking ? "Terminer" : "Choisir les jeux";
        PickPanel.Visibility = _picking ? Visibility.Visible : Visibility.Collapsed;
        CoversScroll.Visibility = _picking ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Visibility = !_picking && games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_picking) return;
        Covers.Children.Clear();
        foreach (var view in games) Covers.Children.Add(Cover(view));
    }

    Button Card(string name, Brush color, int games, IEnumerable<object> views, Action open)
    {
        var covers = new UniformGrid { Columns = 4, Margin = new Thickness(-4, 14, -4, 0) };
        foreach (var view in views.Take(4))
            covers.Children.Add(new Viewbox { Margin = new Thickness(4, 0, 4, 0), Child = new ContentControl { Content = view, ContentTemplate = (DataTemplate)FindResource("SmallCover"), Width = 80, Height = 120, Focusable = false } });
        while (covers.Children.Count < 4)
        {
            var empty = new Border { Width = 80, Height = 120, CornerRadius = new CornerRadius(8) };
            empty.SetResourceReference(Border.BackgroundProperty, "Fill");
            covers.Children.Add(new Viewbox { Margin = new Thickness(4, 0, 4, 0), Child = empty, Opacity = 0.6 });
        }
        var count = new TextBlock { Text = Count(games), FontSize = 15, Margin = new Thickness(0, 3, 0, 0) };
        count.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
        var card = new Button
        {
            Style = (Style)FindResource("CardButton"), Margin = new Thickness(8, 0, 8, 16),
            Content = new StackPanel
            {
                Children =
                {
                    new DockPanel
                    {
                        Children =
                        {
                            new Ellipse { Width = 14, Height = 14, Fill = color, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 19, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                    count, covers,
                },
            },
        };
        AutomationProperties.SetName(card, $"{name}, {count.Text}");
        card.Click += (_, _) => open();
        return card;
    }

    Button Cover(GameView view)
    {
        var tile = new Button
        {
            Style = (Style)FindResource("CoverButton"), ToolTip = "Ouvrir la fiche de " + view.Name, Margin = new Thickness(0, 0, 8, 12),
            Content = new StackPanel
            {
                Width = 150,
                Children =
                {
                    new ContentControl { Content = view, ContentTemplate = (DataTemplate)FindResource("SmallCover"), Width = 150, Height = 225, Focusable = false },
                    new TextBlock { Text = view.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 0) },
                },
            },
        };
        AutomationProperties.SetName(tile, view.Name);
        tile.Click += (_, _) => _host.OpenSheet(view);
        return tile;
    }

    void OnNew(object sender, RoutedEventArgs e)
    {
        if (_host.NewList() is not { } group) return;
        _open = group;
        StartPicking();
    }

    void OnBack(object sender, RoutedEventArgs e) => Back();

    void OnEdit(object sender, RoutedEventArgs e)
    {
        if (_open is not { } group) return;
        var dialog = new ListWindow(group) { Owner = _host };
        if (dialog.ShowDialog() != true) return;
        if (dialog.DeleteAsked) group.Delete();
        else group.Edit(dialog.ListName, dialog.ListColor);
        _host.SaveNow();
        Refresh();
    }

    void OnPick(object sender, RoutedEventArgs e)
    {
        if (!_picking) StartPicking();
        else
        {
            StopPicking();
            Refresh();
        }
    }

    public void StartPicking()
    {
        _picking = true;
        PickSearch.Text = "";
        FillPick();
        Refresh();
        PickSearch.Focus();
    }

    void StopPicking()
    {
        _picking = false;
        PickList.ItemsSource = null;
    }

    void OnPickSearch(object sender, TextChangedEventArgs e) { if (_picking) FillPick(); }

    void FillPick()
    {
        if (_open is not { } group) return;
        var query = MainWindow.Plain(PickSearch.Text.Trim());
        PickList.ItemsSource = _host.Library.Data.Games.Where(g => g.Shown && MainWindow.Plain(g.Name).Contains(query))
            .OrderByDescending(g => group.Has(g.Id)).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new Choice(_host.ViewOf(g), group, () => { _host.SaveNow(); Refresh(); })).ToList();
    }

    void OnSize(object sender, SizeChangedEventArgs e) => Cards.Columns = Math.Max(1, (int)(ActualWidth / 360));
}
