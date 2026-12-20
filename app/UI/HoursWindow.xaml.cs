using System.Globalization;
using System.Windows;
using PipouGames.Core;

namespace PipouGames.UI;

public partial class HoursWindow : Window
{
    public int Minutes { get; private set; }

    public HoursWindow(Game game)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkTitle(this);
        Heading.Text = game.Name;
        HoursBox.Text = (game.ManualMinutes / 60.0).ToString("0.##", CultureInfo.CurrentCulture);
        Loaded += (_, _) => { HoursBox.Focus(); HoursBox.SelectAll(); };
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var text = HoursBox.Text.Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var hours) || hours > 100_000)
        {
            ErrorText.Text = "Écris un nombre d’heures, par exemple 120 ou 35,5.";
            return;
        }
        Minutes = (int)Math.Round(hours * 60);
        DialogResult = true;
    }
}
