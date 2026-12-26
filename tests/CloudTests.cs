using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PipouGames.Core;

/// <summary>Essais de la sauvegarde : deux PC simulés, un faux OneDrive et des dossiers.</summary>
static class CloudTests
{
    static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"attendu « {expected} », obtenu « {actual} »"); }

    static Library Pc(string root, string name) => new(Path.Combine(root, "cloud-" + name), name);
    static Game Add(Library lib, string id, double hours = 0, string source = Sources.BattleNet)
    {
        var g = new Game { Id = id, Name = id, Source = source, Installed = true, CountedSeconds = hours * 3600, LaunchTarget = @"C:\jeux\x.exe" };
        lib.Data.Games.Add(g);
        return g;
    }
    static Game Get(Library lib, string id) => lib.Data.Games.Single(g => g.Id == id);
    static void Sync(Library lib, ICloud cloud) => new CloudSync(lib, cloud).RunAsync(null, default).GetAwaiter().GetResult();

    public static void Run(string root, Action<string, Action> test)
    {
        test("Cloud : les heures de deux PC s'additionnent, sans jamais doubler", () =>
        {
            var cloud = new MemoryCloud();
            var (a, b) = (Pc(root, "fixe"), Pc(root, "portable"));
            Add(a, "riot:lol", 10);
            Add(b, "riot:lol", 3);
            for (var i = 0; i < 3; i++) { Sync(a, cloud); Sync(b, cloud); }
            Equal((13 * 60, 13 * 60), (Get(a, "riot:lol").TotalMinutes, Get(b, "riot:lol").TotalMinutes));
            Get(b, "riot:lol").CountedSeconds += 3600;
            Sync(b, cloud); Sync(a, cloud);
            Equal(14 * 60, Get(a, "riot:lol").TotalMinutes);
            a.Save();
            Equal(14 * 60, Get(new Library(a.Folder, "fixe"), "riot:lol").TotalMinutes);
        });

        test("Cloud : nouveau PC, tout revient en « Non installé » sans les chemins de l'ancien", () =>
        {
            var cloud = new MemoryCloud();
            var old = Pc(root, "ancien");
            Add(old, "riot:lol", 10).SetProgress(Progress.Finished);
            Sync(old, cloud);
            var fresh = Pc(root, "nouveau");
            Equal(true, fresh.IsNew);
            var seen = Library.Preview(new CloudSync(fresh, cloud).FetchAsync(null, default).GetAwaiter().GetResult())!;
            Equal((1, 600, "ancien"), (seen.Games.Count, seen.Games[0].TotalMinutes, seen.PcName!));
            Equal(0, fresh.Data.Games.Count); // rien n'est pris avant l'accord
            Sync(fresh, cloud);
            var g = Get(fresh, "riot:lol");
            Equal((false, true, 600, (string?)null), (g.Installed, g.Done, g.TotalMinutes, g.LaunchTarget));
        });

        test("Cloud : le choix le plus récent gagne (terminé, retiré, heures saisies)", () =>
        {
            var cloud = new MemoryCloud();
            var (a, b) = (Pc(root, "c1"), Pc(root, "c2"));
            Add(a, "x").SetProgress(Progress.Finished);
            a.Data.Games[0].SetManual(600);
            Sync(a, cloud); Sync(b, cloud);
            Thread.Sleep(20);
            Get(b, "x").SetProgress(Progress.Playing);
            Get(b, "x").SetManual(60);
            Get(b, "x").SetHidden(true);
            Sync(b, cloud); Sync(a, cloud); Sync(b, cloud);
            foreach (var lib in new[] { a, b }) Equal((false, 60, true), (Get(lib, "x").Done, Get(lib, "x").ManualMinutes, Get(lib, "x").Hidden));
        });

        test("Cloud : changer de cloud garde les heures d'un PC disparu", () =>
        {
            var (first, second) = (new MemoryCloud(), new MemoryCloud());
            var (gone, kept) = (Pc(root, "d1"), Pc(root, "d2"));
            Add(gone, "x", 5);
            Sync(gone, first); Sync(kept, first);
            Sync(kept, second);
            var fresh = Pc(root, "d3");
            Sync(fresh, second);
            Equal(300, Get(fresh, "x").TotalMinutes);
        });

        test("Cloud : dossier recopié sur un autre PC, puis réuni, rien ne double", () =>
        {
            var a = Pc(root, "e1");
            Add(a, "x", 5);
            a.Save();
            var b = new Library(a.Folder, "e2"); // même fichier, autre ordinateur
            Equal((300, 0.0), (Get(b, "x").TotalMinutes, Get(b, "x").CountedSeconds));
            Get(b, "x").CountedSeconds = 3600;
            var cloud = new MemoryCloud();
            Sync(a, cloud); Sync(b, cloud); Sync(a, cloud);
            Equal((360, 360), (Get(a, "x").TotalMinutes, Get(b, "x").TotalMinutes));
        });

        test("Cloud : fichier abîmé signalé, pas d'envoi inutile, connexion absente de la copie", () =>
        {
            var cloud = new MemoryCloud();
            cloud.Files["bibliotheque-mauvais.json"] = "{ coupé";
            var a = Pc(root, "f1");
            Add(a, "x", 1);
            a.Data.Cloud = new CloudSettings { Service = "Dropbox", Account = "secret@exemple.fr" };
            var problems = 0;
            var sync = new CloudSync(a, cloud);
            for (var i = 0; i < 3; i++) sync.RunAsync(_ => problems++, default).GetAwaiter().GetResult();
            Equal((3, 1), (problems, cloud.Writes));
            Equal(false, cloud.Files.Values.Any(t => t.Contains("secret")));
        });

        test("Cloud : OneDrive par le dossier de Windows, et message clair s'il est absent", () =>
        {
            CloudServices.TestOneDrive = Path.Combine(root, "OneDrive");
            try { new SyncedFolder(CloudServices.OneDrive).ListAsync(default).GetAwaiter().GetResult(); throw new Exception("aurait dû être refusé"); }
            catch (CloudSignInException) { }
            Directory.CreateDirectory(CloudServices.TestOneDrive);
            var (a, b) = (Pc(root, "g1"), Pc(root, "g2"));
            Add(a, "x", 2);
            Sync(a, new SyncedFolder(CloudServices.OneDrive)); Sync(b, new SyncedFolder(CloudServices.OneDrive)); Sync(a, new SyncedFolder(CloudServices.OneDrive));
            Equal(120, Get(b, "x").TotalMinutes);
            Equal(2, Directory.GetFiles(Path.Combine(CloudServices.TestOneDrive, "PipouGames")).Length);
        });

        test("Cloud : changer de dossier OneDrive, l'autre PC et un nouveau PC le retrouvent", () =>
        {
            var drive = Directory.CreateDirectory(CloudServices.TestOneDrive = Path.Combine(root, "OneDrive2")).FullName;
            var (a, b) = (Pc(root, "h1"), Pc(root, "h2"));
            Add(a, "x", 2);
            var (ca, cb) = (new SyncedFolder(CloudServices.OneDrive), new SyncedFolder(CloudServices.OneDrive));
            Sync(a, ca); Sync(b, cb);
            var target = Directory.CreateDirectory(Path.Combine(drive, "Documents", "Jeux")).FullName;
            ca.MoveAsync(target).GetAwaiter().GetResult();
            Equal(@"Documents\Jeux\PipouGames", ca.Setting);
            Equal(false, Directory.Exists(Path.Combine(drive, "PipouGames")));
            Get(b, "x").CountedSeconds = 3600;
            Sync(b, cb); Sync(a, ca);
            Equal((ca.Setting, 180), (cb.Setting, Get(a, "x").TotalMinutes));
            var fresh = Pc(root, "h3");
            Sync(fresh, new SyncedFolder(CloudServices.OneDrive));
            Equal(180, Get(fresh, "x").TotalMinutes);
            Equal(3, Directory.GetFiles(drive, "*", SearchOption.AllDirectories).Length);
            foreach (var outside in new[] { root, drive + "-autre" })
                try { ca.MoveAsync(outside).GetAwaiter().GetResult(); throw new Exception("aurait dû être refusé"); }
                catch (InvalidDataException) { }
        });

        test("Sécurité : un fichier piégé ne peut rien lancer", () =>
        {
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            Game Trap(string id, string source, string target) => new()
            {
                Id = id, Name = id, Source = source, Installed = true, LaunchTarget = target, LaunchArgs = "/c calc", InstallUri = target, InstallDir = @"C:\Windows", IconPath = cmd,
                CustomCover = cmd, CustomHero = @"\\pirate\x.jpg", CountedSeconds = 3600,
                CoverHints = new() { @"\\pirate\x.jpg", "https://pirate.example/x.jpg", "https://steamstatic.com.pirate.example/x.jpg", "https://shared.steamstatic.com/x.jpg" }, HeroHints = null!,
            };
            var file = new LibraryFile { PcId = "pirate", Games = new() { Trap("manuel:a", Sources.Manual, cmd), Trap("steam:12", Sources.Steam, "cmd.exe"), Trap("steam:12/../x", Sources.Steam, "cmd.exe"), Trap("epic:b", Sources.Epic, "file:///C:/x.exe") } };
            var path = Path.Combine(root, "piege.json");
            File.WriteAllText(path, JsonSerializer.Serialize(file));
            void Check(Library lib)
            {
                foreach (var g in lib.Data.Games)
                {
                    Equal((false, null, null, null, null), (g.Installed, g.LaunchTarget, g.LaunchArgs, g.InstallDir, g.IconPath));
                    Equal((null, null, "https://shared.steamstatic.com/x.jpg", 0), (g.CustomCover, g.CustomHero, string.Join(",", g.CoverHints), g.HeroHints.Count));
                    Equal(g.Id == "steam:12" ? "steam://install/12" : null, g.InstallUri);
                }
                Equal((4, 240), (lib.Data.Games.Count, lib.Data.Games.Sum(g => g.TotalMinutes)));
            }
            var byFile = Pc(root, "s1");
            byFile.Import(path);
            Check(byFile);
            var cloud = new MemoryCloud();
            cloud.Files["bibliotheque-pirate.json"] = File.ReadAllText(path);
            var byCloud = Pc(root, "s2");
            Sync(byCloud, cloud);
            Check(byCloud);
        });

        test("Sécurité : la copie ne contient aucun chemin, et ne change rien aux jeux déjà connus ici", () =>
        {
            var a = Pc(root, "s3");
            var g = Add(a, "x", 2, Sources.Manual);
            (g.InstallDir, g.IconPath, g.CustomCover, g.LaunchArgs) = (@"C:\Users\moi\Jeu", @"C:\Users\moi\Jeu\x.exe", @"C:\Users\moi\i.jpg", "-secret");
            var text = a.ExportText();
            Equal((false, false, false), (text.Contains(@"C:\\"), text.Contains("moi"), text.Contains("-secret")));
            var path = Path.Combine(root, "copie-sure.json");
            a.Export(path);
            a.Import(path);
            Equal((@"C:\jeux\x.exe", "-secret", 120), (Get(a, "x").LaunchTarget, Get(a, "x").LaunchArgs, Get(a, "x").TotalMinutes));
        });

        test("Cloud : dossier Dropbox lu dans info.json", () =>
        {
            Equal(@"D:\Dropbox", CloudServices.DropboxFromInfo("{\"personal\":{\"path\":\"D:\\\\Dropbox\"}}"));
            Equal(@"E:\Pro", CloudServices.DropboxFromInfo("{\"business\":{\"path\":\"E:\\\\Pro\"}}"));
            Equal((string?)null, CloudServices.DropboxFromInfo("{ coupé"));
        });

        test("Cloud : dossier de mon choix, partagé, déplacé, puis débranché", () =>
        {
            var place = Path.Combine(root, "cle");
            var folder = new SyncedFolder(CloudServices.Folder, SyncedFolder.TargetIn(place));
            Equal(Path.Combine(place, "PipouGames"), folder.Setting);
            var (a, b) = (Pc(root, "k1"), Pc(root, "k2"));
            Add(a, "x", 2);
            Sync(a, folder); Sync(b, new SyncedFolder(CloudServices.Folder, folder.Setting));
            Equal(120, Get(b, "x").TotalMinutes);
            var other = Directory.CreateDirectory(Path.Combine(root, "disque")).FullName;
            folder.MoveAsync(other).GetAwaiter().GetResult();
            Equal((Path.Combine(other, "PipouGames"), false), (folder.Setting, Directory.Exists(Path.Combine(place, "PipouGames"))));
            var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
            var free = "QRSTUVWXYZ".First(l => !used.Contains(l));
            var gone = new SyncedFolder(CloudServices.Folder, free + @":\PipouGames");
            Equal(false, gone.Reachable());
            try { Sync(a, gone); throw new Exception("aurait dû attendre"); }
            catch (CloudWaitingException) { }
        });
    }

    internal sealed class MemoryCloud : ICloud
    {
        public Dictionary<string, string> Files = new();
        public int Writes;
        public Task<string?> AccountAsync(CancellationToken token) => Task.FromResult<string?>(null);
        public Task<List<string>> ListAsync(CancellationToken token) => Task.FromResult(Files.Keys.ToList());
        public Task<string> ReadAsync(string name, CancellationToken token) => Task.FromResult(Files[name]);
        public Task WriteAsync(string name, string text, CancellationToken token) { Files[name] = text; Writes++; return Task.CompletedTask; }
    }

}
