using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PowerX.App.Services;
using PowerX.Core.Telemetry;

namespace PowerX.App.Controls;

/// <summary>
/// "What was busy then?" under a history chart: click a point of the chart, or press Show the peak
/// (the way there without a mouse), and it lists the programs that were using the most in those ten
/// seconds. From <see cref="TelemetryHub.Activity"/>, which is kept in memory for the last hour.
/// </summary>
public sealed class ActivityPanel : StackPanel
{
    private const int Rows = 6;

    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly HyperlinkButton _peak = new() { Content = "Show the peak", Padding = new Thickness(6, 2, 6, 3), FontSize = 12 };
    private readonly HyperlinkButton _close = new() { Content = "Hide", Padding = new Thickness(6, 2, 6, 3), FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly Grid _table = new() { ColumnSpacing = 16, RowSpacing = 5, Visibility = Visibility.Collapsed };
    private ResourceKind _kind;
    private AreaChart? _chart;

    public ActivityPanel()
    {
        Spacing = 6;
        var head = new Grid { ColumnSpacing = 4 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_peak, 1);
        Grid.SetColumn(_close, 2);
        head.Children.Add(_title);
        head.Children.Add(_peak);
        head.Children.Add(_close);
        Children.Add(head);

        foreach (double width in new[] { double.NaN, 64, 84, 84 })
            _table.ColumnDefinitions.Add(new ColumnDefinition { Width = double.IsNaN(width) ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        Children.Add(_table);

        // The answer appears away from the button that asked for it, so a screen reader is told.
        AutomationProperties.SetLiveSetting(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _close.Click += (_, _) => { Hide(); _peak.Focus(FocusState.Programmatic); };
        Hide();
    }

    public void Attach(AreaChart chart, ResourceKind kind)
    {
        _kind = kind;
        _chart = chart;
        chart.SampleInvoked += ShowAt;
        ToolTipService.SetToolTip(_peak, kind == ResourceKind.Memory
            ? "The programs that were running when memory use was highest in the time shown"
            : "The programs that were running when the processor was busiest in the time shown");
        _peak.Click += (_, _) =>
        {
            // The highest point of the chart itself, as if it had been clicked. The programs' own sum
            // peaks elsewhere (it leaves out Windows' share and programs that have already ended), and
            // the time shown is longer than capacity times interval after sampling in the background.
            var hub = TelemetryHub.Instance;
            bool memory = kind == ResourceKind.Memory;
            double back;
            if (ChartToolbar.ShowHour)
            {
                var ring = memory ? hub.MemHour : hub.CpuHour;
                back = Back(ring.ToArray(), ring.SecondsBack);
            }
            else
            {
                var ring = memory ? hub.MemHistory : hub.CpuHistory;
                back = Back(ring.ToArray(), ring.SecondsBack);
            }
            if (back < 0) Show(null); else ShowAt(back);

            static double Back(double[] data, Func<int, double> secondsBack)
            {
                int i = ChartMath.Highest(data);
                return i < 0 ? -1 : secondsBack(data.Length - 1 - i);
            }
        };
    }

    /// <summary>Show the moment so many seconds before the newest sample, and mark it on the chart.
    /// Without the mark nothing told which point of the chart the list belonged to.</summary>
    private void ShowAt(double secondsBack)
    {
        var history = TelemetryHub.Instance.Activity;
        long ticks = history.LatestTicks - (long)(secondsBack * TimeSpan.TicksPerSecond);
        var moment = history.At(ticks);
        Show(moment);
        if (_chart is null) return;
        if (moment is null) { _chart.MarkedAge = null; return; }
        long bucket = TelemetryHub.HourBucket.Ticks;
        // The hour view counts from the start of its newest ten seconds, not from the newest sample.
        _chart.MarkedAge = () => (ChartToolbar.ShowHour
            ? (history.LatestTicks / bucket - ticks / bucket) * bucket
            : history.LatestTicks - ticks) / (double)TimeSpan.TicksPerSecond;
    }

    private void Hide()
    {
        if (_chart is not null) _chart.MarkedAge = null;
        _table.Visibility = _close.Visibility = Visibility.Collapsed;
        _title.Text = "Click the chart to see what was running at that moment.";
        _title.Foreground = AppResources.Brush("TextFillColorSecondaryBrush");
    }

    private void Show(ActivityMoment? moment)
    {
        _close.Visibility = Visibility.Visible;
        _title.Foreground = AppResources.Brush("TextFillColorPrimaryBrush");
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        if (moment is null)
        {
            _table.Visibility = Visibility.Collapsed;
            _title.Text = "Nothing was recorded at that moment. The list goes back an hour and is not kept when PowerX closes.";
            Announce();
            return;
        }

        string time = moment.From.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        _title.Text = _kind == ResourceKind.Memory
            ? $"Using the most memory at {time}"
            : $"Using the most processor time at {time}, when programs used {moment.CpuPercent:0}% together";
        AddRow("Program", "CPU", "Memory", "Disk and other", header: true);
        foreach (var r in (_kind == ResourceKind.Memory ? moment.TopMemory : moment.TopCpu).Take(Rows))
            AddRow(r.Processes > 1 ? $"{r.Name} ({r.Processes})" : r.Name,
                r.CpuPercent < 0.05 ? "—" : $"{r.CpuPercent:0.0}%", Fmt.Bytes(r.MemoryBytes), Fmt.Rate(r.IoBytesPerSec), header: false);
        _table.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(_table, "Averages over ten seconds. A program that ran only for an instant can be missing.");
        AutomationProperties.SetName(_table, _title.Text);
        Announce();
    }

    private void Announce() =>
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(_title)
            ?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);

    private void AddRow(string name, string cpu, string memory, string io, bool header)
    {
        int row = _table.RowDefinitions.Count;
        _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] cells = [name, cpu, memory, io];
        for (int i = 0; i < cells.Length; i++)
        {
            var text = new TextBlock
            {
                Text = cells[i], Style = (Style)AppResources.Get("NumberStyle"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            };
            if (header) text.Foreground = AppResources.Brush("TextFillColorSecondaryBrush");
            Grid.SetRow(text, row);
            Grid.SetColumn(text, i);
            _table.Children.Add(text);
        }
    }
}
