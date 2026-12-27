using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using PowerX.Core.Diagnostics.Storage;

namespace PowerX.App.Controls;

/// <summary>One block. <paramref name="Tooltip"/> replaces the default "label, detail" tooltip
/// when given (the full path and figures, say). <paramref name="Tag"/> is handed back on click;
/// null for a block that only shows (the live map during a scan).</summary>
public sealed record TreemapItem(string Label, string Detail, double Value, Brush Fill, object? Tag, string? Tooltip = null);

/// <summary>
/// A squarified treemap (<see cref="TreemapLayout"/>): one rectangle per item, area proportional
/// to its value, drawn on a Canvas. Big rectangles carry their name and size; every one has a
/// tooltip, and clicking one raises <see cref="ItemInvoked"/>. One level only: the Storage
/// explorer redraws it for the folder you drill into, so it stays cheap and readable.
/// Tab enters the map once. Arrow keys move among actionable blocks, Enter or Space opens one.
/// </summary>
public sealed class Treemap : Grid
{
    private const double Gap = 2;
    private readonly Canvas _canvas = new()
    {
        TabFocusNavigation = KeyboardNavigationMode.Once,
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
    };

    internal bool HasKeyboardFocus => _canvas.Children.OfType<Button>()
        .Any(button => button.FocusState == FocusState.Keyboard);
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
        var focused = _canvas.Children.OfType<Button>().FirstOrDefault(b => b.FocusState == FocusState.Keyboard)?.Tag;
        _canvas.Children.Clear();
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _items.Count == 0) return;

        var rects = TreemapLayout.Squarify(_items.Select(i => i.Value).ToList(), 0, 0, w + Gap, h + Gap);
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        for (int i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            if (r.Width - Gap < 3 || r.Height - Gap < 3) continue;
            var item = _items[i];
            var cell = new Border
            {
                Width = r.Width - Gap,
                Height = r.Height - Gap,
                Background = Readable(item.Fill),
                CornerRadius = new CornerRadius(4),
                // The hover ring is drawn in a border that is always there (transparent until
                // hovered), so the label does not move. Hover used to fade the cell instead, which
                // in the light theme let the pale page show through and washed out the white text.
                BorderThickness = new Thickness(2),
                BorderBrush = clear,
            };
            if (cell.Width >= 64 && cell.Height >= 34)
            {
                var label = new StackPanel { Padding = new Thickness(6, 3, 4, 2), Spacing = 0 };
                label.Children.Add(new TextBlock
                {
                    Text = item.Label, Foreground = white, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                });
                if (cell.Height >= 50)
                    label.Children.Add(new TextBlock
                    {
                        Text = item.Detail, Foreground = white, FontSize = 11,
                        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                    });
                cell.Child = label;
            }
            FrameworkElement block = cell;
            if (item.Tag is not null)
            {
                // Use a real button for keyboard activation and the UI Automation Invoke pattern.
                // The cell still paints the whole surface, including under the pointer.
                var button = new Button
                {
                    Content = cell, Tag = item, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                    MinWidth = 0, MinHeight = 0, Background = clear, FocusVisualMargin = new Thickness(-2),
                    // A click opens a block without taking the focus. The map is drawn again soon after,
                    // which removes the block, and Windows then moved the focus somewhere else.
                    AllowFocusOnInteraction = false,
                };
                button.PointerEntered += (_, _) => cell.BorderBrush = white;
                button.PointerExited += (_, _) => cell.BorderBrush = clear;
                button.Click += (_, _) => ItemInvoked?.Invoke(this, item);
                block = button;
            }
            Canvas.SetLeft(block, r.X);
            Canvas.SetTop(block, r.Y);
            ToolTipService.SetToolTip(block, item.Tooltip ?? $"{item.Label}\n{item.Detail}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(block, $"{item.Label}, {item.Detail}");
            _canvas.Children.Add(block);
            if (ReferenceEquals(focused, item) && block is Button replacement)
                replacement.Focus(FocusState.Keyboard);
        }
    }

    private static readonly Dictionary<Windows.UI.Color, Brush> Darkened = new();

    /// <summary>
    /// The fill, darkened just enough for white text to reach 4.5:1 (the design system's text
    /// contrast). The labels sit on the fill, not on the page, so this holds in both themes. Only
    /// solid colours are adjusted; anything else is drawn as given.
    /// </summary>
    private static Brush Readable(Brush fill)
    {
        if (fill is not SolidColorBrush { Color: var c }) return fill;
        if (Darkened.TryGetValue(c, out var cached)) return cached;
        Brush result = fill;
        double factor = 1;
        while (ContrastWithWhite(c, factor) < 4.5 && factor > 0.3) factor -= 0.04;
        if (factor < 1)
            result = new SolidColorBrush(Windows.UI.Color.FromArgb(c.A, (byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor)));
        Darkened[c] = result;
        return result;
    }

    internal static double ContrastWithWhite(Windows.UI.Color c, double factor = 1)
    {
        static double Lin(double v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        double l = 0.2126 * Lin(c.R * factor / 255) + 0.7152 * Lin(c.G * factor / 255) + 0.0722 * Lin(c.B * factor / 255);
        return 1.05 / (l + 0.05);
    }
}
