using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Telemetry;

namespace PowerX.App.Views;

public sealed partial class CpuPage : Page
{
    private readonly ObservableCollection<CoreVm> _cores = [];
    private IDisposable? _subscription;

    public CpuPage()
    {
        InitializeComponent();
        Spark.Resource = ResourceKind.Cpu;
        Activity.Attach(Spark, ResourceKind.Cpu);
        Spark.MaxLabel = "100%";
        Spark.HoverValue = v => $"{v:0}%";
        Cores.ItemsSource = _cores;
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        Range.RangeChanged += (_, _) => DrawChart();

        var ci = TelemetryHub.Instance.CpuInfo;
        if (ci is not null)
        {
            CpuName.Text = ci.Name;
            SpecEmpty.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            // No-break spaces inside each size, so a narrow card wraps between caches and never
            // between a number and its unit.
            string caches = string.Join("   ",
                new[] { ci.L1, ci.L2, ci.L3 }
                    .Where(c => c is not null)
                    .Select(c => $"L{c!.Level} {Fmt.Bytes(c.TotalBytes)}".Replace(' ', '\u00A0')));

            Spec.ItemsSource = new List<NameValueVm>
            {
                NV("Vendor", string.IsNullOrWhiteSpace(ci.Vendor) ? NotReported : ci.Vendor),
                NV("Base speed", ci.BaseClockMhz > 0 ? $"{ci.BaseClockMhz / 1000.0:0.00} GHz" : NotReported),
                NV("Max speed", ci.MaxClockMhz > 0 ? $"{ci.MaxClockMhz / 1000.0:0.00} GHz" : NotReported),
                NV("Sockets", ci.Packages.ToString()),
                NV("Cores", ci.PhysicalCores.ToString()),
                NV("Logical processors", ci.LogicalProcessors.ToString()),
                NV("SMT (Hyper-Threading)", ci.HyperThreading ? "On" : "Off or not supported"),
                NV("Hybrid cores", ci.IsHybrid ? $"{ci.PerformanceCores} performance + {ci.EfficiencyCores} efficiency" : "No"),
                NV("Virtualization", ci.VirtualizationFirmwareEnabled ? "Enabled in firmware" : ci.HypervisorPresent ? "In use by Hyper-V or another hypervisor" : "Not enabled in firmware"),
                NV("SLAT / nested paging", ci.SecondLevelAddressTranslation ? "Supported" : NotReported),
                NV("Cache", string.IsNullOrEmpty(caches) ? NotReported : caches),
            };
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    protected override void OnNavigatedFrom(NavigationEventArgs e) => _subscription?.Dispose();

    private void OnTick(object? sender, EventArgs e)
    {
        var hub = TelemetryHub.Instance;
        if (hub.LastCpu?.Value is not { } cpu)
        {
            if (hub.LastCpu is null) return;
            Gauge.Value = 0;   // no arc left over from the last sample
            Gauge.ValueText = "n/a";
            OverallSub.Text = "";
            _cores.Clear();   // the last sample's bars would read as current ones
            Detail.Text = "Windows did not return processor usage. PowerX keeps trying.";
            return;
        }

        Gauge.Value = cpu.TotalUsagePercent;
        Gauge.ValueText = $"{cpu.TotalUsagePercent:0}%";
        OverallSub.Text = $"kernel {cpu.KernelUsagePercent:0.0}%";
        Detail.Text = $"{cpu.ProcessCount:N0} processes  ·  {cpu.ThreadCount:N0} threads  ·  {cpu.HandleCount:N0} handles  ·  up {Fmt.Duration(cpu.Uptime)}";
        DrawChart();
        Range.SetStats(hub.CpuSession, v => $"{v:0}%");

        var per = cpu.PerLogicalProcessor;
        while (_cores.Count < per.Count) _cores.Add(new CoreVm(_cores.Count));
        while (_cores.Count > per.Count) _cores.RemoveAt(_cores.Count - 1);
        for (int i = 0; i < per.Count; i++) _cores[i].Usage = per[i];

        // The two cards end on one line, as on Memory and GPU. Not with very many processors: the
        // specification card would be stretched to a tall, mostly empty box.
        var align = per.Count <= 32 ? Microsoft.UI.Xaml.VerticalAlignment.Stretch : Microsoft.UI.Xaml.VerticalAlignment.Top;
        SpecCard.VerticalAlignment = CoresCard.VerticalAlignment = align;
    }

    private void DrawChart()
    {
        var (data, slots) = Controls.ChartToolbar.Series(TelemetryHub.Instance.CpuHistory, TelemetryHub.Instance.CpuHour);
        Spark.Slots = slots;
        Spark.HoverAge = Controls.ChartToolbar.Age(TelemetryHub.Instance.CpuHistory, TelemetryHub.Instance.CpuHour);
        Spark.SetData(data, 100);
    }

    private const string NotReported = "Not reported";

    private static NameValueVm NV(string n, string v) => new() { Name = n, Value = v };
}
