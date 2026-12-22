using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace PipouGames.Core;

public enum UpdateState { Disabled, UpToDate, Ready }

/// <summary>
/// Mises à jour par GitHub : lit la dernière version publiée, télécharge PipouGames.exe à côté du programme,
/// le vérifie, puis prend sa place quand l'utilisateur le demande. Rien d'autre que la demande n'est envoyé.
/// </summary>
public sealed class Updater
{
    const string AssetName = "PipouGames.exe";

    readonly HttpClient _http;
    readonly string _latestUrl, _downloadPrefix;
    readonly string _program;
    readonly bool _enabled;

    public Version Current { get; }
    public Version? Ready { get; private set; }

    readonly string? _staging;

    /// <summary>Nouvelle version téléchargée : à côté du programme, ou dans un dossier de l'utilisateur quand le programme est dans Program Files.</summary>
    public string Staged => _staging is null ? Path.ChangeExtension(_program, ".maj.exe") : Path.Combine(_staging, "PipouGames.maj.exe");
    public string Old => Path.ChangeExtension(_program, ".ancien.exe");

    /// <param name="repository">« compte/depot » sur GitHub ; vide = pas de mises à jour.</param>
    /// <param name="testServer">Faux GitHub pour les essais, accepté seulement sur ce PC.</param>
    /// <param name="staging">Dossier où télécharger, si celui du programme est réservé à l'administrateur.</param>
    public Updater(string repository, Version current, string program, string? testServer = null, HttpMessageHandler? handler = null, string? staging = null)
    {
        _staging = staging;
        _program = program;
        Current = Normalize(current);
        var local = testServer is not null && Uri.TryCreate(testServer, UriKind.Absolute, out var uri) && uri.IsLoopback;
        if (local && repository.Length == 0) repository = "essai/PipouGames";
        _enabled = repository.Length > 0;
        _latestUrl = (local ? testServer!.TrimEnd('/') : "https://api.github.com") + $"/repos/{repository}/releases/latest";
        _downloadPrefix = (local ? testServer!.TrimEnd('/') : "https://github.com") + $"/{repository}/releases/download/";
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan; // les délais sont fixés demande par demande
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PipouGames");
    }

    public static Updater ForThisProgram(string? testServer, string? staging = null)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var repository = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "DepotMaj")?.Value ?? "";
        return new Updater(repository, assembly.GetName().Version ?? new Version(0, 0, 0), Environment.ProcessPath!, testServer, staging: staging);
    }

    /// <summary>Cherche une version plus récente et la télécharge. Lève une exception si GitHub ou le fichier pose problème.</summary>
    public async Task<UpdateState> CheckAsync()
    {
        if (!_enabled) return UpdateState.Disabled;

        string json;
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        using (var answer = await _http.GetAsync(_latestUrl, limit.Token))
        {
            if (answer.StatusCode == HttpStatusCode.NotFound) return UpdateState.UpToDate; // rien de publié
            answer.EnsureSuccessStatusCode();
            json = await answer.Content.ReadAsStringAsync(limit.Token);
        }

        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var parsed))
            throw new InvalidDataException("Numéro de version illisible sur GitHub");
        var version = Normalize(parsed);
        if (version <= Current) return UpdateState.UpToDate;
        if (Ready == version) return UpdateState.Ready;

        var asset = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == AssetName);
        if (asset.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException($"{AssetName} manque dans la version {version}");
        var url = asset.GetProperty("browser_download_url").GetString() ?? "";
        if (!url.StartsWith(_downloadPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Adresse de téléchargement inattendue");
        var size = asset.GetProperty("size").GetInt64();
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Empreinte du fichier absente");
        var hash = digest["sha256:".Length..];

        if (!await MatchesAsync(Staged, size, hash))
        {
            await DownloadAsync(url, size);
            if (!await MatchesAsync(Staged, size, hash))
            {
                File.Delete(Staged);
                throw new InvalidDataException("Le fichier téléchargé est abîmé");
            }
        }
        Ready = version;
        return UpdateState.Ready;
    }

    async Task DownloadAsync(string url, long size)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var answer = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        answer.EnsureSuccessStatusCode();
        await using var source = await answer.Content.ReadAsStreamAsync(limit.Token);
        if (_staging is not null) Directory.CreateDirectory(_staging);
        await using var target = new FileStream(Staged, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, limit.Token)) > 0)
        {
            if ((total += read) > size) break; // plus gros qu'annoncé : la vérification le refusera
            await target.WriteAsync(buffer.AsMemory(0, read), limit.Token);
        }
    }

    static async Task<bool> MatchesAsync(string file, long size, string hash)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != size) return false;
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Met la nouvelle version à la place du programme. Windows permet de renommer un programme ouvert, pas de l'écraser.</summary>
    public void Install()
    {
        if (Ready is null) throw new InvalidOperationException("Aucune mise à jour prête");
        File.Delete(Old);
        File.Move(_program, Old);
        try { File.Move(Staged, _program); }
        catch
        {
            File.Move(Old, _program);
            throw;
        }
    }

    /// <summary>Remet l'ancienne version si la nouvelle n'a pas pu être ouverte.</summary>
    public void Undo()
    {
        File.Move(_program, Staged, true);
        File.Move(Old, _program);
    }

    /// <summary>Efface l'ancienne version une fois la nouvelle bien ouverte.</summary>
    public void Clean()
    {
        try
        {
            if (_staging is null) File.Delete(Old); // dans Program Files, l'administrateur s'en est chargé
            else if (Directory.Exists(_staging)) File.Delete(Staged);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // encore en train de se fermer : au prochain démarrage
    }

    public void Start(IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(_program) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        Process.Start(start)?.Dispose();
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
