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
        Rail.ItemsSource = _shown;
        SourceInitialized += (_, _) => UseDarkTitleBar();
        Loaded += async (_, _) => await ScanAsync();
        Loaded += async (_, _) => await CheckUpdateAsync();
        _updateTimer.Tick += async (_, _) => await CheckUpdateAsync();
        _updateTimer.Start();
        Activated += async (_, _) => { if (DateTime.Now - _lastScan > TimeSpan.FromMinutes(1)) await ScanAsync(); };
        _tracker.Tick += async (_, _) => await TrackAsync();
        _tracker.Start();
        _messageTimer.Tick += (_, _) => { _messageTimer.Stop(); MessageText.Text = ""; };
        StartCloud();
        Rebuild();
    }

    // ---------- Recherche des jeux ----------

    async Task ScanAsync(bool announce = false)
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var result = await Task.Run(Scanner.ScanAll);
            var installedBefore = _library.Data.Games.ToDictionary(g => g.Id, g => g.Installed);
            _library.Merge(result);
            _firstScanDone = true;
            _lastScan = DateTime.Now;
            foreach (var view in _views.Values)
                view.Refresh(reloadCover: installedBefore.TryGetValue(view.Game.Id, out var was) && was != view.Game.Installed);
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
            var games = _library.Data.Games.Where(g => !g.Hidden).ToList();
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
            Rail.SelectedItem = keep;
            if (keep is not null && keep != _current) Rail.ScrollIntoView(keep);
            Show(keep);

            SortButton.Content = "Trier : " + Sorts.First(s => s.Key == _library.Data.Sort || s.Key == "recent" && Sorts.All(x => x.Key != _library.Data.Sort)).Label.ToLowerInvariant();
            var done = views.Count(v => v.Game.Done);
            CountText.Text = $"{views.Count} {(views.Count > 1 ? "jeux" : "jeu")}, {views.Sum(v => (long)v.Game.TotalMinutes) / 60:N0} h de jeu, {done} {(done > 1 ? "terminés" : "terminé")}";
            EmptyPanel.Visibility = views.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ResetButton.Visibility = games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = games.Count > 0 ? "Aucun jeu ne correspond."
                : _firstScanDone ? "Aucun jeu trouvé sur ce PC. Installe un jeu, ou ajoute-en un à la main." : "Recherche des jeux…";
        }
        finally { _filling = false; }
        CloudPanel.ShowWall();
    }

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
        if (CloudPanel.IsOpen) return;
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
        InfoPanel.Padding = small ? new Thickness(24, 16, 24, 18) : new Thickness(32, 28, 32, 32);
        InfoPanel.Margin = small ? new Thickness(40, 0, 40, 14) : new Thickness(40, 0, 40, 36);
        InfoButtons.Margin = new Thickness(0, small ? 14 : 24, 0, 0);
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

    void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && Rail.SelectedItem is GameView view) Show(view);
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
            var games = _library.Data.Games.Where(g => !g.Hidden).ToList();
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
            Rail.SelectedItem = view;
            Rail.ScrollIntoView(view);
        }
    }

    // ---------- Mises à jour ----------

    async Task CheckUpdateAsync(bool announce = false)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            if (announce) Say("Recherche d’une mise à jour…");
            var state = await Task.Run(_updater.CheckAsync);
            if (state == UpdateState.Ready)
            {
                UpdateButton.Content = $"Mettre à jour vers {_updater.Ready}";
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

    void OnUpdate(object sender, RoutedEventArgs e)
    {
        try { ((App)Application.Current).RestartUpdated(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            App.Log(error);
            Say("Mise à jour impossible : " + error.Message);
        }
    }

    // ---------- Menus ----------

    void OnMenu(object sender, RoutedEventArgs e)
    {
        var items = new List<(string, Action)>
        {
            ("Chercher les nouveaux jeux", async () => await ScanAsync(announce: true)),
            ("Sauvegarde dans le cloud…", () => CloudPanel.Open(this, welcome: false)),
            ("Enregistrer une copie de ma bibliothèque…", Export),
            ("Récupérer la bibliothèque d’un autre PC…", Import),
        };
        var hidden = _library.Data.Games.Where(g => g.Hidden).ToList();
        if (hidden.Count > 0) items.Add(($"Remettre les jeux retirés ({hidden.Count})", () =>
        {
            foreach (var g in hidden) g.SetHidden(false);
            TrySave();
            Rebuild();
        }));
        items.Add(($"Chercher une mise à jour (version {_updater.Current})", async () => await CheckUpdateAsync(announce: true)));
        items.Add(("Quitter", () => ((App)Application.Current).Quit()));
        OpenMenu(MenuButton, items);
    }

    void OnSort(object sender, RoutedEventArgs e)
    {
        var menu = OpenMenu(SortButton, Sorts.Select(s => (s.Label, (Action)(() =>
        {
            _library.Data.Sort = s.Key;
            TrySave();
            Rebuild();
            if (_current is not null) Rail.ScrollIntoView(_current);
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

    void Export()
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

    async void Import()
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

    /// <summary>La croix range PipouGames près de l'horloge, sinon il ne pourrait plus compter le temps.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!Application.Current.Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            Hide();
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
