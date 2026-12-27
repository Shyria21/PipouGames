using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PipouGames.Core;

/// <summary>Un jeu proposé, que l'utilisateur n'a pas.</summary>
public sealed class Suggestion
{
    public int App { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Genres à montrer, par exemple « RPG, monde ouvert ».</summary>
    public string Kinds { get; set; } = "";
    /// <summary>Le jeu de la bibliothèque qui lui ressemble le plus.</summary>
    public string? Because { get; set; }
    /// <summary>Part d'avis positifs, 0 si le jeu n'est pas encore noté.</summary>
    public int Percent { get; set; }
    public DateTime? Release { get; set; }
    /// <summary>Précision de la date annoncée par Steam. Null pour un jeu déjà sorti.</summary>
    public string? ReleaseKind { get; set; }
    public string? Cover { get; set; }
    public string? Hero { get; set; }

    static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public string ReleaseLabel => Release is not { } date ? ReleaseKind is null ? "" : "Date à venir" : ReleaseKind switch
    {
        null or "date_full" => date.ToString("d MMM yyyy", French),
        "date_month" => date.ToString("MMMM yyyy", French),
        "date_quarter" => $"{(date.Month < 4 ? "1er" : (date.Month + 2) / 3 + "e")} trimestre {date.Year}",
        "date_year" => date.Year.ToString(CultureInfo.InvariantCulture),
        _ => "Date à venir",
    };
}

/// <summary>Les suggestions reçues, gardées sur le PC pour s'afficher tout de suite et sans Internet.</summary>
public sealed class DiscoverFile
{
    public DateTime At { get; set; }
    public List<Suggestion> Fresh { get; set; } = new();
    public List<Suggestion> Similar { get; set; } = new();
    public List<Suggestion> Soon { get; set; } = new();
    public List<Suggestion> Free { get; set; } = new();
    /// <summary>Numéro Steam des jeux venus d'autres launchers, 0 s'il n'y en a pas. Évite de le redemander chaque jour.</summary>
    public Dictionary<string, int> Known { get; set; } = new();

    public IEnumerable<Suggestion> All => Fresh.Concat(Similar).Concat(Soon).Concat(Free);
}

/// <summary>
/// Cherche dans le catalogue public de Steam des jeux qui ressemblent à ceux que l'utilisateur joue le plus.
/// Sans compte : Steam ne reçoit que des noms ou numéros de jeux et des genres.
/// </summary>
public sealed class Discover
{
    public const int Shown = 40;
    const int Profile = 25, Tags = 10;
    const string Api = "https://api.steampowered.com/", Images = "https://shared.steamstatic.com/store_item_assets/";

    /// <summary>Trop vagues pour décrire un jeu à l'écran. Ils servent quand même à comparer.</summary>
    static readonly HashSet<int> Vague = new() { 4182, 3859, 1685, 7368, 3843, 3839, 113, 597, 493 };
    /// <summary>Jeux pour adultes : jamais proposés.</summary>
    static readonly HashSet<int> AdultTags = new() { 9130, 24904, 12095 }, AdultMarks = new() { 3, 4 };

    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly HttpClient _http;
    readonly string _file, _images;
    readonly SemaphoreSlim _slots = new(4);

    public DiscoverFile Data { get; private set; }

    public Discover(string folder, HttpMessageHandler? handler = null)
    {
        _file = Path.Combine(folder, "decouvrir.json");
        _images = Path.Combine(folder, "images", "decouvrir");
        _http = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PipouGames/1.0");
        Data = Load();
    }

    /// <summary>Une fois par jour suffit : le catalogue bouge peu.</summary>
    public bool IsOld => DateTime.UtcNow - Data.At > TimeSpan.FromHours(20) || Data.At > DateTime.UtcNow.AddHours(1);

    DiscoverFile Load()
    {
        try
        {
            var data = JsonSerializer.Deserialize<DiscoverFile>(File.ReadAllText(_file), Json);
            if (data is { Fresh: not null, Similar: not null, Soon: not null, Free: not null, Known: not null } && data.All.All(s => s?.Name is not null)) return data;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new DiscoverFile(); // absent ou abîmé : il sera refait
    }

    void Save()
    {
        try
        {
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Data, Json));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // on le refera à la prochaine ouverture
    }

    // ---------- Recherche ----------

    /// <summary>Un jeu du catalogue, avec le poids de chacun de ses genres.</summary>
    sealed record Item(int App, string Name, Dictionary<int, double> Tags, List<int> Order, int Percent, int Reviews, DateTime? Release, string? ReleaseKind, bool Soon, bool Free, bool Adult, string? Cover, string? Hero)
    {
        public int Rank { get; set; } = int.MaxValue;
    }

    /// <summary>Un jeu aimé : plus il est joué, plus il compte.</summary>
    public sealed record Liked(string Id, string Name, double Weight);

    /// <summary>Les jeux qui disent ce que l'utilisateur aime. Ceux qu'il a abandonnés ou mal notés ne comptent pas.</summary>
    public static List<Liked> Favorites(LibraryFile data) => data.Games
        .Where(g => g.Shown && g.TotalMinutes >= 60 && g.Progress != Progress.Dropped && g.Rating is 0 or > 2)
        .Select(g => new Liked(g.Id, g.Name, Math.Sqrt(Math.Min(g.TotalMinutes / 60d, 100)) * (g.Rating >= 4 ? 1.5 : 1)))
        .OrderByDescending(g => g.Weight).ThenBy(g => g.Id, StringComparer.Ordinal).Take(Profile).ToList();

    /// <summary>Refait les suggestions. En cas d'échec, les anciennes restent.</summary>
    public async Task RefreshAsync(List<Liked> liked, Owned owned)
    {
        var known = new Dictionary<string, int>(Data.Known);
        var apps = (await Task.WhenAll(liked.Select(async g => (Game: g, App: await AppOf(g, known))))).Where(g => g.App > 0).DistinctBy(g => g.App).ToList();
        var names = await TagNames();

        var mine = new List<(Liked Game, Item Item)>();
        if (apps.Count > 0)
        {
            var ids = string.Join(",", apps.Select(a => $"{{\"appid\":{a.App}}}"));
            var items = Read(await Get(Api + "IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString($"{{\"ids\":[{ids}],{Asked}}}")));
            foreach (var item in items)
                if (apps.FirstOrDefault(a => a.App == item.App).Game is { } game) mine.Add((game, item));
        }

        var profile = new Dictionary<int, double>();
        foreach (var (game, item) in mine)
            foreach (var (tag, weight) in item.Tags) profile[tag] = profile.GetValueOrDefault(tag) + weight * game.Weight;

        // Sans jeu connu, on propose simplement ce qui plaît le plus sur Steam
        var searches = profile.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(Tags).Select(p => (int?)p.Key).DefaultIfEmpty(null).ToList();
        var found = new Dictionary<int, Item>();
        foreach (var list in await Task.WhenAll(searches.SelectMany(t => new[] { Search(t, soon: false), Search(t, soon: true) })))
            for (var i = 0; i < list.Count; i++)
            {
                var item = found.TryGetValue(list[i].App, out var same) ? same : found[list[i].App] = list[i];
                item.Rank = Math.Min(item.Rank, i);
            }

        var pool = found.Values.Where(i => !i.Adult && i.Cover is not null && i.Name.Any(c => char.IsAsciiLetterOrDigit(c)) && !owned.Has(i.App, i.Name)).ToList();
        var now = DateTime.UtcNow;
        double Score(Item i) => profile.Count == 0 ? 1000 - i.Rank : i.Tags.Sum(t => profile.GetValueOrDefault(t.Key) * t.Value) / (Length(i) + 0.01);
        List<Suggestion> Pick(IEnumerable<Item> items, Func<Item, double> score) => items.OrderByDescending(score).ThenBy(i => i.App).Take(Shown).Select(i => Present(i, mine, names)).ToList();

        var fresh = Pick(pool.Where(i => !i.Soon && i.Release > now.AddDays(-183) && i.Release <= now && i.Reviews >= 200 && i.Percent >= 70), Score);
        var recent = fresh.Select(s => s.App).ToHashSet();
        var data = new DiscoverFile
        {
            At = now, Known = known, Fresh = fresh,
            Similar = Pick(pool.Where(i => !i.Soon && !recent.Contains(i.App) && i.Reviews >= 3000 && i.Percent >= 85), Score),
            // Pas encore d'avis pour trier : Steam donne d'abord les plus attendus
            Soon = Pick(pool.Where(i => i.Soon), i => Score(i) / (1 + i.Rank / 8d)),
            Free = Pick(pool.Where(i => !i.Soon && i.Free && i.Reviews >= 1000 && i.Percent >= 70), Score),
        };
        if (!data.All.Any()) throw new InvalidDataException("Steam n'a rien proposé.");
        Data = data;
        Save();
    }

    static double Length(Item i) => Math.Sqrt(i.Tags.Values.Sum(w => w * w));

    static Suggestion Present(Item i, List<(Liked Game, Item Item)> mine, Dictionary<int, string> names)
    {
        double Alike(Item other) => i.Tags.Sum(t => t.Value * other.Tags.GetValueOrDefault(t.Key)) / (Length(i) * Length(other) + 1e-9);
        var closest = mine.Select(m => (m.Game.Name, Likeness: Alike(m.Item))).DefaultIfEmpty().MaxBy(m => m.Likeness);
        var kinds = new List<string>();
        foreach (var kind in i.Order.Where(t => !Vague.Contains(t) && names.ContainsKey(t)).Select(t => Tone(names[t])))
            // « Action et RPG, RPG » dirait deux fois la même chose
            if (kinds.Count < 2 && !kinds.Any(k => k.Contains(kind, StringComparison.OrdinalIgnoreCase) || kind.Contains(k, StringComparison.OrdinalIgnoreCase))) kinds.Add(kind);
        return new Suggestion
        {
            App = i.App, Name = i.Name, Percent = i.Reviews > 0 ? i.Percent : 0, Release = i.Release, ReleaseKind = i.ReleaseKind, Cover = i.Cover, Hero = i.Hero,
            Because = closest.Likeness >= 0.5 ? closest.Name : null,
            Kinds = string.Join(", ", kinds) is { Length: > 0 } all ? char.ToUpper(all[0]) + all[1..] : "",
        };
    }

    /// <summary>Steam met des majuscules partout : on garde seulement celles des sigles.</summary>
    static string Tone(string kind) => string.Join(' ', kind.Replace('\u00A0', ' ').Split(' ').Select(w => w == "Souls" || w.Skip(1).Any(char.IsUpper) ? w : w.ToLowerInvariant()));

    // ---------- Steam ----------

    const string Asked = "\"context\":{\"language\":\"french\",\"country_code\":\"FR\"},\"data_request\":{\"include_assets\":true,\"include_tag_count\":12,\"include_release\":true,\"include_reviews\":true}";

    async Task<string> Get(string address)
    {
        await _slots.WaitAsync();
        try { return await _http.GetStringAsync(address); }
        finally { _slots.Release(); }
    }

    async Task<List<Item>> Search(int? tag, bool soon)
    {
        var filters = "\"type_filters\":{\"include_games\":true}," + (tag is null ? "" : $"\"tagids_must_match\":[{{\"tagids\":[\"{tag}\"]}}],") + (soon ? "\"coming_soon_only\":true" : "\"released_only\":true");
        return Read(await Get(Api + "IStoreQueryService/Query/v1/?input_json=" + Uri.EscapeDataString($"{{\"query\":{{\"start\":0,\"count\":100,\"sort\":10,\"filters\":{{{filters}}}}},{Asked}}}")));
    }

    async Task<Dictionary<int, string>> TagNames()
    {
        using var doc = JsonDocument.Parse(await Get("https://store.steampowered.com/tagdata/populartags/french"));
        var names = new Dictionary<int, string>();
        foreach (var tag in doc.RootElement.EnumerateArray())
            if (Number(tag, "tagid") is { } id && Text(tag, "name") is { } name) names[id] = name;
        return names;
    }

    /// <summary>Le numéro Steam d'un jeu aimé. Pour un autre launcher, celui du jeu qui porte exactement le même nom.</summary>
    async Task<int> AppOf(Liked game, Dictionary<string, int> known)
    {
        if (game.Id.StartsWith("steam:", StringComparison.Ordinal)) return int.TryParse(game.Id["steam:".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var own) ? own : 0;
        lock (known) if (known.TryGetValue(game.Id, out var before)) return before;
        var app = 0;
        using (var doc = JsonDocument.Parse(await Get($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(game.Name)}&l=english&cc=US")))
        {
            var wanted = ImageService.Normalize(game.Name);
            if (wanted.Length > 0 && doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var item in items.EnumerateArray())
                    if (app == 0 && ImageService.Normalize(Text(item, "name") ?? "") == wanted) app = Number(item, "id") ?? 0;
        }
        lock (known) known[game.Id] = app;
        return app;
    }

    static JsonElement? Child(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
    static string? Text(JsonElement e, string key) => Child(e, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static int? Number(JsonElement e, string key) => Child(e, key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;
    static bool True(JsonElement e, string key) => Child(e, key) is { ValueKind: JsonValueKind.True };
    static IEnumerable<JsonElement> List(JsonElement e, string key) => Child(e, key) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    static List<Item> Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var items = new List<Item>();
        if (Child(doc.RootElement, "response") is not { } response) return items;
        foreach (var e in List(response, "store_items"))
        {
            if (Number(e, "appid") is not (> 0 and var app) || Text(e, "name") is not { Length: > 0 } name) continue;
            var tags = new Dictionary<int, double>();
            var order = new List<int>();
            foreach (var tag in List(e, "tags"))
                if (Number(tag, "tagid") is { } id && Number(tag, "weight") is > 0 and var weight && tags.TryAdd(id, weight)) order.Add(id);
            var most = tags.Values.DefaultIfEmpty(1).Max();
            foreach (var id in order) tags[id] /= most;

            var reviews = Child(e, "reviews") is { } r ? Child(r, "summary_filtered") : null;
            var release = Child(e, "release");
            var soon = release is { } d && True(d, "is_coming_soon") || True(e, "is_coming_soon");
            DateTime? date = release is { } when && Child(when, "steam_release_date") is { ValueKind: JsonValueKind.Number } t && t.TryGetInt64(out var unix) && unix is > 0 and < 4102444800
                ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : null;
            var assets = Child(e, "assets");
            var format = assets is { } a ? Text(a, "asset_url_format") : null;
            string? Image(string key) => assets is { } from && format is not null && Text(from, key) is { Length: > 0 } file && Images + format.Replace("${FILENAME}", file) is var url && IsSteamImage(url) ? url : null;

            items.Add(new Item(app, name.Trim(), tags, order, reviews is { } p ? Number(p, "percent_positive") ?? 0 : 0, reviews is { } c ? Number(c, "review_count") ?? 0 : 0,
                date, soon ? release is { } k ? Text(k, "coming_soon_display") ?? "" : "" : null, soon, True(e, "is_free"),
                List(e, "content_descriptorids").Any(m => m.TryGetInt32(out var mark) && AdultMarks.Contains(mark)) || order.Any(AdultTags.Contains),
                Image("library_capsule"), Image("library_hero")));
        }
        return items;
    }

    // ---------- Images ----------

    public static bool IsSteamImage(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase);

    string PathOf(int app, ImageKind kind) => Path.Combine(_images, $"{app.ToString(CultureInfo.InvariantCulture)}-{(kind == ImageKind.Cover ? "jaquette" : "banniere")}.jpg");

    /// <summary>Le fichier de l'image, téléchargé au besoin. Null si elle est introuvable ou sans Internet.</summary>
    public async Task<string?> ImageAsync(Suggestion s, ImageKind kind)
    {
        var path = PathOf(s.App, kind);
        if (File.Exists(path)) return path;
        var address = kind == ImageKind.Cover ? s.Cover : s.Hero;
        if (!IsSteamImage(address)) return null;
        await _slots.WaitAsync();
        try
        {
            if (File.Exists(path)) return path;
            var bytes = await _http.GetByteArrayAsync(address);
            Directory.CreateDirectory(_images);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, path, true);
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException) { return null; }
        finally { _slots.Release(); }
    }

    /// <summary>Efface les images des jeux qui ne sont plus proposés, pour ne pas remplir le disque.</summary>
    public void Tidy(IEnumerable<Suggestion> alsoKeep)
    {
        if (!Directory.Exists(_images)) return;
        var keep = Data.All.Concat(alsoKeep).SelectMany(s => new[] { PathOf(s.App, ImageKind.Cover), PathOf(s.App, ImageKind.Hero) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_images).Where(f => !keep.Contains(f)).ToList()) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // une image encore ouverte : la prochaine fois
    }
}
