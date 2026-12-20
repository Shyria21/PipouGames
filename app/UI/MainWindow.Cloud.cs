using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Cloud choisi mais pas encore accepté. Found : bibliothèque déjà présente, venue d'autres PC.</summary>
public sealed record CloudCandidate(string Service, string? Account, ICloud Cloud, LibraryFile? Found);

public partial class MainWindow
{
    readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    TokenStore _tokens = null!;
    CloudSync? _sync;
    ICloud? _cloud;
    Task? _syncing;
    bool _unsaved;
    DateTime _lastTry = DateTime.MinValue;
    bool _openCloud;

    /// <summary>Essais automatiques : sans prendre le clavier, et directement sur les écrans de sauvegarde.</summary>
    public void UseForTests(bool openCloud) => (ShowActivated, _openCloud) = (false, openCloud);

    public CloudSettings? CloudSettings => _library.Data.Cloud;
    public string? CloudProblem { get; private set; }

    void StartCloud()
    {
        _tokens = new TokenStore(_library.Folder);
        if (CloudSettings is { } settings && CloudServices.Available().Contains(settings.Service)) _sync = new CloudSync(_library, _cloud = CloudServices.Open(settings.Service, _tokens, settings.Folder));
        _syncTimer.Tick += async (_, _) => await AutoSyncAsync();
        _syncTimer.Start();
        Loaded += async (_, _) =>
        {
            if (_library.IsNew) CloudPanel.Open(this, welcome: true);
            else if (_openCloud) CloudPanel.Open(this, welcome: false);
            else await AutoSyncAsync();
        };
    }

    /// <summary>Envoie les changements quand on ne joue pas, et relit les autres PC toutes les dix minutes.</summary>
    async Task AutoSyncAsync()
    {
        if (_sync is null || CloudSettings?.Auto != true || _syncing is not null) return;
        var playing = _views.Values.Any(v => v.Running);
        var since = DateTime.Now - _lastTry;
        if ((_unsaved && !playing && CloudProblem is null) || since > TimeSpan.FromMinutes(10)) await SyncAsync();
    }

    public Task SyncAsync() => _syncing ?? (_syncing = RunSyncAsync());

    async Task RunSyncAsync()
    {
        await Task.Yield();
        try
        {
            if (_sync is not { } sync || CloudSettings is not { } settings) return;
            _lastTry = DateTime.Now;
            _unsaved = false;
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var changed = await sync.RunAsync(App.Log, limit.Token);
            if (sync != _sync) return; // cloud changé entre-temps
            settings.LastSync = DateTime.UtcNow;
            settings.Folder = (_cloud as OneDriveFolder)?.Relative;
            CloudProblem = null;
            _library.Save();
            if (changed) ShowMerged();
        }
        catch (Exception e)
        {
            _unsaved = true;
            CloudProblem = CloudError(e, CloudSettings?.Service ?? "Le cloud");
            if (e is CloudSignInException) Say(CloudProblem);
            if (e is not (System.Net.Http.HttpRequestException or OperationCanceledException)) App.Log(e);
        }
        finally
        {
            _syncing = null;
            CloudPanel.RefreshIfConnected();
        }
    }

    void ShowMerged()
    {
        foreach (var view in _views.Values) view.Refresh();
        Rebuild();
    }

    public static string CloudError(Exception e, string service) => e switch
    {
        CloudSignInException => e.Message,
        System.Net.Http.HttpRequestException { StatusCode: null } or OperationCanceledException => $"{service} ne répond pas. Vérifie ta connexion Internet.",
        UnauthorizedAccessException => $"PipouGames n’a pas le droit d’écrire dans {service}.",
        _ => $"Sauvegarde impossible pour l’instant : {e.Message}",
    };

    // ---------- Appelé par les écrans de sauvegarde ----------

    public async Task<CloudCandidate> PrepareCloudAsync(string service, Action<string> openPage, CancellationToken token)
    {
        if (service != CloudServices.OneDrive) await CloudServices.SignInFor(service, _tokens).RunAsync(openPage, token);
        var cloud = CloudServices.Open(service, _tokens);
        var account = await cloud.AccountAsync(token);
        var others = await new CloudSync(_library, cloud).FetchAsync(App.Log, token);
        return new CloudCandidate(service, account, cloud, Library.Preview(others));
    }

    public async Task AcceptCloudAsync(CloudCandidate candidate)
    {
        if (_syncing is not null) await _syncing;
        _tokens.KeepOnly(candidate.Service);
        _library.Data.Cloud = new CloudSettings { Service = candidate.Service, Account = candidate.Account, Auto = CloudSettings?.Auto ?? true };
        _sync = new CloudSync(_library, _cloud = candidate.Cloud);
        CloudProblem = null;
        _library.Save();
        await SyncAsync();
        ShowMerged();
    }

    public string? CloudFolder => _cloud is OneDriveFolder drive ? @"OneDrive\" + drive.Relative : null;

    /// <summary>Déplace la sauvegarde. Rend un message si ce n'est pas possible.</summary>
    public async Task<string?> ChooseCloudFolderAsync()
    {
        if (_cloud is not OneDriveFolder drive || CloudSettings is not { } settings) return null;
        try
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Où ranger le dossier PipouGames ?", InitialDirectory = OneDriveFolder.Root() };
            if (dialog.ShowDialog(this) != true) return null;
            if (_syncing is not null) await _syncing;
            await drive.MoveAsync(dialog.FolderName);
            settings.Folder = drive.Relative;
            _library.Save();
            await SyncAsync();
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or CloudSignInException) { return e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return "Déplacement impossible : " + e.Message; }
    }

    public void DropCandidate(CloudCandidate candidate) => _tokens.KeepOnly(CloudSettings?.Service);

    public void DisconnectCloud()
    {
        _sync = null;
        _cloud = null;
        CloudProblem = null;
        _library.Data.Cloud = null;
        _tokens.KeepOnly(null);
        TrySave();
    }

    public void SetAutoSync(bool on)
    {
        if (CloudSettings is not { } settings) return;
        settings.Auto = on;
        TrySave();
    }

    public void CloudClosed()
    {
        if (!_library.IsNew) return;
        TrySave(); // le choix est fait : on ne repose plus la question
    }

    public void OpenPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception e) { App.Log(e); }
    }

    public List<GameView> ViewsForWall() => _library.Data.Games
        .Where(g => !g.Hidden && (g.Source is Sources.Steam or Sources.Gog || _images.Find(g, ImageKind.Cover) is not null))
        .OrderByDescending(g => g.Installed).ThenByDescending(g => g.TotalMinutes).Take(9).Select(ViewOf).ToList();

    public string Totals()
    {
        var games = _library.Data.Games.Where(g => !g.Hidden).ToList();
        var done = games.Count(g => g.Done);
        return $"{games.Count} {(games.Count > 1 ? "jeux" : "jeu")}, {games.Sum(g => (long)g.TotalMinutes) / 60:N0} h de jeu, {done} {(done > 1 ? "terminés" : "terminé")}";
    }

    public string PcNames() => string.Join(", ", _library.Data.Peers.Select(p => p.PcName ?? "Autre PC").Prepend($"{_library.Data.PcName} (celui-ci)"));
}
