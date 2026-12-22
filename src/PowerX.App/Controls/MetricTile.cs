using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PowerX.App.Services;

namespace PowerX.App.Controls;

/// <summary>
/// One live total in the strip above the process list: a dot in the resource's colour, its name, a
/// large figure, and its last minute as a chart that fades in behind the figure.
/// </summary>
public sealed class MetricTile : Grid
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { FontSize = 12 };
    private readonly Run _value = new() { Text = "—" };
    private readonly Run _unit = new() { FontSize = 14, FontWeight = FontWeights.Normal };
    private readonly TextBlock _figure = new() { FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _text = new() { IsHitTestVisible = false };

    public AreaChart Chart { get; } = new() { Backdrop = true, VerticalAlignment = VerticalAlignment.Stretch, MinHeight = 0 };

    public MetricTile()
    {
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(Chart, 1);
        Children.Add(Chart);

        _label.Foreground = AppResources.Brush("TextFillColorSecondaryBrush");
        _unit.Foreground = AppResources.Brush("TextFillColorSecondaryBrush");
        Typography.SetNumeralAlignment(_figure, FontNumeralAlignment.Tabular);
        _figure.Inlines.Add(_value);
        _figure.Inlines.Add(_unit);
        _text.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { _dot, _label } });
        _text.Children.Add(_figure);
        SetColumnSpan(_text, 2);
        Children.Add(_text);
        Compact = false;
    }

    public string Label { get => _label.Text; set => _label.Text = value; }

    public ResourceKind Resource
    {
        set { _dot.Fill = Design.ResourceBrush(value); Chart.Resource = value; }
    }

    /// <summary>The lower tile with the smaller figure, for a narrow window.</summary>
    public bool Compact
    {
        set
        {
            Height = value ? 64 : 92;
            // The figure needs more of a narrow tile, and the chart must not run through it.
            ColumnDefinitions[0].Width = new GridLength(value ? 60 : 44, GridUnitType.Star);
            ColumnDefinitions[1].Width = new GridLength(value ? 40 : 56, GridUnitType.Star);
            _figure.FontSize = value ? 20 : 28;
            _unit.FontSize = value ? 12 : 14;
            _text.Margin = value ? new Thickness(12, 7, 8, 0) : new Thickness(14, 10, 10, 0);
        }
    }

    /// <summary>The figure as text, its unit after a space or a percent sign: "37%", "4.2 MB/s", "—".</summary>
    public string Text
    {
        get => field;
        set
        {
            if (field == value) return;
            field = value;
            int cut = value.EndsWith('%') ? value.Length - 1 : value.IndexOf(' ');
            _value.Text = cut < 0 ? value : value[..cut];
            _unit.Text = cut < 0 ? "" : value[cut..].Replace(' ', '\u2009');
            AutomationProperties.SetName(this, $"{Label} {value}");
        }
    } = "";
}
