using System.Net;
using PipouGames.Core;

/// <summary>Essais des suggestions, avec un faux Steam : aucun accès à Internet.</summary>
static class DiscoverTests
{
    static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"attendu « {expected} », obtenu « {actual} »"); }

    sealed class FakeSteam : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();
        public bool Down { get; set; }
        public string Released = "", Soon = "", Mine = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            lock (Asked) Asked.Add(url);
            if (Down) throw new HttpRequestException("pas d'Internet");
            string Items(string list) => "{\"response\":{\"store_items\":[" + list + "]}}";
            var answer = url.Contains("populartags") ? "[{\"tagid\":1,\"name\":\"RPG\"},{\"tagid\":2,\"name\":\"Monde ouvert\"},{\"tagid\":3,\"name\":\"Sport\"},{\"tagid\":4182,\"name\":\"Jeu solo\"}]"
                : url.Contains("storesearch") ? "{\"items\":[{\"id\":70,\"name\":\"Autre chose\"},{\"id\":77,\"name\":\"Jeu™ Epic\"}]}"
                : url.Contains("GetItems") ? Items(Mine) : url.Contains("coming_soon_only") ? Items(Soon) : url.Contains("Query") ? Items(Released) : null;
            return Task.FromResult(answer is null ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) } : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) });
        }
    }

    static string Item(int app, string name, string tags, int percent = 90, int reviews = 5000, int daysAgo = 1000, string extra = "") =>
        $"{{\"appid\":{app},\"name\":\"{name}\",\"tags\":[{string.Join(",", tags.Split(' ').Select((t, i) => $"{{\"tagid\":{t},\"weight\":{100 - i * 20}}}"))}],"
        + $"\"reviews\":{{\"summary_filtered\":{{\"review_count\":{reviews},\"percent_positive\":{percent}}}}},"
        + $"\"release\":{{\"steam_release_date\":{DateTimeOffset.UtcNow.AddDays(-daysAgo).ToUnixTimeSeconds()}}},"
        + $"\"assets\":{{\"asset_url_format\":\"steam/apps/{app}/${{FILENAME}}?t=1\",\"library_capsule\":\"c.jpg\",\"library_hero\":\"h.jpg\"}}{extra}}}";

    static string Later(int app, string name, string kind, long date) =>
        $"{{\"appid\":{app},\"name\":\"{name}\",\"tags\":[{{\"tagid\":1,\"weight\":9}}],\"release\":{{\"is_coming_soon\":true,\"coming_soon_display\":\"{kind}\"{(date > 0 ? ",\"steam_release_date\":" + date : "")}}},"
        + $"\"assets\":{{\"asset_url_format\":\"steam/apps/{app}/${{FILENAME}}\",\"library_capsule\":\"c.jpg\"}}}}";

    static Game Played(Library lib, string id, string name, int hours)
    {
        var g = new Game { Id = id, Name = name, Source = id.StartsWith("steam") ? Sources.Steam : Sources.Epic, LauncherMinutes = hours * 60 };
        lib.Data.Games.Add(g);
        return g;
    }

    static string Apps(IEnumerable<Suggestion> list) => string.Join(" ", list.Select(s => s.App));

    public static void Run(string root, Action<string, Action> test)
    {
        Library Pc(string name) => new(Path.Combine(root, "decouvrir-" + name), name);
        void Refresh(Discover d, Library lib) => d.RefreshAsync(Discover.Favorites(lib.Data), new Owned(lib.Data)).GetAwaiter().GetResult();

        test("Découvrir : ressemblant d'abord, sans les jeux déjà là ni ceux pour adultes", () =>
        {
            var lib = Pc("a");
            Played(lib, "steam:10", "Mon RPG", 200);
            Played(lib, "epic:e", "Jeu Epic", 5);
            Played(lib, "epic:g", "Déjà Là", 0);
            var steam = new FakeSteam
            {
                Mine = Item(10, "Mon RPG", "1 2 4182") + "," + Item(77, "Jeu Epic", "3"),
                Released = string.Join(",",
                    Item(20, "Sportif", "3"), Item(21, "Vieux RPG", "1 2 4182"), Item(22, "RPG neuf", "4182 1 2", daysAgo: 20), Item(23, "Neuf mal noté", "1", percent: 40, daysAgo: 20),
                    Item(24, "deja la!", "1"), Item(10, "Mon RPG", "1"), Item(25, "Adulte", "1", extra: ",\"content_descriptorids\":[1,3]"), Item(26, "Osé", "1 24904"),
                    Item(27, "Gratuit", "1", percent: 75, reviews: 2000, extra: ",\"is_free\":true"), Item(28, "重启战纪", "1")),
                Soon = Later(30, "Bientôt", "date_quarter", 1806476400) + "," + Later(31, "Un jour", "text_tba", 0),
            };
            var d = new Discover(lib.Folder, steam);
            Equal(true, d.IsOld);
            Refresh(d, lib);
            Equal(("22", "21 20", "30 31", "27"), (Apps(d.Data.Fresh), Apps(d.Data.Similar), Apps(d.Data.Soon), Apps(d.Data.Free)));
            var fresh = d.Data.Fresh[0];
            Equal(("RPG, monde ouvert", "Mon RPG", 90), (fresh.Kinds, fresh.Because, fresh.Percent)); // « Jeu solo » est trop vague
            Equal("Jeu Epic", d.Data.Similar[1].Because);
            Equal(("1er trimestre 2027", "Date à venir"), (d.Data.Soon[0].ReleaseLabel, d.Data.Soon[1].ReleaseLabel));
            Equal("https://shared.steamstatic.com/store_item_assets/steam/apps/22/h.jpg?t=1", fresh.Hero);

            // Relu depuis le disque, et le numéro du jeu Epic n'est pas redemandé
            var again = new Discover(lib.Folder, steam);
            Equal((false, "22"), (again.IsOld, Apps(again.Data.Fresh)));
            steam.Asked.Clear();
            Refresh(again, lib);
            Equal(0, steam.Asked.Count(u => u.Contains("storesearch")));
        });

        test("Découvrir : sans Internet, les anciennes suggestions restent", () =>
        {
            var lib = Pc("b");
            var steam = new FakeSteam { Released = Item(40, "Populaire", "1") };
            var d = new Discover(lib.Folder, steam);
            Refresh(d, lib); // bibliothèque vide : les plus aimés de Steam
            Equal(("40", null), (Apps(d.Data.Similar), d.Data.Similar[0].Because));
            steam.Down = true;
            try { Refresh(d, lib); throw new Exception("aurait dû échouer"); } catch (HttpRequestException) { }
            Equal("40", Apps(d.Data.Similar));
            Equal(null, d.ImageAsync(d.Data.Similar[0], ImageKind.Cover).GetAwaiter().GetResult());
            steam.Down = false;
            var image = d.ImageAsync(d.Data.Similar[0], ImageKind.Cover).GetAwaiter().GetResult();
            Equal(true, File.Exists(image));
            d.Tidy(Array.Empty<Suggestion>());
            Equal(true, File.Exists(image));
            d.Data.Similar.Clear();
            d.Tidy(Array.Empty<Suggestion>());
            Equal(false, File.Exists(image));
            File.WriteAllText(Path.Combine(lib.Folder, "decouvrir.json"), "{abîmé");
            Equal(true, new Discover(lib.Folder, steam).IsOld);
        });

        test("Découvrir : jeux abandonnés ou mal notés ne comptent pas", () =>
        {
            var lib = Pc("c");
            Played(lib, "steam:1", "Aimé", 50).SetRating(5);
            Played(lib, "steam:2", "Joué", 90);
            Played(lib, "steam:3", "Abandonné", 90).SetProgress(Progress.Dropped);
            Played(lib, "steam:4", "Mal noté", 90).SetRating(1);
            Played(lib, "steam:5", "À peine lancé", 0);
            Equal("Aimé Joué", string.Join(" ", Discover.Favorites(lib.Data).Select(g => g.Name)));
        });

        test("Envies : enregistrées, réunies entre PC, retirées quand le jeu arrive", () =>
        {
            Library a = Pc("d1"), b = Pc("d2");
            var s = new Suggestion { App = 50, Name = "Rêve", Kinds = "RPG", Cover = "https://shared.steamstatic.com/x.jpg" };
            Wish.Set(a.Data, s, keep: true, refused: false);
            Wish.Set(a.Data, new Suggestion { App = 51, Name = "Non merci" }, keep: false, refused: true);
            a.Save();
            Equal("50", Apps(Wish.Kept(Pc("d1").Data)));
            LibraryMerge.Combine(b.Data, Library.Parse(a.ExportText()));
            Equal(("50", true), (Apps(Wish.Kept(b.Data)), Wish.Of(b.Data, 51)!.Refused));
            Thread.Sleep(20);
            Wish.Set(b.Data, s, keep: false, refused: false); // retirée sur l'autre PC : le plus récent gagne, dans les deux sens
            LibraryMerge.Combine(b.Data, Library.Parse(a.ExportText()));
            LibraryMerge.Combine(a.Data, Library.Parse(b.ExportText()));
            Equal((0, 0), (Wish.Kept(a.Data).Count, Wish.Kept(b.Data).Count));
            Wish.Set(a.Data, s, keep: true, refused: false);
            Played(a, "epic:r", "RÊVE", 0);
            Equal(0, Wish.Kept(a.Data).Count);
        });

        test("Envies : un fichier piégé est nettoyé", () =>
        {
            var data = Library.Parse("{\"Games\":[],\"Wishes\":{\"60\":{\"Name\":\"Ok\",\"Keep\":true,\"Cover\":\"https://pirate.example/x.jpg\",\"Hero\":\"file:///c:/x\"},\"abc\":{\"Name\":\"x\",\"Keep\":true},\"-5\":{\"Name\":\"x\"},\"61\":null}}");
            Equal((1, null, null), (data.Wishes.Count, data.Wishes["60"].Cover, data.Wishes["60"].Hero));
            Equal(0, Library.Parse("{\"Games\":[]}").Wishes.Count);
        });
    }
}
