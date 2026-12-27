using System.ComponentModel;
using System.Windows.Media;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Un jeu proposé tel qu'il est affiché. Mêmes noms que GameView : le modèle « SmallCover » sert aux deux.</summary>
public sealed class SuggestionView(Suggestion game, Discover discover) : INotifyPropertyChanged
{
    static readonly Brush Plain = MakePlain();

    ImageSource? _cover;
    bool _asked;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Suggestion Game => game;
    public string Name => game.Name;
    public Brush Background => Plain;
    public ImageSource? Icon => null;
    public double IconOpacity => 1;

    /// <summary>Ligne sous la jaquette : l'avis des joueurs, ou la date si le jeu n'est pas sorti.</summary>
    public string Label => game.ReleaseKind is not null || game.Percent == 0 ? game.ReleaseLabel : $"{game.Percent} % d’avis positifs";

    public string About
    {
        get
        {
            var parts = new List<string>();
            if (game.Kinds.Length > 0) parts.Add(game.Kinds);
            if (game.ReleaseLabel.Length > 0) parts.Add(game.ReleaseKind is null ? "sorti le " + game.ReleaseLabel : game.Release is null ? "date à venir" : "prévu : " + game.ReleaseLabel);
            if (game.Percent > 0) parts.Add($"{game.Percent} % d’avis positifs");
            return string.Join(", ", parts);
        }
    }

    public string Because => game.Because is null ? "" : "Parce que tu joues à " + game.Because;

    /// <summary>Téléchargée seulement quand la jaquette arrive à l'écran.</summary>
    public ImageSource? Cover
    {
        get
        {
            if (!_asked) LoadCover();
            return _cover;
        }
    }

    async void LoadCover()
    {
        _asked = true;
        try
        {
            _cover = await Task.Run(async () => ImageService.Load(await discover.ImageAsync(game, ImageKind.Cover), 450, false));
            if (_cover is null) _asked = false; // sans Internet : on réessaiera au prochain affichage
            else PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
        }
        catch (Exception e) { App.Log(e); }
    }

    public Task<ImageSource?> HeroAsync() => Task.Run(async () => ImageService.Load(await discover.ImageAsync(game, ImageKind.Hero), 0, false));

    static Brush MakePlain()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x2B, 0x35, 0x44));
        brush.Freeze();
        return brush;
    }
}
