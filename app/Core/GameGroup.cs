using System.Text.Json.Serialization;

namespace PipouGames.Core;

/// <summary>Une liste de jeux faite par l'utilisateur.</summary>
public sealed class GameGroup
{
    public const string Favorites = "favoris";
    public const int NameLimit = 40;
    /// <summary>Nombre de couleurs proposées. Une couleur est enregistrée par son numéro.</summary>
    public const int Colors = 6;

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Color { get; set; }
    public DateTime CreatedAt { get; set; }

    // Entre deux PC, le plus récent gagne : pour le nom, la couleur et la suppression ensemble, et pour chaque jeu séparément
    public bool Deleted { get; set; }
    public DateTime ChangedAt { get; set; }
    public Dictionary<string, GroupEntry> Games { get; set; } = new();

    [JsonIgnore] public bool IsFavorites => Id == Favorites;

    public bool Has(string game) => Games.TryGetValue(game, out var entry) && entry is { In: true };
    public void Put(string game, bool inside) => Games[game] = new GroupEntry { In = inside, At = DateTime.UtcNow };

    public void Edit(string name, int color) => (Name, Color, ChangedAt) = (name, color, DateTime.UtcNow);
    public void Delete() => (Deleted, ChangedAt) = (true, DateTime.UtcNow);

    public static GameGroup Create(LibraryFile data, string name, int color)
    {
        var now = DateTime.UtcNow;
        var group = new GameGroup { Id = Guid.NewGuid().ToString("N"), Name = name, Color = color, CreatedAt = now, ChangedAt = now };
        data.Groups.Add(group);
        return group;
    }

    /// <summary>Les listes à montrer : « Favoris » toujours en premier, puis dans l'ordre de création.</summary>
    public static List<GameGroup> Visible(LibraryFile data)
    {
        if (data.Groups.All(g => !g.IsFavorites)) data.Groups.Insert(0, new GameGroup { Id = Favorites, Name = "Favoris" });
        return data.Groups.Where(g => !g.Deleted || g.IsFavorites).OrderBy(g => g.IsFavorites ? 0 : 1).ThenBy(g => g.CreatedAt).ToList();
    }

    public static void Combine(LibraryFile mine, LibraryFile other)
    {
        var known = mine.Groups.ToDictionary(g => g.Id);
        foreach (var o in other.Groups)
        {
            if (!known.TryGetValue(o.Id, out var g))
            {
                known[o.Id] = g = new GameGroup { Id = o.Id, Name = o.Name, Color = o.Color, CreatedAt = o.CreatedAt, Deleted = o.Deleted, ChangedAt = o.ChangedAt };
                mine.Groups.Add(g);
            }
            else if (o.ChangedAt > g.ChangedAt) (g.Name, g.Color, g.Deleted, g.ChangedAt) = (o.Name, o.Color, o.Deleted, o.ChangedAt);
            foreach (var (game, entry) in o.Games)
                if (!g.Games.TryGetValue(game, out var here) || entry.At > here.At) g.Games[game] = new GroupEntry { In = entry.In, At = entry.At };
        }
    }

    /// <summary>Remet d'aplomb un fichier abîmé ou écrit par une ancienne version.</summary>
    public static List<GameGroup> Clean(List<GameGroup>? groups)
    {
        var good = (groups ?? new()).Where(g => g is { Id.Length: > 0 }).DistinctBy(g => g.Id).ToList();
        foreach (var g in good)
        {
            g.Name = g.IsFavorites ? "Favoris" : string.IsNullOrWhiteSpace(g.Name) ? "Sans nom" : g.Name.Length > NameLimit ? g.Name[..NameLimit] : g.Name;
            g.Color = Math.Clamp(g.Color, 0, Colors - 1);
            g.Games = (g.Games ?? new()).Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value);
        }
        return good;
    }
}

public sealed class GroupEntry
{
    public bool In { get; set; }
    public DateTime At { get; set; }
}
