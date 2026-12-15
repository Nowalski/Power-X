using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace PowerX.App.Views;

/// <summary>
/// Lays out two children side by side: a name (first child) that is trimmed when space runs out,
/// and a count (second child) that always stays whole, right after the name. A Grid can't do this
/// (an Auto column is not limited to the space left) and a horizontal StackPanel never trims.
/// </summary>
public sealed partial class NameCountPanel : Panel
{
    public double Spacing { get; set; } = 6;

    protected override Size MeasureOverride(Size available)
    {
        if (Children.Count == 0) return new Size(0, 0);
        UIElement name = Children[0];
        UIElement? count = Children.Count > 1 ? Children[1] : null;

        double countWidth = 0, height = 0;
        if (count is not null)
        {
            count.Measure(new Size(double.PositiveInfinity, available.Height));
            countWidth = count.DesiredSize.Width;
            height = count.DesiredSize.Height;
        }
        double gap = countWidth > 0 ? Spacing : 0;
        double room = double.IsInfinity(available.Width) ? double.PositiveInfinity : Math.Max(0, available.Width - countWidth - gap);
        name.Measure(new Size(room, available.Height));
        height = Math.Max(height, name.DesiredSize.Height);
        return new Size(name.DesiredSize.Width + gap + countWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;
        UIElement name = Children[0];
        UIElement? count = Children.Count > 1 ? Children[1] : null;
        double countWidth = count?.DesiredSize.Width ?? 0;
        double gap = countWidth > 0 ? Spacing : 0;
        double nameWidth = Math.Min(name.DesiredSize.Width, Math.Max(0, finalSize.Width - countWidth - gap));
        name.Arrange(new Rect(0, 0, nameWidth, finalSize.Height));
        count?.Arrange(new Rect(nameWidth + gap, 0, countWidth, finalSize.Height));
        return finalSize;
    }
}
