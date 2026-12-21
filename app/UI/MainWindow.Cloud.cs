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
        if (CloudSettings is { } settings && CloudServices.IsKnown(settings.Service))
            try { _sync = new CloudSync(_library, _cloud = CloudServices.Open(settings.Service, settings.Folder)); }
            catch (ArgumentException e) { App.Log(e); }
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
        // Clé USB rebranchée ou cloud reconnecté : on n'attend pas dix minutes
        var back = CloudProblem is not null && _unsaved && !playing && _cloud is SyncedFolder folder && folder.Reachable();
        if ((_unsaved && !playing && CloudProblem is null) || back || since > TimeSpan.FromMinutes(10)) await SyncAsync();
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
            settings.Folder = (_cloud as SyncedFolder)?.Setting;
            CloudProblem = null;
            _library.Save();
            if (changed) ShowMerged();
        }
        catch (Exception e)
        {
            _unsaved = true;
            CloudProblem = CloudError(e, CloudSettings?.Service ?? "Le cloud");
            if (e is CloudSignInException) Say(CloudProblem);
            if (e is not (System.Net.Http.HttpRequestException or OperationCanceledException or CloudWaitingException)) App.Log(e);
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
        CloudSignInException or CloudWaitingException => e.Message,
        System.Net.Http.HttpRequestException { StatusCode: null } or OperationCanceledException => $"{service} ne répond pas. Vérifie ta connexion Internet.",
        UnauthorizedAccessException => $"PipouGames n’a pas le droit d’écrire dans {service}.",
        _ => $"Sauvegarde impossible pour l’instant : {e.Message}",
    };

    // ---------- Appelé par les écrans de sauvegarde ----------

    /// <param name="folder">Pour « Dossier » : l'endroit choisi.</param>
    public async Task<CloudCandidate> PrepareCloudAsync(string service, string? folder, CancellationToken token)
    {
        var cloud = CloudServices.Open(service, folder is null ? null : SyncedFolder.TargetIn(folder));
        var account = await cloud.AccountAsync(token);
        var others = await new CloudSync(_library, cloud).FetchAsync(App.Log, token);
        return new CloudCandidate(service, account, cloud, Library.Preview(others));
    }

    public async Task AcceptCloudAsync(CloudCandidate candidate)
    {
        if (_syncing is not null) await _syncing;
        _library.Data.Cloud = new CloudSettings { Service = candidate.Service, Account = candidate.Account, Folder = (candidate.Cloud as SyncedFolder)?.Setting, Auto = CloudSettings?.Auto ?? true };
        _sync = new CloudSync(_library, _cloud = candidate.Cloud);
        CloudProblem = null;
        _library.Save();
        await SyncAsync();
        ShowMerged();
    }

    public string? CloudFolder => (_cloud as SyncedFolder)?.Display;

    /// <summary>Conseil pour un dossier choisi : clé à rebrancher, ou disque de Windows peu sûr.</summary>
    public string? CloudNote => _cloud is SyncedFolder { Service: CloudServices.Folder } folder
        ? CloudServices.IsRemovable(folder.Setting) ? "Branche la clé de temps en temps : PipouGames sauvegarde dès qu’il la voit. Débranchée, il attend sans rien perdre."
        : CloudServices.IsSystemDrive(folder.Setting) ? "Ce dossier est sur le même disque que Windows : si le PC tombe en panne, la sauvegarde disparaît avec lui. Une clé USB, un autre disque ou un cloud est plus sûr."
        : null
        : null;

    /// <summary>Déplace la sauvegarde. Rend un message si ce n'est pas possible.</summary>
    public async Task<string?> ChooseCloudFolderAsync()
    {
        if (_cloud is not SyncedFolder drive || CloudSettings is not { } settings) return null;
        try
        {
            var start = drive.Service == CloudServices.Folder ? Path.GetDirectoryName(drive.Setting) : drive.Root();
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Où ranger le dossier PipouGames ?", InitialDirectory = Directory.Exists(start) ? start : null };
            if (dialog.ShowDialog(this) != true) return null;
            if (_syncing is not null) await _syncing;
            await drive.MoveAsync(dialog.FolderName);
            settings.Folder = drive.Setting;
            settings.Account = await drive.AccountAsync(default);
            _library.Save();
            await SyncAsync();
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or CloudSignInException or CloudWaitingException) { return e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return "Déplacement impossible : " + e.Message; }
    }

    public void DisconnectCloud()
    {
        _sync = null;
        _cloud = null;
        CloudProblem = null;
        _library.Data.Cloud = null;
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
        .Where(g => g.Shown && (g.Source is Sources.Steam or Sources.Gog || _images.Find(g, ImageKind.Cover) is not null))
        .OrderByDescending(g => g.Installed).ThenByDescending(g => g.TotalMinutes).Take(9).Select(ViewOf).ToList();

    public string Totals()
    {
        var games = _library.Data.Games.Where(g => g.Shown).ToList();
        var done = games.Count(g => g.Done);
        return $"{games.Count} {(games.Count > 1 ? "jeux" : "jeu")}, {games.Sum(g => (long)g.TotalMinutes) / 60:N0} h de jeu, {done} {(done > 1 ? "terminés" : "terminé")}";
    }

    public string PcNames() => string.Join(", ", _library.Data.Peers.Select(p => p.PcName ?? "Autre PC").Prepend($"{_library.Data.PcName} (celui-ci)"));
}
