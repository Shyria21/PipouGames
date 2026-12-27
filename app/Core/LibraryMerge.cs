namespace PipouGames.Core;

/// <summary>
/// Réunit les bibliothèques de plusieurs PC, dans n'importe quel ordre et autant de fois qu'on veut, sans rien compter deux fois.
/// Chaque PC garde son propre compteur : le total est la somme des compteurs, jamais un compteur recopié.
/// </summary>
public static class LibraryMerge
{
    public static void Combine(LibraryFile mine, LibraryFile other)
    {
        // Même PC, ou copie faite par une ancienne version : c'est le même compteur
        var samePc = other.PcId is null || other.PcId == mine.PcId;
        if (!samePc) AddPeer(mine, other.PcId!, other.PcName, other.Games.Select(g => (g.Id, g.CountedSeconds)));

        var known = mine.Games.ToDictionary(g => g.Id);
        foreach (var o in other.Games)
        {
            if (!known.TryGetValue(o.Id, out var g))
            {
                known[o.Id] = g = Adopt(o, samePc);
                mine.Games.Add(g);
                continue;
            }
            if (samePc) g.CountedSeconds = Math.Max(g.CountedSeconds, o.CountedSeconds);
            g.LauncherMinutes = Math.Max(g.LauncherMinutes, o.LauncherMinutes);
            if (o.LastPlayed > (g.LastPlayed ?? DateTime.MinValue)) g.LastPlayed = o.LastPlayed;

            // Choix de l'utilisateur : le plus récent gagne
            if (o.DoneAt is null && g.DoneAt is null) g.Done |= o.Done;
            else if (Newer(o.DoneAt, g.DoneAt)) (g.Done, g.Status, g.DoneAt) = (o.Done, o.Status, o.DoneAt);
            else if (o.DoneAt == g.DoneAt) g.Status ??= o.Status; // même choix, passé entre-temps par une version qui ne connaît que « terminé »
            if (Newer(o.RatingAt, g.RatingAt)) (g.Rating, g.RatingAt) = (o.Rating, o.RatingAt);
            if (Newer(o.NoteAt, g.NoteAt)) (g.Note, g.NoteAt) = (o.Note, o.NoteAt);
            if (o.ManualAt is null && g.ManualAt is null) g.ManualMinutes = Math.Max(g.ManualMinutes, o.ManualMinutes);
            else if (Newer(o.ManualAt, g.ManualAt)) (g.ManualMinutes, g.ManualAt) = (o.ManualMinutes, o.ManualAt);
            if (Newer(o.HiddenAt, g.HiddenAt)) (g.Hidden, g.HiddenAt) = (o.Hidden, o.HiddenAt);
        }

        foreach (var peer in other.Peers)
        {
            if (peer.PcId != mine.PcId) AddPeer(mine, peer.PcId, peer.PcName, peer.Seconds.Select(s => (s.Key, s.Value)));
            else
                foreach (var (id, seconds) in peer.Seconds)
                    if (known.TryGetValue(id, out var g)) g.CountedSeconds = Math.Max(g.CountedSeconds, seconds);
        }
        GameGroup.Combine(mine, other);
        Journal.Combine(mine, other);
        Wish.Combine(mine, other);
        Recount(mine);
    }

    static bool Newer(DateTime? a, DateTime? b) => a is not null && (b is null || a > b);

    /// <summary>
    /// Ce qu'un jeu peut emporter d'un PC à l'autre. Un fichier reçu peut être piégé : jamais de programme, d'argument ni de chemin.
    /// Le jeu reste « Non installé » jusqu'à ce que PipouGames le trouve lui-même sur ce PC, ou que l'utilisateur choisisse son programme.
    /// Sert aussi aux copies envoyées, pour ne pas y laisser les dossiers de ce PC.
    /// </summary>
    public static Game Portable(Game o) => new()
    {
        Id = o.Id, Name = o.Name, Source = o.Source, InstallUri = SafeInstallUri(o),
        LauncherMinutes = o.LauncherMinutes, CountedSeconds = o.CountedSeconds,
        ManualMinutes = o.ManualMinutes, ManualAt = o.ManualAt, LastPlayed = o.LastPlayed,
        Done = o.Done, Status = o.Status, DoneAt = o.DoneAt, Rating = o.Rating, RatingAt = o.RatingAt, Note = o.Note, NoteAt = o.NoteAt, Hidden = o.Hidden, HiddenAt = o.HiddenAt,
        CoverHints = SafeImages(o.CoverHints), HeroHints = SafeImages(o.HeroHints), SearchNames = o.SearchNames ?? new(),
    };

    static Game Adopt(Game o, bool samePc)
    {
        var game = Portable(o);
        if (!samePc) game.CountedSeconds = 0;
        return game;
    }

    /// <summary>Adresse d'installation refaite d'après le numéro du jeu, jamais recopiée.</summary>
    static string? SafeInstallUri(Game o)
    {
        var number = o.Id[(o.Id.IndexOf(':') + 1)..];
        if (number.Length is 0 or > 20 || !number.All(char.IsAsciiDigit)) return null;
        if (o.Source == Sources.Steam && o.Id == "steam:" + number) return "steam://install/" + number;
        if (o.Source == Sources.Gog && o.Id == "gog:" + number) return "goggalaxy://openGameView/" + number;
        return null;
    }

    static readonly string[] ImageSites = { ".steamstatic.com", ".gog.com", ".gog-statics.com" };

    static List<string> SafeImages(List<string>? hints) => (hints ?? new())
        .Where(h => Uri.TryCreate(h, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && ImageSites.Any(s => uri.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase))).ToList();

    public static void AddPeer(LibraryFile mine, string pcId, string? pcName, IEnumerable<(string Id, double Seconds)> counts)
    {
        var peer = mine.Peers.FirstOrDefault(p => p.PcId == pcId);
        if (peer is null) mine.Peers.Add(peer = new Peer { PcId = pcId });
        peer.PcName = pcName ?? peer.PcName;
        foreach (var (id, seconds) in counts)
            if (seconds > peer.Seconds.GetValueOrDefault(id)) peer.Seconds[id] = seconds; // un compteur ne fait que monter
    }

    public static void Recount(LibraryFile data)
    {
        foreach (var g in data.Games) g.OtherSeconds = data.Peers.Sum(p => p.Seconds.GetValueOrDefault(g.Id));
    }

    /// <summary>Donne une identité à ce PC. Si le fichier a été recopié depuis un autre PC, les heures comptées là-bas restent à leur nom.</summary>
    public static void Identify(LibraryFile data, string machine)
    {
        if (data.PcId is null || data.PcName != machine)
        {
            if (data.PcId is not null)
            {
                AddPeer(data, data.PcId, data.PcName, data.Games.Select(g => (g.Id, g.CountedSeconds)));
                foreach (var g in data.Games) g.CountedSeconds = 0;
                data.Cloud = null; // la connexion appartient à l'autre PC
            }
            data.PcId = Guid.NewGuid().ToString("N");
            data.PcName = machine;
        }
        Recount(data);
    }
}
