using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Telemetry;

namespace PowerX.App.Views;

public sealed partial class MemoryPage : Page
{
    private static readonly string[] Rows =
        ["In use", "Available", "Cached", "Committed", "Commit limit", "Paged pool", "Non-paged pool"];

    private readonly ObservableCollection<NameValueVm> _breakdown = [];
    private IDisposable? _subscription;

    public MemoryPage()
    {
        InitializeComponent();
        Spark.Resource = ResourceKind.Memory;
        InUseKey.Fill = CachedKey.Fill = Design.ResourceBrush(ResourceKind.Memory);
        Activity.Attach(Spark, ResourceKind.Memory);
        Spark.MaxLabel = "100%";
        Spark.HoverValue = v => $"{v:0}%";
        foreach (var r in Rows) _breakdown.Add(new NameValueVm { Name = r });
        Breakdown.ItemsSource = _breakdown;
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        Range.RangeChanged += (_, _) => DrawChart();
        _ = LoadHardwareAsync();
    }

    private void DrawChart()
    {
        var (data, slots) = Controls.ChartToolbar.Series(TelemetryHub.Instance.MemHistory, TelemetryHub.Instance.MemHour);
        Spark.Slots = slots;
        Spark.HoverAge = Controls.ChartToolbar.Age(TelemetryHub.Instance.MemHistory, TelemetryHub.Instance.MemHour);
        Spark.SetData(data, 100);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    protected override void OnNavigatedFrom(NavigationEventArgs e) => _subscription?.Dispose();

    private static Color InUseColor => Design.ResourceColor(ResourceKind.Memory);
    private static Color CachedColor => InUseColor with { A = 0x80 };
    private static readonly Color FreeColor = Color.FromArgb(0x40, 0x88, 0x88, 0x88);

    /// <summary>RAM as one bar: in use, the cached part of what is available, and the rest.</summary>
    private void ShowComposition(ulong inUse, ulong available, ulong cached)
    {
        cached = Math.Min(cached, available);
        Composition.SetSegments(
        [
            new("In use", inUse, InUseColor),
            new("Cached", cached, CachedColor),
            new("Free", available - cached, FreeColor),
        ]);
        Legend.Visibility = Visibility.Visible;
    }

    private async Task LoadHardwareAsync()
    {
        try
        {
            var hw = await TelemetryHub.Instance.GetMemoryHardwareAsync();
            string type = KnownType(hw.DominantType);
            string speed = hw.EffectiveSpeedMtps > 0 ? $"{hw.EffectiveSpeedMtps} MT/s" : "";
            string size = Fmt.Bytes(hw.TotalPhysicalBytes);
            HwSummary.Text = string.Join(" · ", new[]
            {
                type.Length > 0 ? $"{size} {type}" : size,
                speed.Length > 0 ? speed : type.Length > 0 ? "speed not reported" : "type and speed not reported",
                hw.SlotsTotal > 0 ? $"{hw.SlotsUsed} of {hw.SlotsTotal} slots used" : "",
            }.Where(s => s.Length > 0));

            if (hw.Modules.Count > 0)
            {
                var items = new List<NameValueVm>();
                bool described = false;   // any type or speed at all
                int number = 0;
                foreach (var m in hw.Modules)
                {
                    number++;
                    // "Rated" only beside a configured speed that differs from it. Without a
                    // configured speed the rated one is what is shown, and it used to follow
                    // itself: "3200 MT/s (rated 3200)". Neither known: say so, not "0 MT/s".
                    int running = m.ConfiguredSpeedMtps > 0 ? m.ConfiguredSpeedMtps : m.SpeedMtps;
                    string rated = m.ConfiguredSpeedMtps > 0 && m.SpeedMtps > 0 && m.SpeedMtps != m.ConfiguredSpeedMtps
                        ? $" (rated {m.SpeedMtps})" : "";
                    string speedText = running > 0 ? $"{running} MT/s{rated}" : "";
                    string kind = KnownType(m.Type);
                    described |= kind.Length > 0 || running > 0;
                    string maker = string.Join(" ", new[] { m.Manufacturer, m.PartNumber }.Where(IsReal));
                    // One line of what is known; a part the firmware left out is left out here.
                    string facts = string.Join(" · ", new[]
                    {
                        Fmt.Bytes(m.CapacityBytes), kind, speedText, IsReal(m.FormFactor) ? m.FormFactor : "",
                    }.Where(s => s.Length > 0));
                    items.Add(new NameValueVm
                    {
                        // Virtual machines label theirs "M0001", which says nothing on its own.
                        Name = kind.Length == 0 && running <= 0 ? $"Module {number} ({m.Slot})" : m.Slot,
                        Value = facts + (maker.Length > 0 ? $"\n{maker}" : ""),
                    });
                }
                if (hw.MaxCapacityBytes > 0)
                    items.Add(new NameValueVm { Name = "Max capacity", Value = Fmt.Bytes(hw.MaxCapacityBytes) });
                Modules.ItemsSource = items;
                ModulesNote.Visibility = described ? Visibility.Collapsed : Visibility.Visible;
                ModulesCard.Visibility = Visibility.Visible;
                AboutCard.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception)
        {
            HwSummary.Text = "Hardware details are not available";
        }
    }

    /// <summary>The memory type, or empty when the firmware did not name one. SMBIOS uses 1 for
    /// "other" and 2 for "unknown", which came through as "Type 1" and "Type 2".</summary>
    private static string KnownType(string type) => type is "Type 1" or "Type 2" || !IsReal(type) ? "" : type;

    private static bool IsReal(string? s) =>
        !string.IsNullOrWhiteSpace(s)
        && !s.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("None", StringComparison.OrdinalIgnoreCase);

    private void OnTick(object? sender, EventArgs e)
    {
        if (TelemetryHub.Instance.LastMemory?.Value is not { } m)
        {
            if (TelemetryHub.Instance.LastMemory is null) return;
            Gauge.Value = 0;   // no arc or bar left over from the last sample
            Gauge.ValueText = "n/a";
            Sub.Text = "Not available";
            Composition.SetSegments([]);
            Legend.Visibility = Visibility.Collapsed;
            foreach (var row in _breakdown) row.Value = "—";
            return;
        }

        Gauge.Value = m.UsedPercent;
        Gauge.ValueText = $"{m.UsedPercent:0}%";
        Sub.Text = $"{Fmt.Bytes(m.InUsePhysical)}\nof {Fmt.Bytes(m.TotalPhysical)}";
        DrawChart();
        Range.SetStats(TelemetryHub.Instance.MemSession, v => $"{v:0}%");

        ShowComposition(m.InUsePhysical, m.AvailablePhysical, m.CachedApprox);
        _breakdown[0].Value = Fmt.Bytes(m.InUsePhysical);
        _breakdown[1].Value = Fmt.Bytes(m.AvailablePhysical);
        _breakdown[2].Value = Fmt.Bytes(m.CachedApprox);
        _breakdown[3].Value = $"{Fmt.Bytes(m.CommitTotal)}  ({m.CommitPercent:0}%)";
        _breakdown[4].Value = Fmt.Bytes(m.CommitLimit);
        _breakdown[5].Value = Fmt.Bytes(m.PagedPool);
        _breakdown[6].Value = Fmt.Bytes(m.NonPagedPool);
    }
}
