using System.Diagnostics;

namespace PipouGames.Core;

public sealed record ShortcutCandidate(string Name, string Exe, string? Args);

/// <summary>Propose les raccourcis du bureau qui pourraient être des jeux sans launcher.</summary>
public static class Shortcuts
{
    static readonly string[] NotGames =
    {
        "Microsoft", "Google", "Mozilla", "Adobe", "Discord", "Valve", "Epic Games", "Electronic Arts", "Ubisoft", "Blizzard",
        "GOG", "Riot Games", "Logitech", "CPUID", "Guru3D", "MSI", "Micro-Star", "GitHub", "NVIDIA", "Advanced Micro Devices", "Intel",
        "Brave", "Opera", "Spotify", "VideoLAN", "Anthropic", "OBS", "Zoom", "Razer", "Corsair", "7-Zip", "win.rar", "PipouGames",
    };

    static readonly string[] NotGameFolders = { @"\Microsoft Office\", @"\Windows\", @"\WindowsApps\", @"\Riot Client\", @"\steamapps\" };

    public static List<ShortcutCandidate> Find(IEnumerable<Game> library)
    {
        var games = library.Where(g => !g.Hidden).ToList();
        var result = new List<ShortcutCandidate>();
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return result;
        dynamic shell = Activator.CreateInstance(shellType)!;

        foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory }.Select(Environment.GetFolderPath).Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(folder, "*.lnk"))
            {
                string exe, args;
                try
                {
                    var link = shell.CreateShortcut(file);
                    exe = link.TargetPath;
                    args = link.Arguments;
                }
                catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { continue; }

                if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) continue;
                if (NotGameFolders.Any(f => exe.Contains(f, StringComparison.OrdinalIgnoreCase))) continue;
                if (games.Any(g => exe.Equals(g.LaunchTarget, StringComparison.OrdinalIgnoreCase)
                    || (g.Source != Sources.Manual && g.Installed && g.InstallDir is { Length: > 3 } d && exe.StartsWith(Paths.Native(d) + "\\", StringComparison.OrdinalIgnoreCase)))) continue;
                var info = FileVersionInfo.GetVersionInfo(exe);
                var about = $"{info.CompanyName} {info.ProductName} {info.LegalCopyright}";
                if (NotGames.Any(n => about.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(new ShortcutCandidate(Path.GetFileNameWithoutExtension(file), exe, string.IsNullOrWhiteSpace(args) ? null : args));
            }
        return result.DistinctBy(r => r.Exe.ToLowerInvariant()).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
