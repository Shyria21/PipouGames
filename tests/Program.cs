using System.Text;
using PipouGames.Core;

// Essais sans outil extérieur : « dotnet run » dans ce dossier. Les faux launchers sont créés dans un dossier temporaire.
var root = Path.Combine(Path.GetTempPath(), "PipouGames-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0, failed = 0;

void Test(string name, Action run)
{
    try { run(); passed++; Console.WriteLine("ok     " + name); }
    catch (Exception e) { failed++; Console.WriteLine($"ECHEC  {name}\n       {e.Message}"); }
}
void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"attendu « {expected} », obtenu « {actual} »"); }
string Write(string path, string text) { path = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
FoundGame Found(string id, bool installed = true, int minutes = 0, string source = Sources.Steam) => new() { Id = id, Name = id, Source = source, Installed = installed, Minutes = minutes };
ScanResult Result(string[] sources, params FoundGame[] games) { var r = new ScanResult(); r.Games.AddRange(games); r.CompletedSources.UnionWith(sources); return r; }

byte[] Kv(string key, params (string Key, object Value)[] values)
{
    var b = new List<byte>();
    void Text(string s) { b.AddRange(Encoding.UTF8.GetBytes(s)); b.Add(0); }
    b.Add(0); Text(key); b.Add(0); Text("common");
    foreach (var (k, v) in values) { b.Add((byte)(v is int ? 2 : 1)); Text(k); if (v is int i) b.AddRange(BitConverter.GetBytes(i)); else Text((string)v); }
    b.AddRange(new byte[] { 8, 8, 8 });
    return b.ToArray();
}
byte[] Field(int number, byte[] data) => new[] { (byte)(number << 3 | 2), (byte)(data.Length & 0x7F | 0x80), (byte)(data.Length >> 7) }.Concat(data).ToArray();
byte[] Product(string code, string dir) => Field(1, Field(1, Encoding.UTF8.GetBytes(code)).Concat(Field(2, Encoding.UTF8.GetBytes(code))).Concat(Field(3, Field(1, Encoding.UTF8.GetBytes(dir)))).ToArray());

Test("Steam : jeu installé, jeu désinstallé, outil ignoré", () =>
{
    var steam = Path.Combine(root, "Steam");
    Write(@"Steam\steamapps\libraryfolders.vdf", "\"libraryfolders\" { \"0\" { \"path\" \"" + Path.Combine(root, "Steam2").Replace(@"\", @"\\") + "\" } }");
    Write(@"Steam2\steamapps\appmanifest_10.acf", "\"AppState\" { \"appid\" \"10\" \"name\" \"Le \\\"Jeu\\\"\" \"StateFlags\" \"4\" \"installdir\" \"Jeu\" }");
    Write(@"Steam2\steamapps\appmanifest_11.acf", "\"AppState\" { \"appid\" \"11\" \"name\" \"En téléchargement\" \"StateFlags\" \"1026\" \"installdir\" \"X\" }");
    Write(@"Steam2\steamapps\appmanifest_228980.acf", "\"AppState\" { \"appid\" \"228980\" \"name\" \"Redist\" \"StateFlags\" \"4\" }");
    Write(@"Steam\userdata\1\config\localconfig.vdf", "\"UserLocalConfigStore\" { \"Software\" { \"valve\" { \"Steam\" { \"apps\" { \"10\" { \"Playtime\" \"90\" \"LastPlayed\" \"1700000000\" } \"20\" { \"Playtime\" \"30\" } \"21\" { \"Playtime\" \"5\" } } } } } }");
    var info = new List<byte>(BitConverter.GetBytes(0x07564428)); // ancien format de Steam
    info.AddRange(BitConverter.GetBytes(1));
    foreach (var (id, name, type) in new[] { (20u, "Ancien jeu", "game"), (21u, "Outil", "tool") })
    {
        var kv = Kv("appinfo", ("name", name), ("type", type), ("nombre", 3));
        info.AddRange(BitConverter.GetBytes(id)); info.AddRange(BitConverter.GetBytes(60 + kv.Length)); info.AddRange(new byte[60]); info.AddRange(kv);
    }
    info.AddRange(BitConverter.GetBytes(0));
    Directory.CreateDirectory(Path.Combine(steam, "appcache"));
    File.WriteAllBytes(Path.Combine(steam, "appcache", "appinfo.vdf"), info.ToArray());

    var games = SteamScanner.Scan(steam).OrderBy(g => g.Id).ToList();
    Equal("steam:10,steam:20", string.Join(",", games.Select(g => g.Id)));
    Equal("Le \"Jeu\"", games[0].Name);
    Equal(90, games[0].Minutes);
    Equal("Ancien jeu", games[1].Name);
    Equal(false, games[1].Installed);
});

Test("Epic : jeu trouvé, extension et dossier absent ignorés", () =>
{
    var dir = Path.Combine(root, "EpicJeu");
    Directory.CreateDirectory(dir);
    string Item(string app, string main, string path) => $"{{\"AppName\":\"{app}\",\"DisplayName\":\"{app}\",\"MainGameAppName\":\"{main}\",\"InstallLocation\":{System.Text.Json.JsonSerializer.Serialize(path)},\"CatalogNamespace\":\"ns\",\"CatalogItemId\":\"it\",\"AppCategories\":[\"public\",\"games\"]}}";
    Write(@"Epic\a.item", Item("Jeu", "Jeu", dir));
    Write(@"Epic\b.item", Item("Extension", "Jeu", dir));
    Write(@"Epic\c.item", Item("Parti", "Parti", dir + "-absent"));
    Write(@"Epic\d.item", "{ abîmé");
    var game = EpicScanner.Scan(Path.Combine(root, "Epic")).Single();
    Equal("com.epicgames.launcher://apps/ns%3Ait%3AJeu?action=launch&silent=true", game.LaunchTarget);
});

Test("Riot n'est plus suivi : caché, mais ses heures restent", () =>
{
    var lib = new Library(Path.Combine(root, "sansriot"));
    lib.Data.Games.Add(new Game { Id = "riot:x", Name = "X", Source = "Riot", Installed = true, CountedSeconds = 3600 });
    lib.Merge(Scanner.ScanAll());
    lib.Save();
    var g = new Library(Path.Combine(root, "sansriot")).Data.Games.First(g => g.Id == "riot:x");
    Equal((false, false, 60), (g.Shown, g.Installed, g.TotalMinutes));
    Equal(false, lib.Data.Games.Any(g => g.Source == "Riot" && g.Id != "riot:x"));
});

Test("Battle.net : jeu trouvé, launcher lui-même ignoré", () =>
{
    var client = Path.GetDirectoryName(Write(@"Bnet\Battle.net.exe", ""))!;
    var diablo = Path.GetDirectoryName(Write(@"Diablo IV\Diablo IV.exe", ""))!;
    var game = BattleNetScanner.Scan(Product("bna", client).Concat(Product("fenris", diablo)).ToArray()).Single();
    Equal("Diablo IV", game.Name);
    Equal("--exec=\"launch Fen\"", game.LaunchArgs);
});

Test("Images : même nom avec ou sans ™, ® et accents", () =>
{
    Equal(ImageService.Normalize("The Sims 4"), ImageService.Normalize("The Sims™ 4"));
    Equal(ImageService.Normalize("Assassin's Creed Odyssey"), ImageService.Normalize("Assassin’s Creed® Odyssey"));
    Equal(false, ImageService.Normalize("The Sims 4") == ImageService.Normalize("The Sims™ 4 Seasons"));
});

Test("Démarrage avec Windows : activer, refus de Windows, programme déplacé, désactiver", () =>
{
    var key = @"Software\PipouGames-tests-" + Guid.NewGuid().ToString("N");
    var user = Microsoft.Win32.Registry.CurrentUser;
    string? Command() { using var run = user.OpenSubKey(key + @"\Run"); return run?.GetValue("PipouGames") as string; }
    try
    {
        var startup = new WindowsStartup(@"C:\Mes jeux\PipouGames.exe", key);
        startup.Repair(true);
        Equal((false, null), (startup.IsOn, Command())); // rien n'est activé sans le demander
        startup.Set(true, true);
        Equal((true, "\"C:\\Mes jeux\\PipouGames.exe\" --discret"), (startup.IsOn, Command()));
        using (var approved = user.CreateSubKey(key + @"\Explorer\StartupApproved\Run")) approved.SetValue("PipouGames", new byte[] { 3, 0, 0, 0 });
        Equal(false, startup.IsOn); // désactivé dans le Gestionnaire des tâches
        new WindowsStartup(@"D:\PipouGames.exe", key).Repair(false);
        Equal((false, "\"D:\\PipouGames.exe\""), (startup.IsOn, Command())); // réparé, sans annuler ce refus
        startup.Set(true, false);
        Equal(true, startup.IsOn);
        startup.Set(false, false);
        Equal((false, null), (startup.IsOn, Command()));
    }
    finally { user.DeleteSubKeyTree(key, false); }
});

Test("Réglages : gardés sur ce PC, absents des copies", () =>
{
    var folder = Path.Combine(root, "reglages");
    var lib = new Library(folder);
    Equal((false, true), (lib.Data.CloseQuits, lib.Data.QuietStart));
    (lib.Data.CloseQuits, lib.Data.QuietStart, lib.Data.Design) = (true, false, "salon");
    lib.Save();
    var again = new Library(folder);
    Equal((true, false, "salon"), (again.Data.CloseQuits, again.Data.QuietStart, again.Data.Design));
    var copy = Library.Parse(lib.ExportText());
    Equal((false, true, null), (copy.CloseQuits, copy.QuietStart, copy.Design));
});

Test("Images : adresse donnée par Steam, puis adresse habituelle", () =>
{
    var (covers, heroes) = ImageService.ReadSteamImages(7, "{\"response\":{\"store_items\":[{\"assets\":{\"asset_url_format\":\"steam/apps/7/${FILENAME}?t=1\",\"library_capsule\":\"abc/library_capsule.jpg\"}}]}}");
    Equal("https://shared.steamstatic.com/store_item_assets/steam/apps/7/abc/library_capsule.jpg?t=1", covers[0]);
    Equal((2, 1), (covers.Count, heroes.Count));
    Equal(1, ImageService.ReadSteamImages(7, "{\"response\":{}}").Covers.Count);
});

Test("EA : fiche d'installation", () =>
{
    Write(@"EA Games\Jeu\jeu.exe", "");
    Write(@"EA Games\Jeu\__Installer\installerdata.xml", "<DiPManifest><contentIDs><contentID>123</contentID></contentIDs><gameTitles><gameTitle locale=\"en_US\">Game™</gameTitle><gameTitle locale=\"fr_FR\">Le Jeu™</gameTitle></gameTitles><runtime><launcher><filePath>[HKEY_LOCAL_MACHINE\\SOFTWARE\\X\\Install Dir]jeu.exe</filePath><trial>0</trial></launcher></runtime></DiPManifest>");
    var game = EaScanner.Read(Path.Combine(root, @"EA Games\Jeu"), null)!;
    Equal("ea:123", game.Id);
    Equal(("Le Jeu", "Game,Jeu"), (game.Name, string.Join(",", game.SearchNames)));
    var lib = new Library(Path.Combine(root, "ea"));
    lib.Data.Games.Add(new Game { Id = "ea:123", Name = "Le Jeu", Source = Sources.Ea, ImagesSearchedAt = DateTime.UtcNow });
    lib.Merge(Result(new[] { Sources.Ea }, game));
    Equal(null, lib.Data.Games.Single().ImagesSearchedAt); // l'image est recherchée tout de suite avec le nom anglais
    lib.Data.Games.Single().ImagesSearchedAt = DateTime.UtcNow;
    lib.Merge(Result(new[] { Sources.Ea }, game));
    Equal(true, lib.Data.Games.Single().ImagesSearchedAt is not null); // mais une seule fois
    Equal(Path.Combine(root, @"EA Games\Jeu\jeu.exe"), game.LaunchTarget);
});

Test("Xbox : fiche du jeu et identifiant d'éditeur", () =>
{
    Write(@"XboxGames\Mon Jeu\Content\MicrosoftGame.config", "<Game><Identity Name=\"A.B\" Publisher=\"CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US\"/><ExecutableList><Executable Name=\"j.exe\" Id=\"Game\"/></ExecutableList><ShellVisuals DefaultDisplayName=\"ms-resource:x\"/></Game>");
    var game = XboxScanner.ScanFolder(Path.Combine(root, "XboxGames")).Single();
    Equal("Mon Jeu", game.Name);
    Equal(@"shell:AppsFolder\A.B_8wekyb3d8bbwe!Game", game.LaunchTarget);
});

Test("Désinstaller garde le jeu, ses heures et « fini »", () =>
{
    var lib = new Library(Path.Combine(root, "bib1"));
    lib.Merge(Result(new[] { Sources.Steam }, Found("steam:1", minutes: 100)));
    lib.Data.Games[0].Done = true;
    lib.Merge(Result(new[] { Sources.Steam }));
    var g = lib.Data.Games.Single();
    Equal((false, true, 100), (g.Installed, g.Done, g.TotalMinutes));
    lib.Merge(Result(new[] { Sources.Steam }, Found("steam:1", minutes: 20)));
    Equal((true, true, 100), (g.Installed, g.Done, g.TotalMinutes));
});

Test("Un launcher illisible ne désinstalle rien", () =>
{
    var lib = new Library(Path.Combine(root, "bib2"));
    lib.Merge(Result(new[] { Sources.Steam }, Found("steam:1")));
    lib.Merge(Result(Array.Empty<string>()));
    Equal(true, lib.Data.Games.Single().Installed);
});

Test("Enregistrement, relecture et fichier abîmé", () =>
{
    var folder = Path.Combine(root, "bib3");
    var lib = new Library(folder);
    lib.Merge(Result(new[] { Sources.Steam }, Found("steam:1", minutes: 7)));
    lib.Save();
    lib.Save();
    Equal(7, new Library(folder).Data.Games.Single().TotalMinutes);
    File.WriteAllText(Path.Combine(folder, "bibliotheque.json"), "{ coupé");
    Equal(7, new Library(folder).Data.Games.Single().TotalMinutes);
});

Test("Passage d'un PC à l'autre", () =>
{
    var a = new Library(Path.Combine(root, "pcA"));
    a.Merge(Result(new[] { Sources.BattleNet }, Found("riot:x", source: Sources.BattleNet)));
    a.Data.Games[0].Done = true;
    a.Data.Games[0].ManualMinutes = 600;
    a.AddManual("Perso", @"D:\absent\jeu.exe");
    var copy = Path.Combine(root, "copie.json");
    a.Export(copy);
    var b = new Library(Path.Combine(root, "pcB"));
    b.Merge(Result(new[] { Sources.BattleNet }, Found("riot:x", source: Sources.BattleNet)));
    b.Import(copy);
    b.Import(copy); // deux fois : rien ne doit doubler
    Equal(2, b.Data.Games.Count);
    var x = b.Data.Games.First(g => g.Id == "riot:x");
    Equal((true, true, 600), (x.Installed, x.Done, x.TotalMinutes));
    Equal(false, b.Data.Games.First(g => g.Name == "Perso").Installed);
});

Test("Repérage du jeu en cours", () =>
{
    var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    var games = new[]
    {
        new Game { Id = "dossier", Installed = true, Source = Sources.BattleNet, InstallDir = @"C:\Jeux\A" },
        new Game { Id = "vrac", Installed = true, InstallDir = downloads, LaunchTarget = Path.Combine(downloads, "jeu.exe") },
    };
    Equal("dossier", string.Join(",", PlayTracker.FindRunning(games, new[] { @"c:\jeux\a\bin\a.exe", @"C:\Jeux\AB\b.exe", Path.Combine(downloads, "autre.exe") })));
    Equal("vrac", string.Join(",", PlayTracker.FindRunning(games, new[] { Path.Combine(downloads, "jeu.exe") })));
});

// ---------- Mises a jour ----------

byte[] newProgram = Encoding.UTF8.GetBytes("nouvelle version");
string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();
(Updater Updater, string Program) Update(string name, string tag, byte[]? served = null, string? digest = null, string url = "https://github.com/a/b/releases/download/v/PipouGames.exe", string asset = "PipouGames.exe", string repository = "a/b")
{
    var program = Write(name + @"\PipouGames.exe", "ancienne version");
    var json = $"{{\"tag_name\":\"{tag}\",\"assets\":[{{\"name\":\"{asset}\",\"size\":{newProgram.Length},\"digest\":\"{digest ?? "sha256:" + Sha(newProgram)}\",\"browser_download_url\":\"{url}\"}}]}}";
    return (new Updater(repository, new Version(1, 1, 0, 0), program, null, new FakeGitHub(json, served ?? newProgram)), program);
}
void Refused(Updater u)
{
    try { u.CheckAsync().GetAwaiter().GetResult(); }
    catch (InvalidDataException) { Equal(null, u.Ready); return; }
    throw new Exception("aurait du etre refuse");
}

Test("Mise a jour : telechargement, remplacement, retour et nettoyage", () =>
{
    var (u, program) = Update("maj1", "v1.2");
    Equal(UpdateState.Ready, u.CheckAsync().GetAwaiter().GetResult());
    Equal("ancienne version", File.ReadAllText(program));
    u.Install();
    Equal("nouvelle version", File.ReadAllText(program));
    u.Undo();
    Equal("ancienne version", File.ReadAllText(program));
    u.Install();
    u.Clean();
    Equal("PipouGames.exe", string.Join(",", Directory.GetFiles(Path.GetDirectoryName(program)!).Select(Path.GetFileName)));
});

Test("Mise a jour : rien a faire si la version est la meme, plus ancienne, ou sans depot", () =>
{
    Equal(UpdateState.UpToDate, Update("maj2", "v1.1.0").Updater.CheckAsync().GetAwaiter().GetResult());
    Equal(UpdateState.UpToDate, Update("maj2", "1.0.9").Updater.CheckAsync().GetAwaiter().GetResult());
    Equal(UpdateState.Ready, Update("maj2", "v1.10.0").Updater.CheckAsync().GetAwaiter().GetResult());
    Equal(UpdateState.Disabled, Update("maj2", "v9.0.0", repository: "").Updater.CheckAsync().GetAwaiter().GetResult());
});

Test("Mise a jour : fichier abime, empreinte absente, autre adresse ou fichier manquant refuses", () =>
{
    Refused(Update("maj3", "v1.2.0", Encoding.UTF8.GetBytes("nouvelle versioN")).Updater);
    Refused(Update("maj3", "v1.2.0", new byte[500]).Updater);
    Refused(Update("maj3", "v1.2.0", digest: "").Updater);
    Refused(Update("maj3", "v1.2.0", url: "https://github.com/autre/b/releases/download/v/PipouGames.exe").Updater);
    Refused(Update("maj3", "v1.2.0", asset: "autre.exe").Updater);
    Equal(false, File.Exists(Path.Combine(root, @"maj3\PipouGames.maj.exe")));
});

Test("Mise a jour : telechargee ailleurs quand le programme est dans Program Files", () =>
{
    var program = Write(@"maj4\PipouGames.exe", "ancienne version");
    var staging = Path.Combine(root, "maj4-utilisateur");
    var json = $"{{\"tag_name\":\"v2.0.0\",\"assets\":[{{\"name\":\"PipouGames.exe\",\"size\":{newProgram.Length},\"digest\":\"sha256:{Sha(newProgram)}\",\"browser_download_url\":\"https://github.com/a/b/releases/download/v/PipouGames.exe\"}}]}}";
    var user = new Updater("a/b", new Version(1, 0, 0), program, null, new FakeGitHub(json, newProgram), staging);
    Equal(UpdateState.Ready, user.CheckAsync().GetAwaiter().GetResult());
    Equal((1, true), (Directory.GetFiles(Path.GetDirectoryName(program)!).Length, File.Exists(user.Staged)));
    // Un autre programme a remplacé le fichier téléchargé : l'administrateur le refuse et reprend celui de GitHub
    File.WriteAllText(user.Staged, "programme pirat!");
    var admin = new Updater("a/b", new Version(1, 0, 0), program, null, new FakeGitHub(json, newProgram));
    Installation.CopyContent(user.Staged, admin.Staged);
    Equal(UpdateState.Ready, admin.CheckAsync().GetAwaiter().GetResult());
    admin.Install();
    Equal("nouvelle version", File.ReadAllText(program));
    user.Clean();
    Equal(false, File.Exists(user.Staged));
});

Test("Installation : fichiers, raccourcis, liste de Windows, remplacement puis retrait", () =>
{
    var place = Path.Combine(root, "installation");
    var install = new Installation(place) { Logo = new byte[] { 1, 2, 3 } };
    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
    string IconOf(string link) => (string)shell.CreateShortcut(link).IconLocation;
    var user = Microsoft.Win32.Registry.CurrentUser;
    const string list = @"Software\PipouGames-essai\Uninstall";
    try
    {
        Equal(null, install.Installed);
        var source = Write("telecharge.exe", "un");
        File.WriteAllText(source + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
        install.Install(source, new Version(1, 7, 0));
        Equal(("un", true, true), (File.ReadAllText(install.Program), File.Exists(Path.Combine(place, "Bureau", "PipouGames.lnk")), File.Exists(Path.Combine(place, "Menu", "PipouGames.lnk"))));
        Equal((true, false), (install.Contains(install.Program.ToUpperInvariant()), install.Contains(source)));
        Equal(false, File.Exists(install.Program + ":Zone.Identifier"));
        File.WriteAllText(source, "deux");
        install.Install(source, new Version(1, 8, 0));
        using (var key = user.OpenSubKey(list)!) Equal(("1.8.0", $"\"{install.Program}\" --desinstaller"), ((string)key.GetValue("DisplayVersion")!, (string)key.GetValue("UninstallString")!));
        Equal(("deux", 2), (File.ReadAllText(install.Program), Directory.GetFiles(Path.GetDirectoryName(install.Program)!).Length)); // programme et logo

        // Nouveau logo : les raccourcis changent de fichier d'icône, sauf ceux que l'utilisateur a personnalisés
        var (shared, own) = (Path.Combine(place, "Bureau", "PipouGames.lnk"), Path.Combine(place, "Bureau perso"));
        var before = IconOf(shared);
        Equal(true, before.Contains("logo-"));
        Directory.CreateDirectory(own);
        foreach (var (name, target, icon) in new[] { ("PipouGames.lnk", install.Program, ""), ("PipouGames perso.lnk", install.Program, @"C:\mon.ico,0"), ("PipouGames autre.lnk", source, "") })
        {
            var link = shell.CreateShortcut(Path.Combine(own, name));
            link.TargetPath = target;
            if (icon != "") link.IconLocation = icon;
            link.Save();
        }
        var next = new Installation(place) { Logo = new byte[] { 4, 5, 6, 7 } };
        var data = Directory.CreateDirectory(Path.Combine(place, "PipouGames")).FullName;
        Equal((true, false), (next.RefreshOwnLinks(data), next.RefreshOwnLinks(data)));
        Equal(true, IconOf(Path.Combine(own, "PipouGames.lnk")).StartsWith(data));
        Equal((@"C:\mon.ico,0", ",0"), (IconOf(Path.Combine(own, "PipouGames perso.lnk")), IconOf(Path.Combine(own, "PipouGames autre.lnk"))));
        next.RefreshSharedLinks();
        Equal((false, 2), (IconOf(shared) == before, Directory.GetFiles(Path.GetDirectoryName(install.Program)!).Length));
        Directory.Delete(own, true);
        install.Uninstall();
        using (var key = user.OpenSubKey(list)) Equal(true, key is null);
        Equal(0, Directory.GetFiles(place, "*.lnk", SearchOption.AllDirectories).Length);
        for (var n = 0; n < 60 && Directory.Exists(Path.GetDirectoryName(install.Program)); n++) Thread.Sleep(200);
        Equal(false, Directory.Exists(Path.GetDirectoryName(install.Program)));
    }
    finally { user.DeleteSubKeyTree(list, false); }
});

CloudTests.Run(root, Test);
DiaryTests.Run(root, Test);
DiscoverTests.Run(root, Test);

Directory.Delete(root, true);
Console.WriteLine($"\n{passed} réussis, {failed} en échec");
return failed == 0 ? 0 : 1;

sealed class FakeGitHub(string json, byte[] program) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(new HttpResponseMessage { Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(json) : new ByteArrayContent(program) });
}
