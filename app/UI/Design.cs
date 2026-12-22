using System.Windows;
using System.Windows.Media;

namespace PipouGames.UI;

/// <summary>
/// Un design : ses couleurs, et une clé que MainWindow.Design.cs utilise pour placer les éléments.
/// Tous les designs partagent les mêmes boutons : une nouveauté du logiciel marche donc partout.
/// </summary>
public sealed record Design(string Key, string Name, string About, bool Dark, string[] Colors)
{
    public const string Night = "nuit", Day = "jour", Living = "salon", Glass = "verre", Candy = "guimauve";

    /// <summary>Rôle de chaque couleur, dans l'ordre des palettes ci-dessous.</summary>
    static readonly string[] Roles =
    {
        "Ink", "Paper", "Soft", "Dim",                  // texte, fond, texte doux, titres de section
        "Accent", "AccentHover", "OnAccent",            // bouton principal et choix actifs
        "Fill", "FillHover", "Line", "RowLine",         // boutons, contours, séparations
        "Panel", "Bubble", "Card", "Subtle", "Menu",    // carte du jeu, message, écran posé dessus, zone discrète, menus
        "Error", "Warn", "WarnFill", "Off",             // erreur, conseil, interrupteur éteint
    };

    public static readonly Design[] All =
    {
        new(Night, "Nuit", "Noir, l’image en grand", true, new[]
        {
            "#FFFFFF", "#000000", "#CFCFCF", "#9A9A9A", "#FFFFFF", "#DADADA", "#000000", "#262626", "#3A3A3A", "#777777", "#333333",
            "#E60C0C0C", "#E60C0C0C", "#0D0D0D", "#141414", "#1C1C1C", "#FFB4A8", "#F3D39A", "#2A2215", "#5C5C5C",
        }),
        new(Day, "Jour", "La même chose, en blanc", false, new[]
        {
            "#111111", "#FFFFFF", "#4F4F4F", "#666666", "#111111", "#3A3A3A", "#FFFFFF", "#ECECEC", "#DCDCDC", "#8A8A8A", "#DDDDDD",
            "#F2FFFFFF", "#F2FFFFFF", "#FFFFFF", "#F4F4F4", "#FFFFFF", "#B3261E", "#6B4200", "#FFF0D2", "#8A8A8A",
        }),
        new(Living, "Salon", "Comme une console sur la télé", true, new[]
        {
            "#FFFFFF", "#07080B", "#D6D8DD", "#A6A9B2", "#FFFFFF", "#DADADA", "#000000", "#38FFFFFF", "#5CFFFFFF", "#7D818C", "#3A3D46",
            "#00000000", "#D910131A", "#12151C", "#1AFFFFFF", "#1B1F28", "#FFB4A8", "#F3D39A", "#2A2215", "#5C616C",
        }),
        new(Glass, "Verre", "Panneaux transparents, filtres sur le côté", true, new[]
        {
            "#FFFFFF", "#17293B", "#DCE5EE", "#B4C2D0", "#F4F8FB", "#D5E0EA", "#12202C", "#3DFFFFFF", "#5CFFFFFF", "#7F93A6", "#4A6076",
            "#B30E1E2E", "#E60E1E2E", "#1B2F43", "#1AFFFFFF", "#22384E", "#FFC0B5", "#F8DCA8", "#4A3C1E", "#5D7389",
        }),
        new(Candy, "Guimauve", "Pastel et tout rond", false, new[]
        {
            "#54224A", "#FFE6F0", "#6E3F63", "#7D4B71", "#CB2C6B", "#AD2058", "#FFFFFF", "#FFFFFF", "#FFD0E2", "#C77BA2", "#F3BFD5",
            "#00000000", "#F2FFFFFF", "#FFE6F0", "#FFF5F9", "#FFFFFF", "#B3261E", "#6B4200", "#FFE9B8", "#C295AE",
        }),
    };

    public static Design Current { get; private set; } = All[0];

    public Uri Preview => new($"pack://application:,,,/Assets/design-{Key}.jpg");

    /// <summary>Change toutes les couleurs tout de suite. Un nom inconnu donne « Nuit ».</summary>
    public static void Apply(string? key)
    {
        Current = All.FirstOrDefault(d => d.Key == key) ?? All[0];
        var resources = Application.Current.Resources;
        for (var i = 0; i < Roles.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Current.Colors[i]));
            brush.Freeze();
            resources[Roles[i]] = brush;
        }
        var round = Current.Key == Candy;
        resources["TitleFont"] = new FontFamily(new Uri("pack://application:,,,/"), "./Assets/#" + (round ? "Fredoka" : "Unbounded"));
        resources["TextFont"] = new FontFamily(new Uri("pack://application:,,,/"), "./Assets/#" + (round ? "Fredoka" : "Figtree"));
        var side = Current.Key == Glass; // filtres en colonne
        resources["PillAlign"] = side ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        resources["PillHeight"] = side ? 38d : 44d;
        resources["PillRadius"] = new CornerRadius(side ? 13 : 22);
    }
}
