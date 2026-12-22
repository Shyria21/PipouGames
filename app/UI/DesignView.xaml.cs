using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PipouGames.UI;

/// <summary>Choix du design, appliqué dès le clic. L'écran reste ouvert pour comparer.</summary>
public partial class DesignView : UserControl
{
    MainWindow _host = null!;

    public DesignView() => InitializeComponent();

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(MainWindow host)
    {
        _host = host;
        if (Choices.Children.Count == 0)
            foreach (var design in Design.All)
            {
                var choice = new RadioButton { DataContext = design, GroupName = "Design", Style = (Style)FindResource("Preview"), IsChecked = design.Key == host.DesignKey };
                choice.Checked += (_, _) => _host.SetDesign(design.Key);
                Choices.Children.Add(choice);
            }
        Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => CloseButton.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    void OnClose(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Visibility = Visibility.Collapsed;
    }
}
