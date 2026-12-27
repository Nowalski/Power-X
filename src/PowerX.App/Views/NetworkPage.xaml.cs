using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;

namespace PowerX.App.Views;

public sealed record ConnVm(string Name, string Proto, string Local, string Remote, string State, NetworkConnection Source)
{
    public string MenuName => $"More actions for {Name}, {Remote}";
}
public sealed record ListenVm(string Port, string Proto, string Process, string Bound, string Reach, Brush ReachBrush, NetworkConnection Source)
{
    public string MenuName => $"More actions for {Process}, port {Port}";
}
public sealed record ProcNetVm(string Name, string Down, string Up, string Total);

public sealed partial class NetworkPage : Page
{
    private IDisposable? _subscription;
    private int _tick;
    private string _connFilter = "";
    private IReadOnlyList<NetworkConnection> _connections = [];
    private bool _onPage;
    private bool _refreshingConnections;
    private bool _resolve;
    private CancellationTokenSource? _resolveCts;
    private Task? _resolving;

    public NetworkPage()
    {
        InitializeComponent();
        DownSpark.Resource = ResourceKind.Network;
        UpSpark.Resource = ResourceKind.Network;
        UpSpark.Dashed = true;
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        Range.RangeChanged += (_, _) => DrawCharts();
        DownSpark.HoverValue = UpSpark.HoverValue = Fmt.Rate;
        ProcNetList.ItemsSource = _procNet;
        ListenList.ItemsSource = _listen;
        Connections.ItemsSource = _conns;
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<ProcNetVm> _procNet = [];
    private readonly System.Collections.ObjectModel.ObservableCollection<ListenVm> _listen = [];
    private readonly System.Collections.ObjectModel.ObservableCollection<ConnVm> _conns = [];

    private void DrawCharts()
    {
        var hub = TelemetryHub.Instance;
        var (down, slots) = Controls.ChartToolbar.Series(hub.NetDownHistory, hub.NetDownHour);
        var (up, _) = Controls.ChartToolbar.Series(hub.NetUpHistory, hub.NetUpHour);
        // Both charts share one scale so download and upload can be compared by eye.
        // It moves in doublings and is written on the charts: a scale that followed the exact peak
        // had no number to go with it, so 5 KB/s and 50 MB/s drew the same picture.
        double peak = 0, scale = 64 * 1024;
        foreach (var v in down) if (v > peak) peak = v;
        foreach (var v in up) if (v > peak) peak = v;
        while (scale < peak && double.IsFinite(peak)) scale *= 2;
        DownSpark.MaxLabel = UpSpark.MaxLabel = Fmt.Rate(scale);
        DownSpark.Slots = UpSpark.Slots = slots;
        DownSpark.HoverAge = UpSpark.HoverAge = Controls.ChartToolbar.Age(hub.NetDownHistory, hub.NetDownHour);
        DownSpark.SetData(down, scale);
        UpSpark.SetData(up, scale);
    }

    private PowerX.Core.Telemetry.NetworkUsageEtw? _netUsage;
    private Dictionary<int, (long sent, long recv)> _lastNetTotals = new();
    private long _lastNetAt;   // Stopwatch: the wall clock can be set back between two readings

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _onPage = true;
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
        _ = LoadAdaptersAsync();

        if (!Services.DemoData.Active)
        {
            // One shared session for the app (see NetworkUsageSession); this page is one user of it.
            _holdsNetUsage = true;
            _ = AttachNetUsageAsync(NetworkUsageSession.AcquireAsync());
        }
        else
        {
            ProcNetCard.Visibility = Visibility.Visible;
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _onPage = false;
        _subscription?.Dispose();
        _diagCts?.Cancel();
        _resolveCts?.Cancel();
        _netUsage = null;
        if (_holdsNetUsage)
        {
            _holdsNetUsage = false;
            NetworkUsageSession.Release();
        }
    }

    /// <summary>This page counts as a user of the shared ETW session.</summary>
    private bool _holdsNetUsage;

    private async Task AttachNetUsageAsync(Task<PowerX.Core.Telemetry.NetworkUsageEtw?> session)
    {
        PowerX.Core.Telemetry.NetworkUsageEtw? etw;
        try { etw = await session; }
        catch (Exception ex) { App.Log("Network.Etw", ex); etw = null; }
        if (!_onPage) return;
        _netUsage = etw;
        if (etw is null) { ProcNetCard.Visibility = Visibility.Collapsed; return; }

        // The session may have been running since an earlier visit, and its totals count from
        // when it started: start the rates from what it has now, or the first tick would show
        // everything since then as one second's traffic.
        _lastNetTotals = etw.Totals().ToDictionary(t => t.Pid, t => (t.BytesSent, t.BytesReceived));
        _lastNetAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ProcNetCard.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- diagnostics

    private CancellationTokenSource? _diagCts;

    /// <summary>Enter in the host box pings it, the most common of the three.</summary>
    private void DiagHost_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || !PingButton.IsEnabled) return;
        e.Handled = true;
        Ping_Click(PingButton, new RoutedEventArgs());
    }

    private async void Ping_Click(object s, RoutedEventArgs e) =>
        await RunDiag(ct => PowerX.Core.Diagnostics.NetTools.PingAsync(DiagHost.Text.Trim(), 6, DiagLine, ct));

    private async void Trace_Click(object s, RoutedEventArgs e) =>
        await RunDiag(ct => PowerX.Core.Diagnostics.NetTools.TracerouteAsync(DiagHost.Text.Trim(), DiagLine, ct));

    private async void Dns_Click(object s, RoutedEventArgs e) =>
        await RunDiag(ct => PowerX.Core.Diagnostics.NetTools.DnsLookupAsync(DiagHost.Text.Trim(), DiagLine, ct));

    private void DiagStop_Click(object s, RoutedEventArgs e) => _diagCts?.Cancel();

    private void DiagLine(string line) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            DiagOut.Text += line + "\n";
            DiagOut.Select(DiagOut.Text.Length, 0);
        });

    private async Task RunDiag(Func<CancellationToken, Task> op)
    {
        if (_diagCts is not null || DemoData.RefuseChanges()) return;
        if (string.IsNullOrWhiteSpace(DiagHost.Text))
        {
            DiagHint.Text = "Enter a host name or IP address first.";
            DiagHint.Visibility = Visibility.Visible;
            DiagHost.Focus(FocusState.Programmatic);
            return;
        }
        _diagCts = new CancellationTokenSource();
        DiagHint.Visibility = Visibility.Collapsed;
        DiagOut.Visibility = Visibility.Visible;
        DiagOut.Text = "";
        var focused = FocusManager.GetFocusedElement(XamlRoot) as Control;
        SetDiagBusy(true);
        var cts = _diagCts;
        try { await op(cts.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DiagLine($"error: {ex.Message}"); }
        finally
        {
            if (cts.IsCancellationRequested && _onPage) DiagLine("Stopped.");
            SetDiagBusy(false, focused);
            _diagCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Whichever side is about to be needed is enabled first, so keyboard focus has
    /// somewhere to go; when Stop had it at the end it goes back to where the run was started.
    /// The host box stays enabled: its text is read when a run starts, and disabling it threw the
    /// focus out of it after pressing Enter.</summary>
    private void SetDiagBusy(bool busy, Control? returnTo = null)
    {
        if (busy) DiagStop.IsEnabled = true;
        PingButton.IsEnabled = TraceButton.IsEnabled = DnsButton.IsEnabled = !busy;
        if (busy) return;
        if (DiagStop.FocusState != FocusState.Unfocused) returnTo?.Focus(FocusState.Programmatic);
        DiagStop.IsEnabled = false;
    }

    // ---------------------------------------------------------------- live tick

    private void OnTick(object? sender, EventArgs e)
    {
        var hub = TelemetryHub.Instance;
        // Connection tables and the per-process trace do not depend on the adapter counters.
        RefreshProcNet();
        bool refresh = _tick++ % 3 == 0;
        if (refresh) _ = RefreshConnectionsAsync();
        if (hub.LastNetwork?.Value is not { } net)
        {
            DownValue.Text = UpValue.Text = "n/a";
            Range.SetStatsText("Network traffic is unavailable. PowerX keeps trying.");
            Interfaces.Visibility = Visibility.Collapsed;
            return;
        }

        bool partial = hub.LastNetwork.Quality == ProviderQuality.Approximate;
        DownValue.Text = partial ? "—" : Fmt.Rate(net.TotalReceiveBytesPerSec);
        UpValue.Text = partial ? "—" : Fmt.Rate(net.TotalSendBytesPerSec);
        DrawCharts();
        Range.SetStatsText(partial ? hub.LastNetwork.Detail ?? "Partial reading" :
            hub.NetDownSession.Count == 0 ? "" :
            $"Since {ChartMath.SinceText(hub.NetDownSession.Since, DateTimeOffset.Now)}   down avg {Fmt.Rate(hub.NetDownSession.Mean)}, peak {Fmt.Rate(hub.NetDownSession.Max)}"
            + $"  ·  up avg {Fmt.Rate(hub.NetUpSession.Mean)}, peak {Fmt.Rate(hub.NetUpSession.Max)}");

        // Every time, like the figures at the top: on every third sample only, a card said "down
        // 5 KB/s" under a total of 0/s. It rebuilds nothing while the adapters are the same.
        RebuildInterfaces(net);
        Interfaces.Visibility = Visibility.Visible;
    }

    private ProcessSnapshot? _namesFrom;
    private IReadOnlyDictionary<int, string> _names = new Dictionary<int, string>();

    /// <summary>PID to process name for the latest process snapshot, built once per snapshot with
    /// one plain pass (the first process seen for a PID wins, as before) instead of a GroupBy every
    /// call. A new snapshot gets a new dictionary, so one already handed to a background
    /// connection scan is never changed under it.</summary>
    private IReadOnlyDictionary<int, string> PidNames()
    {
        var snap = TelemetryHub.Instance.LastProcesses;
        if (ReferenceEquals(snap, _namesFrom)) return _names;
        var map = new Dictionary<int, string>(snap?.Processes.Count ?? 0);
        if (snap is not null)
            foreach (var p in snap.Processes) map.TryAdd(p.Pid, p.Name);
        _namesFrom = snap;
        _names = map;
        return map;
    }

    private void RefreshProcNet()
    {
        if (Services.DemoData.Active)
        {
            ListSync.Sync(_procNet, DemoData.ProcNet().ToList());
            ProcNetSummary.Text = "Live per-process throughput from an ETW session (needs administrator rights).";
            return;
        }
        if (_netUsage is { Running: false })
        {
            // Another tool stopped the trace. The list stayed as it was then, rates and all.
            _netUsage = null;
            _ = AttachNetUsageAsync(NetworkUsageSession.RenewAsync());
        }
        if (_netUsage is not { } etw) return;

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double secs = Math.Max(0.5, System.Diagnostics.Stopwatch.GetElapsedTime(_lastNetAt, now).TotalSeconds);
        var totals = etw.Totals();
        var names = PidNames();

        var rows = new List<(string name, double down, double up, long total)>();
        var next = new Dictionary<int, (long, long)>();
        foreach (var t in totals)
        {
            next[t.Pid] = (t.BytesSent, t.BytesReceived);
            _lastNetTotals.TryGetValue(t.Pid, out var prev);
            double up = Math.Max(0, t.BytesSent - prev.sent) / secs;
            double down = Math.Max(0, t.BytesReceived - prev.recv) / secs;
            if (t.BytesSent + t.BytesReceived == 0) continue;
            rows.Add((names.GetValueOrDefault(t.Pid, $"PID {t.Pid}"), down, up, t.BytesSent + t.BytesReceived));
        }
        _lastNetTotals = next;
        _lastNetAt = now;

        var top = rows.OrderByDescending(r => r.down + r.up).ThenByDescending(r => r.total).Take(15).ToList();
        ListSync.Sync(_procNet, top.Select(r => new ProcNetVm(
            r.name, Fmt.Rate(r.down), Fmt.Rate(r.up), Fmt.Bytes((ulong)r.total))).ToList());
        ProcNetSummary.Text = top.Count == 0
            ? "No process has sent or received anything yet."
            : $"Top {top.Count} by current rate. Totals count from when PowerX started watching.";
    }

    // ---------------------------------------------------------------- connections

    private async Task RefreshConnectionsAsync()
    {
        if (_refreshingConnections) return;
        _refreshingConnections = true;
        try
        {
            IReadOnlyList<NetworkConnection> conns;
            if (DemoData.Active)
            {
                conns = DemoData.Connections();
            }
            else
            {
                var names = PidNames();
                conns = await Task.Run(() => ConnectionProvider.Enumerate(names));
            }
            if (!_onPage) return;
            if (conns.Count == 0)
            {
                ConnectionsUnavailable();
                return;
            }
            _connections = conns;
            CopyConnButton.IsEnabled = true;

            var s = ConnectionProvider.Summarize(conns);
            ConnSummary.Text = $"{s.Total} connection{Fmt.S(s.Total)}  ·  {s.Established} established  ·  {s.Listening} listening"
                             + (s.TimeWait > 0 ? $"  ·  {s.TimeWait} time-wait" : "")
                             + (s.Udp > 0 ? $"  ·  {s.Udp} UDP" : "");

            RenderListening();
            RenderConnections();
            if (_resolve) StartResolving();
        }
        catch (Exception ex)
        {
            // The next refresh tries again; until one works, do not stay on "Scanning…".
            if (_onPage && ConnSummary.Text != ConnFailed)
            {
                App.Log("Network.Connections", ex);
                ConnectionsUnavailable();
            }
        }
        finally
        {
            _refreshingConnections = false;
        }
    }

    private const string ConnFailed = "Could not read the connections. PowerX keeps trying.";

    private void ConnectionsUnavailable()
    {
        _connections = [];
        _listen.Clear();
        _conns.Clear();
        CopyConnButton.IsEnabled = false;
        ConnEmpty.Visibility = Visibility.Collapsed;
        ConnSummary.Text = ListenSummary.Text = ConnFailed;
    }

    private void RenderListening()
    {
        var ports = ConnectionProvider.ListeningPorts(_connections);
        int exposed = ports.Count(p => p.Exposed);
        ListenSummary.Text = ports.Count == 0
            ? "Nothing is listening for connections."
            : $"{ports.Count} listening  ·  {exposed} reachable from the network";

        if (_connFilter.Length > 0)
        {
            int all = ports.Count;
            ports = ports.Where(p => ConnectionProvider.Matches(p, _connFilter)).ToList();
            ListenSummary.Text = ports.Count == 0 && all > 0
                ? $"Nothing that is listening matches \u201C{_connFilter}\u201D."
                : $"{ports.Count} of {all} listening";
        }

        var caution = (Brush)AppResources.Get("SystemFillColorCautionBrush");
        var muted = (Brush)AppResources.Get("TextFillColorSecondaryBrush");
        ListSync.Sync(_listen, ports.Select(p => new ListenVm(
            p.LocalPort.ToString(),
            p.Protocol,
            p.ProcessName,
            p.LocalAddress switch { "0.0.0.0" => "any (IPv4)", "::" => "any (IPv6)", var a => a },
            p.Exposed ? "network" : "local only",
            p.Exposed ? caution : muted,
            p)).ToList());
    }

    /// <summary>The search goes to the top of the page, so what it finds is on screen under it.</summary>
    private void ConnFilter_GotFocus(object sender, RoutedEventArgs e) =>
        ConnFilter.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = Design.AnimationsEnabled });

    private void ConnFilter_Changed(object sender, TextChangedEventArgs e)
    {
        _connFilter = ConnFilter.Text.Trim();
        if (_connections.Count == 0) return;   // still scanning, and the summary says so
        RenderListening();
        RenderConnections();
    }

    private void Resolve_Toggled(object sender, RoutedEventArgs e)
    {
        if (ResolveToggle.IsChecked == true && DemoData.RefuseChanges())
        {
            ResolveToggle.IsChecked = false;
            return;
        }
        _resolve = ResolveToggle.IsChecked == true;
        _resolveCts?.Cancel();
        if (_resolve) StartResolving();
        RenderConnections();
    }

    private void StartResolving()
    {
        var targets = _connections
            .Where(c => c.RemoteAddress is { } ip && ReverseDns.IsResolvable(ip) && !ReverseDns.Attempted(ip))
            .Select(c => c.RemoteAddress!)
            .Distinct()
            .Take(60)
            .ToList();
        if (targets.Count == 0) return;
        // Every connection refresh asks. Restarting a running loop cut off the lookup it was
        // waiting on, and a cut-off lookup is not remembered: with refreshes closer together than
        // the 3 s lookup limit, one address without an answer kept every later one unresolved.
        if (_resolveCts is { IsCancellationRequested: false } && _resolving is { IsCompleted: false }) return;

        // A superseded resolve loop just stops; the CTS carries no timer so GC handles it.
        _resolveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _resolveCts = cts;

        _resolving = Task.Run(async () =>
        {
            foreach (var ip in targets)
            {
                if (cts.IsCancellationRequested) return;
                await ReverseDns.ResolveAsync(ip, cts.Token);
            }
            if (!cts.IsCancellationRequested)
                DispatcherQueue.TryEnqueue(() => { if (_onPage && _resolve) RenderConnections(); });
        }, cts.Token);
    }

    private IReadOnlyList<NetworkConnection> FilteredConnections()
    {
        IEnumerable<NetworkConnection> src = _connections;
        if (_connFilter.Length > 0)
            src = src.Where(c => ConnectionProvider.Matches(c, _connFilter) ||
                (c.RemoteAddress is { } ip && (ReverseDns.Cached(ip)?.Contains(_connFilter, StringComparison.OrdinalIgnoreCase) ?? false)));
        return src.ToList();
    }

    private string RemoteText(NetworkConnection c)
    {
        if (c.RemoteAddress is null) return "*";
        if (_resolve && ReverseDns.Cached(c.RemoteAddress) is { } name)
            return c.RemotePort > 0 ? $"{name}:{c.RemotePort}" : name;
        return c.RemoteEndpoint;
    }

    private void RenderConnections()
    {
        // No cap: the rows are an ItemsRepeater inside its own ScrollViewer (MaxHeight 380), which
        // virtualizes, so a machine with thousands of connections still realizes one screenful.
        ListSync.Sync(_conns, FilteredConnections()
            .Select(c => new ConnVm(c.ProcessName, c.Protocol, c.LocalEndpoint, RemoteText(c), c.State, c))
            .ToList());
        bool noMatch = _conns.Count == 0 && _connections.Count > 0;
        if (noMatch) ConnEmpty.Text = $"No connection matches \u201C{_connFilter}\u201D.";
        ConnEmpty.Visibility = noMatch ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyConn_Click(object sender, RoutedEventArgs e)
    {
        var rows = FilteredConnections();
        var sb = new System.Text.StringBuilder("Process\tProtocol\tLocal\tRemote\tState\n");
        foreach (var c in rows)
            sb.Append(c.ProcessName).Append('\t').Append(c.Protocol).Append('\t')
              .Append(c.LocalEndpoint).Append('\t').Append(RemoteText(c)).Append('\t').Append(c.State).Append('\n');
        CopyConnButton.Content = Services.Clip.SetText(sb.ToString()) ? "Copied" : "Copy failed";
        _ = ResetCopyLabel();
    }

    private async Task ResetCopyLabel()
    {
        await Task.Delay(1400);
        if (_onPage) CopyConnButton.Content = "Copy";
    }

    // ---------------------------------------------------------------- adapters (enable/disable)

    private bool _adaptersBusy;

    private async void AdaptersRefresh_Click(object sender, RoutedEventArgs e) => await LoadAdaptersAsync();

    private async Task LoadAdaptersAsync()
    {
        if (_adaptersBusy) return;
        _adaptersBusy = true;
        AdaptersRefresh.IsEnabled = false;
        try
        {
            var result = DemoData.Active
                ? ProviderResult<IReadOnlyList<NetworkAdapterState>>.Ok(
                    [new NetworkAdapterState { Id = "demo", Name = "Ethernet", Description = "Demo adapter", Enabled = true }])
                : await Task.Run(NetworkAdapterControl.List);
            if (!_onPage) return;
            if (result.Value is { } adapters) RenderAdapters(adapters);
            else
            {
                AdapterRows.Children.Clear();
                AdaptersSummary.Text = "Could not read the network adapters. Choose Refresh to try again.";
            }
        }
        catch (Exception ex)
        {
            App.Log("Network.Adapters", ex);
            if (_onPage) AdaptersSummary.Text = "Could not read the network adapters: " + ex.Message;
        }
        finally
        {
            _adaptersBusy = false;
            if (_onPage) AdaptersRefresh.IsEnabled = true;
        }
    }

    private void RenderAdapters(IReadOnlyList<NetworkAdapterState> adapters)
    {
        AdapterRows.Children.Clear();
        int disabled = adapters.Count(a => a.Enabled == false);
        int unknown = adapters.Count(a => a.Enabled is null);
        AdaptersSummary.Text = adapters.Count == 0
            ? "No adapters found."
            : unknown > 0 ? $"{adapters.Count} adapter{Fmt.S(adapters.Count)}, {disabled} disabled, {unknown} unknown."
            : disabled == 0
                ? (adapters.Count == 1 ? "1 adapter, enabled." : $"{adapters.Count} adapters, all enabled.")
                : $"{adapters.Count} adapter{Fmt.S(adapters.Count)}, {disabled} disabled.";

        foreach (var a in adapters.OrderByDescending(a => a.Enabled).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = a.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(a.Description) && !string.Equals(a.Description, a.Name, StringComparison.OrdinalIgnoreCase))
                text.Children.Add(new TextBlock
                {
                    Text = a.Description, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
                });

            // MinWidth 0, as on the other list pages: the default 154 px left an empty gap between
            // the label and the card edge. On and Off share one cell, so the switches still line up.
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(text);
            FrameworkElement state;
            if (a.Enabled is { } enabled)
            {
                var toggle = new ToggleSwitch
                {
                    IsOn = enabled, OnContent = "Enabled", OffContent = "Disabled",
                    VerticalAlignment = VerticalAlignment.Center, Tag = a, MinWidth = 0,
                    AllowFocusWhenDisabled = true,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, a.Name);
                toggle.Toggled += AdapterToggle_Toggled;
                state = toggle;
            }
            else state = Design.Chip("Unknown");
            Grid.SetColumn(state, 1);
            grid.Children.Add(state);

            AdapterRows.Children.Add(new Border
            {
                Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(12, 8, 12, 8), Child = grid,
            });
        }
    }

    private async void AdapterToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: NetworkAdapterState a } sw || a.Enabled is not { } enabled) return;
        if (sw.IsOn == enabled) return;
        if (DemoData.RefuseChanges()) { sw.IsOn = enabled; return; }

        bool focused = sw.FocusState != FocusState.Unfocused;
        // Off before the question, so flicking the switch again cannot open a second one.
        sw.IsEnabled = false;
        if (!sw.IsOn)
        {
            bool disable = await Dialogs.ConfirmAsync($"Disable {a.Name}?",
                $"\"{a.Name}\" will stop passing any network traffic until you turn it back on here or in "
                + "Network Connections. If this is the adapter carrying your only connection to this PC "
                + "(a remote session, for example), you could lose that connection.",
                "Disable", destructive: true, XamlRoot);
            if (!disable)
            {
                sw.Toggled -= AdapterToggle_Toggled; sw.IsOn = true; sw.Toggled += AdapterToggle_Toggled;
                sw.IsEnabled = true;
                if (focused) sw.Focus(FocusState.Programmatic);
                return;
            }
        }

        bool on = sw.IsOn;
        ActionResult result;
        try
        {
            result = await Task.Run(() => NetworkAdapterControl.SetEnabled(a.Id, on));
        }
        catch (Exception ex) { result = ActionResult.Fail(ex.Message); }
        sw.IsEnabled = true;
        if (!result.Success)
        {
            sw.Toggled -= AdapterToggle_Toggled; sw.IsOn = enabled; sw.Toggled += AdapterToggle_Toggled;
            await Dialogs.InfoAsync("Could not change this adapter", result.Message ?? "Unknown error.", XamlRoot);
            return;
        }
        await LoadAdaptersAsync();
        // The rows were built again, so the switch that had the focus is gone: give it to its successor.
        if (focused && _onPage)
            AdapterRows.Children.OfType<Border>().Select(b => b.Child).OfType<Grid>()
                .SelectMany(g => g.Children.OfType<ToggleSwitch>())
                .FirstOrDefault(t => t.Tag is NetworkAdapterState s && s.Id == a.Id)?.Focus(FocusState.Programmatic);
    }

    // ---------------------------------------------------------------- interfaces

    private string _interfaceSig = "";
    private readonly List<TextBlock> _ifaceThroughput = [];
    private readonly List<TextBlock> _ifaceTotals = [];

    private static string TotalsText(NetworkInterfaceMetrics i) =>
        $"received {Fmt.Bytes((ulong)i.TotalBytesReceived)}, sent {Fmt.Bytes((ulong)i.TotalBytesSent)}";

    private void RebuildInterfaces(NetworkMetrics net)
    {
        // The card contents (name, IP, state, link speed) rarely change tick to tick; only the
        // throughput numbers do. Skip the full teardown-and-rebuild unless the set of interfaces
        // or their addresses, gateways or DNS servers actually changed — just refresh the throughput line in place.
        string sig = string.Join("|", net.Interfaces.Select(i =>
            $"{i.Name};{i.Type};{i.IsUp};{i.LinkSpeedBps};{i.MacAddress};{string.Join(",", i.IpAddresses)};" +
            $"{string.Join(",", i.Gateways)};{string.Join(",", i.DnsServers)}"));
        if (sig == _interfaceSig && _ifaceThroughput.Count == net.Interfaces.Count)
        {
            // The totals move with the traffic too: they were only written when the cards were
            // built, so "Total" stood still while the throughput line above it kept changing.
            for (int n = 0; n < net.Interfaces.Count; n++)
            {
                _ifaceThroughput[n].Text = $"down {Fmt.Rate(net.Interfaces[n].ReceiveBytesPerSec)}    up {Fmt.Rate(net.Interfaces[n].SendBytesPerSec)}";
                _ifaceTotals[n].Text = TotalsText(net.Interfaces[n]);
            }
            return;
        }
        _interfaceSig = sig;
        _ifaceThroughput.Clear();
        _ifaceTotals.Clear();

        Interfaces.Children.Clear();
        foreach (var i in net.Interfaces)
        {
            var rows = new StackPanel { Spacing = 3 };

            // ShrinkRow: a long adapter name ("vEthernet (WSL (Hyper-V firewall))") trims and the
            // state and type chips stay on the card.
            var header = new Controls.ShrinkRow { Spacing = 10 };
            var ifName = new TextBlock
            {
                Text = i.Name,
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            };
            Controls.ShrinkRow.SetShrinkOrder(ifName, 1);
            Controls.ShrinkRow.SetShrinkMin(ifName, 80);
            ToolTipService.SetToolTip(ifName, i.Name);
            header.Children.Add(ifName);
            header.Children.Add(i.IsUp ? Design.Chip("Connected", ChipTone.Good) : Design.Chip("Disconnected"));
            if (!string.Equals(i.Type, i.Name, StringComparison.OrdinalIgnoreCase))
                header.Children.Add(new TextBlock
                {
                    Text = i.Type, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
                });
            rows.Children.Add(header);

            var (throughputRow, throughputValue) = FigurePair("Throughput",
                $"down {Fmt.Rate(i.ReceiveBytesPerSec)}    up {Fmt.Rate(i.SendBytesPerSec)}");
            _ifaceThroughput.Add(throughputValue);
            rows.Children.Add(throughputRow);
            if (i.LinkSpeedBps > 0)
                rows.Children.Add(FigurePair("Link speed", $"{i.LinkSpeedBps / 1_000_000:N0} Mbps").Row);
            var (totalRow, totalValue) = FigurePair("Total", TotalsText(i));
            _ifaceTotals.Add(totalValue);
            rows.Children.Add(totalRow);
            if (i.IpAddresses.Count > 0)
                rows.Children.Add(Line("IP address", string.Join("  ", i.IpAddresses)));
            if (i.Gateways.Count > 0)
                rows.Children.Add(Line("Gateway", string.Join("  ", i.Gateways)));
            if (i.DnsServers.Count > 0)
                rows.Children.Add(Line("DNS", string.Join("  ", i.DnsServers)));
            if (!string.IsNullOrEmpty(i.MacAddress))
                rows.Children.Add(Line("MAC", i.MacAddress));

            Interfaces.Children.Add(new Border
            {
                Style = (Style)AppResources.Get("CardStyle"),
                Child = rows,
            });
        }
    }

    private static Grid Line(string label, string value) => LinePair(label, value).Row;

    /// <summary>A line whose value is a figure: the app's font with even digits, as every number that
    /// changes has. The fixed-width font is for the addresses.</summary>
    private static (Grid Row, TextBlock Value) FigurePair(string label, string value)
    {
        var pair = LinePair(label, value);
        pair.Value.ClearValue(TextBlock.FontFamilyProperty);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(pair.Value, FontNumeralAlignment.Tabular);
        return pair;
    }

    private static (Grid Row, TextBlock Value) LinePair(string label, string value)
    {
        var g = new Grid { Padding = new Thickness(0, 3, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, FontSize = 12, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") };
        var v = new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace") };
        Grid.SetColumn(v, 1);
        g.Children.Add(l);
        g.Children.Add(v);
        return (g, v);
    }
}
