using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PipouGames.Core;

/// <summary>
/// Installation pour tous les utilisateurs du PC : Program Files, raccourcis et liste des applications de Windows.
/// Le programme s'installe lui-même. Seules les méthodes marquées « administrateur » modifient ces endroits.
/// </summary>
public sealed class Installation
{
    // Modes de lancement internes
    public const string AdminInstall = "--admin-installer", AdminUpdate = "--admin-maj", AdminRemove = "--admin-desinstaller", AdminLinks = "--admin-raccourcis", Remove = "--desinstaller";
    const string Name = "PipouGames";

    readonly RegistryKey _root;
    readonly string _listKey, _desktopLink, _menuLink;
    readonly string[] _ownPlaces;

    /// <summary>
    /// Contenu du logo (.ico). Windows garde en mémoire l'icône d'un programme, même après une mise à jour :
    /// les raccourcis utilisent donc un fichier dont le nom change avec le logo.
    /// </summary>
    public byte[]? Logo { get; init; }

    public string Program { get; }
    /// <summary>Essai dans un dossier ordinaire : aucun droit d'administrateur demandé.</summary>
    public bool IsTest { get; }

    string Folder => Path.GetDirectoryName(Program)!;

    /// <param name="test">Dossier d'essai qui remplace Program Files, le bureau et le menu Démarrer.</param>
    public Installation(string? test = null)
    {
        IsTest = test is not null;
        string At(Environment.SpecialFolder real, string trial) => test is null ? Environment.GetFolderPath(real) : Path.Combine(Path.GetFullPath(test), trial);
        Program = Path.Combine(At(Environment.SpecialFolder.ProgramFiles, "Program Files"), Name, Name + ".exe");
        _desktopLink = Path.Combine(At(Environment.SpecialFolder.CommonDesktopDirectory, "Bureau"), Name + ".lnk");
        _menuLink = Path.Combine(At(Environment.SpecialFolder.CommonPrograms, "Menu"), Name + ".lnk");
        // Raccourcis que l'utilisateur a pu faire lui-même : son bureau, son menu Démarrer, sa barre des tâches
        _ownPlaces = new[]
        {
            At(Environment.SpecialFolder.DesktopDirectory, "Bureau perso"),
            At(Environment.SpecialFolder.Programs, "Menu perso"),
            Path.Combine(At(Environment.SpecialFolder.ApplicationData, "Donnees"), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
        };
        _root = test is null ? Registry.LocalMachine : Registry.CurrentUser;
        _listKey = test is null ? @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PipouGames" : @"Software\PipouGames-essai\Uninstall";
    }

    public bool Contains(string program) => Path.GetFullPath(program).Equals(Program, StringComparison.OrdinalIgnoreCase);

    /// <summary>Version installée, ou null.</summary>
    public Version? Installed
    {
        get
        {
            if (!File.Exists(Program)) return null;
            var info = FileVersionInfo.GetVersionInfo(Program);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
    }

    /// <summary>Administrateur. Copie le programme, puis crée les raccourcis et l'entrée dans les applications de Windows.</summary>
    public void Install(string source, Version version)
    {
        Directory.CreateDirectory(Folder);
        var (fresh, old) = (Path.ChangeExtension(Program, ".maj.exe"), Path.ChangeExtension(Program, ".ancien.exe"));
        CopyContent(source, fresh);
        File.Delete(old);
        var replaced = File.Exists(Program);
        if (replaced) File.Move(Program, old); // Windows permet de renommer un programme ouvert, pas de l'écraser
        try { File.Move(fresh, Program); }
        catch
        {
            if (replaced) File.Move(old, Program);
            throw;
        }
        if (replaced) DeleteSoon(old);
        Link(_desktopLink);
        Link(_menuLink);
        Register(version);
        RefreshSharedLinks();
    }

    /// <summary>Copie le contenu seul : la marque « venu d'Internet » ne suit pas, sinon Windows avertirait à chaque ouverture.</summary>
    public static void CopyContent(string source, string target)
    {
        using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        from.CopyTo(to);
    }

    /// <summary>Administrateur. Entrée dans « Applications installées » de Windows.</summary>
    public void Register(Version version)
    {
        using var key = _root.CreateSubKey(_listKey);
        key.SetValue("DisplayName", Name);
        key.SetValue("DisplayVersion", version.ToString(3));
        key.SetValue("Publisher", "Shyria");
        key.SetValue("DisplayIcon", Program);
        key.SetValue("InstallLocation", Folder);
        key.SetValue("UninstallString", $"\"{Program}\" {Remove}");
        key.SetValue("EstimatedSize", (int)(new FileInfo(Program).Length / 1024));
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
    }

    void Link(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = OpenLink(path);
        link.TargetPath = Program;
        link.WorkingDirectory = Folder;
        link.Description = "Tous tes jeux dans une seule bibliothèque";
        link.Save();
    }

    // ---------- Logo des raccourcis ----------

    string LogoName => "logo-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Logo!))[..8].ToLowerInvariant() + ".ico";

    /// <summary>Administrateur. Met le logo actuel sur les raccourcis communs et dans la liste des applications de Windows.</summary>
    public void RefreshSharedLinks()
    {
        if (Logo is null) return;
        var icon = WriteLogo(Folder);
        foreach (var link in new[] { _desktopLink, _menuLink }) SetIcon(link, icon);
        using (var key = _root.OpenSubKey(_listKey, true)) key?.SetValue("DisplayIcon", icon);
        foreach (var old in Directory.GetFiles(Folder, "logo-*.ico").Where(f => f != icon)) DeleteSoon(old);
        RedrawIcons();
    }

    /// <summary>Sans droits particuliers. Met le logo actuel sur les raccourcis de l'utilisateur. Vrai si l'un d'eux a changé.</summary>
    /// <param name="folder">Dossier de l'utilisateur, si le logo n'est pas encore à côté du programme.</param>
    public bool RefreshOwnLinks(string folder)
    {
        if (Logo is null) return false;
        var links = _ownPlaces.Where(Directory.Exists).SelectMany(p => Directory.GetFiles(p, Name + "*.lnk")).ToList();
        if (links.Count == 0) return false;
        var shared = Path.Combine(Folder, LogoName);
        var icon = File.Exists(shared) ? shared : WriteLogo(folder);
        return links.Count(link => SetIcon(link, icon)) > 0;
    }

    string WriteLogo(string folder)
    {
        var path = Path.Combine(folder, LogoName);
        if (!File.Exists(path) || new FileInfo(path).Length != Logo!.Length) File.WriteAllBytes(path, Logo!);
        return path;
    }

    /// <summary>Ne touche ni aux raccourcis d'un autre programme, ni à une icône choisie par l'utilisateur.</summary>
    bool SetIcon(string path, string icon)
    {
        if (!File.Exists(path)) return false;
        var link = OpenLink(path);
        if (!Program.Equals((string)link.TargetPath, StringComparison.OrdinalIgnoreCase)) return false;
        var now = (string)link.IconLocation;
        var file = now.Contains(',') ? now[..now.LastIndexOf(',')] : now;
        if (file.Equals(icon, StringComparison.OrdinalIgnoreCase)) return false;
        var ours = file.Length == 0 || file.Equals(Program, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(file).StartsWith("logo-", StringComparison.OrdinalIgnoreCase) && file.Contains(Name, StringComparison.OrdinalIgnoreCase);
        if (!ours) return false;
        link.IconLocation = icon + ",0";
        link.Save();
        return true;
    }

    static dynamic OpenLink(string path)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Raccourcis impossibles sur ce PC"))!;
        return shell.CreateShortcut(path);
    }

    /// <summary>Demande à Windows de relire les icônes affichées.</summary>
    public static void RedrawIcons() => SHChangeNotify(0x08000000, 0x1000, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, IntPtr first, IntPtr second);

    /// <summary>Administrateur. Retire tout ce que l'installation a posé. La bibliothèque de chacun reste en place.</summary>
    public void Uninstall()
    {
        File.Delete(_desktopLink);
        File.Delete(_menuLink);
        _root.DeleteSubKeyTree(_listKey, false);
        foreach (var file in new[] { ".maj.exe", ".ancien.exe" }) DeleteSoon(Path.ChangeExtension(Program, file));
        if (Directory.Exists(Folder)) foreach (var logo in Directory.GetFiles(Folder, "logo-*.ico")) DeleteSoon(logo);
        // Le programme ouvert ne peut pas s'effacer : Windows le fait juste après sa fermeture. Le dossier ne part que s'il est vide.
        if (!File.Exists(Program)) return;
        var system = Environment.SystemDirectory;
        var erase = $"del /f /q \"{Program}\"";
        Process.Start(new ProcessStartInfo(Path.Combine(system, "cmd.exe"), $"/d /c ping -n 3 127.0.0.1 >nul & {erase} & ping -n 4 127.0.0.1 >nul & {erase} & rmdir \"{Folder}\"")
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = system })?.Dispose();
    }

    /// <summary>Administrateur. Efface maintenant, ou au prochain démarrage de Windows si le fichier sert encore.</summary>
    public static void DeleteSoon(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MoveFileEx(file, null, 4); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileEx(string file, string? target, int flags);
}
