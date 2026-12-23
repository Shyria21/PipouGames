using System.Windows;
using PipouGames.Core;
using PipouGames.UI;

namespace PipouGames;

public partial class App : Application
{
    static string _folder = "";
    Mutex? _single;
    EventWaitHandle? _show;
    System.Windows.Forms.NotifyIcon? _tray;
    MainWindow? _window;
    Updater? _updater;
    string[] _args = Array.Empty<string>();
    Installation _installation = new();
    bool _canInstall;
    const string AfterUpdate = "--apres-maj", AfterInstall = "--apres-installation";

    static string? ValueOf(string[] args, string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Design.Apply(null);

        // --donnees <dossier> : utiliser une autre bibliothèque (pour les essais)
        var i = Array.IndexOf(e.Args, "--donnees");
        _folder = i >= 0 && i + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[i + 1])
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PipouGames");

        // --installation-test <dossier> : installer dans un dossier ordinaire (pour les essais)
        var trial = ValueOf(e.Args, "--installation-test");
        _installation = new Installation(trial) { Logo = ReadLogo() };
        _canInstall = i < 0 || trial is not null;
        if (e.Args.FirstOrDefault(a => a is Installation.AdminInstall or Installation.AdminUpdate or Installation.AdminRemove or Installation.AdminLinks) is { } mode)
        {
            Shutdown(RunAsAdmin(mode, e.Args));
            return;
        }

        // Une seule fenêtre à la fois : un second lancement rappelle la première
        var key = "PipouGames-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_folder.ToLowerInvariant())))[..16];
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-ouvrir");
        var close = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-fermer");
        // Les essais (--donnees) ne touchent jamais au démarrage de Windows
        var startup = i < 0 ? new WindowsStartup(Environment.ProcessPath!) : new WindowsStartup(Environment.ProcessPath!, @"Software\PipouGames-essai");
        if (e.Args.Contains(Installation.Remove))
        {
            Uninstall(key, close, startup, e.Args);
            Shutdown();
            return;
        }
        // Le fichier téléchargé est rouvert alors que PipouGames est déjà installé : on ouvre celui qui est installé
        var installedHere = _installation.Contains(Environment.ProcessPath!);
        if (_canInstall && !installedHere && _installation.Installed is { } present && present >= ThisVersion)
        {
            StartInstalled(e.Args);
            Shutdown();
            return;
        }
        _single = new Mutex(true, key, out var first);
        if (!first && (e.Args.Contains(AfterUpdate) || e.Args.Contains(AfterInstall)))
        {
            // L'ancienne version finit de se fermer
            try { first = _single.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            if (!e.Args.Contains(WindowsStartup.Quiet)) _show.Set();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            MessageBox.Show("Un problème est survenu : " + args.Exception.Message, "PipouGames", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        Library library;
        try { library = new Library(_folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Impossible d'ouvrir le dossier de PipouGames :\n" + error.Message, "PipouGames", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        Design.Apply(library.Data.Design);

        // --maj-test <adresse> : faux GitHub sur ce PC (pour les essais)
        var t = Array.IndexOf(e.Args, "--maj-test");
        _args = e.Args.Where(a => a is not (AfterUpdate or AfterInstall or WindowsStartup.Quiet)).ToArray();
        _updater = Updater.ForThisProgram(t >= 0 && t + 1 < e.Args.Length ? e.Args[t + 1] : null, installedHere ? Path.Combine(_folder, "maj") : null);

        // --onedrive-test <dossier> : faux OneDrive sur ce PC (pour les essais)
        var o = Array.IndexOf(e.Args, "--onedrive-test");
        if (o >= 0 && o + 1 < e.Args.Length) CloudServices.TestOneDrive = e.Args[o + 1];

        if (CanInstall && !library.Data.StayPortable && !e.Args.Contains(WindowsStartup.Quiet))
        {
            if (OfferInstall()) return;
            library.Data.StayPortable = true; // enregistré avec la bibliothèque ; Réglages permet de changer d'avis
        }

        try { startup.Repair(library.Data.QuietStart); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log(error); }

        _window = new MainWindow(library, _updater) { Startup = startup };
        if (!installedHere) _window.ContentRendered += (_, _) => _updater.Clean();
        else if (e.Args.Contains(AfterUpdate) || e.Args.Contains(AfterInstall)) _updater.Clean();
        if (e.Args.Contains(AfterInstall)) _window.Say("PipouGames est installé, avec un raccourci sur le bureau");
        if (e.Args.Contains(AfterUpdate)) _window.Say($"PipouGames est passé en version {_updater.Current}");
        if (o >= 0) _window.UseForTests(e.Args.Contains("--ouvrir-sauvegarde"));
        _window.HiddenToTray += OnHiddenToTray;
        CreateTray();
        if (_canInstall && installedHere) RefreshLinks(e.Args.Contains(AfterUpdate));
        if (!e.Args.Contains(WindowsStartup.Quiet) || library.IsNew) _window.Show();
        _window.Begin();

        new Thread(() =>
        {
            while (WaitHandle.WaitAny(new WaitHandle[] { _show, close }) == 0) Dispatcher.BeginInvoke(OpenWindow);
            Dispatcher.BeginInvoke(Quit); // désinstallation demandée
        }) { IsBackground = true }.Start();
    }

    // ---------- Installation ----------

    static Version ThisVersion
    {
        get
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version!;
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    static byte[] ReadLogo()
    {
        using var stream = GetResourceStream(new Uri("pack://application:,,,/Assets/pipou.ico")).Stream;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Remet le bon logo sur les raccourcis, sans ralentir l'ouverture.</summary>
    void RefreshLinks(bool updated)
    {
        var worker = new Thread(() =>
        {
            try { if (_installation.RefreshOwnLinks(_folder) || updated) Installation.RedrawIcons(); }
            catch (Exception error) { Log(error); } // un logo pas à jour ne doit jamais gêner le reste
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    /// <summary>Vrai si PipouGames tourne depuis un autre dossier que celui de l'installation.</summary>
    public bool CanInstall => _canInstall && !_installation.Contains(Environment.ProcessPath!);

    /// <summary>Propose l'installation. Si elle est faite, ouvre le programme installé et ferme celui-ci.</summary>
    public bool OfferInstall(Window? owner = null)
    {
        var dialog = new InstallWindow(() => ElevateAsync(Installation.AdminInstall), _installation.Installed is not null);
        if (owner is not null) (dialog.Owner, dialog.WindowStartupLocation) = (owner, WindowStartupLocation.CenterOwner);
        if (dialog.ShowDialog() != true) return false;
        _window?.SaveNow();
        _updater?.Clean();
        StartInstalled(_args.Append(AfterInstall));
        Quit();
        return true;
    }

    void StartInstalled(IEnumerable<string> args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(_installation.Program) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        System.Diagnostics.Process.Start(start)?.Dispose();
    }

    /// <summary>Relance ce programme avec les droits d'administrateur, juste pour une étape. Windows demande l'accord de l'utilisateur.</summary>
    async Task ElevateAsync(string mode, string? value = null)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = !_installation.IsTest };
        if (!_installation.IsTest) start.Verb = "runas";
        else foreach (var arg in Environment.GetCommandLineArgs().Skip(1).Where(a => a is not (AfterUpdate or AfterInstall or Installation.Remove))) start.ArgumentList.Add(arg);
        start.ArgumentList.Add(mode);
        if (value is not null) start.ArgumentList.Add(value);
        var code = await Task.Run(() =>
        {
            using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Windows n’a pas ouvert l’installation");
            process.WaitForExit();
            return process.ExitCode;
        });
        if (code != 0) throw new InvalidOperationException("l’étape avec les droits d’administrateur a échoué. Vérifie ta connexion Internet, puis réessaie.");
    }

    /// <summary>L'étape faite avec les droits d'administrateur. Rend 0 si tout va bien.</summary>
    int RunAsAdmin(string mode, string[] args)
    {
        try
        {
            if (mode == Installation.AdminInstall) _installation.Install(Environment.ProcessPath!, ThisVersion);
            else if (mode == Installation.AdminRemove) _installation.Uninstall();
            else if (mode == Installation.AdminLinks) _installation.RefreshSharedLinks();
            else
            {
                // Le fichier vient d'un dossier modifiable par n'importe quel programme : il est recopié dans Program Files,
                // puis comparé à l'empreinte redemandée à GitHub. S'il ne correspond pas, il est téléchargé à nouveau.
                var updater = Updater.ForThisProgram(_installation.IsTest ? ValueOf(args, "--maj-test") : null);
                if (!_installation.Contains(Environment.ProcessPath!)) return 2;
                if (ValueOf(args, mode) is { } staged && File.Exists(staged)) Installation.CopyContent(staged, updater.Staged);
                if (Task.Run(updater.CheckAsync).GetAwaiter().GetResult() != UpdateState.Ready) return 2;
                updater.Install();
                _installation.Register(updater.Ready!);
                Installation.DeleteSoon(updater.Old);
                try
                {
                    // Le nouveau programme, déjà vérifié, met son propre logo sur les raccourcis communs
                    var start = new System.Diagnostics.ProcessStartInfo(_installation.Program) { UseShellExecute = false };
                    if (ValueOf(args, "--installation-test") is { } trial) { start.ArgumentList.Add("--installation-test"); start.ArgumentList.Add(trial); }
                    start.ArgumentList.Add(Installation.AdminLinks);
                    using var links = System.Diagnostics.Process.Start(start);
                    links?.WaitForExit(20000);
                }
                catch (Exception error) { Log(error); }
            }
            return 0;
        }
        catch (Exception error)
        {
            Log(error);
            return 1;
        }
    }

    /// <summary>Demandé depuis les applications de Windows.</summary>
    void Uninstall(string key, EventWaitHandle close, WindowsStartup startup, string[] args)
    {
        if (!_installation.Contains(Environment.ProcessPath!)) return;
        if (MessageBox.Show("Désinstaller PipouGames ?\n\nTa bibliothèque et tes heures restent sur ce PC : tu les retrouveras si tu le réinstalles.", "PipouGames", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            using var running = new Mutex(false, key);
            var free = false;
            try { free = running.WaitOne(0); }
            catch (AbandonedMutexException) { free = true; }
            if (!free)
            {
                close.Set();
                try { free = running.WaitOne(TimeSpan.FromSeconds(15)); }
                catch (AbandonedMutexException) { free = true; }
            }
            if (!free) throw new InvalidOperationException("PipouGames est encore ouvert. Ferme-le, puis réessaie.");
            Task.Run(() => ElevateAsync(Installation.AdminRemove)).GetAwaiter().GetResult();
            startup.Set(false, true);
            running.ReleaseMutex();
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { } // refusé dans la fenêtre de Windows
        catch (Exception error)
        {
            Log(error);
            MessageBox.Show("Désinstallation impossible : " + error.Message, "PipouGames", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void CreateTray()
    {
        using var stream = GetResourceStream(new Uri("pack://application:,,,/Assets/pipou.ico")).Stream;
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Ouvrir PipouGames", null, (_, _) => OpenWindow());
        menu.Items.Add("Quitter", null, (_, _) => Quit());
        _tray = new System.Windows.Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize), Text = "PipouGames", Visible = true, ContextMenuStrip = menu };
        _tray.MouseClick += (_, a) => { if (a.Button == System.Windows.Forms.MouseButtons.Left) OpenWindow(); };
    }

    void OnHiddenToTray(bool firstTime)
    {
        if (firstTime) _tray?.ShowBalloonTip(8000, "PipouGames reste ouvert", "Il continue à compter ton temps de jeu. Pour le fermer vraiment : clic droit sur son icône, puis Quitter.", System.Windows.Forms.ToolTipIcon.Info);
    }

    void OpenWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void Quit()
    {
        if (_window is not null)
        {
            _window.Quitting = true;
            _window.SaveNow();
        }
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Shutdown();
    }

    /// <summary>Installe la mise à jour et rouvre PipouGames. En cas d'échec, la version actuelle reste en place.</summary>
    public async Task RestartUpdatedAsync()
    {
        _window?.SaveNow();
        if (_installation.Contains(Environment.ProcessPath!))
        {
            await ElevateAsync(Installation.AdminUpdate, _updater!.Staged);
            _updater.Start(_args.Append(AfterUpdate));
            Quit();
            return;
        }
        _updater!.Install();
        try { _updater.Start(_args.Append(AfterUpdate)); }
        catch
        {
            _updater.Undo();
            throw;
        }
        Quit();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _window?.SaveNow();
        base.OnSessionEnding(e);
    }

    public static void Log(Exception e)
    {
        try { File.AppendAllText(Path.Combine(_folder, "erreurs.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e}\n\n"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
