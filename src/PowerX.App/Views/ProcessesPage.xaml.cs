using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using PowerX.App.Services;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Windows.System;

namespace PowerX.App.Views;

public sealed partial class ProcessesPage : Page
{
    // The list is a row of fixed slots, one per visible line (see ProcessRow). Each refresh
    // works out the lines (section titles, groups, processes), sorts them and writes line i into
    // slot i. Items are only added or removed at the end, and only when the number of lines
    // changes, so the ListView never moves, re-creates or animates a row: the rows stay put and
    // the values in them change. It used to keep one item per PID, re-sort it with Move/Insert
    // every third tick and cut the list at 300 rows, so rows slid about, vanished at the cut-off
    // and the order lagged and then jumped.
    private readonly ObservableCollection<ProcessRow> _rows = [];
    private readonly List<Line> _lines = [];
    private ProcessSnapshot? _shownSnap;   // the snapshot on screen; a sort while frozen re-sorts it
    private IDisposable? _subscription;
    private string _filter = "";
    private string _sortKey = "cpu";
    private bool _sortDesc = true;
    private bool _loaded;
    private ulong _totalRam;

    // Grouped view (Task Manager's): sections, and same-name processes folded into one line.
    private bool _grouped = AppSettings.Current.ProcessGrouping;
    private readonly HashSet<string> _expanded = [];
    private readonly HashSet<string> _groupKeys = [];

    // Selection belongs to a line's key ("p:PID" or "g:…"), not to a slot: it is remembered when
    // the user picks a row, and each refresh highlights whichever slot now holds it. It is not the
    // ListView's own selection: moving that from slot to slot while the list has keyboard focus
    // also moves focus to the new slot and scrolls it into view, so the list chased the selected
    // process up and down as it re-ranked.
    private string _selectedKey = "";
    private readonly Dictionary<string, Line> _lineByKey = [];

    // Held order. While the pointer is over the list (and for a moment after it leaves) each
    // refresh keeps the lines in the order they were in, and only the values change; a process
    // that starts meanwhile goes to the end of its section. So the line you are pointing at is
    // still the one under the cursor when you click it, and a click never lands on a process that
    // has just jumped into its place. A sort, a filter or the group switch re-sorts at once.
    private readonly Dictionary<string, int> _ranks = [];
    private bool _pointerOverList;
    private DateTime _holdUntil;
    private static readonly TimeSpan HoldAfterLeave = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan HoldAfterReveal = TimeSpan.FromSeconds(6);

    // The tiles show the last minute.
    private const int SparkSamples = 60;

    /// <summary>One line of the list as worked out for this refresh, before it is written into a slot.</summary>
    private sealed class Line
    {
        public required ProcessRowKind Kind { get; init; }
        public required string Key { get; init; }
        public string Display { get; init; } = "";
        public string Name { get; init; } = "";
        public int Pid { get; init; }
        public double Cpu { get; init; }
        public ulong Mem { get; init; }
        public double Io { get; init; }
        public int Threads { get; init; }
        public double? Gpu { get; init; }
        public bool Hung { get; init; }
        public ProcessInfo? Process { get; init; }
        public ProcessGroup? Group { get; init; }
        public string? Path { get; init; }
        public string? ParentKey { get; init; }
        public string SectionTitle { get; init; } = "";
        public int SectionIndex { get; init; }
    }

    public ProcessesPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        List.ItemsSource = _rows;
        _rowMenu = (MenuFlyout)Resources["RowMenu"];
        // A right-click on the list while the menu is open reaches the list (and opens the menu
        // on the new line) instead of only closing the menu.
        _rowMenu.OverlayInputPassThroughElement = List;
        _totalRam = TelemetryHub.Instance.LastMemory?.Value?.TotalPhysical ?? 0;
        GroupButton.IsChecked = _grouped;
        ExpandAllItem.IsEnabled = CollapseAllItem.IsEnabled = _grouped;
        // Until the first snapshot arrives the list says so instead of being blank.
        EmptyText.Text = "Reading processes…";
        EmptyText.Visibility = Visibility.Visible;
        foreach (var tile in TileStrip) tile.Chart.Slots = SparkSamples;
        Map.ItemInvoked += Map_ItemInvoked;
        _loaded = true;
        InitHeaders();
        UpdateHeaderGlyphs();
        InitColumns();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ProcessVisuals.Instance.Changed += Visuals_Changed;
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
        if (_goTo is { } pid) { _goTo = null; Reveal(pid); }
    }

    private static int? _goTo;

    /// <summary>Opens this page with one process selected (the Network page's "Go to process").</summary>
    internal static void GoTo(int pid)
    {
        _goTo = pid;
        App.Window?.Navigate("processes");
    }

    private void Reveal(int pid)
    {
        if (MapShown) { MapButton.IsChecked = false; Map_Click(this, new RoutedEventArgs()); }
        if (_filter.Length > 0) Filter.Text = _filter = "";
        if ((FreezeButton.IsChecked == true ? _shownSnap : TelemetryHub.Instance.LastProcesses) is not { } snap) return;
        Render(snap, resort: true);
        string key = PidKey(pid);
        if (!_lineByKey.ContainsKey(key) && _lines.Find(l => l.Group?.Members.Any(m => m.Pid == pid) == true) is { } group)
            SetExpanded(group.Key, true);
        if (!_ranks.TryGetValue(key, out int at)) return;   // it has exited
        SelectKey(key);
        // The next refreshes would re-rank the line out of view before it had been found.
        _holdUntil = DateTime.UtcNow + HoldAfterReveal;
        // The list has no rows on screen yet on a first visit.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (at < _rows.Count) List.ScrollIntoView(_rows[at], ScrollIntoViewAlignment.Leading);
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ProcessVisuals.Instance.Changed -= Visuals_Changed;
        _subscription?.Dispose();
    }

    /// <summary>Icons and friendly names arrive in the background: draw them into the rows on
    /// screen, in the order already shown.</summary>
    private void Visuals_Changed(object? sender, EventArgs e)
    {
        if (_shownSnap is not { } snap || _menuOpen) return;
        if (MapShown) RenderMap(snap, force: false);
        else Render(snap, resort: false);
    }

    // ---------------------------------------------------------------- refresh

    private bool _menuOpen;

    /// <summary>The line a right-click menu was opened on, copied when it opened. The slot under
    /// the cursor may show another line after the next refresh, and the menu's actions (and the
    /// confirmation dialogs they await) must still act on the one the user clicked.</summary>
    private ProcTarget? _menuTarget;

    /// <param name="StartedAt">When the process started, read as the target was taken: with the
    /// PID it names one process, so an ID Windows has since handed to another program is not acted
    /// on (see <see cref="ProcessActions.EndTask(int, long?)"/>).</param>
    /// <param name="Members">For a group, every process in it (PID and start time); null for one process.</param>
    private sealed record ProcTarget(int Pid, string Name, string Display, long? StartedAt = null,
        IReadOnlyList<(int Pid, long? StartedAt)>? Members = null, string? Path = null)
    {
        public bool IsGroup => Members is { Count: > 1 };
    }

    private ProcTarget? TargetFor(string key)
    {
        if (!_lineByKey.TryGetValue(key, out var line) || line.Kind == ProcessRowKind.Section) return null;
        if (line.Group is { Members.Count: > 1 } g)
            return new ProcTarget(g.Main.Pid, g.Name, line.Display, StartedAt(g.Main),
                g.Members.Select(m => (m.Pid, StartedAt(m))).ToList(), line.Path);
        return line.Process is { Pid: > 0 } p
            ? new ProcTarget(p.Pid, line.Name, line.Display, StartedAt(p), Path: line.Path)
            : line.Group is { } one ? new ProcTarget(one.Main.Pid, line.Name, line.Display, StartedAt(one.Main), Path: line.Path) : null;
    }

    /// <summary>The start time as the snapshot on screen saw it. Asking Windows now would give
    /// the start time of whatever has the PID by now: with the list frozen, a process that had
    /// exited and whose ID was taken over was ended in the old one's place.</summary>
    private static long? StartedAt(ProcessInfo p) => p.StartTime?.ToFileTime();

    private MenuFlyout _rowMenu = null!;

    /// <summary>Opens the line menu for the line under the pointer (or the focused line, for
    /// Shift+F10 and the menu key). Why this, and not a ContextFlyout on the row template, which
    /// worked only most of the time:
    /// <list type="bullet">
    /// <item>The row Grid had no background, so a right-click on a gap between values, on a cool
    /// (unfilled) number cell or at the right edge hit the ListViewItem, outside the Grid, and no
    /// menu opened. Rows are Transparent now and this handler sits on the ListView, so the whole
    /// line takes it.</item>
    /// <item>The line was read from the slot's DataContext when the menu was already opening, so a
    /// refresh landing between the click and the opening could hand it the process that moved into
    /// that slot. The target is copied here, synchronously, from the line under the pointer.</item>
    /// <item>A second right-click while a menu was open was eaten by the menu's light dismiss
    /// (OverlayInputPassThroughElement now lets it through, and this reopens at the new line).</item>
    /// </list></summary>
    private void List_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        var (row, container) = RowAt(e.OriginalSource as DependencyObject);
        if (row is null || row.IsSection || TargetFor(row.Key) is not { } target) return;

        _menuTarget = target;
        _menuOpen = true;                       // hold the list from now, not from Opening
        SelectKey(row.Key);
        // A group's menu has no per-process items: priority or suspend on "Chrome (14)" would
        // only reach one of them.
        bool single = !target.IsGroup;
        _ecoOn = single && !DemoData.Active && ProcessActions.EfficiencyMode(target.Pid) == true;
        EcoItem.Text = _ecoOn ? "Turn off efficiency mode" : "Efficiency mode";
        foreach (var item in _rowMenu.Items)
            if (item.Tag is "single") item.Visibility = single ? Visibility.Visible : Visibility.Collapsed;

        FrameworkElement anchor = List;
        var options = new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard };
        if (e.TryGetPosition(List, out var at)) options.Position = at;
        else if (container is not null) { anchor = container; options.Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft; }

        if (_rowMenu.IsOpen)
        {
            // Reopen at the new line once the open menu has gone.
            _reopening = true;
            _rowMenu.Hide();
            DispatcherQueue.TryEnqueue(() => { _reopening = false; _menuOpen = true; _rowMenu.ShowAt(anchor, options); });
        }
        else _rowMenu.ShowAt(anchor, options);
    }

    private bool _reopening;
    private bool _ecoOn;   // efficiency mode of the process the menu is open on: the item turns it off

    /// <summary>The line an event came from: the first DataContext that is a ProcessRow on the way
    /// up from the element hit, and the ListViewItem holding it.</summary>
    private (ProcessRow? Row, ListViewItem? Container) RowAt(DependencyObject? source)
    {
        ProcessRow? row = null;
        for (var d = source; d is not null && !ReferenceEquals(d, List); d = VisualTreeHelper.GetParent(d))
        {
            if (row is null && d is FrameworkElement { DataContext: ProcessRow r }) row = r;
            if (d is ListViewItem lvi)
            {
                row ??= lvi.Content as ProcessRow ?? lvi.DataContext as ProcessRow;
                return (row, lvi);
            }
        }
        return (row, null);
    }

    private void Menu_Closed(object sender, object e)
    {
        if (_reopening) return;                 // another line's menu opens straight after
        _menuOpen = false;
        // Catch up without re-sorting under the pointer: the order stays held a moment longer,
        // as after the pointer leaves the list.
        _holdUntil = DateTime.UtcNow + HoldAfterLeave;
        if (FreezeButton.IsChecked != true && TelemetryHub.Instance.LastProcesses is { } snap)
            Render(snap, resort: false);
    }

    /// <summary>The keyboard holds the order as the pointer does: the arrow keys step from the
    /// focused line, and a screen reader reads it, so it must not turn into another process.</summary>
    private bool HoldOrder => _pointerOverList || DateTime.UtcNow < _holdUntil || KeyboardInList();

    private bool KeyboardInList()
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not Control { FocusState: FocusState.Keyboard } focused)
            return false;
        for (DependencyObject? d = focused; d is not null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, List)) return true;
        return false;
    }

    // The line that last took focus. The list's focus stays on a slot, so after a line above it
    // has gone (a process exited) the focus is moved to where the line is now.
    private string _focusKey = "";

    private void FollowFocus()
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem { FocusState: FocusState.Keyboard } item
            || List.ItemFromContainer(item) is not ProcessRow row || row.Key == _focusKey) return;
        if (_ranks.TryGetValue(_focusKey, out int i) && List.ContainerFromIndex(i) is ListViewItem now)
            now.Focus(FocusState.Keyboard);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_loaded) return;
        if (TelemetryHub.Instance.LastProcesses is not { } snap) return;
        if (sender is not null) UpdateTiles(snap);       // the tiles stay live even while the list is frozen
        if (_dragIndex >= 0) return;           // a column boundary is being dragged: catch up on release
        if (_menuOpen && !_rowMenu.IsOpen && !_reopening) _menuOpen = false; // never stuck if Closed was missed
        if (_menuOpen) return;                 // hold the list still while a right-click menu is open
        // Freeze stops the *automatic* refresh (sender = TelemetryHub); explicit actions
        // (filter, or the unfrozen sort path) pass sender = null and still go through.
        if (sender is not null && FreezeButton.IsChecked == true) return;
        if (_totalRam == 0) _totalRam = TelemetryHub.Instance.LastMemory?.Value?.TotalPhysical ?? 0;

        // An explicit refresh (sender null: a sort, the filter, the group switch) re-sorts now.
        if (MapShown) RenderMap(snap, force: sender is null);
        else Render(snap, resort: sender is null);
    }

    private void UpdateSummary(ProcessSnapshot snap)
    {
        if (snap.Processes.Count == 0)
        {
            Summary.Text = "Windows did not report any processes.";
            return;
        }
        string state = FreezeButton.IsChecked == true ? " · frozen"
            : MapShown ? (MapHeld ? " · map held while you use it" : "")
            : HoldOrder ? " · order held while you use the list" : "";
        Summary.Text = $"{snap.TotalProcesses:N0} processes · {snap.TotalThreads:N0} threads{state}";
    }

    // ---------------------------------------------------------------- tiles and header totals

    private Controls.MetricTile[] TileStrip => [CpuTile, MemTile, DiskTile, GpuTile, NetTile];

    private void Tiles_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 900;
        if (compact == (e.PreviousSize.Width < 900) && e.PreviousSize.Width > 0) return;
        foreach (var tile in TileStrip) tile.Compact = compact;
    }

    private void UpdateTiles(ProcessSnapshot snap)
    {
        var hub = TelemetryHub.Instance;
        double cpu = hub.LastCpu?.Value?.TotalUsagePercent ?? double.NaN;
        double mem = hub.LastMemory?.Value?.UsedPercent ?? double.NaN;
        double gpu = hub.LastGpu?.Value?.UtilizationPercent ?? double.NaN;
        double disk = hub.LastDisk?.Value is { } d ? (d.ReadBytesPerSec + d.WriteBytesPerSec) ?? double.NaN : double.NaN;
        double net = hub.LastNetwork is { Quality: ProviderQuality.Reliable, Value: { } n }
            ? n.TotalReceiveBytesPerSec + n.TotalSendBytesPerSec : double.NaN;

        CpuTile.Text = Percent(cpu);
        MemTile.Text = Percent(mem);
        GpuTile.Text = Percent(gpu);
        DiskTile.Text = double.IsNaN(disk) ? "—" : Fmt.Rate(disk);
        NetTile.Text = double.IsNaN(net) ? "—" : Fmt.Rate(net);

        CpuTile.Chart.SetData(hub.CpuHistory.ToArray(SparkSamples), 100);
        MemTile.Chart.SetData(hub.MemHistory.ToArray(SparkSamples), 100);
        GpuTile.Chart.SetData(hub.GpuHistory.ToArray(SparkSamples), 100);
        var rates = hub.DiskThroughputHistory.ToArray(SparkSamples);
        DiskTile.Chart.SetData(rates, Math.Max(1024 * 1024, rates.DefaultIfEmpty(0).Max() * 1.15));
        SetRates(NetTile, hub.NetDownHistory, hub.NetUpHistory, 64 * 1024);

        // The column header totals, as in Task Manager: what the whole machine is using. I/O is the
        // sum of its column, which is more than the disks: it counts network and devices too.
        double io = 0;
        foreach (var p in snap.Processes) io += p.IoBytesPerSec;
        _totals["cpu"].Text = CpuTile.Text;
        _totals["mem"].Text = MemTile.Text;
        _totals["gpu"].Text = GpuTile.Text;
        _totals["io"].Text = snap.Processes.Count == 0 ? "—" : Fmt.Rate(io);
        _totals["thr"].Text = snap.Processes.Count == 0 ? "—" : snap.TotalThreads.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        _totals["cpu"].Foreground = TotalBrush(cpu);
        _totals["mem"].Foreground = TotalBrush(mem);

        static string Percent(double v) => double.IsNaN(v) ? "—" : $"{v:0}%";
    }

    /// <summary>The two directions of a rate added up, on a scale no smaller than <paramref name="floor"/>.</summary>
    private static void SetRates(Controls.MetricTile tile, MetricRing one, MetricRing other, double floor)
    {
        double[] a = one.ToArray(SparkSamples), b = other.ToArray(SparkSamples);
        var sum = new double[Math.Min(a.Length, b.Length)];
        for (int i = 0; i < sum.Length; i++) sum[i] = a[a.Length - sum.Length + i] + b[b.Length - sum.Length + i];
        tile.Chart.SetData(sum, Math.Max(floor, sum.DefaultIfEmpty(0).Max() * 1.15));
    }

    private readonly Dictionary<string, TextBlock> _totals = [];
    private readonly Dictionary<string, TextBlock> _labels = [];
    private Brush? _defaultTotalBrush;

    /// <summary>A header total's colour. The theme's status colours, not the gauges' orange, which
    /// is too pale for text on a light card.</summary>
    private Brush? TotalBrush(double pct) => pct switch
    {
        >= 90 => AppResources.Brush("SystemFillColorCriticalBrush"),
        >= 70 => AppResources.Brush("SystemFillColorCautionBrush"),
        _ => _defaultTotalBrush,
    };

    /// <summary>Two-line headers: the total on top, the column's name and sort arrow under it.</summary>
    private void InitHeaders()
    {
        _defaultTotalBrush = AppResources.Brush("TextFillColorPrimaryBrush");
        foreach (var (key, btn) in HeaderButtons())
        {
            bool name = key == "name";
            var total = new TextBlock
            {
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = name ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Text = "",
                Foreground = _defaultTotalBrush,
            };
            var label = new TextBlock
            {
                FontSize = 12,
                HorizontalAlignment = name ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
            };
            _totals[key] = total;
            _labels[key] = label;
            btn.Content = new StackPanel { Children = { total, label } };
        }
    }

    private IEnumerable<(string Key, Button Button)> HeaderButtons() =>
    [
        ("name", HName), ("pid", HPid), ("cpu", HCpu), ("mem", HMem), ("io", HIo), ("gpu", HGpu), ("thr", HThr),
    ];

    // ---------------------------------------------------------------- building the lines

    // Read once with each new snapshot, so a frozen list keeps the values it was frozen with.
    private GpuProcessUsage? _shownGpu;
    private double? _shownCpu;
    private IReadOnlySet<int> _hung = new HashSet<int>();

    private void Take(ProcessSnapshot snap)
    {
        if (ReferenceEquals(snap, _shownSnap)) return;
        _shownSnap = snap;
        _shownGpu = TelemetryHub.Instance.LastGpu?.Value?.ByProcess;
        _shownCpu = TelemetryHub.Instance.LastCpu?.Value?.TotalUsagePercent;
        _shownWindows = null;
    }

    // Which processes have a window and which do not answer: scanned once for each snapshot, when
    // the list first needs it. A frozen list keeps it with its other values, and a sort, a filter
    // or a group opening does not go through every window again.
    private WindowScan? _shownWindows;

    /// <summary>
    /// Filter and sort <paramref name="snap"/> into lines and write them into the slots. When the
    /// number of lines is unchanged this makes no change to the collection at all, only to the
    /// values inside the rows. With <paramref name="resort"/> false and the order held, lines keep
    /// the order they had (see <see cref="HoldOrder"/>).
    /// </summary>
    private void Render(ProcessSnapshot snap, bool resort)
    {
        Take(snap);
        UpdateSummary(snap);
        var visuals = ProcessVisuals.Instance;
        visuals.Prune(snap.Processes);
        bool hold = !resort && HoldOrder;

        string filter = _filter;
        bool digits = filter.Length > 0 && filter.All(char.IsAsciiDigit);
        // Reused from refresh to refresh (Render runs on the UI thread and never re-enters).
        var shown = _shown; shown.Clear();
        var paths = _paths; paths.Clear();
        var aliveKeys = _aliveKeys; aliveKeys.Clear();
        if (_pidKeys.Count > snap.Processes.Count + 256) _pidKeys.Clear();
        foreach (var p in snap.Processes)
        {
            if (p.Pid <= 0) continue;
            aliveKeys.Add(PidKey(p.Pid));
            string? path = visuals.PathOf(p);
            paths[p.Pid] = path;
            // Digits also match a PID by its start, so "12" finds 1204 as you type it. The name
            // matches by the executable or by the friendly name shown in the grouped view.
            if (filter.Length > 0 &&
                !p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !(_grouped && visuals.DisplayName(p.Name, path).Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
                !(digits && p.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith(filter, StringComparison.Ordinal)))
                continue;
            shown.Add(p);
        }

        var windows = _shownWindows ??= DemoData.Active ? DemoData.Windows(snap.Processes) : WindowOwners.Scan();
        _hung = windows.Hung;
        _lines.Clear();
        var order = SortOrder(hold);
        if (!_grouped)
        {
            var flat = shown.Select(p => ProcessLine(p, paths[p.Pid], p.Name, null)).ToList();
            flat.Sort(order);
            _lines.AddRange(flat);
        }
        else
        {
            BuildGrouped(shown, paths, order, digits, aliveKeys, windows.Apps);
        }

        // A process that has exited is forgotten, so its PID being reused later selects nothing.
        // One that is only hidden by the filter stays selected for when the filter is cleared.
        // Nor does a new process that took the ID between two refreshes inherit the selection.
        if (_selectedKey.Length > 0 && (!aliveKeys.Contains(_selectedKey) || PidTakenOver(_selectedKey))) _selectedKey = "";

        // A filter that matches nothing must not leave a blank list.
        bool none = shown.Count == 0 && filter.Length > 0;
        if (none) EmptyText.Text = snap.Processes.Count == 0 ? "Process list unavailable."
            : Fmt.NoMatch("processes", filter, snap.Processes.Count(p => p.Pid > 0));
        EmptyText.Visibility = none ? Visibility.Visible : Visibility.Collapsed;

        _lineByKey.Clear();
        _ranks.Clear();
        for (int i = 0; i < _lines.Count; i++)
        {
            _lineByKey[_lines[i].Key] = _lines[i];
            _ranks[_lines[i].Key] = i;
        }

        while (_rows.Count > _lines.Count) _rows.RemoveAt(_rows.Count - 1);
        for (int i = 0; i < _lines.Count; i++)
        {
            if (i == _rows.Count) _rows.Add(new ProcessRow());
            var line = _lines[i];
            var row = _rows[i];
            switch (line.Kind)
            {
                case ProcessRowKind.Section:
                    row.ShowSection(line.SectionIndex, line.SectionTitle);
                    break;
                case ProcessRowKind.Group:
                    row.ShowGroup(line.Group!, line.Display, visuals.IconOf(line.Path), _totalRam, _expanded.Contains(line.Key),
                        line.Gpu, line.Hung);
                    break;
                default:
                    row.ShowProcess(line.Process!, line.Display, visuals.IconOf(line.Path), _totalRam,
                        child: line.Kind == ProcessRowKind.Child, grouped: _grouped, line.Gpu, line.Hung);
                    break;
            }
            row.SelectionOpacity = line.Key == _selectedKey ? 1 : 0;
        }
        FollowFocus();
        // A row object can change kind in place (a process slot becomes a section title), which
        // raises no ContainerContentChanging, so the realized containers are brought up to date
        // here. Only those: asking ContainerFromIndex for every row cost a WinRT call per process.
        ForEachRealized(c =>
        {
            if (List.ItemFromContainer(c) is ProcessRow r) { c.IsHitTestVisible = !r.IsSection; return true; }
            return false;
        });
        UpdateCommandBar();
    }

    private void BuildGrouped(List<ProcessInfo> shown, Dictionary<int, string?> paths,
        Comparison<Line> order, bool digits, HashSet<string> aliveKeys, IReadOnlySet<int> windowed)
    {
        var visuals = ProcessVisuals.Instance;
        var groups = ProcessGrouping.Build(shown, windowed, pid => paths.GetValueOrDefault(pid));

        _groupKeys.Clear();
        string[] titles = ["Apps", "Background processes", "Windows processes"];
        foreach (var cat in new[] { ProcessCategory.App, ProcessCategory.Background, ProcessCategory.Windows })
        {
            var inSection = groups.Where(g => g.Category == cat).ToList();
            if (inSection.Count == 0) continue;
            _lines.Add(new Line
            {
                Kind = ProcessRowKind.Section,
                Key = $"s:{(int)cat}",
                SectionIndex = (int)cat,
                SectionTitle = $"{titles[(int)cat]} ({inSection.Count})",
            });

            var tops = new List<Line>(inSection.Count);
            foreach (var g in inSection)
            {
                var main = g.Main;
                string? path = paths.GetValueOrDefault(main.Pid);
                string display = visuals.DisplayName(g.Name, path);
                if (g.Members.Count == 1)
                {
                    tops.Add(ProcessLine(main, path, display, null));
                    continue;
                }
                string key = $"g:{g.Key}";
                _groupKeys.Add(key);
                aliveKeys.Add(key);
                tops.Add(new Line
                {
                    Kind = ProcessRowKind.Group, Key = key, Display = display, Name = g.Name, Pid = main.Pid,
                    Cpu = g.CpuPercent, Mem = g.WorkingSetBytes, Io = g.IoBytesPerSec, Threads = g.ThreadCount,
                    Group = g, Path = path,
                    Gpu = _shownGpu?.Of(g.Members.Select(m => m.Pid)), Hung = g.Members.Any(m => _hung.Contains(m.Pid)),
                });
            }
            tops.Sort(order);

            foreach (var top in tops)
            {
                _lines.Add(top);
                // A PID typed into the filter opens the groups that hold a match, so it is seen.
                if (top.Group is not { } g || !(_expanded.Contains(top.Key) || digits)) continue;
                var children = g.Members.Select(m => ProcessLine(m, paths.GetValueOrDefault(m.Pid), m.Name, top.Key)).ToList();
                children.Sort(order);
                _lines.AddRange(children);
            }
        }
    }

    private readonly List<ProcessInfo> _shown = [];
    private readonly Dictionary<int, string?> _paths = [];
    private readonly HashSet<string> _aliveKeys = new(StringComparer.Ordinal);

    // "p:PID" for each PID, made once per process instead of twice per process per refresh.
    private readonly Dictionary<int, string> _pidKeys = [];

    private string PidKey(int pid)
    {
        if (!_pidKeys.TryGetValue(pid, out var key)) _pidKeys[pid] = key = $"p:{pid}";
        return key;
    }

    private Line ProcessLine(ProcessInfo p, string? path, string display, string? parentKey) => new()
    {
        Kind = parentKey is null ? ProcessRowKind.Process : ProcessRowKind.Child,
        Key = PidKey(p.Pid),
        Display = display,
        Name = p.Name,
        Pid = p.Pid,
        Cpu = p.CpuPercent,
        Mem = p.WorkingSetBytes,
        Io = p.IoBytesPerSec,
        Threads = p.ThreadCount,
        Gpu = _shownGpu?.Of(p.Pid),
        Hung = _hung.Contains(p.Pid),
        Process = p,
        Path = path,
        ParentKey = parentKey,
    };

    /// <summary>
    /// The order for the current sort column. Always a total order (the key breaks ties): List.Sort
    /// is not stable, and lines that compare equal would otherwise swap places between refreshes
    /// for no visible reason. CPU sorts on the value shown (one decimal, and anything under 0.05%
    /// shows as idle), so the hundreds of idle processes keep a steady order by memory instead of
    /// shuffling on noise in the third decimal. With <paramref name="hold"/>, lines that were on
    /// screen keep their previous order and new ones follow them.
    /// </summary>
    private Comparison<Line> SortOrder(bool hold)
    {
        int dir = _sortDesc ? -1 : 1;
        Comparison<Line> by = _sortKey switch
        {
            "name" => (a, b) => Then(dir * string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase), a, b),
            "pid" => (a, b) => Then(dir * a.Pid.CompareTo(b.Pid), a, b),
            "mem" => (a, b) => Then(dir * a.Mem.CompareTo(b.Mem), a, b),
            "io" => (a, b) => Then(dir * a.Io.CompareTo(b.Io), a, b),
            // As CPU: on the value shown, then by memory.
            "gpu" => (a, b) =>
            {
                int c = dir * Shown(a.Gpu ?? 0).CompareTo(Shown(b.Gpu ?? 0));
                if (c == 0) c = b.Mem.CompareTo(a.Mem);
                return Then(c, a, b);
            },
            "thr" => (a, b) => Then(dir * a.Threads.CompareTo(b.Threads), a, b),
            _ => (a, b) =>
            {
                int c = dir * Shown(a.Cpu).CompareTo(Shown(b.Cpu));
                if (c == 0) c = b.Mem.CompareTo(a.Mem);   // then by memory, largest first
                return Then(c, a, b);
            },
        };
        if (!hold || _ranks.Count == 0) return by;
        // No copy needed: Render sorts with this comparison before it rebuilds _ranks.
        var ranks = _ranks;
        return (a, b) =>
        {
            int ra = ranks.TryGetValue(a.Key, out var x) ? x : int.MaxValue;
            int rb = ranks.TryGetValue(b.Key, out var y) ? y : int.MaxValue;
            return ra != rb ? ra.CompareTo(rb) : by(a, b);
        };

        static int Then(int c, Line a, Line b) => c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
        static double Shown(double percent) => percent < 0.05 ? 0 : Math.Round(percent, 1);
    }

    // ---------------------------------------------------------------- selection and keys

    private long? _selectedStart;

    private bool PidTakenOver(string key) =>
        !DemoData.Active && _selectedStart is { } then && key.StartsWith("p:", StringComparison.Ordinal)
        && int.TryParse(key.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid)
        && _shownSnap?.Processes.FirstOrDefault(p => p.Pid == pid)?.StartTime?.ToFileTime() is { } now && now != then;

    private void SelectKey(string key)
    {
        _selectedKey = key;
        _selectedStart = _lineByKey.TryGetValue(key, out var line) ? line.Process?.StartTime?.ToFileTime() : null;
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].SelectionOpacity = key.Length > 0 && _rows[i].Key == key ? 1 : 0;
        UpdateCommandBar();
    }

    private void UpdateCommandBar()
    {
        bool any = !MapShown && _selectedKey.Length > 0 && _lineByKey.TryGetValue(_selectedKey, out var l) && l.Kind != ProcessRowKind.Section;
        EndButton.IsEnabled = any;
        DetailsButton.IsEnabled = any;
    }

    private void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ProcessRow { IsSection: false } r) SelectKey(r.Key);
    }

    /// <summary>Arrow keys move keyboard focus from row to row; the row they land on is selected,
    /// as the ListView's own selection did. A click is handled by ItemClick.</summary>
    private void List_GotFocus(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is ListViewItem { FocusState: FocusState.Keyboard } item &&
            List.ItemFromContainer(item) is ProcessRow row)
        {
            _focusKey = row.Key;
            // A section can take keyboard focus even though it ignores pointer clicks.
            // Delete and Enter must not act on the previous process from that heading.
            SelectKey(row.IsSection ? "" : row.Key);
        }
    }

    /// <summary>Task Manager's keys: Right and Left open and close a group (Left on a process in
    /// a group goes back to the group), Enter shows details, Delete ends the task.</summary>
    private async void List_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_lineByKey.TryGetValue(_selectedKey, out var line)) return;
        // Only for the keyboard's own focus. After a click the focus stays on that place in the list,
        // which shows another process once the order changes, while the clicked one keeps the highlight:
        // the keys act on the highlighted one, as the buttons above do, and the question names it.
        if (e.OriginalSource is ListViewItem { FocusState: FocusState.Keyboard } item && List.ItemFromContainer(item) is ProcessRow focused
            && (focused.IsSection || focused.Key != line.Key)) return;
        // A held Enter or Delete repeats: it queued one dialog per repeat.
        if (e.KeyStatus.WasKeyDown && e.Key is VirtualKey.Enter or VirtualKey.Delete) return;
        switch (e.Key)
        {
            case VirtualKey.Right when line.Kind == ProcessRowKind.Group && !_expanded.Contains(line.Key):
                SetExpanded(line.Key, true); e.Handled = true; break;
            case VirtualKey.Left when line.Kind == ProcessRowKind.Group && _expanded.Contains(line.Key):
                SetExpanded(line.Key, false); e.Handled = true; break;
            case VirtualKey.Left when line.ParentKey is { } parent:
                SelectKey(parent); _focusKey = parent; FollowFocus(); e.Handled = true; break;
            case VirtualKey.Enter:
                e.Handled = true;
                if (TargetFor(line.Key) is { } t) await ShowDetails(t);
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                if (TargetFor(line.Key) is { } d) await EndTarget(d);
                break;
        }
    }

    private void List_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOverList = true;
        if (_shownSnap is { } s && FreezeButton.IsChecked != true) UpdateSummary(s);
    }

    private void List_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOverList = false;
        _holdUntil = DateTime.UtcNow + HoldAfterLeave;
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProcessRow { IsGroup: true } r })
        {
            SelectKey(r.Key);
            SetExpanded(r.Key, !_expanded.Contains(r.Key));
        }
    }

    private void SetExpanded(string key, bool open)
    {
        if (open) _expanded.Add(key); else _expanded.Remove(key);
        // Keeps the held order: the group's processes open under it and nothing else moves.
        if (_shownSnap is { } snap) Render(snap, resort: false);
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
        _expanded.UnionWith(_groupKeys);
        if (_shownSnap is { } snap) Render(snap, resort: false);
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e)
    {
        _expanded.Clear();
        if (_shownSnap is { } snap) Render(snap, resort: false);
    }

    // ---------------------------------------------------------------- toolbar / headers

    private void Filter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loaded) return;
        string filter = Filter.Text.Trim();
        if (filter == _filter) return;
        _filter = filter;
        // While frozen the filter works on the frozen snapshot, as sorting does, so the values
        // stay the ones that were frozen.
        if (FreezeButton.IsChecked == true && _shownSnap is { } frozen) Render(frozen, resort: true);
        else OnTick(null, EventArgs.Empty);
        // What matches starts at the top, not where the longer list had been scrolled to.
        if (_rows.Count > 0) List.ScrollIntoView(_rows[0], ScrollIntoViewAlignment.Leading);
    }

    private void Freeze_Click(object sender, RoutedEventArgs e)
    {
        FreezeIcon.Glyph = FreezeButton.IsChecked == true ? "" : "";
        if (FreezeButton.IsChecked != true) OnTick(null, EventArgs.Empty);  // resume right away
        else if (_shownSnap is { } s) UpdateSummary(s);
    }

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        _grouped = GroupButton.IsChecked == true;
        ExpandAllItem.IsEnabled = CollapseAllItem.IsEnabled = _grouped;
        AppSettings.Current.ProcessGrouping = _grouped;
        AppSettings.Current.Save();
        _ranks.Clear();
        if (FreezeButton.IsChecked == true && _shownSnap is { } frozen) Render(frozen, resort: true);
        else OnTick(null, EventArgs.Empty);
    }

    private async void EndSelected_Click(object sender, RoutedEventArgs e)
    {
        if (TargetFor(_selectedKey) is { } t) await EndTarget(t);
    }

    private async void DetailsSelected_Click(object sender, RoutedEventArgs e)
    {
        if (TargetFor(_selectedKey) is { } t) await ShowDetails(t);
    }

    // ---------------------------------------------------------------- resizable columns
    //
    // {Binding} on ColumnDefinition.Width does not propagate in WinUI 3, so widths are applied
    // imperatively to the header grid and to each realized row grid. Column boundaries are
    // draggable through the grips (Grip0-5), small elements laid over the header buttons on
    // each boundary: a press there is the grip's and never sorts, and positions are read in the
    // (never-moving) HeaderGrid's frame. Dragging a boundary transfers width between its two
    // adjacent columns (Excel-style), so the line follows the cursor. While dragging only the
    // header moves with every pointer move; the rows follow once per frame and the list stops
    // refreshing until release (it used to re-lay out every realized row twice per pixel).
    //
    // The saved widths are a preference. When the table is too narrow for all of them plus the
    // Name column's minimum, FitColumns narrows the six fixed columns (each no further than its
    // own minimum) so the table fits; otherwise the last column was simply cut off ("Thre").
    // What is applied to the header and the rows is _applied, never the raw preference, and the
    // boundary maths below works on _applied too.

    private const double NameMinWidth = 190;   // the Name column's MinWidth in the XAML

    // Each boundary: left column (null = the flexible Name column) and right column. Dragging
    // right grows Left and shrinks Right by the same amount.
    private static readonly (string? Left, string Right)[] Boundaries =
    [
        (null, "Pid"),
        ("Pid", "Cpu"),
        ("Cpu", "Mem"),
        ("Mem", "Io"),
        ("Io", "Gpu"),
        ("Gpu", "Thr"),
    ];

    private readonly ProcessColumns _cols = new();
    private readonly double[] _applied = new double[ProcessColumns.Keys.Length];   // widths in use, see FitColumns
    private int _dragIndex = -1;
    private double _dragStartX;
    private double _dragStartLeft;   // start width of the boundary's left column (0 for Name)
    private double _dragStartRight;  // start width of the boundary's right column
    private double _dragStartName;   // start width of the Name column

    private void InitColumns()
    {
        FitColumns();
        // While a boundary is dragged only the header follows every pointer move; the rows catch
        // up once per frame (and the list stops refreshing), so a drag no longer re-lays out
        // every realized row twice per pixel.
        _cols.PropertyChanged += (_, _) => FitColumns(rowsNow: _dragIndex < 0);
        // The Border, not HeaderGrid: when the columns overflow, a Grid is laid out at its full
        // desired width and clipped, so HeaderGrid.ActualWidth would report the overflowing width.
        HeaderBorder.SizeChanged += (_, _) => FitColumns();

        foreach (var grip in Grips)
        {
            grip.ShowResizeCursor(true);
            grip.PointerEntered += Grip_PointerEntered;
            grip.PointerExited += Grip_PointerExited;
            grip.PointerPressed += Grip_PointerPressed;
            grip.PointerMoved += Grip_PointerMoved;
            grip.PointerReleased += Grip_PointerReleased;
            grip.PointerCaptureLost += Grip_PointerReleased;
            grip.DoubleTapped += Grip_DoubleTapped;
        }
    }

    /// <summary>Width the table's columns share: the header row minus HeaderGrid's margins, which
    /// is also a list row minus its right padding.</summary>
    private double TableWidth() =>
        HeaderBorder.ActualWidth - HeaderGrid.Margin.Left - HeaderGrid.Margin.Right;

    /// <summary>Work out the widths actually used (see the comment block above) and apply them to
    /// the header and every realized row.</summary>
    private void FitColumns(bool rowsNow = true)
    {
        var keys = ProcessColumns.Keys;
        double room = TableWidth() - NameMinWidth;
        double wanted = 0, slack = 0;
        foreach (var k in keys)
        {
            wanted += _cols.Get(k);
            slack += Math.Max(0, _cols.Get(k) - ProcessColumns.Min(k));
        }

        // Share the shortfall out in proportion to how far each column is above its minimum.
        double share = TableWidth() > 0 && wanted > room && slack > 0
            ? Math.Min(1, (wanted - room) / slack)
            : 0;
        for (int i = 0; i < keys.Length; i++)
        {
            double want = _cols.Get(keys[i]);
            double over = Math.Max(0, want - ProcessColumns.Min(keys[i]));
            _applied[i] = Math.Floor(want - over * share);
        }

        ApplyColumns(HeaderGrid);
        PositionGrips();
        if (rowsNow) ApplyRows();
        else if (!_rowsPending)
        {
            _rowsPending = true;
            CompositionTarget.Rendering += ApplyRowsOnFrame;
        }
    }

    private bool _rowsPending;

    private void ApplyRowsOnFrame(object? sender, object e)
    {
        CompositionTarget.Rendering -= ApplyRowsOnFrame;
        _rowsPending = false;
        ApplyRows();
    }

    private void ApplyRows() => ForEachRealized(c =>
    {
        if (c.ContentTemplateRoot is Grid g) ApplyColumns(g);
        return true;
    });

    // Containers the list has realized and not put back in its recycle queue, kept up to date by
    // ContainerContentChanging. Only these can be on screen, so per-tick work touches ~a screenful
    // of rows instead of every process.
    private readonly HashSet<SelectorItem> _realized = [];
    private readonly List<SelectorItem> _staleRealized = [];

    /// <summary>Runs <paramref name="apply"/> on every realized container. A container it returns
    /// false for no longer holds a row and is forgotten until the list realizes it again.</summary>
    private void ForEachRealized(Func<SelectorItem, bool> apply)
    {
        foreach (var c in _realized)
            if (!apply(c)) _staleRealized.Add(c);
        foreach (var c in _staleRealized) _realized.Remove(c);
        _staleRealized.Clear();
    }

    private Controls.ResizeGrid[] Grips => _grips ??= [Grip0, Grip1, Grip2, Grip3, Grip4, Grip5];
    private Controls.ResizeGrid[]? _grips;
    private Rectangle[] Dividers => _dividers ??= [Div0, Div1, Div2, Div3, Div4, Div5];
    private Rectangle[]? _dividers;
    private Rectangle[] HotLines => _hotLines ??= [Hot0, Hot1, Hot2, Hot3, Hot4, Hot5];
    private Rectangle[]? _hotLines;

    /// <summary>Centres each grip on its column boundary.</summary>
    private void PositionGrips()
    {
        bool show = TableWidth() > 0;
        for (int i = 0; i < Grips.Length; i++)
        {
            Canvas.SetLeft(Grips[i], Math.Round(BoundaryX(i)) - Grips[i].Width / 2);
            Grips[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void HighlightGrip(int index, bool on)
    {
        // The two lines are drawn in XAML with theme colours; this only picks one. It used to look
        // up two brushes that are not in the page's resources, which threw on every hover, press
        // and release: no highlight, and a finished drag was never saved.
        Dividers[index].Opacity = on ? 0 : 1;
        HotLines[index].Opacity = on ? 1 : 0;
    }

    private void ApplyColumns(Grid grid)
    {
        if (grid.ColumnDefinitions.Count <= _applied.Length) return;
        for (int i = 0; i < _applied.Length; i++)
            if (grid.ColumnDefinitions[i + 1].Width.Value != _applied[i])
                grid.ColumnDefinitions[i + 1].Width = new GridLength(_applied[i]);
    }

    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is { } item)
        {
            if (args.InRecycleQueue) _realized.Remove(item);
            else _realized.Add(item);
        }
        if (args.ItemContainer?.ContentTemplateRoot is Grid g) ApplyColumns(g);
        // A section title is not a row you can select, open a menu on or hover-highlight.
        if (args.ItemContainer is { } c && args.Item is ProcessRow r) c.IsHitTestVisible = !r.IsSection;
    }

    private double Applied(string key) => _applied[Array.IndexOf(ProcessColumns.Keys, key)];

    /// <summary>X (in HeaderGrid space) of boundary <paramref name="index"/>, measured from the
    /// right edge so the flexible Name column doesn't distort it.</summary>
    private double BoundaryX(int index)
    {
        double x = TableWidth();
        for (int i = _applied.Length - 1; i >= index; i--) x -= _applied[i];
        return index >= 0 && index < _applied.Length ? x : 0;
    }

    private void PositionGuide(double headerLocalX) =>
        ResizeGuide.Margin = new Thickness(HeaderGrid.Margin.Left + headerLocalX - 1, 0, 0, 0);

    private static int GripIndex(object sender) =>
        sender is FrameworkElement { Tag: string t } && int.TryParse(t, out int i) ? i : -1;

    private void Grip_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        int i = GripIndex(sender);
        if (i < 0 || (_dragIndex >= 0 && _dragIndex != i)) return;
        HighlightGrip(i, true);
        PositionGuide(BoundaryX(i));
        ResizeGuide.Opacity = 0.55;
    }

    private void Grip_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        int i = GripIndex(sender);
        if (i < 0 || _dragIndex == i) return;   // keep it lit while it is dragged
        HighlightGrip(i, false);
        if (_dragIndex < 0) ResizeGuide.Opacity = 0;
    }

    private void Grip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIndex < 0 || GripIndex(sender) != _dragIndex) return;
        ResizeTo(e.GetCurrentPoint(HeaderGrid).Position.X - _dragStartX);
        PositionGuide(BoundaryX(_dragIndex));
        e.Handled = true;
    }

    private void ResizeTo(double delta)
    {
        var (left, right) = Boundaries[_dragIndex];

        // Clamp the applied delta so both adjacent columns stay in range.
        double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
        if (left is not null)
        {
            lo = Math.Max(lo, ProcessColumns.Min(left) - _dragStartLeft);
            hi = Math.Min(hi, ProcessColumns.Max(left) - _dragStartLeft);
        }
        else
        {
            // The Name column is the left one: PID can only take what Name has above its
            // minimum, or the table would overflow again and FitColumns would squeeze the rest.
            lo = Math.Max(lo, Math.Min(0, NameMinWidth - _dragStartName));
        }
        lo = Math.Max(lo, _dragStartRight - ProcessColumns.Max(right));
        hi = Math.Min(hi, _dragStartRight - ProcessColumns.Min(right));
        if (lo > hi) return;
        delta = Math.Clamp(delta, lo, hi);

        if (left is not null) _cols.SetPixels(left, _dragStartLeft + delta);
        _cols.SetPixels(right, _dragStartRight - delta);
    }

    private void Grip_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        int near = GripIndex(sender);
        if (near < 0 || !e.GetCurrentPoint(HeaderGrid).Properties.IsLeftButtonPressed) return;
        double x = e.GetCurrentPoint(HeaderGrid).Position.X;

        // Start from what is on screen. If FitColumns had narrowed the saved widths to fit, adopt
        // the narrowed ones as the preference first; a drag then moves only the two columns
        // either side of the boundary, so the line stays under the cursor.
        for (int i = 0; i < ProcessColumns.Keys.Length; i++)
            if (_cols.Get(ProcessColumns.Keys[i]) != _applied[i])
                _cols.SetPixels(ProcessColumns.Keys[i], _applied[i]);

        var (left, right) = Boundaries[near];
        _dragIndex = near;
        // Measured from the boundary, not the press: grabbing a grip a few px off the line does
        // not make the line jump to the cursor, and the line keeps that offset while dragging.
        _dragStartX = x;
        _dragStartLeft = left is null ? 0 : Applied(left);
        _dragStartRight = Applied(right);
        _dragStartName = BoundaryX(0);
        ((UIElement)sender).CapturePointer(e.Pointer);
        HighlightGrip(near, true);
        PositionGuide(BoundaryX(near));
        ResizeGuide.Opacity = 0.9;
        e.Handled = true;
    }

    private void Grip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        int i = GripIndex(sender);
        if (_dragIndex < 0 || i != _dragIndex) return;
        _dragIndex = -1;
        ResizeGuide.Opacity = 0;
        HighlightGrip(i, false);
        try { ((UIElement)sender).ReleasePointerCapture(e.Pointer); } catch { }
        FitColumns();                           // the rows, now, at their final widths
        _cols.Persist();
        if (TelemetryHub.Instance.LastProcesses is { } snap && FreezeButton.IsChecked != true)
            Render(snap, resort: false);        // catch up on the refreshes skipped while dragging
        e.Handled = true;
    }

    /// <summary>Double-click a boundary: the column on its left goes back to its default width
    /// (for the first boundary, whose left is the flexible Name column, the PID column does).</summary>
    private void Grip_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        int near = GripIndex(sender);
        if (near < 0) return;
        var (left, right) = Boundaries[near];
        string key = left ?? right;
        _cols.SetPixels(key, ProcessColumns.Default(key));
        _cols.Persist();
        e.Handled = true;
    }

    private void ResetColumns_Click(object sender, RoutedEventArgs e) => _cols.Reset();

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;
        if (_sortKey == key) _sortDesc = !_sortDesc;
        else { _sortKey = key; _sortDesc = key is not "name"; }
        UpdateHeaderGlyphs();

        // Sorting is an explicit action — it works even while the list is frozen. When frozen we
        // re-sort the snapshot already on screen (keeping its frozen values); otherwise a normal
        // refresh re-sorts against live data.
        if (FreezeButton.IsChecked == true) { if (_shownSnap is { } frozen) Render(frozen, resort: true); }
        else OnTick(null, EventArgs.Empty);
    }

    private void UpdateHeaderGlyphs()
    {
        (string key, string label)[] cols =
        [
            ("name", "Name"), ("pid", "PID"), ("cpu", "CPU"), ("mem", "Memory"), ("io", "I/O"), ("gpu", "GPU"), ("thr", "Threads"),
        ];
        foreach (var (key, label) in cols)
        {
            string arrow = _sortDesc ? "▾" : "▴";
            // The arrow goes on the outer side of the label: after Name, but before the
            // right-aligned numeric labels, so their text still ends in line with the values.
            _labels[key].Text = key != _sortKey ? label : key == "name" ? $"{label} {arrow}" : $"{arrow} {label}";
            _labels[key].FontWeight = key == _sortKey ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
        // A button holding two TextBlocks has no name of its own for a screen reader.
        foreach (var (key, button) in HeaderButtons())
        {
            string column = cols.First(c => c.key == key).label;
            AutomationProperties.SetName(button, key != _sortKey ? $"Sort by {column}"
                : $"{column}, sorted {(_sortDesc ? "descending" : "ascending")}");
        }
    }

    // ---------------------------------------------------------------- context menu
    //
    // Every action reads _menuTarget, the PID and name copied when the menu opened, never the
    // row's DataContext: that slot shows another line after the next refresh, which can come
    // between the click and the end of a confirmation dialog.

    private async void End_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is { } t) await EndTarget(t);
    }

    /// <summary>End one process, or every process in a group (as Task Manager's End task on an app).</summary>
    private async Task EndTarget(ProcTarget row)
    {
        if (await DemoBlocked()) return;
        if (row.Members is { Count: > 1 } members)
        {
            // A critical process takes Windows down with it, so that warning is shown whatever the
            // "Confirm before ending processes" setting says.
            bool critical = members.Any(m => ProcessActions.IsCritical(m.Pid));
            bool go = critical
                ? await ConfirmCritical($"{row.Display} includes a critical Windows process",
                    $"Ending all {members.Count} {row.Name} processes makes Windows stop or restart immediately. "
                    + "Unsaved work in every open program is lost.", "End all")
                : await Confirm($"End {row.Display}?",
                    $"All {members.Count} {row.Name} processes are ended. Unsaved work in this program will be lost.", "End task");
            if (!go) return;
            var (failures, failed) = await Task.Run(() =>
            {
                ActionResult? first = null;
                int count = 0;
                foreach (var (pid, started) in members)
                {
                    var r = ProcessActions.EndTask(pid, started);
                    // A helper that quit when its parent was ended is gone, which is what was asked.
                    if (!ProcessActions.Ended(r)) { count++; first ??= r; }
                }
                return (count, first);
            });
            if (failed is { } f)
                Report(new ActionResult(false, $"{failures} of {members.Count} processes could not be ended. {f.Message}"), "End task");
            return;
        }

        bool ok = ProcessActions.IsCritical(row.Pid)
            ? await ConfirmCritical($"{row.Name} is a critical Windows process",
                $"Ending {row.Name} makes Windows stop or restart immediately. "
                + "Unsaved work in every open program is lost.", "End task")
            : await Confirm($"End {row.Display}?", "Unsaved work in this program will be lost.", "End task");
        if (!ok) return;
        Report(ProcessActions.EndTask(row.Pid, row.StartedAt), "End task");
    }

    private async void EndTree_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } row || await DemoBlocked()) return;
        if (TelemetryHub.Instance.LastProcesses is not { } snap) return;
        bool ok = await Task.Run(() => ProcessActions.TreeHasCritical(row.Pid, snap))
            ? await ConfirmCritical("This tree includes a critical Windows process",
                $"{row.Name} or one of its child processes is critical to Windows. Ending the tree "
                + "makes Windows stop or restart immediately. Unsaved work in every open program is lost.", "End tree")
            : await Confirm($"End {row.Name} and its child processes?", "Unsaved work will be lost.", "End tree");
        if (!ok) return;
        // Only the tree checked for critical processes was confirmed. Core rechecks the start
        // time of each member, so a newly arrived process never takes an old one's place.
        Report(await Task.Run(() => ProcessActions.EndTaskTree(row.Pid, snap, row.StartedAt)), "End process tree");
    }

    private async void Suspend_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !await DemoBlocked()) Report(ProcessActions.Suspend(r.Pid, r.StartedAt), "Suspend"); }

    private async void Resume_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !await DemoBlocked()) Report(ProcessActions.Resume(r.Pid, r.StartedAt), "Resume"); }

    private async void Eco_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !await DemoBlocked()) Report(ProcessActions.SetEfficiencyMode(r.Pid, !_ecoOn, r.StartedAt), "Efficiency mode"); }

    private async void Priority_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } r || sender is not FrameworkElement { Tag: string tag }) return;
        if (await DemoBlocked()) return;
        if (Enum.TryParse<ProcessPriority>(tag, out var pri))
            Report(ProcessActions.SetPriority(r.Pid, pri, r.StartedAt), "Set priority");
    }

    /// <summary>
    /// In demo mode the rows are made up, but their PIDs are ordinary numbers that may belong to
    /// a real process on this PC, so an action would land on whatever that happens to be.
    /// </summary>
    private async Task<bool> DemoBlocked()
    {
        if (!Services.DemoData.Active) return false;
        await Services.Dialogs.InfoAsync("Demo mode", "These processes are sample data, so nothing was changed.", XamlRoot);
        return true;
    }

    // In the background: looking for a file on a share that is gone takes many seconds.
    private async void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (DemoData.RefuseChanges()) return;
        if (_menuTarget is not { } r) return;
        Report(await Task.Run(() => ProcessActions.OpenFileLocation(PathFor(r))), "Open file location");
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } r) return;
        Copy(PathFor(r) ?? r.Name);
    }

    /// <summary>The path the line was drawn with. The demo's PIDs are made up, so none is read
    /// from whatever real process has that number.</summary>
    private static string? PathFor(ProcTarget r) =>
        r.Path ?? (DemoData.Active ? null : ProcessDetailsProvider.ImagePath(r.Pid));

    private void CopyPid_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r) Copy(r.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture)); }

    private void Search_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !DemoData.RefuseChanges()) Report(ProcessActions.SearchOnline(r.Name), "Search the web"); }

    private async void Props_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r) await ShowDetails(r); }

    private async void List_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // The line that was double-clicked (its first click selected it). Copy what it shows now:
        // the slot shows something else after the next refresh. A group opens or closes instead.
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ProcessRow { IsSection: false } r) return;
        if (r.IsGroup) { SetExpanded(r.Key, !_expanded.Contains(r.Key)); return; }
        if (TargetFor(r.Key) is { } t) await ShowDetails(t);
    }

    // ---------------------------------------------------------------- helpers

    private static void Copy(string text) => Services.Clip.SetText(text);

    private async Task<bool> Confirm(string title, string body, string primary)
    {
        if (!Services.AppSettings.Current.ConfirmProcessActions) return true;
        return await Services.Dialogs.ConfirmAsync(title, body, primary, destructive: true, XamlRoot);
    }

    /// <summary>The warning before ending a critical process. Never skipped by the Settings
    /// switch, and Cancel is the default so Enter does not take the PC down.</summary>
    private async Task<bool> ConfirmCritical(string title, string body, string primary)
    {
        // A dialog that cannot be shown comes back as None, which is a Cancel, never a yes.
        return await Services.Dialogs.ConfirmAsync(title,
            new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap }, primary, destructive: true, XamlRoot);
    }

    private async void Report(ActionResult result, string what)
    {
        if (result.Success) return;
        // Queued behind any dialog already open, and never thrown out of this fire-and-forget helper.
        await Services.Dialogs.InfoAsync($"Could not {what.ToLowerInvariant()}", result.Message ?? "Unknown error.", XamlRoot);
    }

    private async Task ShowDetails(ProcTarget row)
    {
        // A group opens on its main process with a picker for the others.
        var inspector = new Controls.ProcessInspector(row.Pid, row.Name, row.StartedAt, row.Members);
        var dialog = new ContentDialog
        {
            Content = inspector,
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };
        // A ContentDialog clamps its content to ContentDialogMaxWidth (548 by default) and
        // ContentDialogMaxHeight. The inspector sizes itself to the window within these and
        // scrolls its cards inside, so raise both enough for it to be worth reading.
        dialog.Resources["ContentDialogMaxWidth"] = 840.0;
        dialog.Resources["ContentDialogMaxHeight"] = 1000.0;
        // The dialog opens in a popup, outside the window content that carries PowerX's own theme
        // setting: follow the page so a Light choice on a dark Windows is not shown a dark dialog.
        if ((XamlRoot?.Content ?? App.Window?.Content) is FrameworkElement themed) dialog.RequestedTheme = themed.ActualTheme;
        try { await Services.Dialogs.ShowAsync(dialog); }
        finally { inspector.Dispose(); }
    }
}
