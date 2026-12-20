using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Écrans de la sauvegarde : choix du cloud, connexion, bibliothèque retrouvée, réglages.</summary>
public partial class CloudView : UserControl
{
    MainWindow _host = null!;
    bool _welcome;
    CancellationTokenSource? _work;
    CloudCandidate? _candidate;
    Action? _primary, _secondary;

    public CloudView() => InitializeComponent();

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(MainWindow host, bool welcome)
    {
        _host = host;
        _welcome = welcome;
        Shade.Background = welcome ? Brushes.Black : new SolidColorBrush(Color.FromArgb(0xC2, 0, 0, 0));
        Card.Background = welcome ? null : new SolidColorBrush(Color.FromRgb(0x0D, 0x0D, 0x0D));
        Card.BorderBrush = (Brush)FindResource("Line");
        Card.BorderThickness = new Thickness(welcome ? 0 : 1);
        Card.CornerRadius = new CornerRadius(22);
        Card.Padding = welcome ? new Thickness(0) : new Thickness(40, 32, 40, 36);
        Card.Width = welcome ? 540 : 800;
        Card.HorizontalAlignment = welcome ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Card.Margin = welcome ? new Thickness(80, 90, 40, 40) : new Thickness(30);
        Title.FontSize = welcome ? 38 : 26;
        Brand.Visibility = Show(welcome);
        CloseButton.Visibility = Show(!welcome);
        Visibility = Visibility.Visible;
        ShowWall();
        if (_host.CloudSettings is null) Choose(); else Connected();
    }

    void Close()
    {
        _work?.Cancel();
        Visibility = Visibility.Collapsed;
        _host.CloudClosed();
    }

    static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    void Layout(string title, string intro, string detail = "", bool who = false, bool choices = false, bool facts = false, bool connected = false, string error = "")
    {
        Title.Text = title;
        Intro.Text = intro;
        Intro.Visibility = Show(intro.Length > 0);
        Detail.Text = detail;
        Detail.Visibility = Show(detail.Length > 0);
        WhoPanel.Visibility = Show(who);
        ChoicePanel.Visibility = Show(choices);
        FactsPanel.Visibility = Show(facts);
        ConnectedPanel.Visibility = Show(connected);
        SetError(error);
        Buttons(null, null, null, null);
    }

    void SetError(string error)
    {
        ErrorText.Text = error;
        ErrorText.Visibility = Show(error.Length > 0);
    }

    void Buttons(string? primary, Action? onPrimary, string? secondary, Action? onSecondary)
    {
        (_primary, _secondary) = (onPrimary, onSecondary);
        Primary.Content = primary;
        Secondary.Content = secondary;
        Primary.Visibility = Show(primary is not null);
        Secondary.Visibility = Show(secondary is not null);
        Actions.Visibility = Show(primary is not null || secondary is not null);
        Dispatcher.BeginInvoke(() =>
        {
            UIElement? first = primary is not null ? Primary : ChoicePanel.IsVisible ? ChoicePanel.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled) : CloseButton.IsVisible ? CloseButton : Secondary;
            if (IsOpen) first?.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    // ---------- 1. Choisir ----------

    void Choose(string error = "")
    {
        var current = _host.CloudSettings?.Service;
        ChoicePanel.Children.Clear();
        foreach (var service in CloudServices.Available())
        {
            var row = new DockPanel();
            row.Children.Add(new Image { Source = IconOf(service), Width = 40, Height = 40, Margin = new Thickness(0, 0, 18, 0) });
            var note = new TextBlock { Text = service == current ? "Utilisé en ce moment" : service == CloudServices.OneDrive ? "Compte Microsoft" : service == CloudServices.Google ? "Compte Google" : "Compte Dropbox", Foreground = (Brush)FindResource("Soft"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(note, Dock.Right);
            row.Children.Add(note);
            row.Children.Add(new TextBlock { Text = service, FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = row, Style = (Style)FindResource("Choice"), IsEnabled = service != current };
            System.Windows.Automation.AutomationProperties.SetName(button, service);
            button.Click += (_, _) => Connect(service);
            ChoicePanel.Children.Add(button);
        }

        if (_welcome)
        {
            Layout("Retrouve ta bibliothèque", "Connecte-toi au cloud où elle est sauvegardée. Si c’est ta première fois, choisis celui que tu utilises déjà.",
                "Tu pourras aussi te connecter plus tard, depuis le menu ••• en haut.", choices: true, error: error);
            Buttons(null, null, "Continuer sans compte", Close);
        }
        else if (current is not null)
        {
            Layout("Changer de cloud", "", $"Ta bibliothèque sera copiée dans le nouveau cloud. L’ancienne sauvegarde reste dans {current}, mais ne sera plus mise à jour.", choices: true, error: error);
            Buttons(null, null, "Retour", Connected);
        }
        else
        {
            Layout("Sauvegarde", "Choisis où garder une copie de ta bibliothèque : tes jeux, tes heures et tes « Terminé ». Tu la retrouveras si tu changes de PC.", choices: true, error: error);
        }
    }

    // ---------- 2. Se connecter ----------

    async void Connect(string service)
    {
        _work?.Cancel();
        var work = _work = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Who(service, "");
        var page = "";
        if (service == CloudServices.OneDrive) Layout("Un instant…", "PipouGames regarde dans ton OneDrive si ta bibliothèque y est déjà.", who: true);
        else
        {
            Layout("Termine dans ton navigateur", $"La page de connexion de {(service == CloudServices.Google ? "Google" : "Dropbox")} vient de s’ouvrir. Connecte-toi, puis reviens ici : la suite se fait toute seule.",
                "PipouGames ne voit jamais ton mot de passe et n’a accès qu’à son propre dossier.", who: true);
            Buttons("Rouvrir la page", () => { if (page.Length > 0) _host.OpenPage(page); }, "Annuler", () => { work.Cancel(); Choose(); });
        }
        try
        {
            var candidate = await _host.PrepareCloudAsync(service, url => { page = url; _host.OpenPage(url); }, work.Token);
            if (work.IsCancellationRequested || !IsOpen) return;
            _host.Activate();
            _candidate = candidate;
            if (candidate.Found is { } found) Retrieved(candidate, found);
            else await AcceptAsync();
        }
        catch (OperationCanceledException) when (work != _work || !IsOpen) { }
        catch (OperationCanceledException) { if (Title.Text == "Termine dans ton navigateur") Choose("La connexion a pris trop de temps. Réessaie quand tu veux."); }
        catch (Exception e)
        {
            App.Log(e);
            if (!work.IsCancellationRequested && IsOpen) Choose(MainWindow.CloudError(e, service));
        }
    }

    void Who(string service, string? account)
    {
        WhoIcon.Source = IconOf(service);
        WhoName.Text = service;
        WhoAccount.Text = account ?? "";
        WhoAccount.Visibility = Show(!string.IsNullOrEmpty(account));
    }

    // ---------- 3. Bibliothèque retrouvée ----------

    void Retrieved(CloudCandidate candidate, LibraryFile found)
    {
        var games = found.Games.Where(g => !g.Hidden).ToList();
        var done = games.Count(g => g.Done);
        FactGames.Text = games.Count.ToString("N0");
        FactGamesLabel.Text = games.Count > 1 ? "jeux" : "jeu";
        FactHours.Text = $"{games.Sum(g => (long)g.TotalMinutes) / 60:N0} h";
        FactDone.Text = done.ToString("N0");
        FactDoneLabel.Text = done > 1 ? "terminés" : "terminé";
        Who(candidate.Service, candidate.Account);
        Layout("Ta bibliothèque est là", "",
            $"Dernière sauvegarde {When(found.SavedAt)}, depuis « {found.PcName} ». Elle sera réunie avec les jeux de ce PC, sans rien effacer.", who: true, facts: true);
        Buttons("Récupérer ma bibliothèque", async () => await AcceptAsync(), "Pas maintenant", () =>
        {
            _host.DropCandidate(candidate);
            if (_welcome) Close(); else if (_host.CloudSettings is null) Choose(); else Connected();
        });
    }

    async Task AcceptAsync()
    {
        if (_candidate is not { } candidate) return;
        _candidate = null;
        Primary.IsEnabled = false;
        try { await _host.AcceptCloudAsync(candidate); }
        finally { Primary.IsEnabled = true; }
        if (!IsOpen) return;
        if (_welcome)
        {
            Close();
            _host.Say(candidate.Found is null ? $"Ta bibliothèque sera sauvegardée dans {candidate.Service}" : "Ta bibliothèque est récupérée");
        }
        else Connected();
    }

    // ---------- 4. Réglages ----------

    void Connected()
    {
        if (_host.CloudSettings is not { } settings) { Choose(); return; }
        Layout("Sauvegarde", "", connected: true);
        ServiceIcon.Source = IconOf(settings.Service);
        ServiceName.Text = settings.Service;
        ServiceAccount.Text = settings.Account ?? "";
        ServiceAccount.Visibility = Show(!string.IsNullOrEmpty(settings.Account));
        ChangeButton.Visibility = Show(CloudServices.Available().Count() > 1);
        AutoSwitch.IsChecked = settings.Auto;
        FolderText.Text = _host.CloudFolder ?? "";
        FolderRow.Visibility = Show(_host.CloudFolder is not null);
        LastText.Text = settings.LastSync is { } last ? $"Dernière sauvegarde : {When(last)}" : "Pas encore sauvegardé";
        TotalText.Text = _host.Totals();
        PcText.Text = _host.PcNames();
        DisconnectText.Text = $"Ta bibliothèque reste sur ce PC et dans {settings.Service}";
        SetError(_host.CloudProblem ?? "");
    }

    public void RefreshIfConnected() { if (IsOpen && ConnectedPanel.IsVisible) Connected(); }

    async void OnSaveNow(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        LastText.Text = "Sauvegarde en cours…";
        await _host.SyncAsync();
        SaveButton.IsEnabled = true;
        if (IsOpen && ConnectedPanel.IsVisible) Connected();
    }

    async void OnFolder(object sender, RoutedEventArgs e)
    {
        var problem = await _host.ChooseCloudFolderAsync();
        if (!IsOpen || !ConnectedPanel.IsVisible) return;
        Connected();
        if (problem is not null) SetError(problem);
    }

    void OnAuto(object sender, RoutedEventArgs e) => _host.SetAutoSync(AutoSwitch.IsChecked == true);
    void OnChange(object sender, RoutedEventArgs e) => Choose();
    void OnDisconnect(object sender, RoutedEventArgs e) { _host.DisconnectCloud(); Choose(); }
    void OnClose(object sender, RoutedEventArgs e) => Close();
    void OnPrimary(object sender, RoutedEventArgs e) => _primary?.Invoke();
    void OnSecondary(object sender, RoutedEventArgs e) => _secondary?.Invoke();

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _welcome) return;
        e.Handled = true;
        Close();
    }

    // ---------- Présentation ----------

    /// <summary>Mur de jaquettes à droite, rempli dès que des jeux sont trouvés.</summary>
    public void ShowWall()
    {
        if (!IsOpen) return;
        var views = _welcome && ActualWidth >= 1100 ? _host.ViewsForWall() : new List<GameView>();
        if (Wall.ItemsSource is not List<GameView> old || !old.SequenceEqual(views)) Wall.ItemsSource = views;
        WallBox.Visibility = Show(views.Count >= 9);
    }

    void OnSize(object sender, SizeChangedEventArgs e) => ShowWall();

    static string When(DateTime? time)
    {
        if (time is null) return "à une date inconnue";
        var local = time.Value.ToLocalTime();
        var day = (DateTime.Today - local.Date).Days switch { <= 0 => "aujourd’hui", 1 => "hier", _ => "le " + local.ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) };
        return $"{day} à {local:%H} h {local:mm}";
    }

    static ImageSource IconOf(string service)
    {
        (string Color, string Path)[] parts = service switch
        {
            CloudServices.OneDrive => new[] { ("#2A8FE6", "M13,38 a10,10 0 0 1 -2,-19.8 A13,13 0 0 1 35.5,18 A10.2,10.2 0 0 1 37,38 z") },
            CloudServices.Google => new[] { ("#FBBC04", "M17,6 h14 l15,26 H32 z"), ("#34A853", "M17,6 L2,32 l7,11 L24,18 z"), ("#4285F4", "M16,32 h30 l-7,11 H9 z") },
            _ => new[] { ("#3D7BFF", "M13,5 l11,7 -11,7 L2,12 z M35,5 l11,7 -11,7 -11,-7 z M13,19 l11,7 -11,7 -11,-7 z M35,19 l11,7 -11,7 -11,-7 z M24,29 l11,7 -11,7 -11,-7 z") },
        };
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 48, 48))));
        foreach (var (color, path) in parts) group.Children.Add(new GeometryDrawing((Brush)new BrushConverter().ConvertFromString(color)!, null, Geometry.Parse(path)));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
