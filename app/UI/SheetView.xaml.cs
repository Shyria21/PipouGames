using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Fiche d'un jeu : avancement, note, listes et texte libre. Tout est enregistré au fur et à mesure.</summary>
public partial class SheetView : UserControl
{
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromSeconds(1) };
    MainWindow _host = null!;
    GameView? _view;
    bool _filling;

    public SheetView()
    {
        InitializeComponent();
        NoteBox.MaxLength = Game.NoteLimit;
        _typing.Tick += (_, _) => SaveNote();
    }

    public async void Open(MainWindow host, GameView view)
    {
        (_host, _view) = (host, view);
        Banner.Background = view.Background;
        BannerImage.ImageSource = null;
        CoverBox.Content = view;
        Refresh();
        _filling = true;
        NoteBox.Text = view.Game.Note ?? "";
        NoteBox.IsUndoEnabled = false; // Ctrl+Z ne doit pas ramener le texte du jeu d'avant
        NoteBox.IsUndoEnabled = true;
        _filling = false;
        try
        {
            var hero = await host.HeroAsync(view);
            if (view != _view) return;
            BannerImage.AlignmentY = MainWindow.HeroAlignment(hero);
            BannerImage.ImageSource = hero;
        }
        catch (Exception e) { App.Log(e); }
    }

    /// <summary>Le texte est déjà dans la bibliothèque : il ne reste qu'à l'écrire sur le disque.</summary>
    public void SaveNote()
    {
        if (!_typing.IsEnabled) return;
        _typing.Stop();
        _host.SaveNow();
    }

    public void Refresh()
    {
        if (_view is not { } view) return;
        var g = view.Game;
        NameText.Text = g.Name;
        AboutText.Text = MainWindow.Describe(g);
        PlayButton.Content = MainWindow.PlayLabel(view);
        PlayButton.IsEnabled = !view.Running;

        States.Children.Clear();
        foreach (var (key, label) in Progress.All)
            States.Children.Add(Pill(label, g.Progress == key, on => _host.SetProgress(view, on ? key : null)));

        ShowStars(g.Rating);
        RatingText.Text = g.Rating == 0 ? "Pas encore noté" : $"{g.Rating} sur 5";

        Groups.Children.Clear();
        foreach (var group in GameGroup.Visible(_host.Library.Data))
            Groups.Children.Add(Pill(group.Name, group.Has(g.Id), on => { group.Put(g.Id, on); _host.SaveNow(); }));
        var add = new Button { Style = (Style)FindResource("RoundButton"), Margin = new Thickness(0, 0, 8, 8), ToolTip = "Nouvelle liste avec ce jeu", Content = new System.Windows.Shapes.Path { Style = (Style)FindResource("LineIcon"), Data = (Geometry)FindResource("PlusIcon") } };
        AutomationProperties.SetName(add, "Nouvelle liste avec ce jeu");
        add.Click += (_, _) =>
        {
            if (_host.NewList() is not { } group) return;
            group.Put(g.Id, true);
            _host.SaveNow();
            Refresh();
        };
        Groups.Children.Add(add);

        // Texte changé sur un autre PC. Jamais pendant que l'on écrit ici.
        if (!NoteBox.IsKeyboardFocusWithin && !_typing.IsEnabled && NoteBox.Text != (g.Note ?? ""))
        {
            _filling = true;
            NoteBox.Text = g.Note ?? "";
            _filling = false;
        }
    }

    CheckBox Pill(string label, bool on, Action<bool> set)
    {
        var pill = new CheckBox { Style = (Style)FindResource("ChoicePill"), Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = on, Margin = new Thickness(0, 0, 8, 8) };
        AutomationProperties.SetName(pill, label);
        pill.Click += (_, _) => set(pill.IsChecked == true);
        return pill;
    }

    void ShowStars(int count)
    {
        if (Stars.Children.Count == 0)
            for (var i = 1; i <= 5; i++)
            {
                var value = i;
                var star = new Button { Style = (Style)FindResource("StarButton") };
                AutomationProperties.SetName(star, $"Mettre {i} sur 5");
                star.Click += (_, _) =>
                {
                    if (_view is null) return;
                    _host.SetRating(_view, _view.Game.Rating == value ? 0 : value); // recliquer sur sa note l'enlève
                };
                star.MouseEnter += (_, _) => ShowStars(value);
                star.MouseLeave += (_, _) => ShowStars(_view?.Game.Rating ?? 0);
                Stars.Children.Add(star);
            }
        for (var i = 0; i < 5; i++) ((Button)Stars.Children[i]).Tag = i < count ? "plein" : null;
    }

    void OnNote(object sender, TextChangedEventArgs e)
    {
        if (_filling || _view is null) return;
        _view.Game.SetNote(NoteBox.Text);
        _typing.Stop();
        _typing.Start();
    }

    void OnBack(object sender, RoutedEventArgs e) => _host.CloseSheet();
    void OnPlay(object sender, RoutedEventArgs e) { if (_view is not null) _host.Launch(_view.Game); }

    /// <summary>Fenêtre étroite : les notes passent sous le reste.</summary>
    void OnSize(object sender, SizeChangedEventArgs e)
    {
        var narrow = ActualWidth < 900;
        NoteColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(NotePanel, narrow ? 0 : 1);
        Grid.SetRow(NotePanel, narrow ? 1 : 0);
        NotePanel.Margin = narrow ? new Thickness(0, 16, 0, 0) : new Thickness(16, 0, 0, 0);
    }
}
