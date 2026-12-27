using System.Globalization;

namespace PipouGames.Core;

/// <summary>Ce que l'utilisateur a décidé pour un jeu proposé qu'il n'a pas : le garder pour plus tard, ou ne plus le voir.</summary>
public sealed class Wish
{
    public string Name { get; set; } = "";
    public bool Keep { get; set; }
    public bool Refused { get; set; }
    /// <summary>Entre deux PC, le choix le plus récent gagne.</summary>
    public DateTime At { get; set; }

    // De quoi montrer le jeu sans redemander à Steam
    public string? Kinds { get; set; }
    public DateTime? Release { get; set; }
    public string? ReleaseKind { get; set; }
    public string? Cover { get; set; }
    public string? Hero { get; set; }

    public static void Set(LibraryFile data, Suggestion s, bool keep, bool refused) => data.Wishes[s.App.ToString(CultureInfo.InvariantCulture)] = new Wish
    {
        Name = s.Name, Keep = keep, Refused = refused, At = DateTime.UtcNow,
        Kinds = s.Kinds, Release = s.Release, ReleaseKind = s.ReleaseKind, Cover = s.Cover, Hero = s.Hero,
    };

    public static Wish? Of(LibraryFile data, int app) => data.Wishes.GetValueOrDefault(app.ToString(CultureInfo.InvariantCulture));

    /// <summary>Les envies à montrer, la dernière ajoutée en premier. Un jeu arrivé dans la bibliothèque n'en est plus une.</summary>
    public static List<Suggestion> Kept(LibraryFile data)
    {
        var owned = new Owned(data);
        return data.Wishes.Where(w => w.Value.Keep).OrderByDescending(w => w.Value.At).Select(w => new Suggestion
        {
            App = int.Parse(w.Key, CultureInfo.InvariantCulture), Name = w.Value.Name, Kinds = w.Value.Kinds ?? "",
            Release = w.Value.Release, ReleaseKind = w.Value.ReleaseKind, Cover = w.Value.Cover, Hero = w.Value.Hero,
        }).Where(s => !owned.Has(s.App, s.Name)).ToList();
    }

    public static void Combine(LibraryFile mine, LibraryFile other)
    {
        foreach (var (app, wish) in other.Wishes)
            if (!mine.Wishes.TryGetValue(app, out var here) || wish.At > here.At) mine.Wishes[app] = wish;
    }

    /// <summary>Un fichier reçu peut être piégé : seulement de vrais numéros de jeux, et des images de chez Steam.</summary>
    public static Dictionary<string, Wish> Clean(Dictionary<string, Wish>? wishes)
    {
        var good = new Dictionary<string, Wish>();
        foreach (var (app, wish) in wishes ?? new())
        {
            if (wish is null || string.IsNullOrWhiteSpace(wish.Name) || !int.TryParse(app, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0) continue;
            if (!Discover.IsSteamImage(wish.Cover)) wish.Cover = null;
            if (!Discover.IsSteamImage(wish.Hero)) wish.Hero = null;
            good[number.ToString(CultureInfo.InvariantCulture)] = wish;
        }
        return good;
    }
}

/// <summary>Reconnaît les jeux déjà dans la bibliothèque, même venus d'un autre launcher que Steam.</summary>
public sealed class Owned
{
    readonly HashSet<string> _ids, _names;

    public Owned(LibraryFile data)
    {
        _ids = data.Games.Select(g => g.Id).ToHashSet();
        _names = data.Games.Select(g => ImageService.Normalize(g.Name)).Where(n => n.Length > 0).ToHashSet();
    }

    public bool Has(int app, string name) => _ids.Contains("steam:" + app.ToString(CultureInfo.InvariantCulture)) || _names.Contains(ImageService.Normalize(name));
}
