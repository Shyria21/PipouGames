using System.Windows;
using System.Windows.Controls;

namespace PipouGames.UI;

/// <summary>Cadre aux bouts bien ronds : l'arrondi suit toujours la vraie taille, un arrondi trop grand déforme le bord.</summary>
public sealed class RoundBorder : Border
{
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        CornerRadius = new CornerRadius(Math.Min(info.NewSize.Width, info.NewSize.Height) / 2);
    }
}
