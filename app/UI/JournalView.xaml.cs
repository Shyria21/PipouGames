using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>« Mon journal » : un mois en calendrier, et les dernières parties.</summary>
public partial class JournalView : UserControl
{
    const int PlaysShown = 8;
    static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    /// <summary>À partir de combien de minutes un jour prend la teinte suivante.</summary>
    static readonly int[] Steps = { 1, 60, 120, 240 };
    static readonly string[] StepNames = { "Moins de 1 h", "1 à 2 h", "2 à 4 h", "4 h et plus" };

    MainWindow _host = null!;
    DateTime _month;

    public JournalView() => InitializeComponent();

    static DateTime ThisMonth => new(DateTime.Today.Year, DateTime.Today.Month, 1);

    public void Open(MainWindow host)
    {
        _host = host;
        _month = ThisMonth;
        Refresh();
    }

    public void Refresh()
    {
        var names = _host.Library.Data.Games.Where(g => g.Shown).ToDictionary(g => g.Id);
        var known = _host.Library.Data.Plays.Where(p => names.ContainsKey(p.Game)).ToList();
        var plays = known.Where(p => Journal.Day(p) is var d && d.Year == _month.Year && d.Month == _month.Month).ToList();
        var current = _month == ThisMonth;
        var title = _month.ToString("MMMM yyyy", French);
        MonthText.Text = char.ToUpper(title[0], French) + title[1..];
        AfterButton.IsEnabled = !current;

        FillDays(plays, names);

        var games = plays.Select(p => p.Game).Distinct().Count();
        var done = names.Values.Count(g => g.Progress == Progress.Finished && g.DoneAt?.ToLocalTime() is { } d && d.Year == _month.Year && d.Month == _month.Month);
        SumTitle.Text = current ? "Ce mois-ci" : "En " + title;
        SumHours.Text = GameView.FormatTime(Minutes(plays));
        SumText.Text = $"sur {games} {(games > 1 ? "jeux" : "jeu")}, {done} {(done > 1 ? "terminés" : "terminé")}";

        PlaysTitle.Text = current ? "Dernières parties" : "Dernières parties du mois";
        Plays.Children.Clear();
        // Sur toutes les parties, sinon une partie commencée le dernier soir du mois d'avant serait coupée
        foreach (var play in Journal.Sessions(known).Where(p => p.Seconds >= 60 && Journal.Day(p) is var d && d.Year == _month.Year && d.Month == _month.Month).Take(PlaysShown))
            Plays.Children.Add(Row(play, _host.ViewOf(names[play.Game])));
        EmptyText.Visibility = Plays.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = known.Count == 0
            ? "Ton journal commence maintenant. Lance un jeu, et ta partie s’affichera ici. PipouGames la compte tant qu’il est ouvert, même près de l’horloge."
            : "Aucune partie ce mois-là.";
    }

    static int Minutes(IEnumerable<Play> plays) => (int)(plays.Sum(p => p.Seconds) / 60);

    void FillDays(List<Play> plays, Dictionary<string, Game> names)
    {
        if (WeekDays.Children.Count == 0)
            foreach (var day in new[] { "Lun", "Mar", "Mer", "Jeu", "Ven", "Sam", "Dim" })
            {
                var label = new TextBlock { Text = day, FontSize = 14, Margin = new Thickness(6, 0, 0, 4) };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
                WeekDays.Children.Add(label);
            }

        var heat = Design.Current.Heat;
        var byDay = plays.ToLookup(Journal.Day);
        Days.Children.Clear();
        for (var i = ((int)_month.DayOfWeek + 6) % 7; i > 0; i--) Days.Children.Add(new Border());
        for (var day = _month; day.Month == _month.Month; day = day.AddDays(1))
        {
            var minutes = Minutes(byDay[day]);
            var level = Steps.Count(s => minutes >= s);
            var number = new TextBlock { Text = day.Day.ToString(), FontSize = 14, FontWeight = day == DateTime.Today ? FontWeights.Bold : FontWeights.Normal };
            var time = new TextBlock { Text = minutes > 0 ? GameView.FormatTime(minutes) : "", FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
            foreach (var text in new[] { number, time })
                if (level > 0) text.Foreground = Design.Readable(heat[level]);
                else text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var cell = new Border
            {
                Height = 76, Margin = new Thickness(3), Padding = new Thickness(10, 7, 6, 8), CornerRadius = new CornerRadius(12), Background = heat[level],
                Opacity = day > DateTime.Today ? 0.4 : 1, Child = new Grid { Children = { number, time } },
            };
            if (day == DateTime.Today)
            {
                cell.SetResourceReference(Border.BorderBrushProperty, "Ink");
                cell.BorderThickness = new Thickness(2);
                cell.Padding = new Thickness(8, 5, 4, 6);
            }
            if (minutes > 0)
            {
                var games = byDay[day].GroupBy(p => p.Game).Select(g => (names[g.Key].Name, Minutes: Minutes(g))).Where(g => g.Minutes > 0).OrderByDescending(g => g.Minutes);
                cell.ToolTip = day.ToString("dddd d MMMM", French) + "\n" + string.Join("\n", games.Select(g => $"{g.Name} : {GameView.FormatTime(g.Minutes)}"));
                AutomationProperties.SetName(cell, (string)cell.ToolTip);
            }
            Days.Children.Add(cell);
        }

        Legend.Children.Clear();
        for (var i = 0; i < StepNames.Length; i++)
        {
            var text = new TextBlock { Text = StepNames[i], FontSize = 14, Margin = new Thickness(7, 0, 20, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
            Legend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(4), Background = heat[i + 1], VerticalAlignment = VerticalAlignment.Center }, text },
            });
        }
    }

    Button Row(Play play, GameView view)
    {
        var start = play.Start.ToLocalTime();
        var time = new TextBlock { Text = GameView.FormatTime((int)(play.Seconds / 60)), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        var when = new TextBlock { Text = $"{GameView.FormatDay(start)} à {start.Hour} h {start.Minute:00}", FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        when.SetResourceReference(TextBlock.ForegroundProperty, "Soft");
        var cover = new ContentControl { Content = view, ContentTemplate = (DataTemplate)FindResource("SmallCover"), Width = 40, Height = 54, Margin = new Thickness(0, 0, 12, 0), Focusable = false };
        DockPanel.SetDock(cover, Dock.Left);
        DockPanel.SetDock(time, Dock.Right);
        var row = new Button
        {
            Style = (Style)FindResource("RowButton"), ToolTip = "Ouvrir la fiche de " + view.Name,
            Content = new DockPanel
            {
                Children =
                {
                    cover, time,
                    new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = view.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, when } },
                },
            },
        };
        AutomationProperties.SetName(row, $"{view.Name}, {when.Text}, {time.Text}");
        row.Click += (_, _) => _host.OpenSheet(view);
        return row;
    }

    void OnBefore(object sender, RoutedEventArgs e) => Move(-1);
    void OnAfter(object sender, RoutedEventArgs e) => Move(1);

    void Move(int months)
    {
        var target = _month.AddMonths(months);
        if (target > ThisMonth) return;
        _month = target;
        Refresh();
    }

    /// <summary>Fenêtre étroite : le résumé passe sous le calendrier.</summary>
    void OnSize(object sender, SizeChangedEventArgs e)
    {
        var narrow = ActualWidth < 860;
        SideColumn.Width = new GridLength(narrow ? 0 : 340);
        Grid.SetColumn(Side, narrow ? 0 : 1);
        Grid.SetRow(Side, narrow ? 1 : 0);
        Side.Margin = narrow ? new Thickness(0, 16, 0, 0) : new Thickness(16, 0, 0, 0);
    }
}
