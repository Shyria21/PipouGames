using Microsoft.Win32;

namespace PipouGames.Core;

/// <summary>Lancement avec Windows, pour cet utilisateur seulement (le même réglage que « Applications de démarrage » dans Windows).</summary>
/// <param name="root">Emplacement du réglage ; les essais en utilisent un autre pour ne pas toucher à celui de Windows.</param>
public sealed class WindowsStartup(string program, string root = @"Software\Microsoft\Windows\CurrentVersion")
{
    /// <summary>Démarrer près de l'horloge, sans ouvrir la fenêtre.</summary>
    public const string Quiet = "--discret";
    const string Name = "PipouGames";

    string RunKey => root + @"\Run";
    string ApprovedKey => root + @"\Explorer\StartupApproved\Run";

    string Command(bool quiet) => $"\"{program}\"" + (quiet ? " " + Quiet : "");

    /// <summary>Vrai si Windows lancera PipouGames. Tient compte d'un refus dans le Gestionnaire des tâches.</summary>
    public bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(Name) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(Name) is not byte[] { Length: > 0 } state || state[0] % 2 == 0; // impair : désactivé par l'utilisateur
        }
    }

    public void Set(bool on, bool quiet)
    {
        using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true)) approved?.DeleteValue(Name, false);
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) run.SetValue(Name, Command(quiet));
        else run.DeleteValue(Name, false);
    }

    /// <summary>Si le programme a été déplacé, Windows doit connaître son nouvel endroit. Ne change jamais le choix de l'utilisateur.</summary>
    public void Repair(bool quiet)
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (run?.GetValue(Name) is string known && known != Command(quiet)) run.SetValue(Name, Command(quiet));
    }
}
