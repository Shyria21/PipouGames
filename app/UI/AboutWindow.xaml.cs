using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using PipouGames.Core;

namespace PipouGames.UI;

public partial class AboutWindow : Window
{
    // Écrits dans le code exprès : on ne peut pas les changer depuis le logiciel
    const string CreatorName = "S Ħ Y Ŕ Ï Λ";
    const string CreatorUser = "@shivxrush";
    const string CreatorProfile = "https://discord.com/users/199703695351480320";

    public AboutWindow(Version current, UpdateState? state, Version? ready)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkTitle(this);
        VersionText.Text = $"Version {current.ToString(3)}";
        NameText.Text = CreatorName;
        UserText.Text = CreatorUser;

        if (ready is not null) { StateText.Text = $"Version {ready.ToString(3)} prête à installer"; StateDot.Fill = System.Windows.Media.Brushes.Orange; }
        else if (state == UpdateState.UpToDate) StateText.Text = "C’est la dernière version";
        else StatePill.Visibility = Visibility.Collapsed;

        var news = ReadNews();
        if (news.Count == 0) NewsPanel.Visibility = Visibility.Collapsed;
        foreach (var line in news)
            NewsList.Children.Add(new TextBlock { Text = "•  " + line, Foreground = (System.Windows.Media.Brush)FindResource("Soft"), FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
    }

    /// <summary>La liste publiée avec cette version (NOUVEAUTES.md, rangé dans le programme).</summary>
    static List<string> ReadNews()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("nouveautes.md");
        if (stream is null) return new();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ")).Select(l => l[2..].Trim()).ToList();
    }

    void OnDiscord(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(CreatorProfile) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { App.Log(error); }
    }
}
