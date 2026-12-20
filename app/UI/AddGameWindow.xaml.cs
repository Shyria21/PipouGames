using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using PipouGames.Core;

namespace PipouGames.UI;

public partial class AddGameWindow : Window
{
    readonly Library _library;
    readonly ObservableCollection<ShortcutCandidate> _found;

    public Game? LastAdded { get; private set; }

    public AddGameWindow(Library library)
    {
        _library = library;
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkTitle(this);
        _found = new(Shortcuts.Find(library.Data.Games));
        Suggestions.ItemsSource = _found;
        ShowSuggestions();
    }

    void ShowSuggestions() => SuggestionPanel.Visibility = _found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    void OnAddSuggestion(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ShortcutCandidate candidate) return;
        LastAdded = _library.AddManual(candidate.Name, candidate.Exe, candidate.Args);
        _found.Remove(candidate);
        ShowSuggestions();
    }

    void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choisir le programme du jeu", Filter = "Programmes|*.exe" };
        if (dialog.ShowDialog(this) != true) return;
        PathBox.Text = dialog.FileName;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
    }

    void OnAdd(object sender, RoutedEventArgs e)
    {
        var path = PathBox.Text.Trim().Trim('"');
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            ErrorText.Text = "Choisis le programme du jeu, un fichier .exe qui existe sur ce PC.";
            return;
        }
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            ErrorText.Text = "Donne un nom au jeu.";
            return;
        }
        LastAdded = _library.AddManual(NameBox.Text, path);
        Close();
    }
}
