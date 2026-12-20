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
            else if (Newer(o.DoneAt, g.DoneAt)) (g.Done, g.DoneAt) = (o.Done, o.DoneAt);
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
        Recount(mine);
    }

    static bool Newer(DateTime? a, DateTime? b) => a is not null && (b is null || a > b);

    /// <summary>Jeu venu d'un autre PC : « Non installé » ici, et sans les chemins de l'autre PC.</summary>
    static Game Adopt(Game o, bool samePc) => new()
    {
        Id = o.Id, Name = o.Name, Source = o.Source,
        Installed = o.Source == Sources.Manual && File.Exists(o.LaunchTarget),
        InstallDir = o.Source == Sources.Manual ? o.InstallDir : null,
        LaunchTarget = o.Source != Sources.Manual && o.LaunchTarget is not null && Path.IsPathFullyQualified(o.LaunchTarget) ? null : o.LaunchTarget,
        LaunchArgs = o.LaunchArgs, InstallUri = o.InstallUri, IconPath = o.IconPath,
        LauncherMinutes = o.LauncherMinutes, CountedSeconds = samePc ? o.CountedSeconds : 0,
        ManualMinutes = o.ManualMinutes, ManualAt = o.ManualAt, LastPlayed = o.LastPlayed,
        Done = o.Done, DoneAt = o.DoneAt, Hidden = o.Hidden, HiddenAt = o.HiddenAt,
        CustomCover = File.Exists(o.CustomCover) ? o.CustomCover : null,
        CustomHero = File.Exists(o.CustomHero) ? o.CustomHero : null,
        CoverHints = o.CoverHints ?? new(), HeroHints = o.HeroHints ?? new(), SearchNames = o.SearchNames ?? new(),
    };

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
