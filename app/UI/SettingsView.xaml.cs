using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PipouGames.UI;

/// <summary>Réglages de ce PC : démarrage, fermeture, copie de la bibliothèque et jeux retirés.</summary>
public partial class SettingsView : UserControl
{
    MainWindow _host = null!;
    bool _filling = true; // on remplit l'écran : ce n'est pas un choix de l'utilisateur

    public SettingsView() => InitializeComponent();

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(MainWindow host)
    {
        _host = host;
        Note("");
        _filling = true;
        DesignText.Text = Design.Current.Name;
        QuietSwitch.IsChecked = host.QuietStart;
        (StayChoice.IsChecked, QuitChoice.IsChecked) = (!host.CloseQuits, host.CloseQuits);
        Visibility = Visibility.Visible;
        Refresh();
        Dispatcher.BeginInvoke(() => CloseButton.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    void Refresh()
    {
        var on = false;
        try { on = _host.Startup.IsOn; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { App.Log(e); }
        _filling = true;
        StartSwitch.IsChecked = on;
        _filling = false;
        QuietRow.IsEnabled = on;
        QuietRow.Opacity = on ? 1 : 0.45;
        InstallPanel.Visibility = ((App)Application.Current).CanInstall ? Visibility.Visible : Visibility.Collapsed;
        var hidden = _host.HiddenGames().Count;
        HiddenText.Text = hidden > 1 ? $"{hidden} jeux cachés de ta bibliothèque" : "1 jeu caché de ta bibliothèque";
        HiddenRow.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        ImportRow.BorderThickness = new Thickness(0, 0, 0, hidden > 0 ? 1 : 0);
    }

    public void Note(string text)
    {
        NoteText.Text = text;
        NoteText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnStart(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        Note("");
        try { _host.SetStartup(StartSwitch.IsChecked == true, QuietSwitch.IsChecked == true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            App.Log(error);
            Note("Windows refuse ce réglage : " + error.Message);
        }
        Refresh();
    }

    void OnCloseChoice(object sender, RoutedEventArgs e) 
    {
        if (!_filling) _host.SetCloseQuits(QuitChoice.IsChecked == true);
    }

    void OnInstall(object sender, RoutedEventArgs e) => ((App)Application.Current).OfferInstall(_host);
    void OnDesign(object sender, RoutedEventArgs e)
    {
        Visibility = Visibility.Collapsed;
        _host.ChooseDesign();
    }

    void OnExport(object sender, RoutedEventArgs e) => _host.Export();

    async void OnImport(object sender, RoutedEventArgs e)
    {
        await _host.ImportAsync();
        Refresh();
    }

    void OnRestore(object sender, RoutedEventArgs e)
    {
        _host.RestoreHidden();
        Refresh();
        CloseButton.Focus();
    }

    void OnClose(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Visibility = Visibility.Collapsed;
    }
}
