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
        AddSection("CLOUDS SUR CE PC");
        foreach (var service in CloudServices.Clouds)
        {
            var root = CloudServices.RootOf(service);
            var help = service switch
            {
                CloudServices.OneDrive => "Connecte-toi à OneDrive pour le choisir",
                CloudServices.Google => "Installe « Google Drive pour ordinateur » pour le choisir",
                _ => "Installe l’application Dropbox pour le choisir",
            };
            AddChoice(service, root ?? help, service == current ? "Utilisé en ce moment" : root is null ? "Pas installé" : "Installé",
                root is not null && service != current, () => Connect(service));
        }
        AddSection("SANS CLOUD");
        AddChoice(CloudServices.Folder, "Clé USB, autre disque, NAS, ou un autre cloud (iCloud, MEGA, pCloud…)", current == CloudServices.Folder ? "Utilisé en ce moment" : "", true, PickFolder);

        if (_welcome)
        {
            Layout("Retrouve ta bibliothèque", "Connecte-toi au cloud où elle est sauvegardée. Si c’est ta première fois, choisis celui que tu utilises déjà.",
                "Tu pourras aussi te connecter plus tard, depuis le menu ••• en haut.", choices: true, error: error);
            Buttons(null, null, "Continuer sans compte", Close);
        }
        else if (current is not null)
        {
            Layout("Changer d’endroit", "", $"Ta bibliothèque sera copiée au nouvel endroit. L’ancienne sauvegarde reste dans « {CloudServices.DisplayName(current)} », mais ne sera plus mise à jour.", choices: true, error: error);
            Buttons(null, null, "Retour", Connected);
        }
        else
        {
            Layout("Sauvegarde", "Choisis où garder une copie de ta bibliothèque : tes jeux, tes heures et tes « Terminé ». Avec un cloud, tu la retrouves sur tous tes PC.", choices: true, error: error);
        }
    }

    void AddSection(string text) => ChoicePanel.Children.Add(new TextBlock
    {
        Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
        Margin = new Thickness(0, ChoicePanel.Children.Count == 0 ? 0 : 8, 0, 10),
    });

    void AddChoice(string service, string detail, string note, bool enabled, Action run)
    {
        var row = new DockPanel();
        row.Children.Add(new Image { Source = IconOf(service), Width = 40, Height = 40, Margin = new Thickness(0, 0, 18, 0) });
        var tag = new TextBlock { Text = note, Foreground = (Brush)FindResource("Soft"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        DockPanel.SetDock(tag, Dock.Right);
        row.Children.Add(tag);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = CloudServices.DisplayName(service), FontSize = 19, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 14, Foreground = (Brush)FindResource("Soft"), TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        var button = new Button { Content = row, Style = (Style)FindResource("Choice"), IsEnabled = enabled };
        System.Windows.Automation.AutomationProperties.SetName(button, CloudServices.DisplayName(service));
        button.Click += (_, _) => run();
        ChoicePanel.Children.Add(button);
    }

    void PickFolder()
    {
        var usb = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady)?.RootDirectory.FullName;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Où ranger ta sauvegarde ?", InitialDirectory = usb };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Connect(CloudServices.Folder, dialog.FolderName);
    }

    // ---------- 2. Se connecter ----------

    async void Connect(string service, string? folder = null)
    {
        _work?.Cancel();
        var work = _work = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Who(service, folder is null ? "" : CloudServices.DescribePlace(folder));
        Layout("Un instant…", folder is null ? $"PipouGames regarde dans ton {service} si ta bibliothèque y est déjà." : "PipouGames regarde si ta bibliothèque est déjà dans ce dossier.", who: true);
        try
        {
            var candidate = await _host.PrepareCloudAsync(service, folder, work.Token);
            if (work.IsCancellationRequested || !IsOpen) return;
            _host.Activate();
            _candidate = candidate;
            if (candidate.Found is { } found) Retrieved(candidate, found);
            else await AcceptAsync();
        }
        catch (OperationCanceledException) when (work != _work || !IsOpen) { }
        catch (OperationCanceledException) { Choose("Ça a pris trop de temps. Réessaie quand tu veux."); }
        catch (Exception e)
        {
            App.Log(e);
            if (!work.IsCancellationRequested && IsOpen) Choose(MainWindow.CloudError(e, CloudServices.DisplayName(service)));
        }
    }

    void Who(string service, string? account)
    {
        WhoIcon.Source = IconOf(service);
        WhoName.Text = CloudServices.DisplayName(service);
        WhoAccount.Text = account ?? "";
        WhoAccount.Visibility = Show(!string.IsNullOrEmpty(account));
    }

    // ---------- 3. Bibliothèque retrouvée ----------

    void Retrieved(CloudCandidate candidate, LibraryFile found)
    {
        var games = found.Games.Where(g => g.Shown).ToList();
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
            _host.Say(candidate.Found is null ? $"Ta bibliothèque sera sauvegardée dans « {CloudServices.DisplayName(candidate.Service)} »" : "Ta bibliothèque est récupérée");
        }
        else Connected();
    }

    // ---------- 4. Réglages ----------

    void Connected()
    {
        if (_host.CloudSettings is not { } settings) { Choose(); return; }
        Layout("Sauvegarde", "", connected: true);
        ServiceIcon.Source = IconOf(settings.Service);
        ServiceName.Text = CloudServices.DisplayName(settings.Service);
        ServiceAccount.Text = settings.Account ?? "";
        ServiceAccount.Visibility = Show(!string.IsNullOrEmpty(settings.Account));
        NoteText.Text = _host.CloudNote ?? "";
        NotePanel.Visibility = Show(_host.CloudNote is not null);
        AutoSwitch.IsChecked = settings.Auto;
        FolderText.Text = _host.CloudFolder ?? "";
        FolderRow.Visibility = Show(_host.CloudFolder is not null);
        LastText.Text = settings.LastSync is { } last ? $"Dernière sauvegarde : {When(last)}" : "Pas encore sauvegardé";
        TotalText.Text = _host.Totals();
        PcText.Text = _host.PcNames();
        DisconnectText.Text = settings.Service == CloudServices.Folder ? "Ta bibliothèque reste sur ce PC et dans ce dossier" : $"Ta bibliothèque reste sur ce PC et dans {settings.Service}";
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
            CloudServices.Folder => new[] { ("#9A9A9A", "M4,10 a3,3 0 0 1 3,-3 h11 l4,5 h19 a3,3 0 0 1 3,3 v22 a3,3 0 0 1 -3,3 H7 a3,3 0 0 1 -3,-3 z") },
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
