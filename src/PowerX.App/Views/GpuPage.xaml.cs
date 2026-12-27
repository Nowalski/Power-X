using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Telemetry;

namespace PowerX.App.Views;

public sealed partial class GpuPage : Page
{
    private readonly ObservableCollection<CoreVm> _engines = [];
    private IDisposable? _subscription;
    private ulong _vramTotal;
    private readonly Dictionary<long, AdapterCardRefs> _adapterCards = [];
    private readonly Dictionary<long, ulong> _adapterVramTotal = [];
    private readonly List<long?> _pickerLuids = [];   // null = Combined; parallel to AdapterPicker's items
    private long? _selectedLuid;                       // null = Combined
    private GpuMetrics? _lastGpu;

    private sealed record AdapterCardRefs(Border Card, Controls.LoadBar Bar, TextBlock Percent, TextBlock Vram, TextBlock Engine);

    public GpuPage()
    {
        InitializeComponent();
        Spark.Resource = ResourceKind.Gpu;
        Spark.MaxLabel = "100%";
        Spark.HoverValue = v => $"{v:0}%";
        Engines.ItemsSource = _engines;
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        // Redraw at once when the range changes (here or on another chart's toolbar), as the CPU,
        // Memory and Network pages do; the chart otherwise kept the old range until the next tick.
        Range.RangeChanged += (_, _) => { if (_lastGpu is { } g) RenderHero(g); };
        SetupAdapters();
    }

    /// <summary>The adapter list version the name, spec, cards and picker were built from.</summary>
    private int _adaptersVersion = -1;

    /// <summary>
    /// Everything on the page that depends on which GPUs there are. Built again when the list
    /// changes under the page (a driver update or GPU reset gives an adapter a new LUID, an eGPU
    /// comes or goes); the picker keeps the chosen GPU when it is still there.
    /// </summary>
    private void SetupAdapters()
    {
        _adaptersVersion = TelemetryHub.Instance.GpuAdaptersVersion;
        var adapters = TelemetryHub.Instance.GpuAdapters;
        var primary = adapters.OrderByDescending(a => a.DedicatedMemoryTotal).FirstOrDefault();
        // The picker and adapter cards already name each GPU. Repeating every name here
        // wrapped the suffix of the last adapter onto a line of its own on narrow windows.
        AdapterName.Text = adapters.Count > 1
            ? $"{adapters.Count} graphics adapters"
            : primary?.Name ?? "Display adapter";
        // The hero card's VRAM bar is a combined used/total across every adapter (matching how
        // the blended utilisation number above it works), so it needs every adapter's capacity,
        // not just the biggest one's.
        _vramTotal = adapters.Aggregate(0UL, (sum, a) => sum + a.DedicatedMemoryTotal);
        _adapterVramTotal.Clear();
        foreach (var a in adapters.Where(a => a.Luid != 0)) _adapterVramTotal[a.Luid] = a.DedicatedMemoryTotal;

        if (adapters.Count > 1)
        {
            BuildAdapterCards(adapters);
            BuildPicker(adapters, primary);
        }
        else
        {
            AdapterCards.Children.Clear();
            _adapterCards.Clear();
            AdaptersSection.Visibility = Visibility.Collapsed;
            _pickerLuids.Clear();
            AdapterPicker.Visibility = Visibility.Collapsed;
            _selectedLuid = null;
        }
        RenderSpec();
    }

    /// <summary>The Adapter card: the GPU picked above, or the main one for "Combined". It used to
    /// stay on the main GPU, so its driver was shown under another GPU's name.</summary>
    private void RenderSpec()
    {
        var adapters = TelemetryHub.Instance.GpuAdapters;
        var a = (_selectedLuid is { } luid ? adapters.FirstOrDefault(x => x.Luid == luid) : null)
                ?? adapters.OrderByDescending(x => x.DedicatedMemoryTotal).FirstOrDefault();
        if (a is null)
        {
            Spec.ItemsSource = new List<NameValueVm> { NV("Adapter", "Windows did not report a graphics adapter") };
            return;
        }
        var spec = new List<NameValueVm>();
        if (adapters.Count > 1) spec.Add(NV("Name", a.Name));
        spec.Add(NV("Driver version", string.IsNullOrWhiteSpace(a.DriverVersion) ? "Not reported" : a.DriverVersion));
        spec.Add(NV("Dedicated memory", a.DedicatedMemoryTotal > 0 ? Fmt.Bytes(a.DedicatedMemoryTotal) : "None reported"));
        if (a.CurrentResolution.W > 0)
            spec.Add(NV("Current mode", $"{a.CurrentResolution.W} × {a.CurrentResolution.H}"
                                        + (a.RefreshHz > 0 ? $" @ {a.RefreshHz} Hz" : "")));
        if (adapters.Count > 1)
            spec.Add(NV("Other adapters", string.Join(", ", adapters.Where(x => x != a).Select(x => x.Name))));
        Spec.ItemsSource = spec;
    }

    // A picker to choose which GPU's numbers drive the hero gauge/chart/engine list — defaults to
    // the same adapter the page always showed before per-adapter data existed (the one with the
    // most VRAM), not "Combined", so nothing changes for someone who never touches it.
    private void BuildPicker(IReadOnlyList<GpuAdapter> adapters, GpuAdapter? primary)
    {
        // On a rebuild, the GPU the user picked stays picked if it is still in the list (and
        // "Combined" stays Combined); otherwise the default applies.
        bool rebuilding = _pickerLuids.Count > 0;
        long? keep = _selectedLuid;
        _pickerLuids.Clear();

        var items = new List<string> { "Combined" };
        _pickerLuids.Add(null);
        int defaultIndex = 0;
        foreach (var a in adapters.Where(a => a.Luid != 0))
        {
            items.Add(a.Name);
            _pickerLuids.Add(a.Luid);
            if (primary is not null && a.Luid == primary.Luid) defaultIndex = items.Count - 1;
        }
        if (rebuilding && _pickerLuids.IndexOf(keep) is int kept and >= 0) defaultIndex = kept;
        AdapterPicker.ItemsSource = items;
        AdapterPicker.Visibility = Visibility.Visible;
        AdapterPicker.SelectedIndex = defaultIndex;
        _selectedLuid = _pickerLuids[defaultIndex];
    }

    private void AdapterPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int i = AdapterPicker.SelectedIndex;
        _selectedLuid = i >= 0 && i < _pickerLuids.Count ? _pickerLuids[i] : null;
        RenderSpec();
        if (_lastGpu is { } g) RenderHero(g);
    }

    // GPUs with more than one real adapter (integrated + discrete is the common case) get one
    // card per GPU below the hero — an always-visible overview regardless of which one the
    // picker above has selected.
    //
    // A card stays hidden until a sample carries usage for its adapter, and the section stays
    // hidden until at least one card has some. The adapter list comes from DXGI but the numbers
    // from performance counters, and an adapter can have no counters (or a sample can carry no
    // per-adapter data at all), which used to leave a card with a name, an empty bar and blank
    // lines where the numbers go.
    private void BuildAdapterCards(IReadOnlyList<GpuAdapter> adapters)
    {
        AdaptersSection.Visibility = Visibility.Collapsed;
        AdapterCards.Children.Clear();
        _adapterCards.Clear();

        foreach (var a in adapters.Where(a => a.Luid != 0))
        {
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = a.Name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var loadRow = new Grid { ColumnSpacing = 10 };
            loadRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            loadRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bar = new Controls.LoadBar { Resource = ResourceKind.Gpu, VerticalAlignment = VerticalAlignment.Center };
            var pct = new TextBlock { Style = (Style)AppResources.Get("NumberStyle"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pct, 1);
            loadRow.Children.Add(bar);
            loadRow.Children.Add(pct);
            body.Children.Add(loadRow);

            var vram = new TextBlock { FontSize = 12, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") };
            var engine = new TextBlock { FontSize = 12, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") };
            body.Children.Add(vram);
            body.Children.Add(engine);

            var card = new Border { Style = (Style)AppResources.Get("CardStyle"), Child = body, Visibility = Visibility.Collapsed };
            AdapterCards.Children.Add(card);
            _adapterCards[a.Luid] = new AdapterCardRefs(card, bar, pct, vram, engine);
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    protected override void OnNavigatedFrom(NavigationEventArgs e) => _subscription?.Dispose();

    private void OnTick(object? sender, EventArgs e)
    {
        if (TelemetryHub.Instance.GpuAdaptersVersion != _adaptersVersion) SetupAdapters();

        var res = TelemetryHub.Instance.LastGpu;
        if (res is null) return;

        if (!res.HasValue)
        {
            UnavailableCard.Visibility = Visibility.Visible;
            UnavailableText.Text = "GPU performance counters are not available on this system. " + (res.Detail ?? "");
            // Nothing from the last good sample may stay on screen as if it were current.
            _lastGpu = null;
            ShowNoData("");
            AdaptersSection.Visibility = Visibility.Collapsed;
            foreach (var c in _adapterCards.Values) c.Card.Visibility = Visibility.Collapsed;
            return;
        }
        UnavailableCard.Visibility = Visibility.Collapsed;

        var g = res.Value!;
        _lastGpu = g;
        RenderHero(g);

        foreach (var au in g.Adapters)
        {
            if (!_adapterCards.TryGetValue(au.Luid, out var refs)) continue;
            refs.Card.Visibility = Visibility.Visible;
            AdaptersSection.Visibility = Visibility.Visible;
            refs.Bar.Value = au.UtilizationPercent;
            refs.Percent.Text = $"{au.UtilizationPercent:0}%";
            refs.Vram.Text = MemoryText(au.DedicatedMemoryUsed, au.DedicatedMemoryTotal, au.SharedMemoryUsed);
            string top = GpuEngineList.Busiest(au.Engines);
            refs.Engine.Text = top.Length > 0 ? top : "idle";
        }
    }

    /// <summary>One line on a GPU's memory. One without any of its own works in the PC's memory, and
    /// "VRAM 0 B" read as nothing in use.</summary>
    internal static string MemoryText(ulong used, ulong total, ulong shared) =>
        total > 0 ? $"VRAM {Fmt.Bytes(used)} / {Fmt.Bytes(total)}"
        : used > 0 || shared == 0 ? $"VRAM {Fmt.Bytes(used)}"
        : $"shared {Fmt.Bytes(shared)}";

    private void ShowNoData(string reason)
    {
        Gauge.Value = 0;
        Gauge.ValueText = "n/a";
        OverallSub.Text = reason;
        Spark.SetData([], 100);
        Range.SetStatsText("");
        SyncEngines([]);
        VramBar.Visibility = Visibility.Collapsed;
        VramText.Text = "Not available";
        SharedText.Text = "";
    }

    // Drives the hero gauge/chart/engine list/VRAM bar from either the blended totals or one
    // specific adapter, depending on what AdapterPicker has selected.
    private void RenderHero(GpuMetrics g)
    {
        var selected = _selectedLuid is { } luid ? g.Adapters.FirstOrDefault(a => a.Luid == luid) : null;
        bool showingOne = selected is not null;
        // The picked GPU has no counters while others do: the totals of all GPUs must not appear
        // under its name.
        if (_selectedLuid is not null && !showingOne && g.Adapters.Count > 0)
        {
            ShowNoData("no usage data");
            return;
        }
        var hub = TelemetryHub.Instance;

        double util = showingOne ? selected!.UtilizationPercent : g.UtilizationPercent;
        var engines = showingOne ? selected!.Engines : g.Engines;
        ulong used = showingOne ? selected!.DedicatedMemoryUsed : g.DedicatedMemoryUsed;
        ulong shared = showingOne ? selected!.SharedMemoryUsed : g.SharedMemoryUsed;
        ulong total = showingOne ? _adapterVramTotal.GetValueOrDefault(selected!.Luid) : _vramTotal;
        var history = showingOne ? hub.GpuAdapterHistory.GetValueOrDefault(selected!.Luid, hub.GpuHistory) : hub.GpuHistory;
        var hour = showingOne ? hub.GpuAdapterHour.GetValueOrDefault(selected!.Luid, hub.GpuHour) : hub.GpuHour;
        var session = showingOne ? hub.GpuAdapterSession.GetValueOrDefault(selected!.Luid, hub.GpuSession) : hub.GpuSession;

        Gauge.Value = util;
        Gauge.ValueText = $"{util:0}%";
        string busiest = GpuEngineList.Busiest(engines);
        OverallSub.Text = !showingOne && g.Adapters.Count > 1
            ? string.Join("  ·  ", new[] { busiest, $"combined across {g.Adapters.Count} GPUs" }.Where(s => s.Length > 0))
            : busiest;
        var (data, slots) = Controls.ChartToolbar.Series(history, hour);
        Spark.Slots = slots;
        Spark.HoverAge = Controls.ChartToolbar.Age(history, hour);
        Spark.SetData(data, 100);
        Range.SetStats(session, v => $"{v:0}%");

        SyncEngines(engines);

        VramText.Text = total > 0 ? $"{Fmt.Bytes(used)} / {Fmt.Bytes(total)}" : used > 0 ? Fmt.Bytes(used) : "None";
        VramBar.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;   // no total, no share to draw
        VramBar.Value = total > 0 ? Math.Clamp(100.0 * used / total, 0, 100) : 0;
        SharedText.Text = $"Shared memory in use: {Fmt.Bytes(shared)}";
    }

    // GPUs expose ~20 engine types, most permanently idle (OFA, JPEG decode, timers…).
    private void SyncEngines(IReadOnlyList<GpuEngineLoad> engines)
    {
        var shown = GpuEngineList.Pick(engines);

        EnginesEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        while (_engines.Count < shown.Count) _engines.Add(new CoreVm(_engines.Count));
        while (_engines.Count > shown.Count) _engines.RemoveAt(_engines.Count - 1);
        for (int i = 0; i < shown.Count; i++)
        {
            _engines[i].SetLabel(shown[i].Engine);
            _engines[i].Usage = shown[i].Percent;
        }
    }

    private static NameValueVm NV(string n, string v) => new() { Name = n, Value = v };
}
