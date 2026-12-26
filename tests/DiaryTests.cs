using System.Text.Json;
using PipouGames.Core;

/// <summary>Essais du journal, des avis et des listes.</summary>
static class DiaryTests
{
    static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"attendu « {expected} », obtenu « {actual} »"); }

    static Library Pc(string root, string name) => new(Path.Combine(root, "journal-" + name), name);
    static void Sync(Library lib, ICloud cloud) => new CloudSync(lib, cloud).RunAsync(null, default).GetAwaiter().GetResult();
    static Game Add(Library lib, string id)
    {
        var g = new Game { Id = id, Name = id, Source = Sources.Epic };
        lib.Data.Games.Add(g);
        return g;
    }
    static DateTime At(int day, int hour, int minute, int second = 0) => new DateTime(2026, 12, day, hour, minute, second, DateTimeKind.Local).ToUniversalTime();
    static void Run(Library lib, string game, DateTime from, int minutes)
    {
        for (var s = 10; s <= minutes * 60; s += 10) Journal.Record(lib.Data, game, from.AddSeconds(s), 10);
    }
    static string Days(Library lib) => string.Join(" ", lib.Data.Plays.GroupBy(Journal.Day).OrderBy(g => g.Key).Select(g => $"{g.Key:dd}:{g.Sum(p => p.Seconds) / 60:0}"));

    public static void Run(string root, Action<string, Action> test)
    {
        test("Journal : pause courte, longue pause, minuit", () =>
        {
            var lib = Pc(root, "a");
            Run(lib, "x", At(10, 20, 0), 30);
            Run(lib, "x", At(10, 20, 35), 10); // relancé 5 minutes après : même partie
            Equal(1, lib.Data.Plays.Count);
            Run(lib, "x", At(10, 23, 30), 90); // passe minuit
            Equal("10:70 11:60", Days(lib));
            var sessions = Journal.Sessions(lib.Data.Plays);
            Equal((2, 90.0, 40.0), (sessions.Count, sessions[0].Seconds / 60, sessions[1].Seconds / 60));
            Equal(At(10, 23, 30), sessions[0].Start);
            Equal(3, lib.Data.Plays.Count); // l'affichage ne change pas ce qui est enregistré
            lib.Save();
            var again = Pc(root, "a");
            Journal.Record(again.Data, "x", At(11, 1, 5), 10); // PipouGames relancé pendant la partie
            Equal(3, again.Data.Plays.Count);
        });

        test("Journal : deux jeux en même temps, et retour à l'heure d'hiver", () =>
        {
            var lib = Pc(root, "b");
            for (var s = 10; s <= 600; s += 10) foreach (var id in new[] { "x", "y" }) Journal.Record(lib.Data, id, At(5, 15, 0).AddSeconds(s), 10);
            Equal(2, lib.Data.Plays.Count);
            var night = Pc(root, "b2");
            Run(night, "x", new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc), 60);
            Equal((1, 60.0), (night.Data.Plays.Count, night.Data.Plays.Sum(p => p.Seconds) / 60));
        });

        test("Journal : deux PC réunis plusieurs fois, rien ne double", () =>
        {
            var cloud = new CloudTests.MemoryCloud();
            var (a, b) = (Pc(root, "c1"), Pc(root, "c2"));
            Add(a, "x"); Add(b, "x");
            Run(a, "x", At(3, 10, 0), 30);
            Run(b, "x", At(3, 10, 0), 20);
            for (var i = 0; i < 3; i++) { Sync(a, cloud); Sync(b, cloud); }
            Equal(("03:50", "03:50"), (Days(a), Days(b)));
            Run(a, "x", At(3, 10, 30), 15);
            Sync(a, cloud); Sync(b, cloud); Sync(a, cloud);
            Equal(("03:65", "03:65", 2), (Days(a), Days(b), b.Data.Plays.Count));
            var writes = cloud.Writes;
            var sync = new CloudSync(a, cloud);
            sync.RunAsync(null, default).GetAwaiter().GetResult();
            Equal(false, sync.RunAsync(null, default).GetAwaiter().GetResult());
            Equal(writes + 1, cloud.Writes); // rien de neuf : pas de nouvel envoi
        });

        test("Avis : « terminé » déjà coché est gardé, et l'ancienne version reste comprise", () =>
        {
            var old = Library.Parse("""{ "Games": [ { "Id": "a", "Name": "A", "Source": "Epic", "Done": true }, { "Id": "b", "Name": "B", "Source": "Epic" } ] }""");
            Equal((Progress.Finished, null, 0, 0), (old.Games[0].Progress, old.Games[1].Progress, old.Groups.Count, old.Plays.Count));

            // Un PC resté en ancienne version recopie Done et sa date, mais pas Status
            var now = Pc(root, "d1");
            var game = Add(now, "x");
            game.SetProgress(Progress.Dropped);
            var relay = new LibraryFile { PcId = "ancien", Games = { new Game { Id = "x", Name = "x", Source = Sources.Epic, DoneAt = game.DoneAt } } };
            LibraryMerge.Combine(now.Data, relay);
            Equal(Progress.Dropped, game.Progress);
            var third = Pc(root, "d2");
            LibraryMerge.Combine(third.Data, relay);
            LibraryMerge.Combine(third.Data, Library.Parse(now.ExportText()));
            Equal(Progress.Dropped, third.Data.Games[0].Progress);
            relay.Games[0].Done = true;
            relay.Games[0].DoneAt = DateTime.UtcNow.AddSeconds(5);
            LibraryMerge.Combine(now.Data, relay);
            Equal((Progress.Finished, true), (game.Progress, game.Done));
            game.SetProgress(null);
            Equal((null, false), (game.Progress, game.Done));
        });

        test("Avis : note et texte, le plus récent gagne entre deux PC", () =>
        {
            var cloud = new CloudTests.MemoryCloud();
            var (a, b) = (Pc(root, "e1"), Pc(root, "e2"));
            Add(a, "x").SetRating(4);
            a.Data.Games[0].SetNote("Finir la quête\nde l'île");
            Sync(a, cloud); Sync(b, cloud);
            Equal((4, "Finir la quête\nde l'île"), (b.Data.Games[0].Rating, b.Data.Games[0].Note));
            Thread.Sleep(20);
            b.Data.Games[0].SetNote("");
            a.Data.Games[0].SetRating(0);
            for (var i = 0; i < 2; i++) { Sync(b, cloud); Sync(a, cloud); }
            foreach (var lib in new[] { a, b }) Equal((0, ""), (lib.Data.Games[0].Rating, lib.Data.Games[0].Note));
            a.Save();
            Equal("", Pc(root, "e1").Data.Games[0].Note);
        });

        test("Listes : ajouts des deux PC réunis, nom, retrait et suppression suivis", () =>
        {
            var cloud = new CloudTests.MemoryCloud();
            var (a, b) = (Pc(root, "f1"), Pc(root, "f2"));
            foreach (var id in new[] { "x", "y" }) { Add(a, id); Add(b, id); }
            GameGroup.Visible(a.Data)[0].Put("x", true);
            GameGroup.Visible(b.Data)[0].Put("y", true);
            var list = GameGroup.Create(a.Data, "À deux", 2);
            list.Put("x", true);
            for (var i = 0; i < 2; i++) { Sync(a, cloud); Sync(b, cloud); }
            foreach (var lib in new[] { a, b })
            {
                var seen = GameGroup.Visible(lib.Data);
                Equal(("Favoris", "À deux", 2, true, true), (seen[0].Name, seen[1].Name, seen[1].Color, seen[0].Has("x"), seen[0].Has("y")));
            }
            Thread.Sleep(20);
            var there = GameGroup.Visible(b.Data)[1];
            there.Edit("Le soir", 4);
            there.Put("x", false);
            Sync(b, cloud); Sync(a, cloud);
            Equal(("Le soir", 4, false), (list.Name, list.Color, list.Has("x")));
            Thread.Sleep(20);
            list.Delete();
            for (var i = 0; i < 2; i++) { Sync(a, cloud); Sync(b, cloud); }
            Equal((1, 1), (GameGroup.Visible(a.Data).Count, GameGroup.Visible(b.Data).Count));
            a.Save();
            Equal((1, true), (GameGroup.Visible(Pc(root, "f1").Data).Count, GameGroup.Visible(Pc(root, "f1").Data)[0].Has("y")));
        });

        test("Journal, avis et listes : un fichier abîmé ne bloque rien", () =>
        {
            var file = Library.Parse("""
            { "Games": [ { "Id": "a", "Name": "A", "Source": "Epic", "Rating": 99, "Status": "bizarre" } ],
              "Groups": [ null, { "Id": "" }, { "Id": "l", "Name": "  ", "Color": 77, "Games": { "a": null } }, { "Id": "l" }, { "Id": "favoris", "Name": "Pirate", "Deleted": true, "Games": null } ],
              "Plays": [ null, { "Game": "a" }, { "Game": "a", "Pc": null, "Seconds": 5 }, { "Game": "a", "Pc": "p", "Seconds": 1e12, "Start": "2026-12-01T10:00:00Z" }, { "Game": "a", "Pc": "p", "Seconds": 60, "Start": "2026-12-01T10:00:00Z" } ] }
            """);
            Equal((5, null, 1), (file.Games[0].Rating, file.Games[0].Progress, file.Plays.Count));
            Equal("Favoris,Sans nom", string.Join(",", GameGroup.Visible(file).Select(g => g.Name)));
            Equal(5, file.Groups.Single(g => g.Id == "l").Color);
            JsonSerializer.Serialize(file);
        });
    }
}
