using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using PowerX.Core.Telemetry;
using Windows.UI;

namespace PowerX.App.Controls;

public sealed record Segment(string Label, double Value, Color Color);

/// <summary>
/// A horizontal stacked bar (Windows-Settings-style) — one coloured slice per category,
/// width proportional to its value. Zero-value segments are skipped. Rounded ends, hairline gaps.
/// </summary>
public sealed class SegmentBar : Grid
{
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private IReadOnlyList<Segment> _segments = [];

    public SegmentBar()
    {
        Height = 12;
        Background = new SolidColorBrush(Color.FromArgb(0x1C, 0x88, 0x88, 0x88));
        CornerRadius = new CornerRadius(6);
        _row.Children.Clear();
        Children.Add(_row);
        SizeChanged += (_, _) => Render();
    }

    public void SetSegments(IReadOnlyList<Segment> segments)
    {
        _segments = segments;
        Render();
    }

    private void Render()
    {
        var visible = _segments.Where(s => s.Value > 0).ToList();
        var widths = ChartMath.SliceWidths(visible.Select(s => s.Value).ToList(), ActualWidth);

        // Same number of slices: change them where they are. A bar fed on every sample (Memory)
        // would otherwise close its own tooltip each time.
        if (ActualWidth > 0 && visible.Count > 0 && _row.Children.Count == visible.Count)
        {
            for (int i = 0; i < visible.Count; i++)
            {
                var rect = (Rectangle)_row.Children[i];
                rect.Width = widths[i];
                rect.Height = ActualHeight;
                if (rect.Fill is SolidColorBrush b && b.Color != visible[i].Color) b.Color = visible[i].Color;
                SetTip(rect, visible[i]);
            }
            return;
        }

        // Grow in only when the bar first gets something to show. A list that fills in row by
        // row (Cleanup's scan) or a resize redraws it many times, and replaying the animation
        // each time made the bar flicker. Never with Windows' animation effects off.
        bool animate = _row.Children.Count == 0 && PowerX.App.Design.AnimationsEnabled;
        _row.Children.Clear();
        if (ActualWidth <= 0) return;

        for (int i = 0; i < visible.Count; i++)
        {
            var scale = new ScaleTransform { ScaleX = animate ? 0 : 1, CenterX = 0 };
            var rect = new Rectangle
            {
                Width = widths[i],
                Height = ActualHeight,
                Fill = new SolidColorBrush(visible[i].Color),
                Margin = new Thickness(0, 0, i < visible.Count - 1 ? 1.5 : 0, 0),
                RenderTransform = scale,
                RenderTransformOrigin = new Point(0, 0.5),
            };
            SetTip(rect, visible[i]);
            _row.Children.Add(rect);
            if (!animate) continue;

            var anim = new DoubleAnimation
            {
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(320)),
                BeginTime = TimeSpan.FromMilliseconds(40 * i),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(anim, scale);
            Storyboard.SetTargetProperty(anim, "ScaleX");
            new Storyboard { Children = { anim } }.Begin();
        }
    }

    private static void SetTip(Rectangle rect, Segment s)
    {
        string tip = $"{s.Label}   {Fmt.Bytes((ulong)s.Value)}";
        if (!tip.Equals(ToolTipService.GetToolTip(rect) as string, StringComparison.Ordinal))
            ToolTipService.SetToolTip(rect, tip);
    }
}
