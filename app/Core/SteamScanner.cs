using Microsoft.Win32;

namespace PipouGames.Core;

public static class SteamScanner
{
    const string Images = "https://shared.steamstatic.com/store_item_assets/steam/apps/";

    public static string? FindSteam()
    {
        using var user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        var path = user?.GetValue("SteamPath") as string ?? Reg.MachineValue(@"SOFTWARE\Valve\Steam", "InstallPath");
        return path is not null && Directory.Exists(path) ? Paths.Native(path) : null;
    }

    public static IEnumerable<FoundGame> Scan() => FindSteam() is { } steam ? Scan(steam) : Enumerable.Empty<FoundGame>();

    public static IEnumerable<FoundGame> Scan(string steam)
    {
        var infos = ReadAppInfos(steam);
        var played = ReadPlaytimes(steam);
        var games = new List<FoundGame>();
        var installed = new HashSet<string>();

        foreach (var library in Libraries(steam))
        {
            var apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var app = Vdf.ParseText(Paths.ReadShared(file))["AppState"];
                var id = app?.Text("appid");
                var name = app?.Text("name");
                if (id is null || string.IsNullOrWhiteSpace(name)) continue;
                _ = int.TryParse(app!.Text("StateFlags"), out var flags);
                if ((flags & 4) == 0) continue; // 4 = entièrement installé
                if (id == "228980" || infos.GetValueOrDefault(id)?.Text("type")?.ToLowerInvariant() is "tool" or "config" or "music" or "dlc") continue;
                if (!installed.Add(id)) continue;
                var dir = Path.Combine(apps, "common", app.Text("installdir") ?? "");
                var (minutes, last) = played.GetValueOrDefault(id);
                games.Add(Make(id, name, infos.GetValueOrDefault(id), steam, true, dir, minutes, Later(last, Date(app.Text("LastPlayed")))));
            }
        }

        // Jeux déjà joués mais plus installés
        foreach (var (id, (minutes, last)) in played)
        {
            if (installed.Contains(id) || minutes <= 0) continue;
            var info = infos.GetValueOrDefault(id);
            if (info?.Text("name") is not { Length: > 0 } name || info.Text("type")?.ToLowerInvariant() != "game") continue;
            games.Add(Make(id, name, info, steam, false, null, minutes, last));
        }
        return games;
    }

    static FoundGame Make(string id, string name, VdfNode? info, string steam, bool installed, string? dir, int minutes, DateTime? last)
    {
        var cache = Path.Combine(steam, "appcache", "librarycache", id);
        var covers = LocalImages(cache, "library_600x900.jpg", "library_capsule.jpg");
        var heroes = LocalImages(cache, "library_hero.jpg");
        foreach (var (hints, kind, legacy) in new[] { (covers, "library_capsule", "library_600x900.jpg"), (heroes, "library_hero", "library_hero.jpg") })
        {
            var images = info?.Path("library_assets_full", kind, "image")?.Children;
            if ((images?.GetValueOrDefault("english") ?? images?.Values.FirstOrDefault())?.Value is { Length: > 0 } remote) hints.Add($"{Images}{id}/{remote}");
            hints.Add($"{Images}{id}/{legacy}");
        }
        return new FoundGame
        {
            Id = "steam:" + id,
            Name = name.Trim(),
            Source = Sources.Steam,
            Installed = installed,
            InstallDir = dir,
            LaunchTarget = "steam://rungameid/" + id,
            InstallUri = "steam://install/" + id,
            Minutes = minutes,
            LastPlayed = last,
            CoverHints = covers,
            HeroHints = heroes,
        };
    }

    static List<string> LocalImages(string folder, params string[] names)
    {
        if (!Directory.Exists(folder)) return new();
        var files = Directory.EnumerateFiles(folder, "*.jpg", SearchOption.AllDirectories).ToList();
        return names.SelectMany(n => files.Where(f => Path.GetFileName(f).Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    static IEnumerable<string> Libraries(string steam)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
        var file = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(file))
            foreach (var folder in Vdf.ParseText(Paths.ReadShared(file))["libraryfolders"]?.Children.Values ?? Enumerable.Empty<VdfNode>())
                if ((folder.Text("path") ?? folder.Value) is { Length: > 2 } path) result.Add(Paths.Native(path));
        return result;
    }

    /// <summary>Temps de jeu du compte utilisé en dernier sur ce PC.</summary>
    static Dictionary<string, (int Minutes, DateTime? Last)> ReadPlaytimes(string steam)
    {
        var result = new Dictionary<string, (int, DateTime?)>();
        var users = Path.Combine(steam, "userdata");
        if (!Directory.Exists(users)) return result;
        var config = Directory.EnumerateDirectories(users)
            .Select(d => new FileInfo(Path.Combine(d, "config", "localconfig.vdf")))
            .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (config is null) return result;
        var apps = Vdf.ParseText(Paths.ReadShared(config.FullName)).Path("UserLocalConfigStore", "Software", "Valve", "Steam", "apps");
        foreach (var (id, app) in apps?.Children ?? new())
        {
            _ = int.TryParse(app.Text("Playtime"), out var minutes);
            result[id] = (minutes, Date(app.Text("LastPlayed")));
        }
        return result;
    }

    static DateTime? Date(string? unix) =>
        long.TryParse(unix, out var s) && s > 86400 ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : null;

    static DateTime? Later(DateTime? a, DateTime? b) => a is null ? b : b is null || a > b ? a : b;

    /// <summary>Fiches des jeux (nom, type, images). Une fiche illisible ne bloque pas les autres.</summary>
    public static Dictionary<string, VdfNode> ReadAppInfos(string steam)
    {
        var result = new Dictionary<string, VdfNode>();
        var folder = Path.Combine(steam, "appcache", "appinfo");
        var single = Path.Combine(steam, "appcache", "appinfo.vdf");
        var files = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "appinfo_*.vdf").ToList() : new List<string>();
        if (File.Exists(single)) files.Add(single);
        foreach (var file in files)
        {
            try { ReadAppInfo(Paths.ReadSharedBytes(file), result); }
            catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { }
        }
        return result;
    }

    public static void ReadAppInfo(byte[] b, Dictionary<string, VdfNode> result)
    {
        if (b.Length < 8) return;
        void Add(uint id, VdfNode root)
        {
            if ((root["appinfo"] ?? root)["common"] is { } common) result[id.ToString()] = common;
        }

        switch (BitConverter.ToUInt32(b, 0))
        {
            // Depuis fin 2026 : 256 petits fichiers, avec en-tête (44), index (80 par jeu), textes puis données
            case 0x0756442A:
            {
                int count = BitConverter.ToInt32(b, 16), indexSize = BitConverter.ToInt32(b, 20);
                int stringCount = BitConverter.ToInt32(b, 24), stringSize = BitConverter.ToInt32(b, 28);
                var p = 44 + indexSize;
                var table = Strings(b, ref p, stringCount);
                var data = 44 + indexSize + stringSize;
                for (var i = 0; i < count; i++)
                {
                    var entry = 44 + i * 80;
                    var q = data + BitConverter.ToInt32(b, entry + 4) + 20; // 20 = empreinte SHA-1
                    Add(BitConverter.ToUInt32(b, entry), Vdf.ParseBinary(b, ref q, table));
                }
                break;
            }
            // Anciens formats : un seul fichier
            case 0x07564429 or 0x07564428 or 0x07564427:
            {
                var magic = BitConverter.ToUInt32(b, 0);
                var p = 8;
                List<string>? table = null;
                if (magic == 0x07564429)
                {
                    var t = (int)BitConverter.ToInt64(b, 8);
                    var n = BitConverter.ToInt32(b, t);
                    t += 4;
                    table = Strings(b, ref t, n);
                    p = 16;
                }
                var header = magic == 0x07564427 ? 40 : 60;
                while (true)
                {
                    var id = BitConverter.ToUInt32(b, p);
                    if (id == 0) break;
                    var size = BitConverter.ToInt32(b, p + 4);
                    var q = p + 8 + header;
                    Add(id, Vdf.ParseBinary(b, ref q, table));
                    p += 8 + size;
                }
                break;
            }
        }
    }

    static List<string> Strings(byte[] b, ref int p, int count)
    {
        var list = new List<string>(count);
        for (var i = 0; i < count; i++) list.Add(Vdf.CString(b, ref p));
        return list;
    }
}
