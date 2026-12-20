using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PipouGames.Core;

/// <summary>Repère les jeux en cours en comparant les programmes ouverts aux dossiers des jeux.</summary>
public static class PlayTracker
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    const int QueryLimitedInformation = 0x1000; // ne donne que le chemin du programme, comme le Gestionnaire des tâches

    public static List<string> RunningPrograms()
    {
        var paths = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id <= 4) continue;
                var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    var name = new StringBuilder(1024);
                    var size = name.Capacity;
                    if (QueryFullProcessImageName(handle, 0, name, ref size)) paths.Add(name.ToString());
                }
                finally { CloseHandle(handle); }
            }
        }
        return paths;
    }

    public static HashSet<string> FindRunning(IEnumerable<Game> games, IReadOnlyCollection<string> programs)
    {
        var targets = games.Where(g => g.Installed).Select(g => (g.Id, Target: Target(g))).Where(t => t.Target is not null).ToList();
        var running = new HashSet<string>();
        foreach (var program in programs)
        {
            // Si un dossier en contient un autre, le plus précis gagne
            var best = targets
                .Where(t => t.Target!.EndsWith('\\') ? program.StartsWith(t.Target, StringComparison.OrdinalIgnoreCase) : program.Equals(t.Target, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.Target!.Length).FirstOrDefault();
            if (best.Id is not null) running.Add(best.Id);
        }
        return running;
    }

    /// <summary>Dossier du jeu (fini par \), ou programme exact s'il est rangé dans un dossier commun comme Téléchargements.</summary>
    static string? Target(Game g)
    {
        var exe = g.Source == Sources.Manual ? g.LaunchTarget : null;
        if (string.IsNullOrEmpty(g.InstallDir) || IsShared(g.InstallDir)) return exe;
        return Paths.Native(g.InstallDir) + "\\";
    }

    static bool IsShared(string dir)
    {
        dir = Paths.Native(dir);
        if (dir.Length <= 3) return true;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shared = new[]
        {
            profile, Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        return shared.Any(s => s.Length > 0 && s.TrimEnd('\\').Equals(dir, StringComparison.OrdinalIgnoreCase))
            || (dir + "\\").StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
