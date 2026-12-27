using System.Text.Json.Serialization;

namespace PipouGames.Core;

public static class Sources
{
    public const string Steam = "Steam";
    public const string Epic = "Epic";
    public const string Gog = "GOG";
    public const string Ubisoft = "Ubisoft";
    public const string Ea = "EA";
    public const string BattleNet = "Battle.net";
    public const string Xbox = "Xbox";
    public const string Manual = "Autres";

    public static readonly string[] All = { Steam, Epic, Gog, Ubisoft, Ea, BattleNet, Xbox, Manual };
}

/// <summary>Où en est un jeu. Rien tant que l'utilisateur n'a pas choisi.</summary>
public static class Progress
{
    public const string Todo = "afaire", Playing = "encours", Finished = "termine", Dropped = "abandonne";

    public static readonly (string Key, string Label)[] All = { (Todo, "À faire"), (Playing, "En cours"), (Finished, "Terminé"), (Dropped, "Abandonné") };
}

/// <summary>Un jeu tel qu'il est enregistré dans bibliotheque.json.</summary>
public sealed class Game
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = Sources.Manual;

    public bool Installed { get; set; }
    public string? InstallDir { get; set; }

    /// <summary>Programme ou adresse (steam://...) à ouvrir pour jouer.</summary>
    public string? LaunchTarget { get; set; }
    public string? LaunchArgs { get; set; }

    /// <summary>Adresse qui ouvre l'installation dans le launcher, quand il en existe une.</summary>
    public string? InstallUri { get; set; }
    public string? IconPath { get; set; }

    /// <summary>Temps donné par le launcher.</summary>
    public int LauncherMinutes { get; set; }
    /// <summary>Temps mesuré par PipouGames.</summary>
    public double CountedSeconds { get; set; }
    /// <summary>Temps d'avant PipouGames, saisi à la main.</summary>
    public int ManualMinutes { get; set; }
    /// <summary>Temps mesuré par PipouGames sur les autres PC, calculé d'après LibraryFile.Peers.</summary>
    [JsonIgnore] public double OtherSeconds { get; set; }
    public DateTime? LastPlayed { get; set; }

    public bool Done { get; set; }
    /// <summary>Choix enregistré. Lire Progress plutôt : une ancienne version, sur un autre PC, ne change que Done.</summary>
    public string? Status { get; set; }
    public bool Hidden { get; set; }
    /// <summary>De 1 à 5 étoiles, 0 sans note.</summary>
    public int Rating { get; set; }
    /// <summary>Texte libre de l'utilisateur.</summary>
    public string? Note { get; set; }
    public const int NoteLimit = 5000;

    // Date du dernier choix : entre deux PC, le plus récent gagne
    public DateTime? DoneAt { get; set; }
    public DateTime? HiddenAt { get; set; }
    public DateTime? ManualAt { get; set; }
    public DateTime? RatingAt { get; set; }
    public DateTime? NoteAt { get; set; }

    [JsonIgnore] public string? Progress => Done ? Core.Progress.Finished : Status is Core.Progress.Todo or Core.Progress.Playing or Core.Progress.Dropped ? Status : null;

    public void SetProgress(string? status) => (Done, Status, DoneAt) = (status == Core.Progress.Finished, status, DateTime.UtcNow);
    public void SetRating(int stars) => (Rating, RatingAt) = (Math.Clamp(stars, 0, 5), DateTime.UtcNow);
    public void SetNote(string note) => (Note, NoteAt) = (note.Length > NoteLimit ? note[..NoteLimit] : note, DateTime.UtcNow);
    public void SetHidden(bool hidden) => (Hidden, HiddenAt) = (hidden, DateTime.UtcNow);
    public void SetManual(int minutes) => (ManualMinutes, ManualAt) = (minutes, DateTime.UtcNow);

    public string? CustomCover { get; set; }
    public string? CustomHero { get; set; }
    public List<string> CoverHints { get; set; } = new();
    public List<string> HeroHints { get; set; } = new();
    /// <summary>Autres noms du jeu (anglais, dossier) pour trouver ses images quand le nom affiché est traduit.</summary>
    public List<string> SearchNames { get; set; } = new();
    public DateTime? ImagesSearchedAt { get; set; }
    /// <summary>Version de la recherche utilisée : quand elle s'améliore, on réessaie sans attendre.</summary>
    public int ImagesSearch { get; set; }

    [JsonIgnore] public int TotalMinutes => LauncherMinutes + ManualMinutes + (int)((CountedSeconds + OtherSeconds) / 60);

    /// <summary>Faux pour un jeu retiré, ou venu d'un launcher que PipouGames ne suit plus (Riot) : ses heures restent dans le fichier.</summary>
    [JsonIgnore] public bool Shown => !Hidden && Sources.All.Contains(Source);
    /// <summary>Steam et GOG Galaxy tiennent déjà leur propre compteur.</summary>
    [JsonIgnore] public bool CountedByLauncher => Source is Sources.Steam or Sources.Gog;
}

public sealed class LibraryFile
{
    public int Version { get; set; } = 1;
    public bool TrayNoticeShown { get; set; }
    public string Sort { get; set; } = "recent";
    /// <summary>Jeux affichés en tableau plutôt qu'en rangée de jaquettes, au choix sur chaque PC.</summary>
    public bool Table { get; set; }
    /// <summary>La croix ferme vraiment PipouGames, au lieu de le garder près de l'horloge. Propre à chaque PC.</summary>
    public bool CloseQuits { get; set; }
    /// <summary>Lancé par Windows, PipouGames reste près de l'horloge sans ouvrir sa fenêtre. Propre à chaque PC.</summary>
    public bool QuietStart { get; set; } = true;
    /// <summary>L'utilisateur a choisi de garder PipouGames sans l'installer : on ne repose plus la question.</summary>
    public bool StayPortable { get; set; }
    /// <summary>Design choisi sur ce PC. Null : « Nuit ».</summary>
    public string? Design { get; set; }
    public List<Game> Games { get; set; } = new();
    /// <summary>Listes de l'utilisateur.</summary>
    public List<GameGroup> Groups { get; set; } = new();
    /// <summary>Parties de tous les PC, pour le journal.</summary>
    public List<Play> Plays { get; set; } = new();
    /// <summary>Jeux proposés que l'utilisateur garde pour plus tard ou ne veut plus voir, par numéro Steam.</summary>
    public Dictionary<string, Wish> Wishes { get; set; } = new();

    public string? PcId { get; set; }
    public string? PcName { get; set; }
    /// <summary>Temps comptés par les autres PC.</summary>
    public List<Peer> Peers { get; set; } = new();
    /// <summary>Date de la copie envoyée dans le cloud ou enregistrée à la main.</summary>
    public DateTime? SavedAt { get; set; }
    public CloudSettings? Cloud { get; set; }
}

public sealed class Peer
{
    public string PcId { get; set; } = "";
    public string? PcName { get; set; }
    public Dictionary<string, double> Seconds { get; set; } = new();
}

public sealed class CloudSettings
{
    public string Service { get; set; } = "";
    public string? Account { get; set; }
    /// <summary>Dossier choisi dans OneDrive.</summary>
    public string? Folder { get; set; }
    public bool Auto { get; set; } = true;
    public DateTime? LastSync { get; set; }
}
