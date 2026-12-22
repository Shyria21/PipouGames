using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PipouGames.Core;

namespace PipouGames.UI;

public partial class MainWindow : Window
{
    const string AllSources = "Tous";
    static readonly (string Key, string Label)[] Sorts = { ("recent", "Joués récemment"), ("time", "Temps de jeu"), ("name", "Nom") };

    readonly Library _library;
    readonly Updater _updater;
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(3) };
    readonly ImageService _images;
    readonly Dictionary<string, GameView> _views = new();
    readonly ObservableCollection<GameView> _shown = new();
    readonly DispatcherTimer _tracker = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly Stopwatch _sinceTick = Stopwatch.StartNew();
    readonly Stopwatch _sinceSave = Stopwatch.StartNew();

    string _source = AllSources;
    GameView? _current;
    bool _scanning, _ticking, _filling, _updating;
    bool _firstScanDone;
    DateTime _lastScan = DateTime.MinValue;

    public event Action<bool>? HiddenToTray;

    public MainWindow(Library library, Updater updater)
    {
        _updater = updater;
        _library = library;
        _images = new ImageService(library.ImageFolder);
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        ShowView();
        SourceInitialized += (_, _) => UseDarkTitleBar();
        _updateTimer.Tick += async (_, _) => await CheckUpdateAsync();
        _updateTimer.Start();
        Activated += async (_, _) => { if (DateTime.Now - _lastScan > TimeSpan.FromMinutes(1)) await ScanAsync(); };
        _tracker.Tick += async (_, _) => await TrackAsync();
        _tracker.Start();
        _messageTimer.Tick += (_, _) => { _messageTimer.Stop(); MessageText.Text = ""; };
        StartCloud();
        Rebuild();
    }

    /// <summary>Premier travail après l'ouverture. Ne dépend pas de l'affichage : au démarrage discret, la fenêtre reste cachée.</summary>
    public async void Begin() => await Task.WhenAll(OpenCloudAsync(), ScanAsync(), CheckUpdateAsync());

    // ---------- Recherche des jeux ----------

    async Task ScanAsync(bool announce = false)
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var result = await Task.Run(Scanner.ScanAll);
            var searchedBefore = _library.Data.Games.Where(g => g.ImagesSearchedAt is not null).Select(g => g.Id).ToHashSet();
            var installedBefore = _library.Data.Games.ToDictionary(g => g.Id, g => g.Installed);
            _library.Merge(result);
            _firstScanDone = true;
            _lastScan = DateTime.Now;
            foreach (var view in _views.Values)
            {
                var searchAgain = view.Game.ImagesSearchedAt is null && searchedBefore.Contains(view.Game.Id);
                view.Refresh(reloadCover: searchAgain || installedBefore.TryGetValue(view.Game.Id, out var was) && was != view.Game.Installed);
                if (searchAgain && view == _current) _ = LoadHeroAsync(view);
            }
            TrySave();
            Rebuild();
            foreach (var error in result.Errors) App.Log(new InvalidOperationException(error));
            if (result.Errors.Count > 0) Say("Lecture impossible : " + string.Join(" ; ", result.Errors));
            else if (announce) Say("Bibliothèque à jour");
        }
        finally { _scanning = false; }
    }

    // ---------- Filtres et affichage ----------

    void Rebuild()
    {
        if (_filling) return;
        _filling = true;
        try
        {
            var games = _library.Data.Games.Where(g => g.Shown).ToList();
            var sources = Sources.All.Where(s => games.Any(g => g.Source == s)).ToList();
            if (_source != AllSources && !sources.Contains(_source)) _source = AllSources;
            FillSources(sources);

            var query = Plain(SearchBox.Text.Trim());
            var list = games.Where(g =>
                (_source == AllSources || g.Source == _source)
                && (StatusTodo.IsChecked != true || !g.Done)
                && (StatusDone.IsChecked != true || g.Done)
                && (InstalledOnly.IsChecked != true || g.Installed)
                && Plain(g.Name).Contains(query));
            list = _library.Data.Sort switch
            {
                "time" => list.OrderByDescending(g => g.TotalMinutes).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
                "name" => list.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => list.OrderByDescending(g => g.Installed).ThenByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            };
            var views = list.Select(ViewOf).ToList();
            if (!views.SequenceEqual(_shown))
            {
                _shown.Clear();
                foreach (var v in views) _shown.Add(v);
            }

            var keep = _current is not null && views.Contains(_current) ? _current : views.FirstOrDefault();
            GameList.SelectedItem = keep;
            if (keep is not null && keep != _current) GameList.ScrollIntoView(keep);
            Show(keep);

            SortButton.Content = "Trier : " + Sorts.First(s => s.Key == _library.Data.Sort || s.Key == "recent" && Sorts.All(x => x.Key != _library.Data.Sort)).Label.ToLowerInvariant();
            var done = views.Count(v => v.Game.Done);
            ShowHours(views);
            CountText.Text = $"{views.Count} {(views.Count > 1 ? "jeux" : "jeu")}, {done} {(done > 1 ? "terminés" : "terminé")}";
            EmptyPanel.Visibility = views.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ResetButton.Visibility = games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = games.Count > 0 ? "Aucun jeu ne correspond."
                : _firstScanDone ? "Aucun jeu trouvé sur ce PC. Installe un jeu, ou ajoute-en un à la main." : "Recherche des jeux…";
        }
        finally { _filling = false; }
        CloudPanel.ShowWall();
    }

    // ---------- Heures par launcher ----------

    /// <summary>Chaque launcher garde toujours sa couleur, quels que soient les filtres.</summary>
    static readonly Dictionary<string, Brush> SourceColors = new()
    {
        [Sources.Steam] = Solid(0x338CED), [Sources.Epic] = Solid(0xE76624), [Sources.Gog] = Solid(0x00A888), [Sources.Ubisoft] = Solid(0xD28E05),
        [Sources.Ea] = Solid(0xE24D8B), [Sources.BattleNet] = Solid(0x0AAC23), [Sources.Xbox] = Solid(0x9887EF), [Sources.Manual] = Solid(0x8A8A8A),
    };

    static Brush Solid(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    void ShowHours(List<GameView> views)
    {
        var total = views.Sum(v => (long)v.Game.TotalMinutes);
        HoursText.Text = $"{total / 60:N0} h";
        HoursLegend.Children.Clear();
        HoursBar.Children.Clear();
        HoursBar.ColumnDefinitions.Clear();
        HoursPanel.Visibility = total > 0 ? Visibility.Visible : Visibility.Hidden;
        foreach (var source in Sources.All)
        {
            var minutes = views.Where(v => v.Game.Source == source).Sum(v => (long)v.Game.TotalMinutes);
            if (minutes == 0) continue;
            var time = minutes < 60 ? $"{minutes} min" : $"{minutes / 60:N0} h";
            var share = minutes * 100d / total;

            var label = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            label.Inlines.Add(new System.Windows.Documents.Run(source + "  ") { FontWeight = FontWeights.SemiBold });
            label.Inlines.Add(new System.Windows.Documents.Run(time) { Foreground = (Brush)FindResource("Soft") });
            var key = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 4) };
            key.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = SourceColors[source], Margin = new Thickness(0, 1, 7, 0) });
            key.Children.Add(label);
            HoursLegend.Children.Add(key);

            var part = new Border
            {
                Background = SourceColors[source], CornerRadius = new CornerRadius(4), Margin = new Thickness(HoursBar.Children.Count == 0 ? 0 : 3, 0, 0, 0),
                ToolTip = $"{source} : {time}, {(share < 1 ? "moins de 1" : Math.Min(Math.Round(share), minutes == total ? 100 : 99).ToString())} %",
            };
            HoursBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(minutes, GridUnitType.Star), MinWidth = 9 });
            Grid.SetColumn(part, HoursBar.Children.Count);
            HoursBar.Children.Add(part);
        }
        FitLegend();
    }

    /// <summary>Fenêtre étroite et beaucoup de launchers : les noms restent au passage de la souris sur la barre, pour laisser la place au jeu.</summary>
    void FitLegend() => HoursLegend.Visibility = Header.ActualWidth < 1240 && HoursLegend.Children.Count > 2 ? Visibility.Collapsed : Visibility.Visible;

    GameView ViewOf(Game g)
    {
        if (!_views.TryGetValue(g.Id, out var view)) _views[g.Id] = view = new GameView(g, _images);
        return view;
    }

    void FillSources(List<string> sources)
    {
        var wanted = sources.Prepend(AllSources).ToList();
        if (!SourcePanel.Children.OfType<RadioButton>().Select(b => (string)b.Content).SequenceEqual(wanted))
        {
            SourcePanel.Children.Clear();
            foreach (var source in wanted)
            {
                var pill = new RadioButton { Content = source, GroupName = "Source", Style = (Style)FindResource("PillRadio") };
                pill.Checked += (_, _) => { if (_filling) return; _source = source; Rebuild(); };
                SourcePanel.Children.Add(pill);
            }
        }
        foreach (var pill in SourcePanel.Children.OfType<RadioButton>()) if ((string)pill.Content == _source) pill.IsChecked = true;
    }

    static string Plain(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();

    void OnFilterChanged(object sender, RoutedEventArgs e) { if (IsInitialized) Rebuild(); }

    // ---------- Recherche par nom ----------

    /// <summary>La loupe ouvre le champ et devient une croix, qui le vide et le referme.</summary>
    void ShowSearch(bool open)
    {
        SearchBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SearchMark.Data = (Geometry)FindResource(open ? "CloseIcon" : "SearchIcon");
        var label = open ? "Fermer la recherche" : "Chercher un jeu";
        SearchButton.ToolTip = label + (open ? " (Échap)" : " (Ctrl+F)");
        System.Windows.Automation.AutomationProperties.SetName(SearchButton, label);
        if (open)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else SearchBox.Text = "";
    }

    void OnSearch(object sender, RoutedEventArgs e) => ShowSearch(!SearchBox.IsVisible);

    void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (CloudPanel.IsOpen || SettingsPanel.IsOpen) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) ShowSearch(true);
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused)
        {
            ShowSearch(false);
            SearchButton.Focus();
        }
        else return;
        e.Handled = true;
    }

    /// <summary>Fenêtre étroite : les filtres passent sur leur propre ligne, sous le nom et la recherche.</summary>
    void OnHeaderSize(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 1240;
        ShowUpdateLabel();
        FitLegend();
        if (narrow == (Header.Children[0] == FilterPanel)) return;
        Header.Children.Remove(FilterPanel);
        DockPanel.SetDock(FilterPanel, narrow ? Dock.Bottom : Dock.Left);
        FilterPanel.Margin = new Thickness(narrow ? -14 : 0, narrow ? 8 : 0, 0, 0);
        Header.Children.Insert(narrow ? 0 : Header.Children.Count, FilterPanel);
    }

    /// <summary>Image peu haute : la carte se resserre et le titre tient sur une ligne.</summary>
    void OnHeroSize(object sender, SizeChangedEventArgs e)
    {
        var small = e.NewSize.Height < 320;
        var tiny = e.NewSize.Height < 180;
        SubtitleText.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible;
        InfoPanel.Padding = tiny ? new Thickness(24, 8, 24, 10) : small ? new Thickness(24, 16, 24, 18) : new Thickness(32, 28, 32, 32);
        InfoPanel.Margin = tiny ? new Thickness(40, 0, 40, 4) : small ? new Thickness(40, 0, 40, 14) : new Thickness(40, 0, 40, 36);
        InfoButtons.Margin = new Thickness(0, tiny ? 8 : small ? 14 : 24, 0, 0);
        TitleText.FontSize = small ? 26 : 34;
        TitleText.LineHeight = small ? 32 : 38;
        TitleText.MaxHeight = small ? 32 : 114;
        TitleText.TextWrapping = small ? TextWrapping.NoWrap : TextWrapping.Wrap;
        SubtitleText.Margin = new Thickness(0, small ? 4 : 8, 0, 0);
    }

    void OnReset(object sender, RoutedEventArgs e)
    {
        _filling = true;
        _source = AllSources;
        ShowSearch(false);
        StatusAll.IsChecked = true;
        InstalledOnly.IsChecked = false;
        _filling = false;
        Rebuild();
    }

    // ---------- Rangée ou tableau ----------

    ListBox GameList => _library.Data.Table ? TableList : Rail;

    /// <summary>Seule la liste visible est remplie. En tableau, l'image laisse plus de place aux jeux.</summary>
    void ShowView()
    {
        var table = _library.Data.Table;
        (table ? TableChoice : RailChoice).IsChecked = true;
        Rail.Visibility = table ? Visibility.Collapsed : Visibility.Visible;
        TablePanel.Visibility = table ? Visibility.Visible : Visibility.Collapsed;
        if (table) PreviousButton.Visibility = NextButton.Visibility = Visibility.Collapsed;
        HeroRow.Height = new GridLength(table ? 37 : 1, GridUnitType.Star);
        HeroRow.MinHeight = table ? 190 : 0;
        GamesRow.Height = table ? new GridLength(63, GridUnitType.Star) : GridLength.Auto;
        (table ? Rail : TableList).ItemsSource = null;
        GameList.ItemsSource = _shown;
        GameList.SelectedItem = _current;
        if (_current is not null) Dispatcher.BeginInvoke(() => GameList.ScrollIntoView(_current), DispatcherPriority.Loaded);
    }

    void OnViewChoice(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _library.Data.Table == (sender == TableChoice)) return;
        _library.Data.Table = sender == TableChoice;
        ShowView();
        TrySave();
    }

    void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && GameList.SelectedItem is GameView view) Show(view);
    }

    async void Show(GameView? view)
    {
        var changed = view != _current;
        _current = view;
        InfoPanel.Visibility = view is null ? Visibility.Hidden : Visibility.Visible;
        if (view is null)
        {
            HeroBrush.ImageSource = null;
            HeroIcon.Source = null;
            HeroColor.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C));
            return;
        }
        UpdateInfo();
        if (!changed) return;
        HeroBrush.ImageSource = null;
        HeroColor.Background = view.Background;
        HeroIcon.Source = view.Icon;
        await LoadHeroAsync(view);
    }

    async Task LoadHeroAsync(GameView view)
    {
        try
        {
            if (_images.Find(view.Game, ImageKind.Hero) is null) await Task.Run(() => _images.EnsureAsync(view.Game));
            var hero = await Task.Run(() => ImageService.Load(_images.Find(view.Game, ImageKind.Hero), 0, false));
            if (view != _current) return;
            // Les images presque carrées ont leur sujet en haut : on garde le haut plutôt que le milieu
            HeroBrush.AlignmentY = hero is not null && hero.Width / hero.Height < 2.2 ? AlignmentY.Top : AlignmentY.Center;
            HeroBrush.ImageSource = hero;
        }
        catch (Exception e) { App.Log(e); }
    }

    void UpdateInfo()
    {
        if (_current is null) return;
        var g = _current.Game;
        TitleText.Text = g.Name;
        var source = g.Source == Sources.Manual ? "Autre jeu" : g.Source;
        SubtitleText.Text = $"{source}, {GameView.FormatTime(g.TotalMinutes)} de jeu, {GameView.FormatLast(g.LastPlayed)}" + (g.Installed ? "" : ", non installé");
        DoneBox.IsChecked = g.Done;
        PlayButton.IsEnabled = !_current.Running;
        PlayButton.Content = _current.Running ? "En cours"
            : g.Installed ? "Jouer"
            : g.Source == Sources.Manual ? "Retrouver le jeu"
            : g.InstallUri is not null ? "Installer" : "Ouvrir " + g.Source;
    }

    void OnRailWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindScroll(Rail) is not { } scroll) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta * 1.4);
        e.Handled = true;
    }

    /// <summary>Les flèches n'apparaissent que s'il reste des jeux de leur côté.</summary>
    void OnRailScroll(object sender, ScrollChangedEventArgs e)
    {
        var rail = Rail.Visibility == Visibility.Visible;
        PreviousButton.Visibility = rail && e.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = rail && e.HorizontalOffset < e.ExtentWidth - e.ViewportWidth - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnPrevious(object sender, RoutedEventArgs e) => MoveRail(-1);
    void OnNext(object sender, RoutedEventArgs e) => MoveRail(1);

    /// <summary>Avance d'un écran, en nombre entier de jaquettes.</summary>
    void MoveRail(int direction)
    {
        const double cover = 166;
        if (FindScroll(Rail) is not { } scroll) return;
        var step = Math.Max(1, Math.Floor(scroll.ViewportWidth / cover) - 1) * cover;
        scroll.ScrollToHorizontalOffset(Math.Round(scroll.HorizontalOffset / cover) * cover + direction * step);
    }

    static ScrollViewer? FindScroll(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? FindScroll(child)) is { } found) return found;
        }
        return null;
    }

    void OnRailKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _current is null || _current.Running) return;
        e.Handled = true;
        OnPlay(sender, e);
    }

    // ---------- Jouer et compter le temps ----------

    void OnPlay(object sender, RoutedEventArgs e)
    {
        if (_current?.Game is not { } g) return;
        if (g.Installed && g.LaunchTarget is { } target)
        {
            if (Open(target, g.LaunchArgs, g.Source)) Say($"Lancement de {g.Name}…");
        }
        else if (g.Source == Sources.Manual) FindProgram(g);
        else if (!g.Installed && g.InstallUri is { } install)
        {
            if (Open(install, null, g.Source)) Say($"{g.Source} va te proposer d’installer {g.Name}");
        }
        else
        {
            var launcher = g.Source switch
            {
                Sources.Ubisoft => "uplay://",
                Sources.Ea => "origin2://",
                Sources.Xbox => "msxbox://",
                Sources.BattleNet when g.LaunchTarget is null => "battlenet://",
                Sources.Epic when g.LaunchTarget is null => "com.epicgames.launcher://",
                _ => g.LaunchTarget,
            };
            if (launcher is not null) Open(launcher, null, g.Source);
            else Say($"{g.Source} est introuvable sur ce PC");
        }
    }

    bool Open(string target, string? args, string source)
    {
        try
        {
            var start = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo("explorer.exe", target)
                : new ProcessStartInfo(target, args ?? "") { UseShellExecute = true };
            if (Path.IsPathFullyQualified(target)) start.WorkingDirectory = Path.GetDirectoryName(target);
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return false; } // refusé dans la fenêtre de Windows
        catch (Exception error) when (error is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            App.Log(error);
            Say(source == Sources.Manual ? "Ce programme ne s’ouvre pas : " + error.Message : $"{source} ne répond pas. Vérifie qu’il est bien installé sur ce PC.");
            return false;
        }
    }

    async Task TrackAsync()
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            var elapsed = Math.Min(_sinceTick.Elapsed.TotalSeconds, 40); // une mise en veille ne compte pas
            _sinceTick.Restart();
            var games = _library.Data.Games.Where(g => g.Shown).ToList();
            var running = await Task.Run(() => PlayTracker.FindRunning(games, PlayTracker.RunningPrograms()));
            bool counted = false, ended = false, rescan = false;
            foreach (var g in games)
            {
                var view = ViewOf(g);
                var now = running.Contains(g.Id);
                if (now)
                {
                    if (view.Running && !g.CountedByLauncher) g.CountedSeconds += elapsed;
                    g.LastPlayed = DateTime.Now;
                    counted = true;
                }
                else if (view.Running)
                {
                    ended = true;
                    rescan |= g.CountedByLauncher;
                }
                view.Running = now;
                if (now) view.Refresh();
            }
            if (counted || ended) UpdateInfo();
            if (ended || (counted && _sinceSave.Elapsed > TimeSpan.FromMinutes(1))) TrySave();
            if (rescan) await ScanAsync();
        }
        catch (Exception e) { App.Log(e); }
        finally { _ticking = false; }
    }

    // ---------- Actions sur un jeu ----------

    void OnDone(object sender, RoutedEventArgs e)
    {
        if (_current is null || _current.Game.Done == (DoneBox.IsChecked == true)) return; // simple affichage
        _current.Game.SetDone(DoneBox.IsChecked == true);
        _current.Refresh();
        TrySave();
        Rebuild();
    }

    void OnGameMenu(object sender, RoutedEventArgs e)
    {
        if (_current is not { } view) return;
        var g = view.Game;
        var items = new List<(string, Action)>
        {
            ("Changer la jaquette…", () => PickImage(view, ImageKind.Cover)),
            ("Changer la grande image…", () => PickImage(view, ImageKind.Hero)),
        };
        if (!g.CountedByLauncher) items.Add(("Ajouter mes heures d’avant…", () => EditHours(view)));
        if (g.Source == Sources.Manual) items.Add(("Changer le programme…", () => FindProgram(g)));
        if (g.Installed && Directory.Exists(g.InstallDir)) items.Add(("Ouvrir le dossier du jeu", () => Open(g.InstallDir!, null, g.Source)));
        items.Add(("Retirer de la bibliothèque", () =>
        {
            g.SetHidden(true);
            TrySave();
            Rebuild();
            Say($"{g.Name} est retiré. Tu peux le remettre depuis le menu ••• en haut.");
        }));
        OpenMenu(GameMenuButton, items);
    }

    void PickImage(GameView view, ImageKind kind)
    {
        var dialog = new OpenFileDialog { Title = "Choisir une image pour " + view.Name, Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _images.SetCustom(view.Game, kind, dialog.FileName);
            TrySave();
            if (kind == ImageKind.Cover) view.ReloadCover();
            else _ = LoadHeroAsync(view);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { Say(e.Message); }
    }

    void EditHours(GameView view)
    {
        var dialog = new HoursWindow(view.Game) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        view.Game.SetManual(dialog.Minutes);
        view.Refresh();
        TrySave();
        Rebuild();
    }

    void FindProgram(Game g)
    {
        var dialog = new OpenFileDialog { Title = "Où se trouve " + g.Name + " ?", Filter = "Programmes|*.exe" };
        if (dialog.ShowDialog(this) != true) return;
        Library.SetProgram(g, dialog.FileName);
        ViewOf(g).Refresh(reloadCover: true);
        TrySave();
        Rebuild();
    }

    void OnAddGame(object sender, RoutedEventArgs e)
    {
        var dialog = new AddGameWindow(_library) { Owner = this };
        dialog.ShowDialog();
        if (dialog.LastAdded is not { } game) return;
        TrySave();
        OnReset(sender, e);
        if (_shown.FirstOrDefault(v => v.Game == game) is { } view)
        {
            GameList.SelectedItem = view;
            GameList.ScrollIntoView(view);
        }
    }

    // ---------- Mises à jour ----------

    UpdateState? _updateState;

    void ShowUpdateLabel()
    {
        if (_updater.Ready is null) return;
        UpdateButton.Content = Header.ActualWidth < 1240 ? "Mettre à jour" : $"Mettre à jour vers {_updater.Ready}";
        UpdateButton.ToolTip = $"Version {_updater.Ready}";
    }

    async Task CheckUpdateAsync(bool announce = false)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            if (announce) Say("Recherche d’une mise à jour…");
            var state = await Task.Run(_updater.CheckAsync);
            _updateState = state;
            if (state == UpdateState.Ready)
            {
                ShowUpdateLabel();
                UpdateButton.Visibility = Visibility.Visible;
                if (announce) Say("Une mise à jour est prête");
            }
            else if (announce) Say(state == UpdateState.Disabled ? "Les mises à jour ne sont pas encore activées" : "Tu as déjà la dernière version");
        }
        catch (Exception e)
        {
            // Sans Internet, on réessaiera plus tard sans déranger
            if (e is not (HttpRequestException or OperationCanceledException)) App.Log(e);
            if (announce) Say(e is UnauthorizedAccessException ? "PipouGames ne peut pas se mettre à jour dans ce dossier. Range-le par exemple dans Documents." : "Mise à jour impossible pour l’instant : " + e.Message);
        }
        finally { _updating = false; }
    }

    async void OnUpdate(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try { await ((App)Application.Current).RestartUpdatedAsync(); }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { Say("Mise à jour annulée"); } // refusé dans la fenêtre de Windows
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            App.Log(error);
            Say("Mise à jour impossible : " + error.Message);
        }
        finally { UpdateButton.IsEnabled = true; }
    }

    // ---------- Menus ----------

    void OnMenu(object sender, RoutedEventArgs e)
    {
        var items = new List<(string, Action)>
        {
            ("Chercher les nouveaux jeux", async () => await ScanAsync(announce: true)),
            ("Sauvegarde…", () => CloudPanel.Open(this, welcome: false)),
            ("Réglages…", () => SettingsPanel.Open(this)),
            ("Chercher une mise à jour", async () => await CheckUpdateAsync(announce: true)),
            ("À propos", () => new AboutWindow(_updater.Current, _updateState, _updater.Ready) { Owner = this }.ShowDialog()),
            ("Quitter", () => ((App)Application.Current).Quit()),
        };
        OpenMenu(MenuButton, items);
    }

    // ---------- Appelé par l'écran Réglages ----------

    public required WindowsStartup Startup { get; init; }
    public bool QuietStart => _library.Data.QuietStart;
    public bool CloseQuits => _library.Data.CloseQuits;

    public void SetStartup(bool on, bool quiet)
    {
        Startup.Set(on, quiet);
        _library.Data.QuietStart = quiet;
        TrySave();
    }

    public void SetCloseQuits(bool quits)
    {
        _library.Data.CloseQuits = quits;
        TrySave();
    }

    public List<Game> HiddenGames() => _library.Data.Games.Where(g => g.Hidden && Sources.All.Contains(g.Source)).ToList();

    public void RestoreHidden()
    {
        foreach (var g in HiddenGames()) g.SetHidden(false);
        TrySave();
        Rebuild();
    }

    void OnSort(object sender, RoutedEventArgs e)
    {
        var menu = OpenMenu(SortButton, Sorts.Select(s => (s.Label, (Action)(() =>
        {
            _library.Data.Sort = s.Key;
            TrySave();
            Rebuild();
            if (_current is not null) GameList.ScrollIntoView(_current);
        }))));
        for (var i = 0; i < Sorts.Length; i++) ((MenuItem)menu.Items[i]).IsChecked = Sorts[i].Key == _library.Data.Sort;
    }

    static ContextMenu OpenMenu(FrameworkElement owner, IEnumerable<(string Label, Action Run)> items)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (label, run) in items)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
        return menu;
    }

    public void Export()
    {
        var dialog = new SaveFileDialog { Title = "Enregistrer une copie", FileName = "Ma bibliothèque PipouGames.json", Filter = "Bibliothèque PipouGames|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _library.Export(dialog.FileName);
            Say("Copie enregistrée");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Copie impossible : " + e.Message); }
    }

    public async Task ImportAsync()
    {
        var dialog = new OpenFileDialog { Title = "Choisir la copie de l’autre PC", Filter = "Bibliothèque PipouGames|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var count = _library.Import(dialog.FileName);
            TrySave();
            foreach (var view in _views.Values) view.Refresh();
            await ScanAsync();
            Say($"{count} jeux récupérés");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { Say("Ce fichier n’est pas une bibliothèque PipouGames"); }
    }

    // ---------- Fenêtre ----------

    public void Say(string message)
    {
        MessageText.Text = message;
        if (SettingsPanel.IsOpen) SettingsPanel.Note(message);
        _messageTimer.Stop();
        _messageTimer.Start();
    }

    void TrySave()
    {
        try
        {
            _library.Save();
            _sinceSave.Restart();
            _unsaved = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            Say("Enregistrement impossible : " + e.Message);
        }
    }

    public void SaveNow() => TrySave();

    /// <summary>PipouGames est en train de se fermer pour de bon.</summary>
    public bool Quitting { get; set; }

    /// <summary>La croix range PipouGames près de l'horloge, sauf si l'utilisateur a choisi de le fermer vraiment dans les réglages.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!Quitting && !Application.Current.Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            Hide();
            if (CloseQuits)
            {
                Dispatcher.BeginInvoke(((App)Application.Current).Quit);
                return;
            }
            var first = !_library.Data.TrayNoticeShown;
            _library.Data.TrayNoticeShown = true;
            TrySave();
            HiddenToTray?.Invoke(first);
        }
        base.OnClosing(e);
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    void UseDarkTitleBar() => DarkTitle(this);

    public static void DarkTitle(Window window)
    {
        var on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref on, sizeof(int));
    }
}
