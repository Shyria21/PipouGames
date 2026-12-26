using System.ComponentModel;
using System.Windows.Media;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Un jeu tel qu'il est affiché dans la rangée de jaquettes ou dans le tableau.</summary>
public sealed class GameView : INotifyPropertyChanged
{
    readonly ImageService _images;
    ImageSource? _cover;
    bool _coverRequested;
    bool _running;

    public GameView(Game game, ImageService images)
    {
        Game = game;
        _images = images;
    }

    public Game Game { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => Game.Name;
    public string Time => FormatTime(Game.TotalMinutes);
    public string DoneLabel => Progress.All.FirstOrDefault(p => p.Key == Game.Progress).Label ?? "Pas terminé";
    public string StateLabel => Running ? "En jeu" : Game.Installed ? "" : "Non installé";
    public string Source => Game.Source;
    public bool Installed => Game.Installed;
    public string LastLabel => Running ? "En jeu" : FormatDay(Game.LastPlayed);
    public double IconOpacity => Game.Installed ? 1 : 0.45;

    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            Refresh();
        }
    }

    /// <summary>Chargée seulement quand la jaquette arrive à l'écran.</summary>
    public ImageSource? Cover
    {
        get
        {
            if (!_coverRequested) ReloadCover();
            return _cover;
        }
    }

    public ImageSource? Icon => ImageService.LoadIcon(Game.IconPath);

    public Brush Background
    {
        get
        {
            // Teinte sombre stable, tirée du nom, pour les jeux sans jaquette
            var hue = Game.Name.Aggregate(17, (h, c) => unchecked(h * 31 + c)) & 0x7FFFFFFF;
            var colors = new[] { "#24405F", "#5A2E45", "#2F5140", "#5C4022", "#43366B", "#274F57" };
            var brush = (Brush)new BrushConverter().ConvertFromString(Game.Installed ? colors[hue % colors.Length] : "#333333")!;
            brush.Freeze();
            return brush;
        }
    }

    public async void ReloadCover()
    {
        _coverRequested = true;
        try
        {
            var gray = !Game.Installed;
            if (_images.Find(Game, ImageKind.Cover) is null) await Task.Run(() => _images.EnsureAsync(Game));
            _cover = await Task.Run(() => ImageService.Load(_images.Find(Game, ImageKind.Cover), 450, gray));
            Notify(nameof(Cover));
        }
        catch (Exception e) { App.Log(e); }
    }

    public void Refresh(bool reloadCover = false)
    {
        foreach (var p in new[] { nameof(Name), nameof(Time), nameof(DoneLabel), nameof(StateLabel), nameof(Installed), nameof(LastLabel), nameof(IconOpacity), nameof(Background), nameof(Icon) }) Notify(p);
        if (reloadCover && _coverRequested) ReloadCover();
    }

    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public static string FormatTime(int minutes) =>
        minutes <= 0 ? "0 h" : minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60:00}";

    static readonly System.Globalization.CultureInfo French = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

    public static string FormatDay(DateTime? last) => last is null ? "Jamais" : (DateTime.Today - last.Value.Date).Days switch
    {
        <= 0 => "Aujourd’hui",
        1 => "Hier",
        _ => last.Value.ToString("d MMM yyyy", French),
    };

    public static string FormatLast(DateTime? last)
    {
        if (last is null) return "jamais lancé";
        var days = (DateTime.Today - last.Value.Date).Days;
        return days switch
        {
            <= 0 => "joué aujourd’hui",
            1 => "joué hier",
            < 31 => $"joué il y a {days} jours",
            < 365 => $"joué il y a {Math.Max(1, days / 30)} mois",
            < 730 => "joué il y a 1 an",
            _ => $"joué il y a {days / 365} ans",
        };
    }
}
