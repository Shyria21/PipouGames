using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PipouGames.Core;

namespace PipouGames.UI;

/// <summary>Nom et couleur d'une liste. Supprimer demande un second clic.</summary>
public partial class ListWindow : Window
{
    public string ListName { get; private set; } = "";
    public int ListColor { get; private set; }
    public bool DeleteAsked { get; private set; }
    bool _sure;

    /// <param name="group">Null pour une nouvelle liste.</param>
    public ListWindow(GameGroup? group, int color = 1)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkTitle(this);
        ListColor = group?.Color ?? color;
        for (var i = 0; i < ListsView.Colors.Length; i++)
        {
            var index = i;
            var swatch = new RadioButton { Style = (Style)FindResource("Swatch"), Background = ListsView.Colors[i], ToolTip = ListsView.ColorNames[i], IsChecked = i == ListColor };
            AutomationProperties.SetName(swatch, ListsView.ColorNames[i]);
            swatch.Checked += (_, _) => ListColor = index;
            Swatches.Children.Add(swatch);
        }
        DeleteButton.Visibility = group is null ? Visibility.Collapsed : Visibility.Visible;
        if (group is not null) (Heading.Text, NameBox.Text, SaveButton.Content) = ("Modifier la liste", group.Name, "Enregistrer");
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        ListName = NameBox.Text.Trim();
        if (ListName.Length == 0)
        {
            ErrorText.Text = "Écris un nom pour ta liste.";
            return;
        }
        DialogResult = true;
    }

    void OnDelete(object sender, RoutedEventArgs e)
    {
        if (!_sure)
        {
            _sure = true;
            DeleteButton.Content = "Oui, supprimer";
            ErrorText.Text = "Supprimer cette liste ? Tes jeux restent dans la bibliothèque.";
            return;
        }
        DeleteAsked = true;
        DialogResult = true;
    }
}
