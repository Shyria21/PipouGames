using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Place les éléments de la fenêtre selon le design choisi. Les éléments sont toujours les mêmes, seule leur place change.</summary>
public partial class MainWindow
{
    static bool Glass => Design.Current.Key == Design.Glass;
    static bool Candy => Design.Current.Key == Design.Candy;
    static bool Living => Design.Current.Key == Design.Living;

    /// <summary>Salon avec la rangée de jeux en haut. En tableau, Salon reprend la disposition habituelle.</summary>
    bool LivingRail => Living && !_library.Data.Table;

    bool Narrow => (Root.ActualWidth > 0 ? Root.ActualWidth : Width) < 1320;

    /// <summary>Place prise par un jeu dans la rangée.</summary>
    double CoverStep => Living ? 126 : Glass ? 180 : Candy ? 194 : 166;

    public string DesignKey => Design.Current.Key;

    public void SetDesign(string key)
    {
        Design.Apply(key);
        _library.Data.Design = key;
        DarkTitle(this);
        ShowView();
        Rebuild();
        if (_current is { } view)
        {
            PaintHero(view);
            _ = LoadHeroAsync(view);
        }
        TrySave();
    }

    /// <summary>Donne à ce panneau exactement ces éléments, dans cet ordre, en les retirant de leur ancienne place.</summary>
    static void Fill(Panel panel, params FrameworkElement[] items)
    {
        if (panel.Children.Cast<UIElement>().SequenceEqual(items)) return;
        foreach (var item in items) (item.Parent as Panel)?.Children.Remove(item);
        panel.Children.Clear();
        foreach (var item in items) panel.Children.Add(item);
    }

    static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    void Arrange()
    {
        var table = _library.Data.Table;
        bool rail = LivingRail, glass = Glass, candy = Candy;

        // Qui va où
        FitHeader();
        Fill(SideTop, glass ? new FrameworkElement[] { Logo, NavPanel } : Array.Empty<FrameworkElement>());
        Fill(SideBox, glass ? new FrameworkElement[] { SourcePanel, StatusPanel } : Array.Empty<FrameworkElement>());
        Fill(SideBottom, glass ? new FrameworkElement[] { StatsText } : Array.Empty<FrameworkElement>());
        Fill(CardHours, rail ? new FrameworkElement[] { StatsText, HoursPanel } : Array.Empty<FrameworkElement>());
        Fill(HeroTools, rail ? new FrameworkElement[] { ListTools } : Array.Empty<FrameworkElement>());
        if (!rail) Fill(Stats, glass ? new FrameworkElement[] { ListTools, HoursPanel } : new FrameworkElement[] { ListTools, StatsText, HoursPanel });

        Sidebar.Visibility = Backdrop.Visibility = If(glass);
        LivingCards.Visibility = If(rail && OnLibrary);
        Stats.Visibility = If(!rail && OnLibrary);
        FilterPanel.Visibility = SideBox.Visibility = If(OnLibrary);
        NavPanel.Orientation = glass ? Orientation.Vertical : Orientation.Horizontal;
        NavPanel.Margin = new Thickness(0, 0, 0, glass ? 16 : 0);
        HeroShade.Visibility = If(Living);
        LowerPanel.Visibility = If(OnLibrary && (glass || Living && table));
        if (Living) LowerPanel.SetResourceReference(Border.BackgroundProperty, "Bubble");
        else LowerPanel.Background = Sidebar.Background;
        // Boutons posés directement sur l'image : fond sombre, pour rester lisibles sur une image claire
        Darken(Tools, glass || Living);
        Darken(ListTools, rail);
        CountText.Visibility = If(!rail);

        // Lignes de la fenêtre
        var star = new GridLength(1, GridUnitType.Star);
        Row1.Height = rail ? GridLength.Auto : new GridLength(table ? 37 : 1, GridUnitType.Star);
        Row1.MinHeight = table ? 190 : 0;
        Row2.Height = rail ? star : GridLength.Auto;
        Row3.Height = table ? new GridLength(63, GridUnitType.Star) : GridLength.Auto;
        Grid.SetRow(Games, rail ? 1 : 3);
        Grid.SetRow(HeroFront, rail ? 2 : 1);
        Grid.SetRow(HeroArt, Living ? 0 : 1);
        Grid.SetRowSpan(HeroArt, Living ? 4 : 1);

        // Marges
        if (!glass) Header.Margin = Living ? new Thickness(64, 18, 64, 10) : new Thickness(40, 14, 40, 10);
        Header.VerticalAlignment = glass ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        Header.HorizontalAlignment = glass ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        if (!glass) HeroArt.Margin = HeroFront.Margin = candy ? new Thickness(40, 0, 40, 0) : default;
        if (Living) HeroFront.Margin = new Thickness(24, 0, 24, 0);
        Grid.SetRow(MessageBubble, rail && OnLibrary ? 2 : 1);
        MessageBubble.Margin = new Thickness(40, glass && OnLibrary ? Narrow ? 28 : 108 : 16, glass ? 46 : candy ? 80 : Living ? 64 : 40, 16);
        MessageBubble.VerticalAlignment = OnLibrary ? VerticalAlignment.Top : VerticalAlignment.Bottom; // sur les autres pages, les boutons sont en haut
        ListsPanel.Margin = JournalPanel.Margin = DiscoverPanel.Margin = SheetPanel.Margin = glass ? new Thickness(0, 12, 24, 0) : Living ? new Thickness(64, 8, 64, 0) : new Thickness(40, 8, 40, 0);
        LowerPanel.Margin = glass ? new Thickness(0, 20, 24, 24) : new Thickness(40, 0, 40, 24);
        Stats.Margin = glass ? new Thickness(24, 36, 48, 8) : LowerPanel.IsVisible || Living ? new Thickness(64, 16, 64, 8) : new Thickness(40, 18, 40, 8);
        Games.Margin = glass ? new Thickness(0, 0, 25, table ? 36 : 26) : Living && table ? new Thickness(24, 0, 24, 26) : default;

        // Rangée
        Rail.ItemContainerStyle = (Style)Root.FindResource(rail ? "RailLiving" : glass ? "RailGlass" : candy ? "RailCandy" : "RailClassic");
        Rail.Height = rail ? 206 : glass ? 322 : candy ? 320 : 296;
        Rail.Padding = new Thickness(rail ? 56 : glass ? 18 : 34, 6, 0, 4);
        var arrow = rail ? 36 : glass ? 102 : 98;
        PreviousButton.Margin = new Thickness(12, arrow, 0, 0);
        NextButton.Margin = new Thickness(0, arrow, glass ? 12 : 24, 0);
        TablePanel.Margin = glass ? new Thickness(16, 8, 0, 0) : new Thickness(39, 8, 21, 12);

        // Filtres
        SourcePanel.ItemWidth = StatusPanel.ItemWidth = glass ? 204 : double.NaN;
        SourcePanel.Margin = glass ? new Thickness(0, 0, 0, 14) : new Thickness(0, 0, 12, 4);
        StatusPanel.Margin = new Thickness(0, 0, 0, glass ? 0 : 4);
        InstalledOnly.Margin = new Thickness(glass ? 0 : 6, 0, 0, 0);
        Logo.Margin = glass ? new Thickness(6, 0, 0, 12) : new Thickness(0, 0, 16, 0);
        StatsText.Margin = glass ? new Thickness(14, 12, 0, 0) : new Thickness(0, 0, 28, 0);
        HoursPanel.Margin = new Thickness(0, 0, rail ? 0 : 28, 0);

        // Boutons du jeu : « Jouer » passe devant quand le texte est posé directement sur l'image
        var playFirst = Living || candy;
        Fill(InfoButtons, playFirst ? new FrameworkElement[] { PlayButton, StateButton, SheetButton, GameMenuButton } : new FrameworkElement[] { GameMenuButton, SheetButton, StateButton, PlayButton });
        InfoButtons.LastChildFill = !playFirst;
        PlayButton.Margin = new Thickness(playFirst ? 0 : 12, 0, 0, 0);
        PlayButton.MinWidth = playFirst ? 186 : 0;
        GameMenuButton.Margin = new Thickness(playFirst ? 12 : 0, 0, 0, 0);

        // Coins de l'image
        HeroColor.CornerRadius = new CornerRadius(glass ? 28 : candy ? 44 : 0);
        FitHero();
        FitInfo();
        FitLegend();
        ShowUpdateLabel();
        UpdateInfo();
    }

    static readonly Brush OnImage = Frozen(0xB3, 0x14, 0x1C, 0x28), OnImageHover = Frozen(0xE6, 0x3A, 0x46, 0x56);

    static Brush Frozen(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    static void Darken(FrameworkElement group, bool dark)
    {
        group.Resources.Remove("Fill");
        group.Resources.Remove("FillHover");
        if (!dark) return;
        group.Resources["Fill"] = OnImage;
        group.Resources["FillHover"] = OnImageHover;
    }

    /// <summary>Les filtres ont leur propre ligne, sous le nom et les pages, sauf sur un très grand écran.</summary>
    void FitHeader()
    {
        if (Glass)
        {
            LogoText.Visibility = Visibility.Visible;
            // Fenêtre étroite : les boutons passent au-dessus de l'image, sinon ils couvriraient la carte du jeu
            Fill(Header, Tools);
            var above = Narrow || !OnLibrary;
            Grid.SetRow(Header, above ? 0 : 1);
            Header.Margin = above ? new Thickness(0, 16, 24, 0) : new Thickness(0, 44, 46, 0);
            HeroArt.Margin = HeroFront.Margin = new Thickness(0, Narrow ? 12 : 24, 24, 0);
            return;
        }
        Grid.SetRow(Header, 0);
        var twoRows = Root.ActualWidth < 1800;
        DockPanel.SetDock(FilterPanel, twoRows ? Dock.Bottom : Dock.Left);
        FilterPanel.Margin = new Thickness(twoRows ? -14 : 24, twoRows ? 6 : 0, 0, 0);
        NavPanel.Visibility = If(!SearchBox.IsVisible || Root.ActualWidth >= 1240); // la recherche ouverte prend sa place
        LogoText.Visibility = If(Root.ActualWidth >= 1040 || !NavPanel.IsVisible && SearchBox.IsVisible); // petite fenêtre : les pages d'abord
        Fill(FilterPanel, SourcePanel, StatusPanel);
        if (twoRows) Fill(Header, FilterPanel, Logo, Tools, NavPanel);
        else Fill(Header, Logo, NavPanel, Tools, FilterPanel);
    }

    void OnRootSize(object sender, SizeChangedEventArgs e)
    {
        FitHeader();
        FitHero();
        FitLegend();
        FitInfo();
        ShowUpdateLabel();
    }

    /// <summary>Guimauve : l'image occupe la moitié droite de la carte, avec un grand arrondi à gauche.</summary>
    void FitHero()
    {
        var width = HeroArt.ActualWidth;
        HeroImage.Margin = new Thickness(Candy && width > 0 ? Math.Round(Math.Max(width * 0.44, Math.Min(500, width * 0.7))) : 0, 0, 0, 0);
        var left = Candy ? Math.Max(44, Math.Min(200, HeroArt.ActualHeight / 2)) : 0;
        HeroImage.CornerRadius = Candy ? new CornerRadius(left, 44, 44, left) : new CornerRadius(Glass ? 28 : 0);
    }

    void OnHeroSize(object sender, SizeChangedEventArgs e)
    {
        FitHero();
        FitInfo();
    }

    /// <summary>Image peu haute : la carte se resserre et le titre tient sur une ligne.</summary>
    void FitInfo()
    {
        var height = HeroFront.ActualHeight;
        if (height <= 0) return;
        bool small = height < 320, tiny = height < 180;
        if (Living) (small, tiny) = (height < 250, height < 170);
        SubtitleText.Visibility = If(!tiny);
        InfoButtons.Margin = new Thickness(0, tiny ? 8 : small ? 14 : 24, 0, 0);
        SubtitleText.Margin = new Thickness(0, small ? 4 : 8, 0, 0);
        TitleText.TextWrapping = small ? TextWrapping.NoWrap : TextWrapping.Wrap;
        InfoPanel.VerticalAlignment = Candy ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        InfoPanel.MinWidth = Living || Candy ? 0 : 500;

        double font = small ? 26 : 34, width = 436;
        var lines = small ? 1 : 3;
        if (Living)
        {
            (font, lines) = (small ? 30 : height < 330 || Narrow ? 42 : 60, small ? 1 : 2);
            width = Math.Max(300, Math.Min(900, HeroFront.ActualWidth - 80));
            InfoPanel.Padding = default;
            InfoPanel.Margin = new Thickness(40, 0, 40, tiny ? 10 : small ? 14 : 26);
            HeroTools.Margin = new Thickness(0, 0, 40, InfoPanel.Margin.Bottom + 8);
        }
        else if (Candy)
        {
            font = small ? 26 : Narrow ? 32 : 38;
            HeroCover.Height = Math.Max(0, Math.Min(height - 60, 330));
            HeroCover.Width = Math.Round(Math.Max(0, HeroCover.Height - 18) / 1.5) + 18;
            HeroCover.Margin = new Thickness(Math.Round(HeroArt.ActualWidth * 0.44 - HeroCover.Width * 0.38), 0, 0, 0);
            width = HeroCoverFits ? Math.Max(300, HeroCover.Margin.Left - 72) : Math.Max(436, HeroArt.ActualWidth * 0.4);
            InfoPanel.Padding = default;
            InfoPanel.Margin = new Thickness(Narrow ? 28 : 44, 0, 0, 0);
        }
        else
        {
            InfoPanel.Padding = tiny ? new Thickness(24, 8, 24, 10) : small ? new Thickness(24, 16, 24, 18) : new Thickness(32, 28, 32, 32);
            var side = Glass ? 24 : 40;
            InfoPanel.Margin = new Thickness(side, 0, side, tiny ? 4 : small ? 14 : Glass ? 24 : 36);
        }
        TitleText.FontSize = font;
        TitleText.LineHeight = Math.Round(font * (small ? 1.23 : 1.12));
        TitleText.MaxHeight = TitleText.LineHeight * lines;
        TitleText.MaxWidth = SubtitleText.MaxWidth = width;

        HeroCover.Visibility = If(Candy && HeroCoverFits);
    }

    bool HeroCoverFits => !Narrow && HeroFront.ActualHeight >= 280;

    static readonly Brush CandyHero = Solid(0xC9B8FF);

    void PaintHero(GameView? view)
    {
        if (Candy) HeroColor.Background = CandyHero;
        else if (view is not null) HeroColor.Background = view.Background;
        else HeroColor.SetResourceReference(Border.BackgroundProperty, "Subtle");
    }

    // ---------- Verre : l'image du jeu, floue, derrière tout ----------

    static ImageSource? Blurred(string? path)
    {
        if (ImageService.Load(path, 40, false) is not BitmapSource small) return null;
        var source = new FormatConvertedBitmap(small, PixelFormats.Bgr32, null, 0);
        int width = source.PixelWidth, height = source.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);
        // Trois moyennes de suite donnent un flou doux ; l'image est minuscule, c'est instantané
        for (var pass = 0; pass < 3; pass++)
        {
            pixels = Average(pixels, width, height, 4, stride);
            pixels = Average(pixels, height, width, stride, 4);
        }
        // Une image claire est assombrie, sinon le texte blanc posé dessus ne se lirait plus
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var light = pixels[i] * 0.07 + pixels[i + 1] * 0.72 + pixels[i + 2] * 0.21;
            if (light <= 95) continue;
            for (var channel = 0; channel < 3; channel++) pixels[i + channel] = (byte)(pixels[i + channel] * 95 / light);
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    static byte[] Average(byte[] from, int length, int lines, int step, int next)
    {
        const int reach = 4;
        var to = new byte[from.Length];
        for (var line = 0; line < lines; line++)
            for (var i = 0; i < length; i++)
                for (var channel = 0; channel < 3; channel++)
                {
                    var sum = 0;
                    for (var k = -reach; k <= reach; k++) sum += from[line * next + Math.Clamp(i + k, 0, length - 1) * step + channel];
                    to[line * next + i * step + channel] = (byte)(sum / (2 * reach + 1));
                }
        return to;
    }

    // ---------- Salon : jeux terminés et jeu à reprendre ----------

    GameView? _nextUp;

    void ShowLivingCards()
    {
        var games = _library.Data.Games.Where(g => g.Shown).ToList();
        FinishedText.Text = $"{games.Count(g => g.Done)} sur {games.Count}";
        var next = games.Where(g => g.Installed && g.Progress is not (Progress.Finished or Progress.Dropped) && g.LastPlayed is not null && g != _current?.Game).MaxBy(g => g.LastPlayed);
        _nextUp = next is null ? null : ViewOf(next);
        NextUpText.Text = _nextUp?.Name ?? "Aucun jeu en cours";
        NextUpButton.IsEnabled = _nextUp is not null;
    }

    void OnNextUp(object sender, RoutedEventArgs e)
    {
        if (_nextUp is not { } view) return;
        if (!_shown.Contains(view)) OnReset(sender, e);
        GameList.SelectedItem = view;
        GameList.ScrollIntoView(view);
    }
}
