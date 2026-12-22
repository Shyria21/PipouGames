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
    public const string AdminInstall = "--admin-installer", AdminUpdate = "--admin-maj", AdminRemove = "--admin-desinstaller", Remove = "--desinstaller";
    const string Name = "PipouGames";

    readonly RegistryKey _root;
    readonly string _listKey, _desktopLink, _menuLink;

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
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Raccourcis impossibles sur ce PC"))!;
        var link = shell.CreateShortcut(path);
        link.TargetPath = Program;
        link.WorkingDirectory = Folder;
        link.Description = "Tous tes jeux dans une seule bibliothèque";
        link.Save();
    }

    /// <summary>Administrateur. Retire tout ce que l'installation a posé. La bibliothèque de chacun reste en place.</summary>
    public void Uninstall()
    {
        File.Delete(_desktopLink);
        File.Delete(_menuLink);
        _root.DeleteSubKeyTree(_listKey, false);
        foreach (var file in new[] { ".maj.exe", ".ancien.exe" }) DeleteSoon(Path.ChangeExtension(Program, file));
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
