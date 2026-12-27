using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>« Découvrir » : des jeux que l'utilisateur n'a pas, et « On joue à quoi ? » qui en tire un au hasard.</summary>
public partial class DiscoverView : UserControl
{
    const double CardStep = 170;
    static readonly double ScrollBar = SystemParameters.VerticalScrollBarWidth + 1;

    readonly Dictionary<int, SuggestionView> _views = new();
    readonly Random _random = new();

    MainWindow _host = null!;
    Discover _discover = null!;
    SuggestionView? _feature;
    string? _all; // rangée ouverte en entier
    bool _loading, _failed;
    int _columns;
    double _cover = 150; // largeur d'une jaquette, ajustée pour que la rangée remplisse la page

    // On joue à quoi ?
    static readonly string[] MineFilters = { "Installés", "Pas terminés", "Pas joués depuis longtemps", "Jamais lancés" };
    static readonly string[] NewFilters = { "Comme ce que je joue", "Nouveautés", "Bientôt", "Gratuits" };
    readonly HashSet<string> _mineOn = new() { MineFilters[0], MineFilters[1] };
    string _newOn = NewFilters[0];
    bool _picking, _new;
    List<object> _drawn = new(); // GameView ou SuggestionView, dans un ordre tiré au hasard
    int _at;

    public DiscoverView() => InitializeComponent();

    public void Open(MainWindow host, bool keep = false)
    {
        Attach(host);
        if (!keep)
        {
            (_picking, _all, _feature) = (false, null, null);
            HomeScroll.ScrollToTop();
        }
        Refresh();
        if (_discover.IsOld && !keep) _ = LoadAsync();
    }

    void Attach(MainWindow host)
    {
        _host = host;
        _discover ??= new Discover(host.Library.Folder);
    }

    public SuggestionView ViewOf(MainWindow host, Suggestion s)
    {
        Attach(host);
        return ViewOf(s);
    }

    /// <summary>Ouvre directement toutes les envies, depuis « Mes listes ».</summary>
    public void ShowWishes()
    {
        (_all, _feature) = (WishRow, null);
        Refresh();
    }

    /// <summary>Remonte d'un cran. Faux s'il n'y a rien à fermer.</summary>
    public bool Back()
    {
        if (_picking) _picking = false;
        else if (_all is not null) _all = null;
        else return false;
        HomeScroll.ScrollToTop();
        Refresh();
        return true;
    }

    // ---------- Chargement ----------

    async Task LoadAsync()
    {
        if (_loading) return;
        (_loading, _failed) = (true, false);
        Refresh();
        try
        {
            var data = _host.Library.Data;
            var liked = Discover.Favorites(data);
            var owned = new Owned(data);
            await Task.Run(() => _discover.RefreshAsync(liked, owned));
            var kept = Wish.Kept(data);
            await Task.Run(() => _discover.Tidy(kept));
            _views.Clear();
            // Le jeu regardé reste à l'écran s'il est toujours proposé
            _feature = _feature is null ? null : Everything().FirstOrDefault(v => v.Game.App == _feature.Game.App);
            if (_picking && _new) Draw();
        }
        catch (Exception e)
        {
            // Sans Internet, les dernières suggestions restent affichées
            if (e is not (HttpRequestException or OperationCanceledException)) App.Log(e);
            _failed = true;
        }
        finally { _loading = false; }
        if (IsVisible) Refresh();
    }

    void OnRetry(object sender, RoutedEventArgs e) => _ = LoadAsync();

    SuggestionView ViewOf(Suggestion s)
    {
        if (!_views.TryGetValue(s.App, out var view)) _views[s.App] = view = new SuggestionView(s, _discover);
        return view;
    }

    /// <summary>Retire les jeux arrivés depuis dans la bibliothèque, et ceux que l'utilisateur a écartés.</summary>
    List<SuggestionView> Still(IEnumerable<Suggestion> list)
    {
        var data = _host.Library.Data;
        var owned = new Owned(data);
        return list.Where(s => !owned.Has(s.App, s.Name) && Wish.Of(data, s.App) is not { Refused: true }).Select(ViewOf).ToList();
    }

    const string WishRow = "Mes envies";

    List<(string Title, string About, List<SuggestionView> Games)> AllRows()
    {
        var d = _discover.Data;
        return new()
        {
            ("Nouveautés pour toi", "Sorties ces 6 derniers mois, que tu n’as pas", Still(d.Fresh)),
            ("Bientôt", "Pas encore sortis, dans ton style", Still(d.Soon)),
            ("Dans ton style", "Des jeux très bien notés, proches de ceux que tu joues", Still(d.Similar)),
            ("Gratuits", "Rien à payer pour commencer", Still(d.Free)),
            (WishRow, "Gardés pour plus tard", Wish.Kept(_host.Library.Data).Select(ViewOf).ToList()),
        };
    }

    IEnumerable<SuggestionView> Everything() => AllRows().SelectMany(r => r.Games);

    // ---------- Suggestions ----------

    public void Refresh()
    {
        HomePanel.Visibility = _picking ? Visibility.Collapsed : Visibility.Visible;
        PickPanel.Visibility = _picking ? Visibility.Visible : Visibility.Collapsed;
        if (_picking)
        {
            ShowPick();
            return;
        }

        var rows = AllRows().Where(r => r.Games.Count > 0).ToList();
        if (_all is not null && rows.All(r => r.Title != _all)) _all = null;
        HomeScroll.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WaitPanel.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        WaitText.Text = _loading ? "Je cherche des jeux qui te plairont…"
            : _failed ? "Steam ne répond pas. Vérifie ta connexion Internet, puis réessaie." : "Aucune suggestion pour l’instant.";
        RetryButton.Visibility = _loading ? Visibility.Collapsed : Visibility.Visible;
        var refused = _host.Library.Data.Wishes.Count(w => w.Value.Refused);
        RestoreButton.Visibility = refused > 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.Content = refused == 1 ? "Remettre le jeu écarté" : $"Remettre les {refused} jeux écartés";
        if (rows.Count == 0) return;

        Measure();
        Rows.Children.Clear();
        foreach (var (title, about, games) in rows)
        {
            if (_all is not null && title != _all) continue;
            Rows.Children.Add(Heading(title, about, games.Count > _columns));
            var panel = new WrapPanel { Margin = new Thickness(-6, 0, -14, 0) };
            foreach (var view in _all is null ? games.Take(_columns) : games) panel.Children.Add(Card(view));
            Rows.Children.Add(panel);
        }

        var shown = (_all is null ? rows[0] : rows.First(r => r.Title == _all)).Games;
        if (_feature is null || !Everything().Contains(_feature)) _feature = shown[0];
        ShowFeature();
    }

    /// <returns>Vrai si la taille des jaquettes a changé.</returns>
    bool Measure()
    {
        var width = Math.Max(ActualWidth - ScrollBar, 2 * CardStep) + 20;
        var before = (_columns, _cover);
        _columns = (int)(width / CardStep);
        _cover = Math.Floor(width / _columns) - 20;
        return before != (_columns, _cover);
    }

    FrameworkElement Heading(string title, string about, bool more)
    {
        var name = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "TitleFont");
        var info = new TextBlock { Text = about, Margin = new Thickness(14, 3, 12, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        info.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
        var line = new DockPanel { Margin = new Thickness(0, 22, 0, 8), MinHeight = 40 };
        if (_all is not null || more)
        {
            var button = new Button { Style = (Style)FindResource("SoftButton"), Content = _all is null ? "Tout voir" : "Retour", MinHeight = 40, Padding = new Thickness(16, 0, 16, 0) };
            AutomationProperties.SetName(button, _all is null ? "Tout voir : " + title : "Retour à toutes les suggestions");
            button.Click += (_, _) =>
            {
                (_all, _feature) = (_all is null ? title : null, null);
                HomeScroll.ScrollToTop();
                Refresh();
            };
            DockPanel.SetDock(button, Dock.Right);
            line.Children.Add(button);
        }
        line.Children.Add(name);
        line.Children.Add(info);
        return line;
    }

    Button Card(SuggestionView view)
    {
        var label = new TextBlock { Text = view.Label, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 1, 2, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
        var card = new Button
        {
            Style = (Style)FindResource("CoverButton"), ToolTip = view.Name, Margin = new Thickness(0, 0, 8, 6),
            Content = new StackPanel
            {
                Width = _cover,
                Children =
                {
                    new ContentControl { Content = view, ContentTemplate = (DataTemplate)FindResource("SmallCover"), Width = _cover, Height = Math.Round(_cover * 1.5), Focusable = false },
                    new TextBlock { Text = view.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 0) },
                    label,
                },
            },
        };
        AutomationProperties.SetName(card, $"{view.Name}, {view.Label}");
        card.Click += (_, _) =>
        {
            _feature = view;
            ShowFeature();
            HomeScroll.ScrollToTop();
        };
        return card;
    }

    async void ShowFeature()
    {
        if (_feature is not { } view) return;
        LightenFeature();
        FeatureWhy.Text = view.Because;
        FeatureWhy.Visibility = view.Because.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FeatureName.Text = view.Name;
        FeatureAbout.Text = view.About;
        FeatureKeep.Content = KeepLabel(view);
        if (Feature.Tag == view) return;
        Feature.Tag = view;
        FeatureImage.ImageSource = null;
        try
        {
            var hero = await view.HeroAsync();
            if (_feature != view) return;
            FeatureImage.ImageSource = hero;
            FeatureImage.AlignmentY = MainWindow.HeroAlignment(hero);
            if (hero is null) Feature.Tag = null; // sans Internet : on réessaiera
        }
        catch (Exception e) { App.Log(e); }
    }

    /// <summary>Jour : le bouton noir se perdrait sur le fond sombre de l'image, il devient blanc.</summary>
    void LightenFeature()
    {
        var light = Design.Current.Key == Design.Day;
        foreach (var (role, brush) in new[] { ("Accent", Brushes.White), ("AccentHover", Brushes.Gainsboro), ("OnAccent", Brushes.Black), ("Fill", Dark), ("FillHover", DarkHover), ("Ink", Brushes.White) })
            if (light) Feature.Resources[role] = brush;
            else Feature.Resources.Remove(role);
    }

    static readonly SolidColorBrush Dark = Shade(0x33), DarkHover = Shade(0x4A);

    static SolidColorBrush Shade(byte gray)
    {
        var brush = new SolidColorBrush(Color.FromRgb(gray, gray, gray));
        brush.Freeze();
        return brush;
    }

    // ---------- Choix ----------

    bool IsKept(SuggestionView view) => Wish.Of(_host.Library.Data, view.Game.App) is { Keep: true };
    string KeepLabel(SuggestionView view) => IsKept(view) ? "Retirer des envies" : "Garder pour plus tard";

    void Keep(SuggestionView view)
    {
        var keep = !IsKept(view);
        Wish.Set(_host.Library.Data, view.Game, keep, refused: false);
        _host.SaveNow();
        _host.Say(keep ? $"{view.Name} est dans tes envies" : $"{view.Name} n’est plus dans tes envies");
        Refresh();
    }

    void OnStore(object sender, RoutedEventArgs e) { if (_feature is not null) _host.OpenStore(_feature.Game.App); }
    void OnKeep(object sender, RoutedEventArgs e) { if (_feature is not null) Keep(_feature); }

    void OnRefuse(object sender, RoutedEventArgs e)
    {
        if (_feature is not { } view) return;
        // Le suivant de la même rangée prend sa place
        var row = AllRows().Where(r => _all is null || r.Title == _all).Select(r => r.Games).FirstOrDefault(g => g.Contains(view));
        var next = row is null ? null : row.SkipWhile(v => v != view).Skip(1).FirstOrDefault() ?? row.FirstOrDefault(v => v != view);
        Wish.Set(_host.Library.Data, view.Game, keep: false, refused: true);
        _host.SaveNow();
        _host.Say($"{view.Name} ne te sera plus proposé");
        _feature = next;
        Refresh();
    }

    void OnRestore(object sender, RoutedEventArgs e)
    {
        foreach (var wish in _host.Library.Data.Wishes.Values.Where(w => w.Refused)) (wish.Refused, wish.At) = (false, DateTime.UtcNow);
        _host.SaveNow();
        Refresh();
    }

    void OnSize(object sender, SizeChangedEventArgs e)
    {
        if (_host is not null && !_picking && Measure()) Refresh();
    }

    // ---------- On joue à quoi ? ----------

    void OnPick(object sender, RoutedEventArgs e)
    {
        (_picking, _new) = (true, false);
        Draw();
        Refresh();
        PickAgain.Focus();
    }

    void OnBack(object sender, RoutedEventArgs e) => Back();

    void OnKind(object sender, RoutedEventArgs e)
    {
        _new = sender == KindNew;
        Draw();
        Refresh();
    }

    /// <summary>Mélange les jeux qui correspondent aux filtres.</summary>
    void Draw()
    {
        _at = 0;
        if (_new)
        {
            var d = _discover.Data;
            _drawn = Still(_newOn == NewFilters[1] ? d.Fresh : _newOn == NewFilters[2] ? d.Soon : _newOn == NewFilters[3] ? d.Free : d.Fresh.Take(20).Concat(d.Similar)).Cast<object>().ToList();
        }
        else
        {
            bool long_ = _mineOn.Contains(MineFilters[2]), never = _mineOn.Contains(MineFilters[3]);
            _drawn = _host.Library.Data.Games.Where(g => g.Shown
                && (!_mineOn.Contains(MineFilters[0]) || g.Installed)
                && (!_mineOn.Contains(MineFilters[1]) || g.Progress is not (Progress.Finished or Progress.Dropped))
                && (!long_ && !never || long_ && g.LastPlayed < DateTime.Now.AddDays(-60) || never && g.LastPlayed is null && g.TotalMinutes == 0))
                .Select(g => (object)_host.ViewOf(g)).ToList();
        }
        for (var i = _drawn.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (_drawn[i], _drawn[j]) = (_drawn[j], _drawn[i]);
        }
    }

    void ShowPick()
    {
        (_new ? KindNew : KindMine).IsChecked = true;
        var wanted = _new ? NewFilters : MineFilters;
        if (!Filters.Children.OfType<CheckBox>().Select(c => (string)c.Content).SequenceEqual(wanted))
        {
            Filters.Children.Clear();
            foreach (var label in wanted)
            {
                var pill = new CheckBox { Style = (Style)FindResource("ChoicePill"), Content = label, Margin = new Thickness(4, 0, 4, 6) };
                pill.Click += (_, _) =>
                {
                    if (_new) _newOn = label;
                    else if (!_mineOn.Remove(label)) _mineOn.Add(label);
                    Draw();
                    Refresh();
                };
                Filters.Children.Add(pill);
            }
        }
        foreach (var pill in Filters.Children.OfType<CheckBox>()) pill.IsChecked = _new ? (string)pill.Content == _newOn : _mineOn.Contains((string)pill.Content);

        // Un jeu a pu être retiré ou acheté entre-temps
        var chosen = _drawn.ElementAtOrDefault(_at);
        _drawn.RemoveAll(o => o is GameView { Game.Shown: false });
        _at = Math.Max(0, chosen is null ? 0 : _drawn.IndexOf(chosen));
        var any = _drawn.Count > 0;
        PickInfo.Visibility = any ? Visibility.Visible : Visibility.Hidden;
        PickEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        PickEmpty.Text = !_new ? "Aucun jeu ne correspond. Enlève un filtre."
            : _loading ? "Je cherche des jeux qui te plairont…" : _failed ? "Steam ne répond pas. Vérifie ta connexion Internet." : "Rien à te proposer ici pour l’instant.";
        PickAgain.IsEnabled = _drawn.Count > 1;
        ShowFan();
        if (any) ShowChosen(_drawn[_at]);
        else (PickImage.ImageSource, PickPanel.Tag) = (null, null);
    }

    void OnStage(object sender, SizeChangedEventArgs e) { if (_picking) ShowFan(); }

    /// <summary>Le jeu tiré au milieu, les suivants et les précédents autour, selon la place.</summary>
    void ShowFan()
    {
        Fan.Children.Clear();
        double width = Stage.ActualWidth, height = Stage.ActualHeight;
        if (_drawn.Count == 0 || width <= 0 || height < 60) return;
        var main = Math.Min(height - 12, 440);
        double Total(int around) => main / 1.5 + 12 + (around > 0 ? 2 * (main * 0.76 / 1.5 + 32) : 0) + (around > 1 ? 2 * (main * 0.6 / 1.5 + 32) : 0);
        var side = _drawn.Count >= 5 && Total(2) <= width ? 2 : _drawn.Count >= 3 && Total(1) <= width ? 1 : 0;
        for (var step = -side; step <= side; step++)
        {
            var index = (_at + step + _drawn.Count) % _drawn.Count;
            var tall = Math.Round(main * (step == 0 ? 1 : Math.Abs(step) == 1 ? 0.76 : 0.6));
            var name = _drawn[index] is GameView g ? g.Name : ((SuggestionView)_drawn[index]).Name;
            var cover = new Button
            {
                Style = (Style)FindResource("CoverButton"), ToolTip = name, VerticalAlignment = VerticalAlignment.Center, IsTabStop = step != 0,
                Margin = new Thickness(step == -side ? 0 : 20, 0, 0, 0), Opacity = step == 0 ? 1 : Math.Abs(step) == 1 ? 0.65 : 0.4,
                Content = new Viewbox { Height = tall, Child = new ContentControl { Content = _drawn[index], ContentTemplate = (DataTemplate)FindResource("SmallCover"), Width = 200, Height = 300, Focusable = false } },
            };
            AutomationProperties.SetName(cover, name);
            cover.Click += (_, _) => { _at = index; Refresh(); };
            Fan.Children.Add(cover);
        }
    }

    async void ShowChosen(object chosen)
    {
        if (chosen is GameView mine)
        {
            (PickName.Text, PickAbout.Text, PickWhy.Text) = (mine.Name, MainWindow.Describe(mine.Game), "");
            PickGo.Content = MainWindow.PlayLabel(mine);
            PickGo.IsEnabled = !mine.Running;
            PickMore.Content = "Voir la fiche";
        }
        else if (chosen is SuggestionView fresh)
        {
            (PickName.Text, PickAbout.Text, PickWhy.Text) = (fresh.Name, fresh.About, fresh.Because);
            PickGo.Content = "Voir sur Steam";
            PickGo.IsEnabled = true;
            PickMore.Content = KeepLabel(fresh);
        }
        PickWhy.Visibility = PickWhy.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (PickPanel.Tag == chosen) return;
        PickPanel.Tag = chosen;
        PickImage.ImageSource = null;
        PickPicture.Opacity = Design.Current.Dark ? 0.2 : 0.13;
        try
        {
            var hero = chosen is GameView g ? await _host.HeroAsync(g) : await ((SuggestionView)chosen).HeroAsync();
            if (PickPanel.Tag == chosen) PickImage.ImageSource = hero;
        }
        catch (Exception e) { App.Log(e); }
    }

    void OnAgain(object sender, RoutedEventArgs e)
    {
        if (_drawn.Count == 0) return;
        _at = (_at + 1) % _drawn.Count;
        Refresh();
    }

    void OnGo(object sender, RoutedEventArgs e)
    {
        if (_drawn.ElementAtOrDefault(_at) is GameView mine) _host.Launch(mine.Game);
        else if (_drawn.ElementAtOrDefault(_at) is SuggestionView fresh) _host.OpenStore(fresh.Game.App);
    }

    void OnMore(object sender, RoutedEventArgs e)
    {
        if (_drawn.ElementAtOrDefault(_at) is GameView mine) _host.OpenSheet(mine);
        else if (_drawn.ElementAtOrDefault(_at) is SuggestionView fresh) Keep(fresh);
    }
}
