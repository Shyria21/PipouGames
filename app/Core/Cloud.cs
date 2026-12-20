using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PipouGames.Core;

/// <summary>Un espace en ligne réservé à PipouGames, avec un petit fichier par PC.</summary>
public interface ICloud
{
    Task<string?> AccountAsync(CancellationToken token);
    Task<List<string>> ListAsync(CancellationToken token);
    Task<string> ReadAsync(string name, CancellationToken token);
    Task WriteAsync(string name, string text, CancellationToken token);
}

/// <summary>La connexion n'est plus valable : il faut se reconnecter.</summary>
public sealed class CloudSignInException(string message) : Exception(message);

public static class CloudServices
{
    public const string OneDrive = "OneDrive", Google = "Google Drive", Dropbox = "Dropbox";

    /// <summary>Identifiants de PipouGames chez chaque service (PipouGames.csproj). Un service sans identifiant n'est pas proposé.</summary>
    public static string GoogleId = "", GoogleSecret = "", DropboxId = "";
    /// <summary>Essais : dossier OneDrive factice et faux serveur sur ce PC.</summary>
    public static string? TestOneDrive, TestServer;

    public static void Configure(System.Reflection.Assembly assembly)
    {
        var values = System.Reflection.CustomAttributeExtensions.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(assembly).ToDictionary(a => a.Key, a => a.Value ?? "");
        // Fichier téléchargé chez Google à l'inscription de PipouGames, déposé tel quel dans le dossier app
        using (var google = assembly.GetManifestResourceStream("google.json"))
            if (google is not null)
            {
                using var document = JsonDocument.Parse(google);
                var client = document.RootElement.GetProperty("installed");
                GoogleId = client.GetProperty("client_id").GetString() ?? "";
                GoogleSecret = client.TryGetProperty("client_secret", out var secret) ? secret.GetString() ?? "" : "";
            }
        DropboxId = values.GetValueOrDefault("DropboxId", "");
    }

    public static void UseTestServer(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsLoopback) return;
        TestServer = address.TrimEnd('/');
        (GoogleId, GoogleSecret, DropboxId) = ("essai", "essai", "essai");
    }

    public static IEnumerable<string> Available()
    {
        yield return OneDrive;
        if (GoogleId.Length > 0) yield return Google;
        if (DropboxId.Length > 0) yield return Dropbox;
    }

    public static ICloud Open(string service, TokenStore tokens, string? folder = null) => service switch
    {
        OneDrive => new OneDriveFolder(folder),
        Google => new GoogleCloud(SignInFor(service, tokens), TestServer),
        Dropbox => new DropboxCloud(SignInFor(service, tokens), TestServer),
        _ => throw new ArgumentException("Cloud inconnu : " + service),
    };

    public static SignIn SignInFor(string service, TokenStore tokens) => service == Google
        ? new SignIn(tokens, service, TestServer is null ? "https://accounts.google.com/o/oauth2/v2/auth" : TestServer + "/google/auth",
            TestServer is null ? "https://oauth2.googleapis.com/token" : TestServer + "/google/token",
            GoogleId, GoogleSecret, "scope=" + Uri.EscapeDataString("https://www.googleapis.com/auth/drive.appdata") + "&access_type=offline&prompt=consent", "http://127.0.0.1:{0}/", 0)
        : new SignIn(tokens, service, TestServer is null ? "https://www.dropbox.com/oauth2/authorize" : TestServer + "/dropbox/auth",
            TestServer is null ? "https://api.dropboxapi.com/oauth2/token" : TestServer + "/dropbox/token",
            DropboxId, "", "token_access_type=offline", "http://localhost:{0}/", 53682); // Dropbox exige une adresse connue à l'avance
}

/// <summary>Garde les connexions dans cloud.dat, chiffrées par Windows pour cet utilisateur seulement.</summary>
public sealed class TokenStore(string folder)
{
    readonly string _file = Path.Combine(folder, "cloud.dat");

    Dictionary<string, string> All()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser)) ?? new(); }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public string? Load(string service) => All().GetValueOrDefault(service);

    public void Save(string service, string refreshToken)
    {
        var all = All();
        all[service] = refreshToken;
        Write(all);
    }

    /// <summary>Oublie les connexions des autres services (toutes si aucun n'est donné).</summary>
    public void KeepOnly(string? service)
    {
        var kept = All().Where(t => t.Key == service).ToDictionary(t => t.Key, t => t.Value);
        if (kept.Count > 0) Write(kept);
        else File.Delete(_file);
    }

    void Write(Dictionary<string, string> all) => File.WriteAllBytes(_file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(all), null, DataProtectionScope.CurrentUser));
}

/// <summary>Connexion par le navigateur (OAuth avec PKCE) : PipouGames ne voit jamais le mot de passe.</summary>
public sealed class SignIn(TokenStore tokens, string service, string authUrl, string tokenUrl, string clientId, string clientSecret, string extra, string redirect, int port)
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
    string? _access;
    DateTime _expires;

    public async Task RunAsync(Action<string> openBrowser, CancellationToken token)
    {
        var verifier = Url64(RandomNumberGenerator.GetBytes(48));
        var state = Url64(RandomNumberGenerator.GetBytes(24));
        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch (SocketException e) { throw new IOException("La connexion est déjà en cours dans un autre programme.", e); }
        try
        {
            var back = string.Format(redirect, ((IPEndPoint)listener.LocalEndpoint).Port);
            openBrowser($"{authUrl}?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(back)}" +
                $"&code_challenge={Url64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))}&code_challenge_method=S256&state={state}&{extra}");
            var code = await WaitForCodeAsync(listener, state, token).ConfigureAwait(false);
            var answer = await AskAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = back, ["code_verifier"] = verifier }, token).ConfigureAwait(false);
            tokens.Save(service, answer.GetProperty("refresh_token").GetString() ?? throw new InvalidDataException("Connexion incomplète"));
        }
        finally { listener.Stop(); }
    }

    static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken token)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            string? line;
            await using var stream = client.GetStream();
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(5)); // un navigateur peut ouvrir une connexion sans rien dire
                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                try { line = await reader.ReadLineAsync(limit.Token).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException || (e is OperationCanceledException && !token.IsCancellationRequested)) { continue; }
            }
            var parts = line?.Split(' ');
            var query = parts is { Length: >= 2 } && parts[0] == "GET" && parts[1].Contains('?')
                ? parts[1][(parts[1].IndexOf('?') + 1)..].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                    .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')))
                : new Dictionary<string, string>();
            var mine = query.GetValueOrDefault("state") == state;
            var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>PipouGames</title><body style='background:#000;color:#fff;font:20px sans-serif;text-align:center;padding-top:20vh'>"
                + (mine && query.ContainsKey("code") ? "C’est bon, tu peux revenir dans PipouGames." : "La connexion n’a pas abouti. Reviens dans PipouGames pour réessayer."));
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(mine ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token).ConfigureAwait(false);
                await stream.WriteAsync(body, token).ConfigureAwait(false);
            }
            catch (IOException) { }
            if (!mine) continue; // pas la réponse attendue : on l'ignore
            return query.TryGetValue("code", out var code) ? code : throw new CloudSignInException("Connexion refusée");
        }
    }

    public async Task<string> AccessAsync(CancellationToken token)
    {
        if (_access is not null && DateTime.UtcNow < _expires) return _access;
        var refresh = tokens.Load(service) ?? throw new CloudSignInException("Reconnecte-toi à " + service);
        await AskAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh }, token).ConfigureAwait(false);
        return _access!;
    }

    async Task<JsonElement> AskAsync(Dictionary<string, string> form, CancellationToken token)
    {
        form["client_id"] = clientId;
        if (clientSecret.Length > 0) form["client_secret"] = clientSecret;
        using var answer = await Http.PostAsync(tokenUrl, new FormUrlEncodedContent(form), token).ConfigureAwait(false);
        var text = await answer.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (answer.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            throw new CloudSignInException("Reconnecte-toi à " + service);
        answer.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement.Clone();
        _access = root.GetProperty("access_token").GetString();
        _expires = DateTime.UtcNow.AddSeconds((root.TryGetProperty("expires_in", out var s) ? s.GetInt32() : 3600) - 60);
        return root;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessAsync(token).ConfigureAwait(false));
        var answer = await Http.SendAsync(request, token).ConfigureAwait(false);
        if (answer.IsSuccessStatusCode) return answer;
        answer.Dispose();
        if (answer.StatusCode == HttpStatusCode.Unauthorized) throw new CloudSignInException("Reconnecte-toi à " + service);
        throw new HttpRequestException($"{service} a répondu {(int)answer.StatusCode}", null, answer.StatusCode);
    }

    static string Url64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// OneDrive passe par le dossier que Windows synchronise déjà : aucun mot de passe, aucune autorisation.
/// (La connexion web limitée au dossier de l'application échoue pour les nouvelles applications, d'après plusieurs développeurs depuis août 2026.)
/// </summary>
public sealed class OneDriveFolder(string? folder = null) : ICloud
{
    const string Default = "PipouGames", Files = "bibliotheque-*.json";

    /// <summary>Dossier de la sauvegarde, à partir de la racine de OneDrive.</summary>
    public string Relative { get; private set; } = folder ?? Default;

    static string? FindRoot()
    {
        if (CloudServices.TestOneDrive is { } test) return Directory.Exists(test) ? test : null;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Personal");
        return key?.GetValue("UserFolder") is string root && Directory.Exists(root) ? root : null;
    }

    public static string Root() => Path.GetFullPath(FindRoot() ?? throw new CloudSignInException("OneDrive n’est pas connecté sur ce PC. Ouvre OneDrive depuis le menu Démarrer, connecte-toi, puis réessaie."));

    static bool HasLibrary(string path) => Directory.Exists(path) && Directory.EnumerateFiles(path, Files).Any();

    /// <summary>Si la sauvegarde n'est pas à l'endroit attendu (nouveau PC, dossier déplacé depuis un autre PC), on la cherche dans OneDrive.</summary>
    string Locate()
    {
        var root = Root();
        var expected = Path.Combine(root, Relative);
        if (HasLibrary(expected)) return expected;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        var found = new DirectoryInfo(root).EnumerateFiles(Files, options).MaxBy(f => f.LastWriteTimeUtc)?.DirectoryName;
        if (found is null) return expected;
        Relative = Path.GetRelativePath(root, found);
        return found;
    }

    /// <summary>Range la sauvegarde dans un dossier PipouGames à l'endroit choisi. Tout est copié avant d'effacer l'ancien.</summary>
    public Task MoveAsync(string parent) => Task.Run(() =>
    {
        var root = Root();
        var chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        if (!(chosen + "\\").StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choisis un dossier qui se trouve dans ton OneDrive, sinon rien ne serait sauvegardé en ligne.");
        var target = Path.GetFileName(chosen).Equals(Default, StringComparison.OrdinalIgnoreCase) ? chosen : Path.Combine(chosen, Default);
        var source = Locate();
        if (target.Equals(source, StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(target);
        var files = Directory.Exists(source) ? Directory.GetFiles(source, Files) : Array.Empty<string>();
        foreach (var file in files) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        Relative = Path.GetRelativePath(root, target);
        foreach (var file in files) File.Delete(file);
        if (Directory.Exists(source) && !Directory.EnumerateFileSystemEntries(source).Any()) Directory.Delete(source);
    });

    public Task<string?> AccountAsync(CancellationToken token)
    {
        Root();
        if (CloudServices.TestOneDrive is not null) return Task.FromResult<string?>("ludo@exemple.fr");
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Personal");
        return Task.FromResult(key?.GetValue("UserEmail") as string);
    }

    public Task<List<string>> ListAsync(CancellationToken token) => Task.Run(() =>
    {
        var path = Locate();
        return Directory.Exists(path) ? Directory.GetFiles(path, Files).Select(f => Path.GetFileName(f)!).ToList() : new List<string>();
    }, token);

    // Task.Run : un fichier resté en ligne est téléchargé par Windows pendant la lecture
    public Task<string> ReadAsync(string name, CancellationToken token) => Task.Run(() => File.ReadAllText(Path.Combine(Root(), Relative, name)), token);

    public Task WriteAsync(string name, string text, CancellationToken token) => Task.Run(() =>
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Root(), Relative)).FullName, name);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, true);
    }, token);
}

/// <summary>Google Drive, dans l'espace caché réservé à l'application (aucun accès aux autres fichiers).</summary>
public sealed class GoogleCloud(SignIn signIn, string? test) : ICloud
{
    readonly string _api = test is null ? "https://www.googleapis.com" : test + "/google";
    readonly Dictionary<string, string> _ids = new();

    async Task<JsonElement> GetAsync(string url, CancellationToken token)
    {
        using var answer = await signIn.SendAsync(new HttpRequestMessage(HttpMethod.Get, _api + url), token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        return document.RootElement.Clone();
    }

    public async Task<string?> AccountAsync(CancellationToken token) =>
        (await GetAsync("/drive/v3/about?fields=user(emailAddress)", token).ConfigureAwait(false)).GetProperty("user").GetProperty("emailAddress").GetString();

    public async Task<List<string>> ListAsync(CancellationToken token)
    {
        var found = await GetAsync("/drive/v3/files?spaces=appDataFolder&pageSize=100&fields=files(id,name)", token).ConfigureAwait(false);
        _ids.Clear();
        foreach (var f in found.GetProperty("files").EnumerateArray()) _ids[f.GetProperty("name").GetString()!] = f.GetProperty("id").GetString()!;
        return _ids.Keys.Where(n => n.StartsWith("bibliotheque-")).ToList();
    }

    public async Task<string> ReadAsync(string name, CancellationToken token)
    {
        using var answer = await signIn.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{_api}/drive/v3/files/{_ids[name]}?alt=media"), token).ConfigureAwait(false);
        return await answer.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    public async Task WriteAsync(string name, string text, CancellationToken token)
    {
        var content = new StringContent(text, Encoding.UTF8, "application/json");
        if (!_ids.ContainsKey(name)) await ListAsync(token).ConfigureAwait(false);
        if (_ids.TryGetValue(name, out var id))
        {
            using var _ = await signIn.SendAsync(new HttpRequestMessage(HttpMethod.Patch, $"{_api}/upload/drive/v3/files/{id}?uploadType=media") { Content = content }, token).ConfigureAwait(false);
            return;
        }
        var parts = new MultipartContent("related")
        {
            new StringContent(JsonSerializer.Serialize(new { name, parents = new[] { "appDataFolder" } }), Encoding.UTF8, "application/json"),
            content,
        };
        using var answer = await signIn.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{_api}/upload/drive/v3/files?uploadType=multipart&fields=id") { Content = parts }, token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        _ids[name] = document.RootElement.GetProperty("id").GetString()!;
    }
}

/// <summary>Dropbox, limité au dossier Applications/PipouGames.</summary>
public sealed class DropboxCloud(SignIn signIn, string? test) : ICloud
{
    readonly string _api = test is null ? "https://api.dropboxapi.com" : test + "/dropbox", _content = test is null ? "https://content.dropboxapi.com" : test + "/dropbox";

    async Task<JsonElement> AskAsync(string path, string body, CancellationToken token)
    {
        using var answer = await signIn.SendAsync(new HttpRequestMessage(HttpMethod.Post, _api + path) { Content = new StringContent(body, Encoding.UTF8, "application/json") }, token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        return document.RootElement.Clone();
    }

    public async Task<string?> AccountAsync(CancellationToken token) => (await AskAsync("/2/users/get_current_account", "null", token).ConfigureAwait(false)).GetProperty("email").GetString();

    public async Task<List<string>> ListAsync(CancellationToken token) =>
        (await AskAsync("/2/files/list_folder", "{\"path\":\"\"}", token).ConfigureAwait(false)).GetProperty("entries").EnumerateArray()
            .Select(e => e.GetProperty("name").GetString()!).Where(n => n.StartsWith("bibliotheque-") && n.EndsWith(".json")).ToList();

    public async Task<string> ReadAsync(string name, CancellationToken token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _content + "/2/files/download");
        request.Headers.Add("Dropbox-API-Arg", JsonSerializer.Serialize(new { path = "/" + name }));
        using var answer = await signIn.SendAsync(request, token).ConfigureAwait(false);
        return await answer.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    public async Task WriteAsync(string name, string text, CancellationToken token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _content + "/2/files/upload") { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("Dropbox-API-Arg", JsonSerializer.Serialize(new { path = "/" + name, mode = "overwrite", mute = true }));
        using var _ = await signIn.SendAsync(request, token).ConfigureAwait(false);
    }
}

/// <summary>Échange la bibliothèque avec le cloud : lit les fichiers des autres PC, puis écrit celui de ce PC s'il a changé.</summary>
public sealed class CloudSync(Library library, ICloud cloud)
{
    string? _lastSent;

    string MyFile => $"bibliotheque-{library.Data.PcId}.json";

    /// <summary>Bibliothèques des autres PC ; un fichier illisible est signalé sans bloquer les autres.</summary>
    public async Task<List<LibraryFile>> FetchAsync(Action<Exception>? log, CancellationToken token)
    {
        var found = new List<LibraryFile>();
        foreach (var name in await cloud.ListAsync(token))
        {
            if (name == MyFile) continue;
            var text = await cloud.ReadAsync(name, token);
            try { found.Add(Library.Parse(text)); }
            catch (Exception e) when (e is JsonException or InvalidDataException) { log?.Invoke(e); }
        }
        return found;
    }

    /// <summary>Rend vrai si la bibliothèque de ce PC a changé. À appeler depuis le fil de l'interface : la fusion s'y fait.</summary>
    public async Task<bool> RunAsync(Action<Exception>? log, CancellationToken token)
    {
        var others = await FetchAsync(log, token);
        var before = library.Content();
        foreach (var other in others) LibraryMerge.Combine(library.Data, other);
        var content = library.Content();
        if (content != _lastSent)
        {
            await cloud.WriteAsync(MyFile, library.ExportText(), token);
            _lastSent = content;
        }
        return content != before;
    }
}
