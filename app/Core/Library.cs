using System.Text.Encodings.Web;
using System.Text.Json;

namespace PipouGames.Core;

/// <summary>Charge, enregistre et met à jour la bibliothèque.</summary>
public sealed class Library
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly string _file;
    public string Folder { get; }
    public string ImageFolder { get; }
    public LibraryFile Data { get; private set; } = new();
    /// <summary>Vrai tant que rien n'a été enregistré : premier démarrage sur ce PC.</summary>
    public bool IsNew => !File.Exists(_file);

    public Library(string folder, string? machine = null)
    {
        Folder = folder;
        ImageFolder = Path.Combine(folder, "images");
        _file = Path.Combine(folder, "bibliotheque.json");
        Directory.CreateDirectory(ImageFolder);
        Load();
        LibraryMerge.Identify(Data, machine ?? Environment.MachineName);
    }

    void Load()
    {
        foreach (var path in new[] { _file, _file + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                Data = Read(path);
                return;
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidDataException)
            {
                // Fichier abîmé : on le met de côté au lieu de l'écraser, puis on essaie la copie de secours
                try { File.Copy(path, $"{path}.abime-{DateTime.Now:yyyyMMdd-HHmmss}", true); } catch (IOException) { }
            }
        }
    }

    static LibraryFile Read(string path) => Parse(File.ReadAllText(path));

    public static LibraryFile Parse(string text)
    {
        var data = JsonSerializer.Deserialize<LibraryFile>(text, Json);
        if (data?.Games is null) throw new InvalidDataException("Ce fichier n'est pas une bibliothèque PipouGames.");
        data.Games.RemoveAll(g => g is null || string.IsNullOrWhiteSpace(g.Id) || string.IsNullOrWhiteSpace(g.Name));
        data.Games = data.Games.DistinctBy(g => g.Id).ToList();
        data.Peers = (data.Peers ?? new()).Where(p => p?.PcId is { Length: > 0 } && p.Seconds is not null).ToList();
        data.Groups = GameGroup.Clean(data.Groups);
        data.Plays = Journal.Clean(data.Plays);
        data.Wishes = Wish.Clean(data.Wishes);
        foreach (var g in data.Games)
        {
            g.Rating = Math.Clamp(g.Rating, 0, 5);
            if (g.Note?.Length > Game.NoteLimit) g.Note = g.Note[..Game.NoteLimit];
        }
        LibraryMerge.Recount(data);
        return data;
    }

    public void Save()
    {
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Data, Json));
        if (File.Exists(_file)) File.Replace(temp, _file, _file + ".bak");
        else File.Move(temp, _file);
    }

    public void Export(string path) => File.WriteAllText(path, ExportText());

    /// <summary>Copie à partager avec un autre PC, sans la connexion au cloud ni les dossiers de ce PC.</summary>
    public string ExportText() => Copy(DateTime.UtcNow);

    /// <summary>Contenu sans date, pour savoir si quelque chose a changé.</summary>
    public string Content() => Copy(null);

    string Copy(DateTime? savedAt) => JsonSerializer.Serialize(new LibraryFile { Games = Data.Games.Select(LibraryMerge.Portable).ToList(), PcId = Data.PcId, PcName = Data.PcName, Peers = Data.Peers, Groups = Data.Groups, Plays = Data.Plays, Wishes = Data.Wishes, SavedAt = savedAt }, Json);

    /// <summary>Applique le résultat d'une recherche de jeux. Rien n'est jamais supprimé : un jeu absent devient « Non installé ».</summary>
    public void Merge(ScanResult scan)
    {
        var known = Data.Games.ToDictionary(g => g.Id);
        var seen = new HashSet<string>();

        foreach (var f in scan.Games)
        {
            if (!seen.Add(f.Id)) continue;
            if (!known.TryGetValue(f.Id, out var g))
            {
                g = new Game { Id = f.Id, Source = f.Source };
                known[f.Id] = g;
                Data.Games.Add(g);
            }
            g.Name = f.Name;
            g.Installed = f.Installed;
            g.LaunchTarget = f.LaunchTarget ?? g.LaunchTarget;
            g.LaunchArgs = f.LaunchTarget is null ? g.LaunchArgs : f.LaunchArgs;
            g.InstallUri = f.InstallUri ?? g.InstallUri;
            g.IconPath = f.IconPath ?? g.IconPath;
            if (f.Installed) g.InstallDir = f.InstallDir;
            if (f.CoverHints.Count > 0) g.CoverHints = f.CoverHints;
            if (f.HeroHints.Count > 0) g.HeroHints = f.HeroHints;
            if (f.SearchNames.Count > 0 && !f.SearchNames.SequenceEqual(g.SearchNames ?? new()))
            {
                g.SearchNames = f.SearchNames;
                g.ImagesSearchedAt = null; // nouveau nom connu : on cherche l'image sans attendre une semaine
            }
            // Le launcher peut perdre son historique (réinstallation) : on garde toujours la plus grande valeur connue
            g.LauncherMinutes = Math.Max(g.LauncherMinutes, f.Minutes);
            if (f.LastPlayed > (g.LastPlayed ?? DateTime.MinValue)) g.LastPlayed = f.LastPlayed;
        }

        foreach (var g in Data.Games)
        {
            if (g.Source == Sources.Manual) g.Installed = File.Exists(g.LaunchTarget);
            else if (!Sources.All.Contains(g.Source)) g.Installed = false;
            else if (scan.CompletedSources.Contains(g.Source) && !seen.Contains(g.Id)) g.Installed = false;
        }
    }

    /// <summary>Ajoute la bibliothèque d'un autre PC : heures, jeux terminés et jeux retirés, sans rien perdre ici.</summary>
    public int Import(string path)
    {
        var other = Read(path);
        LibraryMerge.Combine(Data, other);
        return other.Games.Count;
    }

    /// <summary>Réunit des bibliothèques venues du cloud pour les montrer avant de les accepter.</summary>
    public static LibraryFile? Preview(List<LibraryFile> others)
    {
        if (others.Count == 0) return null;
        var all = new LibraryFile { PcId = "apercu" };
        foreach (var other in others) LibraryMerge.Combine(all, other);
        var latest = others.MaxBy(o => o.SavedAt ?? DateTime.MinValue)!;
        (all.SavedAt, all.PcName) = (latest.SavedAt, latest.PcName);
        return all;
    }

    public Game AddManual(string name, string exe, string? args = null)
    {
        var full = Path.GetFullPath(exe);
        var existing = Data.Games.FirstOrDefault(g => g.Source == Sources.Manual && string.Equals(g.LaunchTarget, full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.SetHidden(false);
            existing.Installed = File.Exists(full);
            return existing;
        }
        var game = new Game { Id = "manuel:" + Guid.NewGuid().ToString("N"), Name = name.Trim(), Source = Sources.Manual };
        SetProgram(game, full, args);
        Data.Games.Add(game);
        return game;
    }

    public static void SetProgram(Game game, string exe, string? args = null)
    {
        game.LaunchTarget = exe;
        game.LaunchArgs = args;
        game.InstallDir = Path.GetDirectoryName(exe);
        game.IconPath = exe;
        game.Installed = File.Exists(exe);
    }
}
