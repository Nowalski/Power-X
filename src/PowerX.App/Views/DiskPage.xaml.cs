using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Controls;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Telemetry;

namespace PowerX.App.Views;

public sealed partial class DiskPage : Page
{
    private sealed record Card(FrameworkElement Root, TextBlock Name, TextBlock Model, AreaChart Chart, TextBlock[] Values);

    private static readonly string[] Labels = ["Active", "Read", "Write", "Response", "Queue"];

    private readonly Dictionary<int, Card> _cards = [];
    private IReadOnlyList<PhysicalDiskInfo> _hardware = [];
    private IDisposable? _subscription;

    public DiskPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        Spark.Resource = ReadSpark.Resource = WriteSpark.Resource = ResourceKind.Disk;
        WriteSpark.Dashed = true;
        Spark.MaxLabel = "100%";
        Spark.HoverValue = v => $"{v:0}%";
        ReadSpark.HoverValue = WriteSpark.HoverValue = Fmt.Rate;
        Range.RangeChanged += (_, _) => DrawCharts();
        _ = LoadHardwareAsync();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    protected override void OnNavigatedFrom(NavigationEventArgs e) => _subscription?.Dispose();

    private int _hardwareGen;

    /// <summary>The disks' model names. The counters know only their numbers.</summary>
    private async Task LoadHardwareAsync()
    {
        int gen = ++_hardwareGen;
        try
        {
            var disks = DemoData.Active ? DemoData.PhysicalDisks() : await Task.Run(StorageInfo.PhysicalDisks);
            if (gen != _hardwareGen) return;   // disks changed again meanwhile: this may be the old one
            _hardware = disks;
            if (TelemetryHub.Instance.LastDisk?.Value is { } m) RenderDisks(m);
        }
        catch (Exception ex) { App.Log("Disk.Hardware", ex); }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var hub = TelemetryHub.Instance;
        if (hub.LastDisk is null) return;
        var m = hub.LastDisk.Value;
        UnavailableCard.Visibility = m is null ? Visibility.Visible : Visibility.Collapsed;
        if (m is null)
        {
            Gauge.Value = 0;   // no arc left over from the last sample
            Gauge.ValueText = "n/a";
            Sub.Text = "";
            ReadValue.Text = WriteValue.Text = "—";
            foreach (var card in _cards.Values)
                foreach (var v in card.Values) v.Text = "—";
            return;
        }

        Gauge.Value = m.ActivePercent;
        Gauge.ValueText = $"{m.ActivePercent:0}%";
        Sub.Text = m.Disks.Count > 1 ? "busiest: " + m.Disks.MaxBy(d => d.ActivePercent)!.Name : "";
        ReadValue.Text = Rate(m.ReadBytesPerSec);
        WriteValue.Text = Rate(m.WriteBytesPerSec);
        Range.SetStats(hub.DiskSession, v => $"{v:0}%");
        RenderDisks(m);
        DrawCharts();
    }

    private static string Rate(double? value) => value is { } rate ? Fmt.Rate(rate) : "—";

    private void DrawCharts()
    {
        var hub = TelemetryHub.Instance;
        Draw(Spark, hub.DiskHistory, hub.DiskHour, 100);
        // One scale for both, so the two can be compared.
        double max = Math.Max(1024 * 1024, 1.15 * Math.Max(
            ChartToolbar.Series(hub.DiskReadHistory, hub.DiskReadHour).Data.DefaultIfEmpty(0).Max(),
            ChartToolbar.Series(hub.DiskWriteHistory, hub.DiskWriteHour).Data.DefaultIfEmpty(0).Max()));
        ReadSpark.MaxLabel = WriteSpark.MaxLabel = Fmt.Rate(max);
        Draw(ReadSpark, hub.DiskReadHistory, hub.DiskReadHour, max);
        Draw(WriteSpark, hub.DiskWriteHistory, hub.DiskWriteHour, max);
        foreach (var (number, card) in _cards)
            if (hub.DiskActivity.For(number) is { } history)
                Draw(card.Chart, history.Recent, history.Hour, 100);
    }

    private static void Draw(AreaChart chart, MetricRing recent, BucketedRing hour, double max)
    {
        var (data, slots) = ChartToolbar.Series(recent, hour);
        chart.Slots = slots;
        chart.HoverAge = ChartToolbar.Age(recent, hour);
        chart.SetData(data, max);
    }

    /// <summary>One card per disk, changed in place while the same disks are there.</summary>
    private void RenderDisks(DiskMetrics m)
    {
        if (_cards.Count != m.Disks.Count || m.Disks.Any(d => !_cards.ContainsKey(d.Number)))
        {
            // A disk came or went. Its number may now belong to another drive, which would be shown
            // under the old one's model and size: ask again, and show neither until the answer is in.
            if (_cards.Count > 0)
            {
                _hardware = [];
                _ = LoadHardwareAsync();
            }
            _cards.Clear();
            Disks.Children.Clear();
            foreach (var d in m.Disks) Disks.Children.Add((_cards[d.Number] = MakeCard()).Root);
        }
        foreach (var d in m.Disks)
        {
            var card = _cards[d.Number];
            card.Name.Text = d.Name;
            card.Model.Text = _hardware.FirstOrDefault(h => h.Number == d.Number) is { } hw
                ? string.Join("  ·  ", new[] { hw.Name, Kind(hw), hw.SizeBytes > 0 ? Fmt.Bytes(hw.SizeBytes) : "" }.Where(s => s.Length > 0))
                : "";
            string[] values =
            [
                $"{d.ActivePercent:0}%", Rate(d.ReadBytesPerSec), Rate(d.WriteBytesPerSec),
                d.ResponseMs is { } ms ? $"{ms:0.0} ms" : "—", d.QueueLength is { } queue ? $"{queue:0}" : "—",
            ];
            for (int i = 0; i < values.Length; i++) card.Values[i].Text = values[i];
        }
    }

    private static string Kind(PhysicalDiskInfo d) =>
        string.Join(" ", new[] { d.BusType, d.MediaType }.Where(s => s != "Unknown"));

    private static Card MakeCard()
    {
        var name = new TextBlock { Style = (Style)AppResources.Get("BodyStrongTextBlockStyle") };
        var model = new TextBlock { Style = (Style)AppResources.Get("MutedStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        var chart = new AreaChart { Height = 56, Resource = ResourceKind.Disk, Slots = TelemetryHub.HistoryCapacity, HoverValue = v => $"{v:0}%" };
        var values = new TextBlock[Labels.Length];
        var figures = new Grid { ColumnSpacing = 12 };
        for (int i = 0; i < Labels.Length; i++)
        {
            figures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            values[i] = new TextBlock { Text = "—", Style = (Style)AppResources.Get("NumberStyle"), FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = new StackPanel { Children = { new TextBlock { Text = Labels[i], Style = (Style)AppResources.Get("MutedStyle") }, values[i] } };
            Grid.SetColumn(cell, i);
            figures.Children.Add(cell);
        }
        var root = new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Child = new StackPanel { Spacing = 12, Children = { new StackPanel { Children = { name, model } }, chart, figures } },
        };
        return new Card(root, name, model, chart, values);
    }
}
