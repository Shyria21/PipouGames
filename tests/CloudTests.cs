using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PipouGames.Core;

/// <summary>Essais de la sauvegarde : deux PC simulés, un faux OneDrive, un faux Google et un faux Dropbox.</summary>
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
            Add(old, "riot:lol", 10).SetDone(true);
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
            Add(a, "x").SetDone(true);
            a.Data.Games[0].SetManual(600);
            Sync(a, cloud); Sync(b, cloud);
            Thread.Sleep(20);
            Get(b, "x").SetDone(false);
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
            try { new OneDriveFolder().ListAsync(default).GetAwaiter().GetResult(); throw new Exception("aurait dû être refusé"); }
            catch (CloudSignInException) { }
            Directory.CreateDirectory(CloudServices.TestOneDrive);
            var (a, b) = (Pc(root, "g1"), Pc(root, "g2"));
            Add(a, "x", 2);
            Sync(a, new OneDriveFolder()); Sync(b, new OneDriveFolder()); Sync(a, new OneDriveFolder());
            Equal(120, Get(b, "x").TotalMinutes);
            Equal(2, Directory.GetFiles(Path.Combine(CloudServices.TestOneDrive, "PipouGames")).Length);
        });

        test("Cloud : changer de dossier OneDrive, l'autre PC et un nouveau PC le retrouvent", () =>
        {
            var drive = Directory.CreateDirectory(CloudServices.TestOneDrive = Path.Combine(root, "OneDrive2")).FullName;
            var (a, b) = (Pc(root, "h1"), Pc(root, "h2"));
            Add(a, "x", 2);
            var (ca, cb) = (new OneDriveFolder(), new OneDriveFolder());
            Sync(a, ca); Sync(b, cb);
            var target = Directory.CreateDirectory(Path.Combine(drive, "Documents", "Jeux")).FullName;
            ca.MoveAsync(target).GetAwaiter().GetResult();
            Equal(@"Documents\Jeux\PipouGames", ca.Relative);
            Equal(false, Directory.Exists(Path.Combine(drive, "PipouGames")));
            Get(b, "x").CountedSeconds = 3600;
            Sync(b, cb); Sync(a, ca);
            Equal((ca.Relative, 180), (cb.Relative, Get(a, "x").TotalMinutes));
            var fresh = Pc(root, "h3");
            Sync(fresh, new OneDriveFolder());
            Equal(180, Get(fresh, "x").TotalMinutes);
            Equal(3, Directory.GetFiles(drive, "*", SearchOption.AllDirectories).Length);
            foreach (var outside in new[] { root, drive + "-autre" })
                try { ca.MoveAsync(outside).GetAwaiter().GetResult(); throw new Exception("aurait dû être refusé"); }
                catch (InvalidDataException) { }
        });

        foreach (var service in new[] { CloudServices.Google, CloudServices.Dropbox })
            test($"Cloud : {service}, connexion, envoi, relecture, puis accès retiré", () =>
            {
                using var server = new FakeCloud();
                CloudServices.UseTestServer(server.Address);
                var a = Pc(root, service + "1");
                Add(a, "x", 2);
                var tokens = new TokenStore(a.Folder);
                CloudServices.SignInFor(service, tokens).RunAsync(url => _ = server.UserAccepts(url), new CancellationTokenSource(15000).Token).GetAwaiter().GetResult();
                Equal(false, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(a.Folder, "cloud.dat"))).Contains("refresh-ok"));
                var cloud = CloudServices.Open(service, tokens);
                Equal("ludo@exemple.fr", cloud.AccountAsync(default).GetAwaiter().GetResult());
                Sync(a, cloud);
                Get(a, "x").CountedSeconds += 3600;
                Sync(a, CloudServices.Open(service, tokens)); // remplace, ne crée pas un second fichier
                Equal(1, server.Files.Count);
                var b = Pc(root, service + "2");
                Sync(b, cloud);
                Equal(180, Get(b, "x").TotalMinutes);
                server.Revoked = true;
                try { CloudServices.Open(service, tokens).ListAsync(default).GetAwaiter().GetResult(); throw new Exception("aurait dû être refusé"); }
                catch (CloudSignInException) { }
            });
    }

    sealed class MemoryCloud : ICloud
    {
        public Dictionary<string, string> Files = new();
        public int Writes;
        public Task<string?> AccountAsync(CancellationToken token) => Task.FromResult<string?>(null);
        public Task<List<string>> ListAsync(CancellationToken token) => Task.FromResult(Files.Keys.ToList());
        public Task<string> ReadAsync(string name, CancellationToken token) => Task.FromResult(Files[name]);
        public Task WriteAsync(string name, string text, CancellationToken token) { Files[name] = text; Writes++; return Task.CompletedTask; }
    }

    sealed class FakeCloud : IDisposable
    {
        readonly HttpListener _http = new();
        string _challenge = "";
        public string Address { get; }
        public Dictionary<string, string> Files = new();
        public bool Revoked;

        public FakeCloud()
        {
            Address = "http://localhost:" + Random.Shared.Next(20000, 40000);
            _http.Prefixes.Add(Address + "/");
            _http.Start();
            _ = Task.Run(async () =>
            {
                while (_http.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _http.GetContextAsync(); } catch { return; }
                    try { Answer(c); } catch (Exception e) { Send(c, 500, e.Message); }
                }
            });
        }

        /// <summary>Joue le rôle du navigateur : une fausse réponse d'abord, qui doit être ignorée, puis la bonne.</summary>
        public async Task UserAccepts(string url)
        {
            var q = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            if (q["code_challenge_method"] != "S256") return;
            _challenge = q["code_challenge"]!;
            using var http = new HttpClient();
            await http.GetAsync(q["redirect_uri"] + "?code=pirate&state=faux");
            await http.GetAsync(q["redirect_uri"] + "?code=bon&state=" + q["state"]);
        }

        void Answer(HttpListenerContext c)
        {
            var path = c.Request.Url!.AbsolutePath;
            var body = new StreamReader(c.Request.InputStream).ReadToEnd();
            if (path.EndsWith("/token"))
            {
                var form = System.Web.HttpUtility.ParseQueryString(body);
                var good = !Revoked && (form["grant_type"] == "refresh_token" ? form["refresh_token"] == "refresh-ok"
                    : form["code"] == "bon" && Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))).TrimEnd('=').Replace('+', '-').Replace('/', '_') == _challenge);
                Send(c, good ? 200 : 400, good ? "{\"access_token\":\"acces\",\"refresh_token\":\"refresh-ok\",\"expires_in\":3600}" : "{\"error\":\"invalid_grant\"}");
                return;
            }
            if (c.Request.Headers["Authorization"] != "Bearer acces") { Send(c, 401, ""); return; }
            var arg = c.Request.Headers["Dropbox-API-Arg"] is { } h ? JsonDocument.Parse(h).RootElement.GetProperty("path").GetString()!.TrimStart('/') : "";
            switch (c.Request.HttpMethod + " " + path)
            {
                case "GET /google/drive/v3/about": Send(c, 200, "{\"user\":{\"emailAddress\":\"ludo@exemple.fr\"}}"); break;
                case "GET /google/drive/v3/files": Send(c, 200, JsonSerializer.Serialize(new { files = Files.Keys.Select(k => new { id = "id-" + k, name = k }) })); break;
                case "POST /google/upload/drive/v3/files":
                    var name = body.Split("\"name\":\"")[1].Split('"')[0];
                    if (!body.Contains("appDataFolder")) { Send(c, 403, ""); break; }
                    Files[name] = body[body.LastIndexOf("\r\n\r\n{", StringComparison.Ordinal)..body.LastIndexOf("\r\n--", StringComparison.Ordinal)].Trim();
                    Send(c, 200, "{\"id\":\"id-" + name + "\"}");
                    break;
                case "POST /dropbox/2/users/get_current_account": Send(c, 200, "{\"email\":\"ludo@exemple.fr\"}"); break;
                case "POST /dropbox/2/files/list_folder": Send(c, 200, JsonSerializer.Serialize(new { entries = Files.Keys.Select(k => new { name = k }) })); break;
                case "POST /dropbox/2/files/upload": Files[arg] = body; Send(c, 200, "{}"); break;
                case "POST /dropbox/2/files/download": Send(c, 200, Files[arg]); break;
                case var get when get.StartsWith("GET /google/drive/v3/files/id-"): Send(c, 200, Files[path.Split("id-")[1]]); break;
                case var patch when patch.StartsWith("PATCH /google/upload/drive/v3/files/id-"): Files[path.Split("id-")[1]] = body; Send(c, 200, "{}"); break;
                default: Send(c, 404, ""); break;
            }
        }

        static void Send(HttpListenerContext c, int status, string text)
        {
            c.Response.StatusCode = status;
            c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(text));
            c.Response.Close();
        }

        public void Dispose() => _http.Close();
    }
}
