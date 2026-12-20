using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PipouGames.Core;

public static class EpicScanner
{
    public static IEnumerable<FoundGame> Scan() => Scan(Path.Combine(Paths.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests"));

    public static IEnumerable<FoundGame> Scan(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
        {
            JsonElement j;
            try { j = JsonDocument.Parse(Paths.ReadShared(file)).RootElement; }
            catch (JsonException) { continue; }
            string? Text(string key) => j.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            var app = Text("AppName");
            var name = Text("DisplayName");
            var dir = Text("InstallLocation");
            if (app is null || string.IsNullOrWhiteSpace(name) || dir is null || !Directory.Exists(dir)) continue;
            if (j.TryGetProperty("bIsIncompleteInstall", out var partial) && partial.ValueKind == JsonValueKind.True) continue;
            if (Text("MainGameAppName") is { Length: > 0 } main && main != app) continue; // extension d'un autre jeu
            if (j.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array && cats.GetArrayLength() > 0
                && !cats.EnumerateArray().Any(c => c.GetString() == "games")) continue;

            var key = Text("CatalogNamespace") is { Length: > 0 } ns && Text("CatalogItemId") is { Length: > 0 } item
                ? $"{ns}%3A{item}%3A{app}" : Uri.EscapeDataString(app);
            var exe = Text("LaunchExecutable") is { Length: > 0 } e ? Path.Combine(dir, Paths.Native(e)) : null;
            yield return new FoundGame
            {
                Id = "epic:" + app,
                Name = name.Trim(),
                Source = Sources.Epic,
                InstallDir = Paths.Native(dir),
                LaunchTarget = $"com.epicgames.launcher://apps/{key}?action=launch&silent=true",
                InstallUri = $"com.epicgames.launcher://apps/{key}?action=install",
                IconPath = exe,
            };
        }
    }
}

public static class GogScanner
{
    static (string Stamp, List<GogPlayed> Rows) _cache = ("", new());

    public sealed record GogPlayed(string Id, string Title, int Minutes, DateTime? Last, string? Cover, string? Hero);

    public static IEnumerable<FoundGame> Scan()
    {
        var played = ReadGalaxy(Path.Combine(Paths.ProgramData, "GOG.com", "Galaxy", "storage", "galaxy-2.0.db")).ToDictionary(p => p.Id);
        var client = Reg.MachineValue(@"SOFTWARE\GOG.com\GalaxyClient\paths", "client") is { } c ? Path.Combine(c, "GalaxyClient.exe") : null;
        if (!File.Exists(client)) client = null;
        var seen = new HashSet<string>();

        foreach (var (id, key) in Reg.MachineChildren(@"SOFTWARE\GOG.com\Games"))
        {
            var name = key.GetValue("gameName") as string;
            var dir = key.GetValue("path") as string;
            var exe = key.GetValue("exe") as string;
            if (string.IsNullOrWhiteSpace(name) || dir is null || !Directory.Exists(dir)) continue;
            if (key.GetValue("dependsOn") is string { Length: > 0 }) continue; // extension
            if (!seen.Add(id)) continue;
            var p = played.GetValueOrDefault(id);
            yield return Make(id, name, p, true) with
            {
                Dir = Paths.Native(dir),
                Target = client ?? exe,
                Args = client is null ? null : $"/command=runGame /gameId={id} /path=\"{Paths.Native(dir)}\"",
                Icon = exe,
            };
        }
        foreach (var p in played.Values)
            if (p.Minutes > 0 && seen.Add(p.Id)) yield return Make(p.Id, p.Title, p, false);
    }

    sealed record Draft(string Id, string Name, GogPlayed? Played, bool Installed)
    {
        public string? Dir, Target, Args, Icon;
        public static implicit operator FoundGame(Draft d) => new()
        {
            Id = "gog:" + d.Id,
            Name = d.Name.Trim(),
            Source = Sources.Gog,
            Installed = d.Installed,
            InstallDir = d.Dir,
            LaunchTarget = d.Target,
            LaunchArgs = d.Args,
            InstallUri = "goggalaxy://openGameView/" + d.Id,
            IconPath = d.Icon,
            Minutes = d.Played?.Minutes ?? 0,
            LastPlayed = d.Played?.Last,
            CoverHints = d.Played?.Cover is { } c ? new() { c } : new(),
            HeroHints = d.Played?.Hero is { } h ? new() { h } : new(),
        };
    }

    static Draft Make(string id, string name, GogPlayed? played, bool installed) => new(id, name, played, installed);

    /// <summary>Lit une copie de la base de GOG Galaxy, pour ne jamais gêner le launcher.</summary>
    static List<GogPlayed> ReadGalaxy(string db)
    {
        if (!File.Exists(db)) return new();
        var files = new[] { "", "-wal" }.Select(s => new FileInfo(db + s)).Where(f => f.Exists).ToList();
        var stamp = string.Join("|", files.Select(f => $"{f.Length}:{f.LastWriteTimeUtc.Ticks}"));
        if (stamp == _cache.Stamp) return _cache.Rows;

        var temp = Path.Combine(Path.GetTempPath(), "PipouGames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var f in files) File.WriteAllBytes(Path.Combine(temp, "g.db" + f.Name["galaxy-2.0.db".Length..]), Paths.ReadSharedBytes(f.FullName));
            using var sqlite = new Sqlite(Path.Combine(temp, "g.db"));
            const string piece = "(select value from GamePieces p join GamePieceTypes y on y.id = p.gamePieceTypeId where p.releaseKey = t.releaseKey and y.type = '{0}' limit 1)";
            var rows = sqlite.Query(
                $"select t.releaseKey, sum(t.minutesInGame), {string.Format(piece, "title")}, {string.Format(piece, "originalImages")}, " +
                "(select max(lastPlayedDate) from LastPlayedDates l where l.gameReleaseKey = t.releaseKey) " +
                "from GameTimes t where t.releaseKey like 'gog\\_%' escape '\\' group by t.releaseKey", 5);
            var list = new List<GogPlayed>();
            foreach (var r in rows)
            {
                if (JsonText(r[2], "title") is not { Length: > 0 } title) continue;
                _ = int.TryParse(r[1], out var minutes);
                DateTime? last = DateTime.TryParse(r[4], null, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) && d.Year > 2000 ? d : null;
                list.Add(new GogPlayed(r[0]!["gog_".Length..], title, minutes, last, Jpg(JsonText(r[3], "verticalCover")), Jpg(JsonText(r[3], "background"))));
            }
            _cache = (stamp, list);
            return list;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static string? Jpg(string? url) => url?.Replace(".webp", ".jpg");

    static string? JsonText(string? json, string key)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}

public static class UbisoftScanner
{
    public static IEnumerable<FoundGame> Scan()
    {
        var seen = new HashSet<string>();
        foreach (var (id, key) in Reg.MachineChildren(@"SOFTWARE\Ubisoft\Launcher\Installs"))
        {
            if (key.GetValue("InstallDir") is not string dir || !Directory.Exists(dir) || !seen.Add(id)) continue;
            dir = Paths.Native(dir);
            var uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Uplay Install " + id;
            yield return new FoundGame
            {
                Id = "ubisoft:" + id,
                Name = Reg.MachineValue(uninstall, "DisplayName") ?? Path.GetFileName(dir),
                Source = Sources.Ubisoft,
                InstallDir = dir,
                LaunchTarget = $"uplay://launch/{id}/0",
                IconPath = Reg.MachineValue(uninstall, "DisplayIcon"),
            };
        }
    }
}

public static class EaScanner
{
    public static IEnumerable<FoundGame> Scan()
    {
        var folders = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { @"SOFTWARE\EA Games", @"SOFTWARE\Electronic Arts" })
            foreach (var (name, key) in Reg.MachineChildren(root))
                if (key.GetValue("Install Dir") is string { Length: > 3 } dir) folders.TryAdd(Paths.Native(dir), key.GetValue("DisplayName") as string ?? name);
        foreach (var files in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var root = Path.Combine(Environment.GetFolderPath(files), "EA Games");
            if (Directory.Exists(root)) foreach (var dir in Directory.EnumerateDirectories(root)) folders.TryAdd(dir, null);
        }
        return folders.Select(f => Read(f.Key, f.Value)).OfType<FoundGame>();
    }

    /// <summary>Un jeu EA contient toujours __Installer\installerdata.xml, même installé par Steam (déjà listé là-bas).</summary>
    public static FoundGame? Read(string dir, string? name)
    {
        var file = Path.Combine(dir, "__Installer", "installerdata.xml");
        if (!File.Exists(file) || dir.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase)) return null;
        XDocument xml;
        try { xml = XDocument.Parse(Paths.ReadShared(file)); }
        catch (System.Xml.XmlException) { return null; }

        var title = xml.Descendants("gameTitle").FirstOrDefault(t => (string?)t.Attribute("locale") == "fr_FR") ?? xml.Descendants("gameTitle").FirstOrDefault();
        var exe = xml.Descendants("launcher")
            .Where(l => (string?)l.Element("trial") != "1")
            .Select(l => Regex.Match((string?)l.Element("filePath") ?? "", @"(?:^|\])([^\]]+\.exe)", RegexOptions.IgnoreCase).Groups[1].Value)
            .Where(p => p.Length > 0).Select(p => Path.Combine(dir, Paths.Native(p).TrimStart('\\'))).FirstOrDefault(File.Exists);
        if (exe is null) return null;
        var id = (string?)xml.Descendants("contentID").FirstOrDefault() ?? Path.GetFileName(dir);
        return new FoundGame
        {
            Id = "ea:" + id,
            Name = (title?.Value ?? name ?? Path.GetFileName(dir)).Replace("™", "").Replace("®", "").Trim(),
            Source = Sources.Ea,
            InstallDir = dir,
            LaunchTarget = exe,
            IconPath = exe,
        };
    }
}

public static class BattleNetScanner
{
    // Code interne -> nom, code de lancement
    static readonly Dictionary<string, (string Name, string Launch)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wow"] = ("World of Warcraft", "WoW"),
        ["wow_classic"] = ("World of Warcraft Classic", "WoWC"),
        ["wow_classic_era"] = ("World of Warcraft Classic Era", "WoWC"),
        ["pro"] = ("Overwatch", "Pro"),
        ["fenris"] = ("Diablo IV", "Fen"),
        ["d3"] = ("Diablo III", "D3"),
        ["osi"] = ("Diablo II: Resurrected", "OSI"),
        ["anbs"] = ("Diablo Immortal", "ANBS"),
        ["hs_beta"] = ("Hearthstone", "WTCG"),
        ["hero"] = ("Heroes of the Storm", "Hero"),
        ["s1"] = ("StarCraft", "S1"),
        ["s2"] = ("StarCraft II", "S2"),
        ["w3"] = ("Warcraft III: Reforged", "W3"),
        ["gryphon"] = ("Warcraft Rumble", "GRY"),
        ["auks"] = ("Call of Duty", "AUKS"),
        ["odin"] = ("Call of Duty: Modern Warfare", "ODIN"),
        ["zeus"] = ("Call of Duty: Black Ops Cold War", "ZEUS"),
        ["fore"] = ("Call of Duty: Vanguard", "FORE"),
        ["lazr"] = ("Call of Duty: Modern Warfare 2 Campaign Remastered", "LAZR"),
        ["viper"] = ("Call of Duty: Black Ops 4", "VIPR"),
        ["wlby"] = ("Crash Bandicoot 4: It's About Time", "WLBY"),
    };

    public static IEnumerable<FoundGame> Scan()
    {
        var file = Path.Combine(Paths.ProgramData, "Battle.net", "Agent", "product.db");
        return File.Exists(file) ? Scan(Paths.ReadSharedBytes(file)) : Enumerable.Empty<FoundGame>();
    }

    public static IEnumerable<FoundGame> Scan(byte[] db)
    {
        var products = new List<(string Code, string Dir)>();
        foreach (var (field, product) in Fields(db))
        {
            if (field != 1) continue;
            string? code = null, dir = null;
            foreach (var (f, value) in Fields(product))
            {
                if (f == 2) code = Encoding.UTF8.GetString(value);
                if (f == 3) dir = Fields(value).Where(x => x.Field == 1).Select(x => Encoding.UTF8.GetString(x.Data)).FirstOrDefault();
            }
            if (code is not null && !string.IsNullOrEmpty(dir)) products.Add((code, Paths.Native(dir)));
        }

        var client = products.Where(p => p.Code == "bna").Select(p => Path.Combine(p.Dir, "Battle.net.exe")).FirstOrDefault(File.Exists);
        foreach (var (code, dir) in products)
        {
            if (code is "bna" or "agent" || !Directory.Exists(dir)) continue;
            var known = Known.TryGetValue(code, out var k);
            yield return new FoundGame
            {
                Id = "battlenet:" + code,
                Name = known ? k.Name : Path.GetFileName(dir),
                Source = Sources.BattleNet,
                InstallDir = dir,
                LaunchTarget = client ?? "battlenet://",
                LaunchArgs = client is not null && known ? $"--exec=\"launch {k.Launch}\"" : null,
                IconPath = Directory.EnumerateFiles(dir, "*.exe").FirstOrDefault(),
            };
        }
    }

    /// <summary>Lecteur minimal du format « protobuf » : ne rend que les champs textes et blocs.</summary>
    static IEnumerable<(int Field, byte[] Data)> Fields(byte[] b)
    {
        var p = 0;
        while (p < b.Length)
        {
            var tag = Varint(b, ref p);
            switch (tag & 7)
            {
                case 0: Varint(b, ref p); break;
                case 1: p += 8; break;
                case 5: p += 4; break;
                case 2:
                    var length = (long)Varint(b, ref p);
                    if (length < 0 || length > b.Length - p) throw new InvalidDataException("product.db illisible");
                    yield return ((int)(tag >> 3), b[p..(p + (int)length)]);
                    p += (int)length;
                    break;
                default: throw new InvalidDataException("product.db illisible");
            }
        }
    }

    static ulong Varint(byte[] b, ref int p)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (p >= b.Length) throw new InvalidDataException("product.db illisible");
            var x = b[p++];
            value |= (ulong)(x & 0x7F) << shift;
            if (x < 0x80) return value;
        }
        throw new InvalidDataException("product.db illisible");
    }
}

public static class RiotScanner
{
    static readonly Dictionary<string, string> Names = new()
    {
        ["league_of_legends"] = "League of Legends",
        ["teamfighttactics"] = "Teamfight Tactics",
        ["valorant"] = "VALORANT",
        ["bacon"] = "Legends of Runeterra",
        ["lion"] = "2XKO",
    };

    public static IEnumerable<FoundGame> Scan() => Scan(Path.Combine(Paths.ProgramData, "Riot Games"));

    public static IEnumerable<FoundGame> Scan(string root)
    {
        var metadata = Path.Combine(root, "Metadata");
        if (!Directory.Exists(metadata)) yield break;
        var client = FindClient(Path.Combine(root, "RiotClientInstalls.json"));

        foreach (var folder in Directory.EnumerateDirectories(metadata, "*.live"))
        {
            var product = Path.GetFileName(folder)[..^".live".Length];
            var settings = Path.Combine(folder, product + ".live.product_settings.yaml");
            if (!File.Exists(settings)) continue;
            var match = Regex.Match(Paths.ReadShared(settings), @"^product_install_full_path:\s*""?([^""\r\n]+)", RegexOptions.Multiline);
            if (!match.Success) continue;
            var dir = Paths.Native(match.Groups[1].Value.Trim());
            // Riot laisse ces fiches après une désinstallation : on vérifie que le jeu est vraiment là
            if (!Directory.Exists(dir) || !Directory.EnumerateFiles(dir, "*.exe").Any()) continue;

            var icon = Path.Combine(folder, product + ".live.ico");
            var league = product == "league_of_legends";
            const string art = "https://ddragon.leagueoflegends.com/cdn/img/champion/";
            yield return new FoundGame
            {
                Id = "riot:" + product,
                Name = Names.GetValueOrDefault(product) ?? Path.GetFileName(dir),
                Source = Sources.Riot,
                InstallDir = dir,
                LaunchTarget = client,
                LaunchArgs = client is null ? null : $"--launch-product={product} --launch-patchline=live",
                IconPath = File.Exists(icon) ? icon : Directory.EnumerateFiles(dir, "*.exe").First(),
                CoverHints = league ? new() { art + "loading/Ahri_0.jpg" } : new(),
                HeroHints = league ? new() { art + "splash/Ahri_0.jpg" } : new(),
            };
        }
    }

    static string? FindClient(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var doc = JsonDocument.Parse(Paths.ReadShared(file));
            foreach (var key in new[] { "rc_live", "rc_default" })
                if (doc.RootElement.TryGetProperty(key, out var v) && v.GetString() is { } path && File.Exists(path)) return Paths.Native(path);
        }
        catch (JsonException) { }
        return null;
    }
}

public static class XboxScanner
{
    public static IEnumerable<FoundGame> Scan()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var folder = GamingFolder(drive.RootDirectory.FullName);
            if (folder is null) continue;
            foreach (var game in ScanFolder(folder)) yield return game;
        }
    }

    static string? GamingFolder(string drive)
    {
        var marker = Path.Combine(drive, ".GamingRoot");
        if (File.Exists(marker))
        {
            var b = Paths.ReadSharedBytes(marker); // « RGBX », un nombre, puis le dossier en UTF-16
            if (b.Length > 8)
            {
                var path = Path.Combine(drive, Encoding.Unicode.GetString(b, 8, (b.Length - 8) & ~1).Split('\0')[0].TrimStart('\\'));
                if (Directory.Exists(path)) return path;
            }
        }
        var usual = Path.Combine(drive, "XboxGames");
        return Directory.Exists(usual) ? usual : null;
    }

    public static IEnumerable<FoundGame> ScanFolder(string folder)
    {
        foreach (var dir in Directory.EnumerateDirectories(folder))
        {
            var content = Path.Combine(dir, "Content");
            var config = Path.Combine(content, "MicrosoftGame.config");
            if (!File.Exists(config)) continue;
            XDocument xml;
            try { xml = XDocument.Parse(Paths.ReadShared(config)); }
            catch (Exception e) when (e is System.Xml.XmlException or UnauthorizedAccessException or IOException) { continue; }

            var identity = xml.Descendants().FirstOrDefault(x => x.Name.LocalName == "Identity");
            var exe = xml.Descendants().FirstOrDefault(x => x.Name.LocalName == "Executable");
            if ((string?)identity?.Attribute("Name") is not { } package || (string?)identity.Attribute("Publisher") is not { } publisher) continue;
            var title = (string?)xml.Descendants().FirstOrDefault(x => x.Name.LocalName == "ShellVisuals")?.Attribute("DefaultDisplayName");
            if (string.IsNullOrWhiteSpace(title) || title.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) title = Path.GetFileName(dir);
            var program = (string?)exe?.Attribute("Name") is { } n ? Path.Combine(content, n) : null;
            yield return new FoundGame
            {
                Id = "xbox:" + package,
                Name = title.Trim(),
                Source = Sources.Xbox,
                InstallDir = content,
                LaunchTarget = $@"shell:AppsFolder\{package}_{PublisherId(publisher)}!{(string?)exe?.Attribute("Id") ?? "Game"}",
                IconPath = program,
            };
        }
    }

    /// <summary>Identifiant d'éditeur que Windows calcule pour chaque application du Store.</summary>
    public static string PublisherId(string publisher)
    {
        var hash = SHA256.HashData(Encoding.Unicode.GetBytes(publisher));
        var bits = string.Concat(hash.Take(8).Select(x => Convert.ToString(x, 2).PadLeft(8, '0'))) + "0";
        return string.Concat(Enumerable.Range(0, 13).Select(i => "0123456789abcdefghjkmnpqrstvwxyz"[Convert.ToInt32(bits.Substring(i * 5, 5), 2)]));
    }
}
