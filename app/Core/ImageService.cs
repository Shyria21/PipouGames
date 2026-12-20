using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PipouGames.Core;

public enum ImageKind { Cover, Hero }

/// <summary>Trouve les jaquettes et bannières, et les garde sur le PC pour fonctionner sans Internet.</summary>
public sealed class ImageService
{
    /// <summary>À augmenter quand la recherche sait trouver de nouvelles images.</summary>
    const int SearchVersion = 2;

    static readonly HttpClient Http = CreateClient();
    readonly string _folder;
    readonly SemaphoreSlim _slots = new(4);

    public ImageService(string folder) => _folder = folder;

    static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PipouGames/1.0");
        return http;
    }

    string CachePath(Game g, ImageKind kind)
    {
        var safe = string.Concat(g.Id.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
        return Path.Combine(_folder, $"{safe}-{(kind == ImageKind.Cover ? "jaquette" : "banniere")}.jpg");
    }

    public string? Find(Game g, ImageKind kind)
    {
        var custom = kind == ImageKind.Cover ? g.CustomCover : g.CustomHero;
        if (File.Exists(custom)) return custom;
        var cached = CachePath(g, kind);
        return File.Exists(cached) ? cached : null;
    }

    /// <summary>Copie l'image choisie, pour qu'elle survive si l'original est déplacé.</summary>
    public void SetCustom(Game g, ImageKind kind, string source)
    {
        var bytes = File.ReadAllBytes(source);
        if (!IsImage(bytes)) throw new InvalidDataException("Cette image ne peut pas être lue. Essaie un fichier JPG ou PNG.");
        var target = Path.ChangeExtension(CachePath(g, kind), null) + "-perso" + Path.GetExtension(source);
        File.WriteAllBytes(target, bytes);
        if (kind == ImageKind.Cover) g.CustomCover = target; else g.CustomHero = target;
    }

    /// <summary>Complète les images manquantes. Une recherche sans résultat n'est refaite qu'après une semaine.</summary>
    public async Task EnsureAsync(Game g)
    {
        await _slots.WaitAsync();
        try
        {
            var online = g.ImagesSearchedAt is null || g.ImagesSearch < SearchVersion || DateTime.UtcNow - g.ImagesSearchedAt > TimeSpan.FromDays(7);
            var reachable = true;
            foreach (var kind in new[] { ImageKind.Cover, ImageKind.Hero })
                if (Find(g, kind) is null) reachable &= await TryHints(g, kind, kind == ImageKind.Cover ? g.CoverHints : g.HeroHints, online);

            var missing = Find(g, ImageKind.Cover) is null || Find(g, ImageKind.Hero) is null;
            if (!missing || !online) return;
            if (g.Source != Sources.Steam && reachable) 
                foreach (var name in (g.SearchNames ?? new()).Prepend(g.Name).DistinctBy(Normalize))
                {
                    reachable &= await SearchSteam(g, name);
                    if (Find(g, ImageKind.Cover) is not null) break;
                }
            if (reachable) (g.ImagesSearchedAt, g.ImagesSearch) = (DateTime.UtcNow, SearchVersion);
        }
        finally { _slots.Release(); }
    }

    /// <returns>Faux si Internet n'a pas répondu : il faudra réessayer.</returns>
    async Task<bool> TryHints(Game g, ImageKind kind, IEnumerable<string> hints, bool online)
    {
        var reachable = true;
        foreach (var hint in hints.ToList())
        {
            try
            {
                byte[] bytes;
                if (!hint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(hint)) continue;
                    bytes = await File.ReadAllBytesAsync(hint);
                }
                else
                {
                    if (!online) continue;
                    using var response = await Http.GetAsync(hint);
                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) continue;
                    response.EnsureSuccessStatusCode();
                    bytes = await response.Content.ReadAsByteArrayAsync();
                }
                if (!IsImage(bytes)) continue;
                var target = CachePath(g, kind);
                await File.WriteAllBytesAsync(target + ".tmp", bytes);
                File.Move(target + ".tmp", target, true);
                return true;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { reachable = false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return reachable;
    }

    /// <summary>Pour les jeux des autres launchers : cherche le même nom exact dans le magasin Steam.</summary>
    async Task<bool> SearchSteam(Game g, string title)
    {
        try
        {
            var json = await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(title)}&l=english&cc=US");
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items)) return true;
            var wanted = Normalize(title);
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var name) || Normalize(name.GetString() ?? "") != wanted || !item.TryGetProperty("id", out var id)) continue;
                var (covers, heroes) = await SteamImages(id.GetInt64());
                var ok = true;
                if (Find(g, ImageKind.Cover) is null) ok &= await TryHints(g, ImageKind.Cover, covers, true);
                if (Find(g, ImageKind.Hero) is null) ok &= await TryHints(g, ImageKind.Hero, heroes, true);
                return ok;
            }
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
        catch (JsonException) { return true; }
    }

    /// <summary>Adresses des images d'un jeu Steam. Les jeux récents les rangent dans un dossier au nom imprévisible, que Steam indique.</summary>
    static async Task<(List<string> Covers, List<string> Heroes)> SteamImages(long id)
    {
        var query = $"{{\"ids\":[{{\"appid\":{id}}}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}";
        return ReadSteamImages(id, await Http.GetStringAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(query)));
    }

    public static (List<string> Covers, List<string> Heroes) ReadSteamImages(long id, string json)
    {
        const string root = "https://shared.steamstatic.com/store_item_assets/";
        List<string> covers = new(), heroes = new();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("response", out var response) && response.TryGetProperty("store_items", out var items)
            && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0 && items[0].TryGetProperty("assets", out var assets))
        {
            string? Text(string key) => assets.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Text("asset_url_format") is { } format)
            {
                if (Text("library_capsule") is { Length: > 0 } cover) covers.Add(root + format.Replace("${FILENAME}", cover));
                if (Text("library_hero") is { Length: > 0 } hero) heroes.Add(root + format.Replace("${FILENAME}", hero));
            }
        }
        covers.Add($"{root}steam/apps/{id}/library_600x900.jpg");
        heroes.Add($"{root}steam/apps/{id}/library_hero.jpg");
        return (covers, heroes);
    }

    /// <summary>Nom réduit à ses lettres et chiffres. « ™ » est retiré d'abord, sinon il devient les lettres « TM ».</summary>
    public static string Normalize(string name) => string.Concat(name.Replace("™", "").Replace("℠", "").Normalize(NormalizationForm.FormKD).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    static bool IsImage(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            return BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count > 0;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or COMException or ArgumentException or OverflowException) { return false; }
    }

    public static ImageSource? Load(string? path, int height, bool gray)
    {
        if (path is null) return null;
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (height > 0) image.DecodePixelHeight = height;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            if (!gray) return image;
            var converted = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            converted.Freeze();
            return converted;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or COMException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[]? ids, uint count, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    public static ImageSource? LoadIcon(string? path)
    {
        if (!File.Exists(path)) return null;
        var icons = new IntPtr[1];
        var count = PrivateExtractIcons(path, 0, 256, 256, icons, null, 1, 0);
        if (count is 0 or uint.MaxValue || icons[0] == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally { DestroyIcon(icons[0]); }
    }
}
