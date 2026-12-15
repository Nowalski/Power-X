using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Processes;

namespace PowerX.App.Views;

public sealed partial class ProcessesPage : Page
{
    // The list is a row of fixed slots, one per visible line (see ProcessRow). Each refresh
    // builds the lines (ProcessView: filter, sections, groups, sort) and writes line i into slot
    // i. Items are only added or removed at the end, and only when the number of lines changes,
    // so the ListView never moves, re-creates or animates a row: the rows stay put and the values
    // in them change.
    private readonly ObservableCollection<ProcessRow> _rows = [];
    private IReadOnlyList<ProcessViewItem> _lines = [];
    private ProcessSnapshot? _shownSnap;   // the snapshot on screen; a sort while frozen re-sorts it
    private IDisposable? _subscription;
    private string _filter = "";
    private string _sortKey = "cpu";
    private bool _sortDesc = true;
    private bool _loaded;
    private ulong _totalRam;

    // Grouping and folding. Expanded groups are remembered by name for this visit; folded
    // sections and the grouping switch are kept in settings.
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ProcessSection> _collapsed = [];

    // Which PIDs own a window (for the Apps section). Asking Windows is cheap, but not every
    // tick's worth of cheap, so it is refreshed every few seconds.
    private HashSet<int> _windowed = [];
    private DateTime _windowedAt = DateTime.MinValue;

    // Hold order: while the pointer is over the list, and for a moment after it leaves, lines keep
    // their positions (their numbers still update) so a row never slides out from under the
    // cursor just before a click. _heldOrder is the order on screen when the hold began.
    private bool _pointerOver;
    private DateTime _holdUntil = DateTime.MinValue;
    private Dictionary<string, int>? _heldOrder;
    private static readonly TimeSpan HoldAfterLeave = TimeSpan.FromSeconds(1.5);

    // Selection belongs to a line's key ("n:chrome.exe", "p:1234"), not to a slot: it is
    // remembered when the user picks a row, and each refresh highlights whichever slot now holds
    // it (ProcessRow.SelectionOpacity). It is not the ListView's own selection: moving that from
    // slot to slot while the list has keyboard focus also moves focus to the new slot and
    // scrolls it into view, so the list chased the selected process up and down as it re-ranked.
    private string _selectedKey = "";

    public ProcessesPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        List.ItemsSource = _rows;
        _totalRam = TelemetryHub.Instance.LastMemory?.Value?.TotalPhysical ?? 0;
        GroupButton.IsChecked = AppSettings.Current.ProcessGrouping;
        foreach (var name in AppSettings.Current.CollapsedProcessSections)
            if (Enum.TryParse<ProcessSection>(name, out var sec)) _collapsed.Add(sec);
        List.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(List_KeyDown), true);
        _loaded = true;
        UpdateHeaderGlyphs();
        InitColumns();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
        ProcessIconCache.IconLoaded += OnIconLoaded;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _subscription?.Dispose();
        ProcessIconCache.IconLoaded -= OnIconLoaded;
    }

    /// <summary>An icon finished loading: show it now rather than on the next tick, without
    /// re-sorting (the order on screen is kept as it is).</summary>
    private void OnIconLoaded(object? sender, EventArgs e)
    {
        if (_shownSnap is { } snap && !_menuOpen) Render(snap, keepOrder: true);
    }

    // ---------------------------------------------------------------- refresh

    private bool _menuOpen;

    /// <summary>The process (or group) a right-click menu was opened on, copied when it opened.
    /// The slot under the cursor shows another line after the next refresh, and the menu's actions
    /// (and the confirmation dialogs they await) must still act on what the user clicked.</summary>
    private ProcTarget? _menuTarget;

    /// <param name="Pids">Every process the target stands for, each with when it started, read as
    /// the target was taken: with the PID it names one process, so an ID Windows has since handed
    /// to another program is not acted on (see <see cref="ProcessActions.EndTask(int, long?)"/>).</param>
    private sealed record ProcTarget(int Pid, string Name, IReadOnlyList<(int Pid, long? StartedAt)> Pids)
    {
        public bool IsGroup => Pids.Count > 1;
        public long? StartedAt => Pids.Count > 0 ? Pids[0].StartedAt : null;
    }

    private static ProcTarget? TargetOf(ProcessRow? r)
    {
        if (r is null || r.IsSection || r.Pid <= 0) return null;
        // The group's lowest PID first: it is the one used for "open file location" and details.
        IReadOnlyList<int> pids = r.Pids.Count > 0 ? r.Pids : new[] { r.Pid };
        return new ProcTarget(r.Pid, r.Name, [.. pids.Select(p => (p, ProcessActions.StartTimeOf(p)))]);
    }

    private void Menu_Opening(object sender, object e)
    {
        var row = sender is FlyoutBase { Target: FrameworkElement { DataContext: ProcessRow r } } ? r : null;
        if (row is null || row.IsSection)
        {
            // A section heading has no menu.
            (sender as FlyoutBase)?.Hide();
            _menuTarget = null;
            return;
        }
        _menuOpen = true;
        _menuTarget = TargetOf(row);
    }

    private void Menu_Closed(object sender, object e)
    {
        if (!_menuOpen) return;
        _menuOpen = false;
        if (FreezeButton.IsChecked != true) OnTick(null, EventArgs.Empty); // catch up (unless frozen on purpose)
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_loaded) return;
        if (_menuOpen) return;                 // hold the list still while a right-click menu is open
        // Freeze stops the *automatic* refresh (sender = TelemetryHub); explicit actions
        // (filter, or the unfrozen sort path) pass sender = null and still go through.
        if (sender is not null && FreezeButton.IsChecked == true) return;
        if (TelemetryHub.Instance.LastProcesses is not { } snap) return;
        if (_totalRam == 0) _totalRam = TelemetryHub.Instance.LastMemory?.Value?.TotalPhysical ?? 0;

        if (DateTime.UtcNow - _windowedAt > TimeSpan.FromSeconds(3))
        {
            _windowedAt = DateTime.UtcNow;
            _windowed = Services.DemoData.Active ? Services.DemoData.WindowedPids(snap) : SafeWindowed();
        }

        Summary.Text = $"{snap.TotalProcesses} processes · {snap.TotalThreads} threads" +
                       (FreezeButton.IsChecked == true ? " · frozen" : "");
        UpdateTotals(snap);
        // An automatic tick keeps the order while the pointer is over the list; an explicit action
        // (sender null: filter, sort, group, freeze off) always sorts afresh.
        Render(snap, keepOrder: sender is not null && Holding());
    }

    private static HashSet<int> SafeWindowed()
    {
        try { return WindowedProcesses.Pids(); }
        catch (Exception) { return []; }
    }

    private bool Holding() => _pointerOver || DateTime.UtcNow < _holdUntil;

    /// <summary>The figures over the column headers: total CPU, memory in use, all disk I/O
    /// and all threads, coloured by load like the gauges.</summary>
    private void UpdateTotals(ProcessSnapshot snap)
    {
        if (TelemetryHub.Instance.LastCpu?.Value is { } cpu)
        {
            TotalCpu.Text = $"{cpu.TotalUsagePercent:0}%";
            TotalCpu.Foreground = Design.LoadBrush(cpu.TotalUsagePercent);
        }
        if (TelemetryHub.Instance.LastMemory?.Value is { } mem)
        {
            TotalMem.Text = $"{mem.UsedPercent:0}%";
            TotalMem.Foreground = Design.LoadBrush(mem.UsedPercent);
        }
        double io = 0;
        foreach (var p in snap.Processes) io += p.IoBytesPerSec;
        TotalIo.Text = Fmt.Rate(io);
        TotalThr.Text = snap.TotalThreads.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>Build the lines for <paramref name="snap"/> and write them into the slots. When
    /// there are as many lines as before this makes no change to the collection at all, only to
    /// the values inside the rows.</summary>
    private void Render(ProcessSnapshot snap, bool keepOrder = false)
    {
        _shownSnap = snap;
        var options = new ProcessViewOptions
        {
            Filter = _filter,
            Group = GroupButton.IsChecked == true,
            Sections = _filter.Length == 0,      // a search shows one plain list of what matched
            SortKey = _sortKey,
            SortDescending = _sortDesc,
            Expanded = _expanded,
            Collapsed = _collapsed,
            Windowed = _windowed,
            HeldOrder = keepOrder ? _heldOrder : null,
        };
        _lines = ProcessView.Build(snap, options);

        // Remember this order for a hold that starts now; while holding, keep the order the hold
        // began with (new lines were placed after it).
        if (!keepOrder || _heldOrder is null)
        {
            _heldOrder = new Dictionary<string, int>(_lines.Count);
            for (int i = 0; i < _lines.Count; i++) _heldOrder[_lines[i].Key] = i;
        }
        HoldPill.Visibility = keepOrder && Holding() ? Visibility.Visible : Visibility.Collapsed;

        // A process that has exited is forgotten, so its PID being reused later selects nothing.
        // One that is only hidden by the filter or a folded section stays selected.
        if (_selectedKey.Length > 0 && !snap.Processes.Any(p => KeyMatches(_selectedKey, p)))
            _selectedKey = "";

        while (_rows.Count > _lines.Count) _rows.RemoveAt(_rows.Count - 1);
        for (int i = 0; i < _lines.Count; i++)
        {
            if (i == _rows.Count) _rows.Add(new ProcessRow());
            _rows[i].Update(_lines[i], _totalRam);
            _rows[i].SelectionOpacity = _selectedKey.Length > 0 && _lines[i].Key == _selectedKey ? 1 : 0;
        }
        UpdateSelectionButtons();
    }

    private static bool KeyMatches(string key, ProcessInfo p) =>
        key.StartsWith("p:", StringComparison.Ordinal)
            ? key == "p:" + p.Pid
            : key.StartsWith("n:", StringComparison.Ordinal) && string.Equals(key[2..], p.Name, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- hold order

    private void List_PointerEntered(object sender, PointerRoutedEventArgs e) => _pointerOver = true;

    private void List_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = false;
        _holdUntil = DateTime.UtcNow + HoldAfterLeave;
    }

    // ---------------------------------------------------------------- selection, groups, sections

    private ProcessRow? SelectedRow() =>
        _selectedKey.Length == 0 ? null : _rows.FirstOrDefault(r => r.Key == _selectedKey);

    private void SelectRow(ProcessRow? row)
    {
        _selectedKey = row is { IsSection: false } ? row.Key : "";
        foreach (var r in _rows) r.SelectionOpacity = _selectedKey.Length > 0 && r.Key == _selectedKey ? 1 : 0;
        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        bool any = _selectedKey.Length > 0 && SelectedRow() is not null;
        EndButton.IsEnabled = any;
        DetailsButton.IsEnabled = any;
    }

    private void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ProcessRow { IsSection: true } section) { ToggleSection(section.Section); return; }
        SelectRow(e.ClickedItem as ProcessRow);
    }

    /// <summary>Arrow keys move keyboard focus from row to row; the row they land on is selected,
    /// as the ListView's own selection did. A click is handled by ItemClick.</summary>
    private void List_GotFocus(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is ListViewItem { FocusState: FocusState.Keyboard } item &&
            List.ItemFromContainer(item) is ProcessRow row)
            SelectRow(row);
    }

    /// <summary>Right opens the selected group, Left closes it, Delete ends the selection.</summary>
    private void List_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Right when row.IsGroup && !row.IsExpanded:
            case Windows.System.VirtualKey.Left when row.IsGroup && row.IsExpanded:
                ToggleGroup(row.Name);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Delete:
                e.Handled = true;
                _ = EndTarget(TargetOf(row));
                break;
        }
    }

    private void Chevron_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProcessRow { IsGroup: true } row }) ToggleGroup(row.Name);
    }

    private void ToggleGroup(string name)
    {
        if (!_expanded.Remove(name)) _expanded.Add(name);
        Rerender();
    }

    private void ToggleSection(ProcessSection section)
    {
        if (!_collapsed.Remove(section)) _collapsed.Add(section);
        AppSettings.Current.CollapsedProcessSections = [.. _collapsed.Select(s => s.ToString())];
        AppSettings.Current.Save();
        Rerender();
    }

    /// <summary>Show a change the user just made (expand, fold, group) at once, keeping the
    /// order on screen; while frozen it works on the frozen snapshot.</summary>
    private void Rerender()
    {
        if (_shownSnap is { } snap) Render(snap, keepOrder: true);
    }

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.ProcessGrouping = GroupButton.IsChecked == true;
        AppSettings.Current.Save();
        Resort();
    }

    private async void EndSelected_Click(object sender, RoutedEventArgs e) => await EndTarget(TargetOf(SelectedRow()));

    private async void DetailsSelected_Click(object sender, RoutedEventArgs e)
    {
        if (TargetOf(SelectedRow()) is { } t) await ShowDetails(t);
    }

    /// <summary>Re-sort now: on the frozen snapshot while frozen (keeping its frozen values),
    /// otherwise against live data.</summary>
    private void Resort()
    {
        if (FreezeButton.IsChecked == true) { if (_shownSnap is { } frozen) Render(frozen); }
        else OnTick(null, EventArgs.Empty);
    }

    // ---------------------------------------------------------------- toolbar / headers

    private void Filter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loaded) return;
        _filter = Filter.Text.Trim();
        Resort();
    }

    private void Freeze_Click(object sender, RoutedEventArgs e)
    {
        bool frozen = FreezeButton.IsChecked == true;
        FreezeGlyph.Glyph = frozen ? "" : "";   // Play while frozen, Pause while live
        if (!frozen) OnTick(null, EventArgs.Empty);          // resume right away
        else if (TelemetryHub.Instance.LastProcesses is { } snap)
            Summary.Text = $"{snap.TotalProcesses} processes · {snap.TotalThreads} threads · frozen";
    }

    // ---------------------------------------------------------------- resizable columns
    //
    // {Binding} on ColumnDefinition.Width does not propagate in WinUI 3, so widths are applied
    // imperatively to the header grid and to each realized row grid. Column boundaries are
    // draggable: pointer events are handled on the (never-moving) HeaderGrid with
    // handledEventsToo — stable coordinate frame, and a header-button press still sorts
    // everywhere except within a few px of a boundary. Dragging a boundary transfers width
    // between its two adjacent columns (Excel-style), so the line follows the cursor.
    //
    // The saved widths are a preference. When the table is too narrow for all of them plus the
    // Name column's minimum, FitColumns narrows the five fixed columns (each no further than its
    // own minimum) so the table fits; otherwise the last column was simply cut off ("Thre").
    // What is applied to the header and the rows is _applied, never the raw preference, and the
    // boundary maths below works on _applied too.

    private const double GripTolerance = 8;
    private const double NameMinWidth = 120;   // the Name column's MinWidth in the XAML

    // Each boundary: left column (null = the flexible Name column) and right column. Dragging
    // right grows Left and shrinks Right by the same amount.
    private static readonly (string? Left, string Right)[] Boundaries =
    [
        (null, "Pid"),
        ("Pid", "Cpu"),
        ("Cpu", "Mem"),
        ("Mem", "Io"),
        ("Io", "Thr"),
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
        _cols.PropertyChanged += (_, _) => FitColumns();
        // The Border, not HeaderGrid: when the columns overflow, a Grid is laid out at its full
        // desired width and clipped, so HeaderGrid.ActualWidth would report the overflowing width.
        HeaderBorder.SizeChanged += (_, _) => FitColumns();

        HeaderGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Header_PointerMoved), true);
        HeaderGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Header_PointerPressed), true);
        HeaderGrid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Header_PointerReleased), true);
        HeaderGrid.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(Header_PointerReleased), true);
        HeaderGrid.PointerExited += (_, _) =>
        {
            if (_dragIndex < 0) { HeaderGrid.ShowResizeCursor(false); ResizeGuide.Opacity = 0; }
        };
    }

    /// <summary>Width the table's columns share: the header row minus HeaderGrid's margins, which
    /// is also a list row minus its right padding.</summary>
    private double TableWidth() =>
        HeaderBorder.ActualWidth - HeaderGrid.Margin.Left - HeaderGrid.Margin.Right;

    /// <summary>Work out the widths actually used (see the comment block above) and apply them to
    /// the header and every realized row.</summary>
    private void FitColumns()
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
        for (int i = 0; i < _rows.Count; i++)
            if (List.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: Grid g })
                ApplyColumns(g);
    }

    private void ApplyColumns(Grid grid)
    {
        if (grid.ColumnDefinitions.Count < 6) return;
        for (int i = 0; i < _applied.Length; i++)
            if (grid.ColumnDefinitions[i + 1].Width.Value != _applied[i])
                grid.ColumnDefinitions[i + 1].Width = new GridLength(_applied[i]);
    }

    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer?.ContentTemplateRoot is Grid g) ApplyColumns(g);
    }

    private double Applied(string key) => _applied[Array.IndexOf(ProcessColumns.Keys, key)];

    /// <summary>X (in HeaderGrid space) of boundary <paramref name="index"/>, measured from the
    /// right edge so the flexible Name column doesn't distort it.</summary>
    private double BoundaryX(int index)
    {
        double x = TableWidth();
        for (int i = _applied.Length - 1; i >= index; i--) x -= _applied[i];
        return index is >= 0 and < 5 ? x : 0;
    }

    private int BoundaryNear(double x)
    {
        if (TableWidth() <= 0) return -1;
        for (int i = 0; i < Boundaries.Length; i++)
            if (Math.Abs(x - BoundaryX(i)) <= GripTolerance) return i;
        return -1;
    }

    private void PositionGuide(double headerLocalX) =>
        ResizeGuide.Margin = new Thickness(HeaderGrid.Margin.Left + headerLocalX - 1, 0, 0, 0);

    private void Header_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        double x = e.GetCurrentPoint(HeaderGrid).Position.X;

        if (_dragIndex >= 0)
        {
            ResizeTo(x - _dragStartX);
            PositionGuide(BoundaryX(_dragIndex));
            e.Handled = true;
            return;
        }

        int near = BoundaryNear(x);
        HeaderGrid.ShowResizeCursor(near >= 0);
        if (near >= 0) { PositionGuide(BoundaryX(near)); ResizeGuide.Opacity = 0.55; }
        else ResizeGuide.Opacity = 0;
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

    private void Header_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        double x = e.GetCurrentPoint(HeaderGrid).Position.X;
        int near = BoundaryNear(x);
        if (near < 0) return;   // not on a boundary — let the header button sort

        // Start from what is on screen. If FitColumns had narrowed the saved widths to fit, adopt
        // the narrowed ones as the preference first; a drag then moves only the two columns
        // either side of the boundary, so the line stays under the cursor.
        for (int i = 0; i < ProcessColumns.Keys.Length; i++)
            if (_cols.Get(ProcessColumns.Keys[i]) != _applied[i])
                _cols.SetPixels(ProcessColumns.Keys[i], _applied[i]);

        var (left, right) = Boundaries[near];
        _dragIndex = near;
        _dragStartX = x;
        _dragStartLeft = left is null ? 0 : Applied(left);
        _dragStartRight = Applied(right);
        _dragStartName = BoundaryX(0);
        HeaderGrid.CapturePointer(e.Pointer);
        PositionGuide(BoundaryX(near));
        ResizeGuide.Opacity = 0.9;
        e.Handled = true;
    }

    private void Header_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        ResizeGuide.Opacity = 0;
        HeaderGrid.ShowResizeCursor(false);
        try { HeaderGrid.ReleasePointerCapture(e.Pointer); } catch { }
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
        Resort();
    }

    private void UpdateHeaderGlyphs()
    {
        (string key, Button btn, string label)[] cols =
        [
            ("name", HName, "Name"), ("pid", HPid, "PID"), ("cpu", HCpu, "CPU"),
            ("mem", HMem, "Memory"), ("io", HIo, "Disk I/O"), ("thr", HThr, "Threads"),
        ];
        foreach (var (key, btn, label) in cols)
        {
            string arrow = _sortDesc ? "▾" : "▴";
            // The arrow goes on the outer side of the label: after Name, but before the
            // right-aligned numeric labels, so their text still ends in line with the values.
            btn.Content = key != _sortKey ? label : key == "name" ? $"{label} {arrow}" : $"{arrow} {label}";
        }
    }

    // ---------------------------------------------------------------- context menu
    //
    // Every action reads _menuTarget, the PID and name copied when the menu opened, never the
    // row's DataContext: that slot shows another process after the next refresh, which can come
    // between the click and the end of a confirmation dialog.

    private async void End_Click(object sender, RoutedEventArgs e) => await EndTarget(_menuTarget);

    /// <summary>End one process, or every process of a group (as Task Manager's End task on an
    /// app does), after the usual confirmation.</summary>
    private async Task EndTarget(ProcTarget? row)
    {
        if (row is null || await DemoBlocked()) return;
        // A critical process takes Windows down with it, so that warning is shown whatever the
        // "Confirm before ending or changing processes" setting says.
        bool critical = row.Pids.Any(p => ProcessActions.IsCritical(p.Pid));
        bool ok = critical
            ? await ConfirmCritical($"{row.Name} is a critical Windows process",
                $"Ending {row.Name} makes Windows stop or restart immediately. "
                + "Unsaved work in every open program is lost.", "End task")
            : row.IsGroup
                ? await Confirm($"End all {row.Pids.Count} {row.Name} processes?", "Unsaved work in this program will be lost.", "End task")
                : await Confirm($"End {row.Name}?", "Unsaved work in this program will be lost.", "End task");
        if (!ok) return;
        ForEach(row, p => ProcessActions.EndTask(p.Pid, p.StartedAt), "End task");
    }

    private async void EndTree_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } row || await DemoBlocked()) return;
        if (TelemetryHub.Instance.LastProcesses is not { } snap) return;
        bool ok = row.Pids.Any(p => ProcessActions.TreeHasCritical(p.Pid, snap))
            ? await ConfirmCritical("This tree includes a critical Windows process",
                $"{row.Name} or one of its child processes is critical to Windows. Ending the tree "
                + "makes Windows stop or restart immediately. Unsaved work in every open program is lost.", "End tree")
            : await Confirm($"End {row.Name} and its child processes?", "Unsaved work will be lost.", "End tree");
        if (!ok) return;
        // The dialog may have been open for a while: work out the tree again from the newest
        // snapshot, so children that exited (and whose PIDs were reused) are not included.
        var fresh = TelemetryHub.Instance.LastProcesses ?? snap;
        ForEach(row, p => ProcessActions.EndTaskTree(p.Pid, fresh, p.StartedAt), "End process tree");
    }

    private async void Suspend_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !await DemoBlocked()) ForEach(r, p => ProcessActions.Suspend(p.Pid), "Suspend"); }

    private async void Resume_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !await DemoBlocked()) ForEach(r, p => ProcessActions.Resume(p.Pid), "Resume"); }

    private async void Eco_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r && !await DemoBlocked()) ForEach(r, p => ProcessActions.SetEfficiencyMode(p.Pid, true), "Efficiency mode"); }

    private async void Priority_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } r || sender is not FrameworkElement { Tag: string tag }) return;
        if (await DemoBlocked()) return;
        if (Enum.TryParse<ProcessPriority>(tag, out var pri))
            ForEach(r, p => ProcessActions.SetPriority(p.Pid, pri), "Set priority");
    }

    /// <summary>Run an action on every process of the target and report the first failure (a
    /// process in a group that exited meanwhile is not worth a dialog of its own).</summary>
    private void ForEach(ProcTarget target, Func<(int Pid, long? StartedAt), PowerX.Core.Processes.ActionResult> action, string what)
    {
        PowerX.Core.Processes.ActionResult? failed = null;
        int failures = 0;
        foreach (var p in target.Pids)
        {
            var result = action(p);
            if (!result.Success) { failures++; failed ??= result; }
        }
        if (failed is null) return;
        // Every process of a group failing is worth saying; one of many (it exited) is not.
        if (!target.IsGroup || failures == target.Pids.Count) Report(failed, what);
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

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } r) return;
        Report(ProcessActions.OpenFileLocation(ProcessDetailsProvider.ImagePath(r.Pid)), "Open file location");
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_menuTarget is not { } r) return;
        Copy(ProcessDetailsProvider.ImagePath(r.Pid) ?? r.Name);
    }

    private void CopyPid_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r) Copy(string.Join(", ", r.Pids.Select(p => p.Pid))); }

    private void Search_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r) Report(ProcessActions.SearchOnline(r.Name), "Search the web"); }

    private async void Props_Click(object sender, RoutedEventArgs e)
    { if (_menuTarget is { } r) await ShowDetails(r); }

    private async void List_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        // A group opens or closes, as in Task Manager; a single process shows its details. Copy
        // the target now: the slot shows something else after the next refresh.
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ProcessRow { IsSection: false } r) return;
        if (r.IsGroup) { ToggleGroup(r.Name); return; }
        if (TargetOf(r) is { } t) await ShowDetails(t);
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

    private async void Report(PowerX.Core.Processes.ActionResult result, string what)
    {
        if (result.Success) return;
        // Queued behind any dialog already open, and never thrown out of this fire-and-forget helper.
        await Services.Dialogs.InfoAsync($"Could not {what.ToLowerInvariant()}", result.Message ?? "Unknown error.", XamlRoot);
    }

    private async Task ShowDetails(ProcTarget row)
    {
        var inspector = new Controls.ProcessInspector(row.Pid, row.Name);
        var dialog = new ContentDialog
        {
            Content = inspector,
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };
        // A ContentDialog clamps its content to ContentDialogMaxWidth, which is 548 by default.
        // The inspector used to declare a fixed 700 width, so every value column was laid out at
        // 700 and then clipped at the dialog edge, cutting long text ("About", the image path)
        // mid-word with no scrollbar to reveal it. The inspector now stretches instead of forcing
        // a width, and the dialog is allowed to be wide enough to be worth reading.
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        try { await Services.Dialogs.ShowAsync(dialog); }
        finally { inspector.Dispose(); }
    }
}
