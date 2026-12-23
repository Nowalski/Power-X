using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PowerX.App.Services;
using PowerX.Core.Telemetry;

namespace PowerX.App.Controls;

/// <summary>
/// The strip under a history chart: how far back it starts, and under that the session's minimum, average and peak on the left, and the
/// time range the chart shows (recent samples or the last hour) on the right. The range is one
/// app-wide preference, so every chart switches together and the choice survives a restart.
/// </summary>
public sealed class ChartToolbar : Grid
{
    private readonly TextBlock _stats = new()
    {
        FontSize = 12,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly ToggleButton _recent = new() { Padding = new Thickness(10, 3, 10, 4), FontSize = 12, MinWidth = 0 };
    private readonly ToggleButton _hour = new() { Content = "1 hour", Padding = new Thickness(10, 3, 10, 4), FontSize = 12, MinWidth = 0 };
    private readonly TextBlock _from = new() { FontSize = 11 };
    private readonly TextBlock _now = new() { FontSize = 11, Text = "now", HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Grid _axis = new() { Margin = new Thickness(1, -3, 1, 0) };
    private readonly HyperlinkButton _reset = new() { Content = "Reset", Padding = new Thickness(6, 2, 6, 3), FontSize = 12 };

    /// <summary>How far the charts above start from this toolbar's left edge, so that "10 min ago"
    /// stands under the charts and not under the figures beside them.</summary>
    public double AxisIndent
    {
        get => _axis.Margin.Left - 1;
        set => _axis.Margin = new Thickness(value + 1, -3, 1, 0);
    }

    /// <summary>Raised when the range changes, here or on another page's toolbar.</summary>
    public event EventHandler? RangeChanged;

    private static event EventHandler? AnyRangeChanged;

    public ChartToolbar()
    {
        ColumnSpacing = 8;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        RowSpacing = 6;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var axis = _axis;
        _from.Foreground = _now.Foreground = AppResources.Brush("TextFillColorSecondaryBrush");
        axis.Children.Add(_from);
        axis.Children.Add(_now);
        SetColumnSpan(axis, 3);
        Children.Add(axis);

        SetRow(_stats, 1);
        SetRow(_reset, 1);
        _stats.Foreground = (Microsoft.UI.Xaml.Media.Brush)AppResources.Get("TextFillColorSecondaryBrush");
        Children.Add(_stats);

        ToolTipService.SetToolTip(_reset, "Start the session minimum, average and peak over from now");
        _reset.Click += (_, _) => TelemetryHub.Instance.ResetSession();
        SetColumn(_reset, 1);
        Children.Add(_reset);

        var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        seg.Children.Add(_recent);
        seg.Children.Add(_hour);
        SetRow(seg, 1);
        SetColumn(seg, 2);
        Children.Add(seg);

        _recent.Click += (_, _) => SetRange(hour: false);
        _hour.Click += (_, _) => SetRange(hour: true);
        ToolTipService.SetToolTip(_hour, "Ten-second averages over the last hour");

        // -= first: WinUI can raise Loaded twice without an Unloaded between (a reparent), which
        // subscribed the static event twice and leaked the toolbar, and its page, until exit.
        Loaded += (_, _) => { AnyRangeChanged -= OnAnyRangeChanged; AnyRangeChanged += OnAnyRangeChanged; Sync(); };
        Unloaded += (_, _) => AnyRangeChanged -= OnAnyRangeChanged;
    }

    /// <summary>True when the chart should draw the hour-long history.</summary>
    public static bool ShowHour => AppSettings.Current.ChartRange == "hour";

    /// <summary>Text for the recent range, which depends on the sampling interval
    /// (300 samples at 2 s is 10 minutes).</summary>
    public static string RecentLabel()
    {
        double minutes = TelemetryHub.HistoryCapacity * TelemetryHub.Instance.Interval.TotalSeconds / 60;
        return minutes >= 1 ? $"{minutes:0.#} min" : $"{minutes * 60:0} s";
    }

    private static void SetRange(bool hour)
    {
        var s = AppSettings.Current;
        string v = hour ? "hour" : "recent";
        if (s.ChartRange != v) { s.ChartRange = v; s.Save(); }
        AnyRangeChanged?.Invoke(null, EventArgs.Empty);
    }

    private void OnAnyRangeChanged(object? sender, EventArgs e)
    {
        Sync();
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Sync()
    {
        _recent.Content = RecentLabel();
        _recent.IsChecked = !ShowHour;
        _hour.IsChecked = ShowHour;
        _from.Text = (ShowHour ? "1 hour" : RecentLabel()) + " ago";
    }

    /// <summary>Show the session statistics, each value formatted by <paramref name="fmt"/>.</summary>
    public void SetStats(SessionStats s, Func<double, string> fmt)
    {
        _stats.Text = s.Count == 0
            ? "Session statistics start with the first sample"
            : $"Since {ChartMath.SinceText(s.Since, DateTimeOffset.Now)}   min {fmt(s.Min)}  ·  avg {fmt(s.Mean)}  ·  peak {fmt(s.Max)}";
        ShowFullOnHover();
    }

    /// <summary>Show a custom statistics line (for charts with two series, like Network).</summary>
    public void SetStatsText(string text) { _stats.Text = text; ShowFullOnHover(); }

    // A narrow window trims the line; the whole of it stays readable on hover.
    private void ShowFullOnHover() => ToolTipService.SetToolTip(_stats, _stats.Text.Length > 0 ? _stats.Text : null);

    /// <summary>How long ago each point of the series <see cref="Series"/> returns was taken.</summary>
    public static Func<int, double> Age(MetricRing recent, BucketedRing hour) =>
        ShowHour ? hour.SecondsBack : recent.SecondsBack;

    /// <summary>The data for a chart: the recent ring or the hour buckets, per the range.</summary>
    public static (double[] Data, int Slots) Series(MetricRing recent, BucketedRing hour) =>
        ShowHour ? (hour.ToArray(), hour.Capacity) : (recent.ToArray(), recent.Capacity);
}
