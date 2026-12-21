using System.Text.Json;
using Microsoft.Win32;

namespace PipouGames.Core;

/// <summary>Un espace réservé à PipouGames, avec un petit fichier par PC.</summary>
public interface ICloud
{
    Task<string?> AccountAsync(CancellationToken token);
    Task<List<string>> ListAsync(CancellationToken token);
    Task<string> ReadAsync(string name, CancellationToken token);
    Task WriteAsync(string name, string text, CancellationToken token);
}

/// <summary>Le cloud n'est pas installé ou pas connecté sur ce PC.</summary>
public sealed class CloudSignInException(string message) : Exception(message);

/// <summary>Le dossier choisi n'est pas là (clé USB ou disque débranché) : on attend sans rien perdre.</summary>
public sealed class CloudWaitingException(string message) : Exception(message);

/// <summary>
/// Chaque cloud passe par le dossier que son application synchronise déjà sur le PC : aucun mot de passe, aucune autorisation.
/// « Dossier » : un endroit choisi librement (clé USB, autre disque, NAS, ou un cloud que PipouGames ne connaît pas).
/// </summary>
public static class CloudServices
{
    public const string OneDrive = "OneDrive", Google = "Google Drive", Dropbox = "Dropbox", Folder = "Dossier";
    public static readonly string[] Clouds = { OneDrive, Google, Dropbox };

    /// <summary>Essais : dossier OneDrive factice sur ce PC.</summary>
    public static string? TestOneDrive;

    public static bool IsKnown(string service) => service == Folder || Clouds.Contains(service);

    public static string DisplayName(string service) => service == Folder ? "Dossier de mon choix" : service;

    /// <summary>Dossier synchronisé par l'application du cloud, ou null si elle n'est pas installée ou pas connectée.</summary>
    public static string? RootOf(string service)
    {
        try
        {
            switch (service)
            {
                case OneDrive:
                    if (TestOneDrive is { } test) return Directory.Exists(test) ? test : null;
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Personal"))
                        return key?.GetValue("UserFolder") is string root && Directory.Exists(root) ? root : null;
                case Google:
                    if (TestOneDrive is not null) return null;
                    return GoogleRoot();
                case Dropbox:
                    if (TestOneDrive is not null) return null;
                    var info = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dropbox", "info.json");
                    var path = File.Exists(info) ? DropboxFromInfo(File.ReadAllText(info)) : null;
                    path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Dropbox");
                    return Directory.Exists(path) ? path : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>Google Drive pour ordinateur : lecteur « Google Drive » (souvent G:) avec « Mon Drive », ou dossier copié dans le profil.</summary>
    static string? GoogleRoot()
    {
        string[] names = { "Mon Drive", "My Drive" };
        foreach (var drive in DriveInfo.GetDrives())
        {
            // Pas de lecteur réseau ni amovible : ils peuvent faire attendre longtemps
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            if (drive.Name.Equals(Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var name in names)
                if (Directory.Exists(Path.Combine(drive.RootDirectory.FullName, name))) return Path.Combine(drive.RootDirectory.FullName, name);
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return names.Select(n => Path.Combine(profile, n)).FirstOrDefault(Directory.Exists);
    }

    /// <summary>Lit le dossier Dropbox dans info.json (compte personnel d'abord).</summary>
    public static string? DropboxFromInfo(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var kind in new[] { "personal", "business" })
                if (doc.RootElement.TryGetProperty(kind, out var account) && account.TryGetProperty("path", out var path) && path.GetString() is { Length: > 0 } text)
                    return text;
        }
        catch (JsonException) { }
        return null;
    }

    public static ICloud Open(string service, string? folder = null) => IsKnown(service)
        ? new SyncedFolder(service, folder)
        : throw new ArgumentException("Cloud inconnu : " + service);

    /// <summary>Nom simple d'un endroit choisi : « Clé USB « SAUVEGARDE » (E:) », « Disque D: »…</summary>
    public static string DescribePlace(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        if (root.StartsWith(@"\\")) return "Dossier réseau";
        var letter = root.TrimEnd('\\');
        try
        {
            var drive = new DriveInfo(root);
            var label = drive.IsReady && drive.VolumeLabel.Length > 0 ? $" « {drive.VolumeLabel} »" : "";
            return drive.DriveType switch
            {
                DriveType.Removable => $"Clé USB{label} ({letter})",
                DriveType.Network => $"Dossier réseau ({letter})",
                _ => IsSystemDrive(path) ? $"Disque de Windows ({letter})" : $"Disque{label} ({letter})",
            };
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return letter; }
    }

    public static bool IsSystemDrive(string path) => string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);

    public static bool IsRemovable(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(path) ?? "").DriveType == DriveType.Removable; }
        catch (ArgumentException) { return false; }
    }
}

/// <summary>Sauvegarde dans un dossier : celui d'un cloud (OneDrive, Google Drive, Dropbox), ou un dossier choisi.</summary>
public sealed class SyncedFolder : ICloud
{
    const string Default = "PipouGames", Files = "bibliotheque-*.json";

    public string Service { get; }
    /// <summary>Cloud : dossier à partir de la racine du cloud. Dossier choisi : chemin complet du dossier PipouGames.</summary>
    public string Setting { get; private set; }

    bool Custom => Service == CloudServices.Folder;

    public SyncedFolder(string service, string? folder = null)
    {
        Service = service;
        Setting = folder ?? Default;
        if (Custom && !Path.IsPathFullyQualified(Setting)) throw new ArgumentException("Dossier de sauvegarde incomplet");
    }

    /// <summary>Racine du cloud, ou dossier PipouGames choisi.</summary>
    public string Root()
    {
        if (Custom)
        {
            if (!Directory.Exists(Path.GetPathRoot(Setting))) throw new CloudWaitingException($"Le dossier {Setting} n’est pas accessible : branche la clé ou le disque. PipouGames sauvegardera dès qu’il le verra, sans rien perdre.");
            return Setting;
        }
        return Path.GetFullPath(CloudServices.RootOf(Service) ?? throw new CloudSignInException(Service switch
        {
            CloudServices.OneDrive => "OneDrive n’est pas connecté sur ce PC. Ouvre OneDrive depuis le menu Démarrer, connecte-toi, puis réessaie.",
            CloudServices.Google => "Google Drive n’est pas installé sur ce PC. Installe « Google Drive pour ordinateur », connecte-toi, puis réessaie.",
            _ => "Dropbox n’est pas installé sur ce PC. Installe l’application Dropbox, connecte-toi, puis réessaie.",
        }));
    }

    /// <summary>Le dossier est-il là maintenant (clé rebranchée, cloud reconnecté) ?</summary>
    public bool Reachable()
    {
        try { Root(); return true; }
        catch (Exception e) when (e is CloudWaitingException or CloudSignInException) { return false; }
    }

    /// <summary>Dossier où sont rangés les fichiers.</summary>
    public string FolderPath => Custom ? Root() : Path.Combine(Root(), Setting);

    /// <summary>Chemin à montrer, par exemple « OneDrive\PipouGames » ou « E:\PipouGames ».</summary>
    public string Display => Custom ? Setting : Path.Combine(Service, Setting);

    static bool HasLibrary(string path) => Directory.Exists(path) && Directory.EnumerateFiles(path, Files).Any();

    /// <summary>Si la sauvegarde n'est pas à l'endroit attendu (nouveau PC, dossier déplacé depuis un autre PC), on la cherche dans le cloud.</summary>
    string Locate()
    {
        var expected = FolderPath;
        if (Custom || HasLibrary(expected)) return expected;
        var root = Root();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        var found = new DirectoryInfo(root).EnumerateFiles(Files, options).MaxBy(f => f.LastWriteTimeUtc)?.DirectoryName;
        if (found is null) return expected;
        Setting = Path.GetRelativePath(root, found);
        return found;
    }

    /// <summary>Dossier PipouGames dans le dossier choisi (sauf s'il s'appelle déjà ainsi).</summary>
    public static string TargetIn(string parent)
    {
        var chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return Path.GetFileName(chosen).Equals(Default, StringComparison.OrdinalIgnoreCase) ? chosen : Path.Combine(chosen, Default);
    }

    /// <summary>Range la sauvegarde dans un dossier PipouGames à l'endroit choisi. Tout est copié avant d'effacer l'ancien.</summary>
    public Task MoveAsync(string parent) => Task.Run(() =>
    {
        var target = TargetIn(parent);
        string? root = null;
        if (!Custom)
        {
            root = Root();
            if (!(target + "\\").StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Choisis un dossier qui se trouve dans ton {Service}, sinon rien ne serait sauvegardé en ligne.");
        }
        string? source = null;
        try { source = Locate(); }
        catch (CloudWaitingException) { } // ancien endroit débranché : on repart du nouveau
        if (target.Equals(source, StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(target);
        var files = source is not null && Directory.Exists(source) ? Directory.GetFiles(source, Files) : Array.Empty<string>();
        foreach (var file in files) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        Setting = root is null ? target : Path.GetRelativePath(root, target);
        foreach (var file in files) File.Delete(file);
        if (source is not null && Directory.Exists(source) && !Directory.EnumerateFileSystemEntries(source).Any()) Directory.Delete(source);
    });

    public Task<string?> AccountAsync(CancellationToken token)
    {
        var root = Root();
        if (Custom) return Task.FromResult<string?>(CloudServices.DescribePlace(Setting));
        if (Service != CloudServices.OneDrive) return Task.FromResult<string?>(root);
        if (CloudServices.TestOneDrive is not null) return Task.FromResult<string?>("ludo@exemple.fr");
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Personal");
        return Task.FromResult(key?.GetValue("UserEmail") as string);
    }

    public Task<List<string>> ListAsync(CancellationToken token) => Task.Run(() =>
    {
        var path = Locate();
        return Directory.Exists(path) ? Directory.GetFiles(path, Files).Select(f => Path.GetFileName(f)!).ToList() : new List<string>();
    }, token);

    // Task.Run : un fichier resté en ligne est téléchargé par Windows pendant la lecture
    public Task<string> ReadAsync(string name, CancellationToken token) => Task.Run(() => File.ReadAllText(Path.Combine(FolderPath, name)), token);

    public Task WriteAsync(string name, string text, CancellationToken token) => Task.Run(() =>
    {
        var path = Path.Combine(Directory.CreateDirectory(FolderPath).FullName, name);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, true);
    }, token);
}

/// <summary>Échange la bibliothèque avec le cloud : lit les fichiers des autres PC, puis écrit celui de ce PC s'il a changé.</summary>
public sealed class CloudSync(Library library, ICloud cloud)
{
    string? _lastSent;

    string MyFile => $"bibliotheque-{library.Data.PcId}.json";

    /// <summary>Bibliothèques des autres PC ; un fichier illisible est signalé sans bloquer les autres.</summary>
    public async Task<List<LibraryFile>> FetchAsync(Action<Exception>? log, CancellationToken token)
    {
        var found = new List<LibraryFile>();
        foreach (var name in await cloud.ListAsync(token))
        {
            if (name == MyFile) continue;
            var text = await cloud.ReadAsync(name, token);
            try { found.Add(Library.Parse(text)); }
            catch (Exception e) when (e is JsonException or InvalidDataException) { log?.Invoke(e); }
        }
        return found;
    }

    /// <summary>Rend vrai si la bibliothèque de ce PC a changé. À appeler depuis le fil de l'interface : la fusion s'y fait.</summary>
    public async Task<bool> RunAsync(Action<Exception>? log, CancellationToken token)
    {
        var others = await FetchAsync(log, token);
        var before = library.Content();
        foreach (var other in others) LibraryMerge.Combine(library.Data, other);
        var content = library.Content();
        if (content != _lastSent)
        {
            await cloud.WriteAsync(MyFile, library.ExportText(), token);
            _lastSent = content;
        }
        return content != before;
    }
}
