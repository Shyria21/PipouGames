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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // --donnees <dossier> : utiliser une autre bibliothèque (pour les essais)
        var i = Array.IndexOf(e.Args, "--donnees");
        _folder = i >= 0 && i + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[i + 1])
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PipouGames");

        // Une seule fenêtre à la fois : un second lancement rappelle la première
        var key = "PipouGames-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_folder.ToLowerInvariant())))[..16];
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-ouvrir");
        _single = new Mutex(true, key, out var first);
        if (!first && e.Args.Contains("--apres-maj"))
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

        // --maj-test <adresse> : faux GitHub sur ce PC (pour les essais)
        var t = Array.IndexOf(e.Args, "--maj-test");
        _args = e.Args.Where(a => a != "--apres-maj" && a != WindowsStartup.Quiet).ToArray();
        _updater = Updater.ForThisProgram(t >= 0 && t + 1 < e.Args.Length ? e.Args[t + 1] : null);

        // --onedrive-test <dossier> : faux OneDrive sur ce PC (pour les essais)
        var o = Array.IndexOf(e.Args, "--onedrive-test");
        if (o >= 0 && o + 1 < e.Args.Length) CloudServices.TestOneDrive = e.Args[o + 1];

        // Les essais (--donnees) ne touchent jamais au démarrage de Windows
        var startup = i < 0 ? new WindowsStartup(Environment.ProcessPath!) : new WindowsStartup(Environment.ProcessPath!, @"Software\PipouGames-essai");
        try { startup.Repair(library.Data.QuietStart); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log(error); }

        _window = new MainWindow(library, _updater) { Startup = startup };
        _window.ContentRendered += (_, _) => _updater.Clean();
        if (e.Args.Contains("--apres-maj")) _window.Say($"PipouGames est passé en version {_updater.Current}");
        if (o >= 0) _window.UseForTests(e.Args.Contains("--ouvrir-sauvegarde"));
        _window.HiddenToTray += OnHiddenToTray;
        CreateTray();
        if (!e.Args.Contains(WindowsStartup.Quiet) || library.IsNew) _window.Show();
        _window.Begin();

        new Thread(() =>
        {
            while (_show.WaitOne()) Dispatcher.BeginInvoke(OpenWindow);
        }) { IsBackground = true }.Start();
    }

    void CreateTray()
    {
        using var stream = GetResourceStream(new Uri("pack://application:,,,/Assets/pipou.ico")).Stream;
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Ouvrir PipouGames", null, (_, _) => OpenWindow());
        menu.Items.Add("Quitter", null, (_, _) => Quit());
        _tray = new System.Windows.Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream), Text = "PipouGames", Visible = true, ContextMenuStrip = menu };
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
    public void RestartUpdated()
    {
        _window?.SaveNow();
        _updater!.Install();
        try { _updater.Start(_args.Append("--apres-maj")); }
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
