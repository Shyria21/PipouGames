using Microsoft.Win32;

namespace PipouGames.Core;

public sealed class FoundGame
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Source { get; init; }
    public bool Installed { get; init; } = true;
    public string? InstallDir { get; init; }
    public string? LaunchTarget { get; init; }
    public string? LaunchArgs { get; init; }
    public string? InstallUri { get; init; }
    public string? IconPath { get; init; }
    public int Minutes { get; init; }
    public DateTime? LastPlayed { get; init; }
    public List<string> CoverHints { get; init; } = new();
    public List<string> HeroHints { get; init; } = new();
    public List<string> SearchNames { get; init; } = new();
}

public sealed class ScanResult
{
    public List<FoundGame> Games { get; } = new();
    /// <summary>Launchers lus jusqu'au bout. En cas d'erreur, on ne touche pas à leurs jeux.</summary>
    public HashSet<string> CompletedSources { get; } = new();
    public List<string> Errors { get; } = new();
}

public static class Scanner
{
    static readonly (string Source, Func<IEnumerable<FoundGame>> Scan)[] Launchers =
    {
        (Sources.Steam, SteamScanner.Scan),
        (Sources.Epic, EpicScanner.Scan),
        (Sources.Gog, GogScanner.Scan),
        (Sources.Ubisoft, UbisoftScanner.Scan),
        (Sources.Ea, EaScanner.Scan),
        (Sources.BattleNet, BattleNetScanner.Scan),
        (Sources.Xbox, XboxScanner.Scan),
    };

    public static ScanResult ScanAll()
    {
        var result = new ScanResult();
        foreach (var (source, scan) in Launchers)
        {
            try
            {
                result.Games.AddRange(scan().ToList());
                result.CompletedSources.Add(source);
            }
            catch (Exception e)
            {
                result.Errors.Add($"{source} : {e.Message}");
            }
        }
        return result;
    }
}

static class Reg
{
    /// <summary>Lit une clé machine dans les deux vues du registre (64 et 32 bits).</summary>
    public static IEnumerable<RegistryKey> Machine(string path)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(path);
            if (key is not null) yield return key;
        }
    }

    public static string? MachineValue(string path, string name) =>
        Machine(path).Select(k => k.GetValue(name) as string).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    public static IEnumerable<(string Name, RegistryKey Key)> MachineChildren(string path)
    {
        foreach (var key in Machine(path))
            foreach (var name in key.GetSubKeyNames())
            {
                using var child = key.OpenSubKey(name);
                if (child is not null) yield return (name, child);
            }
    }
}

static class Paths
{
    public static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    public static string Native(string path) => path.Replace('/', '\\').TrimEnd('\\');

    public static string ReadShared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    public static byte[] ReadSharedBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
