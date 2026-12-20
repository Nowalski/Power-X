using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics.Storage;

namespace PowerX.App.Controls;

public sealed record TreemapItem(string Label, string Detail, double Value, Brush Fill, object Tag);

/// <summary>
/// A squarified treemap (<see cref="TreemapLayout"/>): one rectangle per item, area proportional
/// to its value, drawn on a Canvas. Big rectangles carry their name and size; every one has a
/// tooltip, and clicking one raises <see cref="ItemInvoked"/>. One level only: the Storage
/// explorer redraws it for the folder you drill into, so it stays cheap and readable.
/// The list under it is the keyboard and screen-reader path to the same items.
/// </summary>
public sealed class Treemap : Grid
{
    private const double Gap = 2;
    private readonly Canvas _canvas = new();
    private IReadOnlyList<TreemapItem> _items = [];

    public event EventHandler<TreemapItem>? ItemInvoked;

    public Treemap()
    {
        Children.Add(_canvas);
        SizeChanged += (_, _) => Render();
    }

    public void SetItems(IReadOnlyList<TreemapItem> items)
    {
        _items = items;
        Render();
    }

    private void Render()
    {
        _canvas.Children.Clear();
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _items.Count == 0) return;

        var rects = TreemapLayout.Squarify(_items.Select(i => i.Value).ToList(), 0, 0, w + Gap, h + Gap);
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        for (int i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            if (r.Width - Gap < 3 || r.Height - Gap < 3) continue;
            var item = _items[i];
            var cell = new Border
            {
                Width = r.Width - Gap,
                Height = r.Height - Gap,
                Background = item.Fill,
                CornerRadius = new CornerRadius(4),
            };
            Canvas.SetLeft(cell, r.X);
            Canvas.SetTop(cell, r.Y);
            if (cell.Width >= 64 && cell.Height >= 34)
            {
                var label = new StackPanel { Padding = new Thickness(8, 5, 6, 4), Spacing = 0 };
                label.Children.Add(new TextBlock
                {
                    Text = item.Label, Foreground = white, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                });
                if (cell.Height >= 50)
                    label.Children.Add(new TextBlock
                    {
                        Text = item.Detail, Foreground = white, Opacity = 0.85, FontSize = 11,
                        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                    });
                cell.Child = label;
            }
            ToolTipService.SetToolTip(cell, $"{item.Label}\n{item.Detail}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, $"{item.Label}, {item.Detail}");
            cell.PointerEntered += (_, _) => cell.Opacity = 0.82;
            cell.PointerExited += (_, _) => cell.Opacity = 1;
            cell.Tapped += (_, _) => ItemInvoked?.Invoke(this, item);
            _canvas.Children.Add(cell);
        }
    }
}
