using System.ComponentModel;
using System.Windows;

namespace PipouGames.UI;

/// <summary>Propose d'installer le programme téléchargé. DialogResult vrai : l'installation est faite.</summary>
public partial class InstallWindow : Window
{
    readonly Func<Task> _install;
    readonly string _label;
    bool _working;

    public InstallWindow(Func<Task> install, bool replace)
    {
        InitializeComponent();
        _install = install;
        // L'icône contient plusieurs tailles : on prend la plus grande
        Logo.Source = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/pipou.ico"),
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth);
        SourceInitialized += (_, _) => MainWindow.DarkTitle(this);
        Heading.Text = replace ? "Mettre à jour PipouGames" : "Installer PipouGames";
        Title = Heading.Text;
        InstallButton.Content = _label = replace ? "Mettre à jour" : "Installer";
        Closing += (_, e) => e.Cancel = _working;
    }

    async void OnInstall(object sender, RoutedEventArgs e)
    {
        _working = true;
        InstallButton.IsEnabled = LaterButton.IsEnabled = false;
        InstallButton.Content = "Installation…";
        ErrorText.Visibility = Visibility.Collapsed;
        string? problem = null;
        try { await _install(); }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { problem = "L’autorisation a été refusée : rien n’a été installé."; }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            App.Log(error);
            problem = "Installation impossible : " + error.Message;
        }
        _working = false;
        if (problem is null)
        {
            DialogResult = true;
            return;
        }
        ErrorText.Text = problem;
        ErrorText.Visibility = Visibility.Visible;
        InstallButton.IsEnabled = LaterButton.IsEnabled = true;
        InstallButton.Content = _label;
    }
}
