using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;

namespace PowerX.App.Views;

/// <summary>
/// Disk cleanup, grouped and explained: the system drive's free space and what the selection
/// would add to it, what each location is, how safe it is to clear, a preview of the biggest
/// files in it, a summary of each run (estimate against what it really freed, the free space
/// before and after, and every file left alone and why), and the history of runs. Locations are
/// measured in parallel and each row fills in as soon as its folder is done. Large items PowerX
/// does not delete (Windows.old, the hibernation file, restore points, old downloads) are listed
/// with an explanation and a button to the right tool. The run itself lives in
/// <see cref="CleanupSession"/> and the WinSxS work in <see cref="ComponentStoreSession"/>, so
/// both survive leaving the page.
/// </summary>
public sealed partial class CleanupPage : Page
{
    private static readonly Windows.UI.Color[] Palette =
    [
        Windows.UI.Color.FromArgb(0xFF, 0x2A, 0x9D, 0xB3), Windows.UI.Color.FromArgb(0xFF, 0x33, 0xB0, 0xA6),
        Windows.UI.Color.FromArgb(0xFF, 0xD9, 0xC0, 0x40), Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x8A, 0x3A),
        Windows.UI.Color.FromArgb(0xFF, 0xA9, 0x6B, 0xF0), Windows.UI.Color.FromArgb(0xFF, 0x6C, 0xC0, 0x5A),
        Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x5F, 0x8A), Windows.UI.Color.FromArgb(0xFF, 0x5A, 0xC8, 0xE0),
        Windows.UI.Color.FromArgb(0xFF, 0xC0, 0x8A, 0x5A), Windows.UI.Color.FromArgb(0xFF, 0x8A, 0xC0, 0x40),
        Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x4F, 0x4F), Windows.UI.Color.FromArgb(0xFF, 0x6B, 0x8A, 0xF0),
        Windows.UI.Color.FromArgb(0xFF, 0xB0, 0x60, 0xC8),
    ];

    private const string AdminNote = "Needs PowerX running as administrator. Restart PowerX as administrator to clean this.";

    private sealed class Row
    {
        public required CleanupTarget Target { get; init; }
        /// <summary>Null for a report-only location, which cannot be ticked.</summary>
        public CheckBox? Check { get; init; }
        public required Expander Expander { get; init; }
        public required TextBlock Size { get; init; }
        /// <summary>The pulsing bar shown in place of the size while the folder is measured.</summary>
        public required Border Placeholder { get; init; }
        public Storyboard? Pulse { get; set; }
        public required TextBlock Note { get; init; }
        public required Windows.UI.Color Color { get; init; }
        /// <summary>Needs administrator rights PowerX does not have right now: listed, never ticked.</summary>
        public bool Blocked { get; init; }
        /// <summary>Ticked, measured and allowed: what Clean would take.</summary>
        public bool Ticked => Check?.IsChecked == true && Target.Measured && !Blocked;
    }

    private sealed class GroupView
    {
        public required CleanupGroup Group { get; init; }
        public required TextBlock Total { get; init; }
        public required TextBlock Empty { get; init; }
        public required StackPanel List { get; init; }
    }

    private readonly List<Row> _rows = [];
    private readonly List<GroupView> _groups = [];
    private readonly bool _elevated;
    private bool _scanning;
    private bool _scanStopped;
    private string? _scanError;
    private int _scanned;
    private CancellationTokenSource? _scanCts;
    private DispatcherQueueTimer? _winsxsTimer;
    private DriveSpace? _drive;
    private int _historyShown = 5;
    private CleanupRun? _shownRun;

    public CleanupPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        _elevated = DemoData.Active || PrivilegeCheck.IsElevated();
        // Status colours from code, so they follow the theme PowerX shows (see AppResources).
        var success = AppResources.Brush("SystemFillColorSuccessBrush");
        DriveSelectedFill.Background = success;
        DriveSelectedSwatch.Background = success;
        ResultGainFill.Background = success;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        CleanupSession.Changed += Session_Changed;
        ComponentStoreSession.Changed += WinSxs_Changed;
        RenderWinSxs();
        RenderHistory();
        // A run that ended while another page was open: its summary is still owed.
        if (!CleanupSession.Running && CleanupSession.ResultPending && CleanupSession.LastRun is { } last) ShowResult(last);
        if (CleanupSession.Running)
        {
            _ = RefreshDriveAsync();
            RenderRun();
        }
        else _ = ScanAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        CleanupSession.Changed -= Session_Changed;
        ComponentStoreSession.Changed -= WinSxs_Changed;
        _winsxsTimer?.Stop();
        foreach (var r in _rows) r.Pulse?.Stop();
        // A scan is cheap to redo and the page rescans on return; stop walking folders for nobody.
        _scanCts?.Cancel();
    }

    // ---------------------------------------------------------------- scan

    private async Task ScanAsync()
    {
        if (_scanning || CleanupSession.Running) return;
        _scanning = true;
        _scanStopped = false;
        _scanError = null;
        _scanned = 0;
        using var cts = new CancellationTokenSource();
        _scanCts = cts;
        ShowStop(true);
        CleanButton.IsEnabled = false;
        RecommendedButton.IsEnabled = false;
        TotalText.Text = "Scanning…";
        SelectedText.Text = "Measuring each location. Nothing is deleted until you press Clean.";
        try
        {
            _ = RefreshDriveAsync();
            var targets = DemoData.Active ? DemoData.CleanupTargets() : await Task.Run(() => CleanupScanner.BuildTargets());
            if (DemoData.Active) foreach (var t in targets) t.Measured = false;
            // Remember what was ticked, so a rescan after a cleanup does not reset the choice.
            var ticked = _rows.Count == 0
                ? targets.Where(t => t.RecommendedDefault && !t.ReportOnly).Select(t => t.Id).ToHashSet()
                : _rows.Where(r => r.Check?.IsChecked == true).Select(r => r.Target.Id).ToHashSet();
            BuildRows(targets, ticked);
            ShowScanProgress(targets.Count);

            var ui = DispatcherQueue;
            void Done(CleanupTarget t) => ui.TryEnqueue(() =>
            {
                if (!ReferenceEquals(_scanCts, cts)) return;   // a newer scan owns the rows
                _scanned++;
                if (_rows.FirstOrDefault(r => ReferenceEquals(r.Target, t)) is { } row) FillRow(row);
                ShowScanProgress(targets.Count);
                UpdateTotals();
            });

            if (DemoData.Active)
            {
                // Demo: the sizes are fixed; fill the rows in one by one as a real scan would.
                foreach (var t in targets)
                {
                    await Task.Delay(45, cts.Token);
                    t.Measured = true;
                    Done(t);
                }
            }
            else
            {
                // Independent recursive folder walks, a few at a time; each row fills in as its
                // walk ends, so the big folders do not hold up the small ones.
                await CleanupScanner.MeasureAllAsync(targets, Done, ct: cts.Token);
            }
            // Let the last queued row updates run before the final totals.
            await Task.Yield();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("Cleanup.Scan", ex);
            _scanError = ex.Message;
        }
        finally
        {
            _scanStopped = cts.IsCancellationRequested;
            if (ReferenceEquals(_scanCts, cts)) _scanCts = null;
            _scanning = false;
            ScanPanel.Visibility = Visibility.Collapsed;
            ShowStop(false);
            foreach (var r in _rows) FillRow(r);
            UpdateTotals();
        }
    }

    /// <summary>Stop is a button of its own: while it was Rescan relabelled, F5 (which presses
    /// Rescan) stopped the scan.</summary>
    private void ShowStop(bool scanning)
    {
        Button from = scanning ? RescanButton : StopScanButton, to = scanning ? StopScanButton : RescanButton;
        var focus = from.FocusState;
        StopScanButton.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        StopScanButton.IsEnabled = scanning;
        RescanButton.IsEnabled = !scanning && !CleanupSession.Running;
        // The keyboard stays on the pair rather than falling back to the start of the window.
        if (focus != FocusState.Unfocused) to.Focus(focus);
    }

    private void StopScan_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    private void ShowScanProgress(int total)
    {
        ScanPanel.Visibility = Visibility.Visible;
        ScanProgress.Value = total == 0 ? 100 : 100.0 * _scanned / total;
        ScanText.Text = $"Measured {_scanned} of {total} location{Fmt.S(total)}. Rows fill in as each one finishes.";
    }

    /// <summary>Read the system drive's size and free space off the UI thread, then redraw the drive card.</summary>
    private async Task RefreshDriveAsync()
    {
        try
        {
            _drive = await Task.Run(() => CleanupSession.SystemDrive());
            UpdateTotals();
            RenderResultDrive();
        }
        catch (Exception ex) { App.Log("Cleanup.Drive", ex); }
    }

    private void BuildRows(IReadOnlyList<CleanupTarget> targets, HashSet<string> ticked)
    {
        foreach (var r in _rows) r.Pulse?.Stop();
        _rows.Clear();
        _groups.Clear();
        Groups.Children.Clear();
        int colour = 0;
        foreach (var group in targets.GroupBy(t => t.Group).OrderBy(g => g.Key))
        {
            var list = new StackPanel { Spacing = 0 };
            bool first = true;
            // Cleanable locations first, report-only ones after them, in catalogue order.
            foreach (var t in group.OrderBy(t => t.ReportOnly))
            {
                if (!first) list.Children.Add(new Border { Style = (Style)AppResources.Get("RowDividerStyle") });
                first = false;
                list.Children.Add(BuildRow(t, Palette[colour++ % Palette.Length], ticked.Contains(t.Id)));
            }

            var title = new StackPanel { Spacing = 2 };
            title.Children.Add(new TextBlock { Text = CleanupInsights.GroupName(group.Key), Style = (Style)AppResources.Get("BodyStrongTextBlockStyle") });
            title.Children.Add(new TextBlock { Text = CleanupInsights.GroupDescription(group.Key), Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap });
            var total = new TextBlock
            {
                FontSize = 13, VerticalAlignment = VerticalAlignment.Top, TextAlignment = TextAlignment.Right, Text = "…", MinWidth = 72,
            };
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(total, 1);
            header.Children.Add(title);
            header.Children.Add(total);

            // The empty state: one line instead of a list of "empty" rows.
            var empty = new TextBlock
            {
                Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            };
            _groups.Add(new GroupView { Group = group.Key, Total = total, Empty = empty, List = list });

            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(header);
            body.Children.Add(new Border { Style = (Style)AppResources.Get("CardDividerStyle") });
            body.Children.Add(empty);
            body.Children.Add(list);
            Groups.Children.Add(new Border { Style = (Style)AppResources.Get("CardStyle"), Child = body });
        }

        // What Recommended ticks, by name, and what it leaves alone on purpose.
        var recommended = targets.Where(t => t.RecommendedDefault && !t.ReportOnly).Select(t => t.Name).ToList();
        ToolTipService.SetToolTip(RecommendedButton, recommended.Count == 0
            ? "Ticks only what nobody needs back. Nothing on this PC qualifies right now."
            : "Ticks only what nobody needs back: " + string.Join(", ", recommended) + ".\n\n"
              + "Left for you to choose: browser and app caches (the next start is slower), developer caches (they download again), "
              + "crash dumps and logs (evidence for Crash insights), upgrade leftovers (not while an update is pending) and the Recycle Bin."
              + (_elevated ? "" : "\n\nLocations that need administrator rights are skipped while PowerX is not elevated."));
    }

    private static ChipTone SafetyTone(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => ChipTone.Good,
        CleanupSafety.KeepUntilDiagnosed or CleanupSafety.CheckFirst => ChipTone.Caution,
        CleanupSafety.Redownloads => ChipTone.Info,
        _ => ChipTone.Neutral,
    };

    private FrameworkElement BuildRow(CleanupTarget t, Windows.UI.Color color, bool isChecked)
    {
        bool blocked = t.NeedsAdmin && !_elevated && !t.ReportOnly;
        CheckBox? check = null;
        if (!t.ReportOnly)
        {
            check = new CheckBox { IsChecked = isChecked && !blocked, VerticalAlignment = VerticalAlignment.Center, MinWidth = 30, IsEnabled = false };
            ToolTipService.SetToolTip(check, blocked ? AdminNote : "Include " + t.Name);
            AutomationProperties.SetName(check, "Include " + t.Name);
            check.Checked += (_, _) => UpdateTotals();
            check.Unchecked += (_, _) => UpdateTotals();
        }

        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center,
            Fill = t.ReportOnly || blocked ? (Brush)AppResources.Get("TextFillColorTertiaryBrush") : new SolidColorBrush(color),
        };

        // Wraps, so in a narrow window the chips move under a long name instead of being cut off.
        var title = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        title.Children.Add(new TextBlock { Text = t.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        title.Children.Add(Design.Chip(CleanupInsights.SafetyLabel(t.Safety), SafetyTone(t.Safety)));
        if (blocked) title.Children.Add(Design.Chip("Needs admin", ChipTone.Caution));
        else if (t.NeedsAdmin) title.Children.Add(Design.Chip("Admin"));

        var note = new TextBlock
        {
            FontSize = 12, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(note);

        // Size, right-aligned in tabular figures; a pulsing placeholder bar until it is measured.
        var size = new TextBlock
        {
            Text = "", Style = (Style)AppResources.Get("NumberStyle"), VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 72, TextAlignment = TextAlignment.Right, Visibility = Visibility.Collapsed,
        };
        if (t.ReportOnly) size.Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush");
        var placeholder = new Border
        {
            Width = 56, Height = 10, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0.35,
            Background = (Brush)AppResources.Get("TextFillColorDisabledBrush"),
        };
        var sizeCell = new Grid { MinWidth = 72, VerticalAlignment = VerticalAlignment.Center };
        sizeCell.Children.Add(placeholder);
        sizeCell.Children.Add(size);

        var header = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140 });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(dot, 1); Grid.SetColumn(text, 2); Grid.SetColumn(sizeCell, 3);
        if (check is not null) header.Children.Add(check);
        header.Children.Add(dot); header.Children.Add(text); header.Children.Add(sizeCell);

        // The details: what it deletes and what that costs, the folders, the tool for a
        // report-only item, and the largest files (read when first opened).
        var details = new StackPanel { Spacing = 8, Padding = new Thickness(42, 0, 0, 4) };
        details.Children.Add(new TextBlock
        {
            Text = t.Description, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });
        if (blocked)
            details.Children.Add(new TextBlock
            {
                Text = AdminNote, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Foreground = AppResources.Brush("SystemFillColorCautionBrush"),
            });
        if (t.Paths.Count > 0)
        {
            var where = new TextBlock
            {
                Text = (t.Paths.Count == 1 ? "Location: " : "Locations: ") + string.Join("\n", t.Paths.Take(8))
                    + (t.Paths.Count > 8 ? $"\n… and {t.Paths.Count - 8} more" : "")
                    + (t.FilePattern != "*" ? $"\nOnly files named {t.FilePattern}." : ""),
                FontSize = 11, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            };
            details.Children.Add(where);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (t.Action is { } act)
        {
            var go = new Button { Content = act.Label };
            if (act.Kind == CleanupActionKind.CopyCommand) ToolTipService.SetToolTip(go, act.Target);
            go.Click += (_, _) => RunAction(go, act);
            actions.Children.Add(go);
        }
        var previewHost = new StackPanel { Spacing = 2 };
        if (!t.IsRecycleBin && (t.Paths.Count > 0 || DemoData.Active) && !t.IsShadowStorage && t.Id != "winsxs")
        {
            var preview = new Button { Content = "Show largest files" };
            ToolTipService.SetToolTip(preview, t.ReportOnly ? "The biggest files here" : "The largest files this would delete");
            preview.Click += (_, _) => { preview.IsEnabled = false; LoadPreview(previewHost, t, preview); };
            actions.Children.Add(preview);
        }
        if (actions.Children.Count > 0) details.Children.Add(actions);
        details.Children.Add(previewHost);

        var expander = new Expander
        {
            Header = header,
            Content = details,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };
        // Rows inside a card: no second card around each one.
        foreach (var key in new[] { "ExpanderHeaderBackground", "ExpanderContentBackground", "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush" })
            expander.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetName(expander, t.Name);

        // Keyboard: with the row focused, Space ticks it and Enter opens the details. (The
        // header is a toggle button, which would otherwise open the details on Space too.)
        // Space on the checkbox itself, or on a button inside the details, keeps its own meaning.
        if (check is not null)
        {
            expander.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Space || !IsRowHeader(e.OriginalSource)) return;
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown && check.IsEnabled) check.IsChecked = check.IsChecked != true;
            };
            expander.PreviewKeyUp += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Space && IsRowHeader(e.OriginalSource)) e.Handled = true;
            };
        }

        var row = new Row
        {
            Target = t, Check = check, Expander = expander, Size = size, Placeholder = placeholder,
            Note = note, Color = color, Blocked = blocked,
        };
        if (check is not null) check.Checked += (_, _) => Describe(row);
        if (check is not null) check.Unchecked += (_, _) => Describe(row);
        StartPulse(row);
        _rows.Add(row);
        return expander;
    }

    /// <summary>The Expander's own header toggle (not a checkbox or button inside the row).</summary>
    private static bool IsRowHeader(object source) => source is ToggleButton and not CheckBox;

    private static void StartPulse(Row r)
    {
        if (!Design.AnimationsEnabled || r.Pulse is not null) return;
        var anim = new DoubleAnimation
        {
            From = 0.2, To = 0.55, AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            Duration = new Duration(TimeSpan.FromMilliseconds(700)),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(anim, r.Placeholder);
        Storyboard.SetTargetProperty(anim, "Opacity");
        r.Pulse = new Storyboard { Children = { anim } };
        r.Pulse.Begin();
    }

    /// <summary>The row's name for a screen reader: location, size, safety and whether it is ticked.</summary>
    private static void Describe(Row r)
    {
        var t = r.Target;
        // What the row shows ("empty", "skipped", a size): FillRow has set it before this runs.
        string size = !t.Measured ? "not measured yet" : r.Size.Text;
        string state = r.Check is null ? "review only" : r.Blocked ? "needs administrator rights" : r.Check.IsChecked == true ? "selected" : "not selected";
        AutomationProperties.SetName(r.Expander, $"{t.Name}, {size}, {CleanupInsights.SafetyLabel(t.Safety)}, {state}");
    }

    /// <summary>Show a row's measured size, files and notes (or the placeholder while its folder is still being walked).</summary>
    private void FillRow(Row r)
    {
        var t = r.Target;
        if (!t.Measured)
        {
            if (_scanning)
            {
                r.Placeholder.Visibility = Visibility.Visible;
                r.Size.Visibility = Visibility.Collapsed;
                StartPulse(r);
            }
            else
            {
                // The scan was stopped before this folder was done: say so instead of a size.
                r.Pulse?.Stop();
                r.Placeholder.Visibility = Visibility.Collapsed;
                r.Size.Visibility = Visibility.Visible;
                r.Size.Text = "not measured";
                if (r.Check is { } unmeasured) unmeasured.IsEnabled = false;
            }
            Describe(r);
            return;
        }
        r.Pulse?.Stop();
        r.Pulse = null;
        r.Placeholder.Visibility = Visibility.Collapsed;
        r.Size.Visibility = Visibility.Visible;
        if (t.Id == "winsxs")
        {
            r.Size.Text = ComponentStoreSession.LastResult is { Error: null } cs
                ? Fmt.Bytes((ulong)(cs.BackupsAndDisabledBytes + cs.CacheAndTempBytes))
                : "not analyzed";
        }
        else r.Size.Text = t.Skipped && t.SizeBytes == 0 ? "skipped" : t.SizeBytes == 0 ? "empty" : Fmt.Bytes((ulong)t.SizeBytes);
        if (t.SizeBytes == 0 && t.Id != "winsxs") r.Size.Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush");
        if (r.Check is { } c)
        {
            c.IsEnabled = t.SizeBytes > 0 && !r.Blocked && !CleanupSession.Running;
            if (t.SizeBytes == 0 || r.Blocked) c.IsChecked = false;
        }

        var lines = new List<string>();
        if (t.FileCount > 0 && !t.IsShadowStorage) lines.Add($"{t.FileCount:N0} file{Fmt.S(t.FileCount)}");
        if (t.Detail is { } d) lines.Add(d);
        if (r.Blocked) lines.Add("Needs administrator rights");
        string summary = string.Join(" · ", lines);
        if (t.SkipReason is { } why) summary = summary.Length == 0 ? why : summary + "\n" + why;
        r.Note.Text = summary;
        r.Note.Visibility = summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Describe(r);
    }

    private void RunAction(Button button, CleanupAction act)
    {
        try
        {
            switch (act.Kind)
            {
                case CleanupActionKind.CopyCommand:
                    if (PowerX.App.Services.Clip.SetText(act.Target)) _ = FlashAsync(button, "Copied", act.Label);
                    break;
                case CleanupActionKind.ComponentStore:
                    WinSxsCard.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = Design.AnimationsEnabled });
                    if (ComponentStoreSession.LastResult is null && !ComponentStoreSession.Busy && !DemoData.Active) ComponentStoreSession.Analyze();
                    break;
                case CleanupActionKind.Settings:
                case CleanupActionKind.Folder:
                    if (DemoData.RefuseChanges()) break;
                    var r = ShellLauncher.Open(act.Target);
                    if (!r.Success) throw new InvalidOperationException(r.Message);
                    break;
                case CleanupActionKind.Tool:
                    if (DemoData.RefuseChanges()) break;
                    // System tools by full path (from the catalogue), started like the other
                    // Windows tools PowerX opens. Disk Cleanup needs the rights PowerX already has
                    // to offer "Previous Windows installation(s)".
                    Process.Start(new ProcessStartInfo(act.Target, act.Arguments ?? "") { UseShellExecute = false })?.Dispose();
                    break;
            }
        }
        catch (Exception ex)
        {
            App.Log("Cleanup.Action", ex);
            _ = Dialogs.InfoAsync("Could not open this", ex.Message, XamlRoot);
        }
    }

    /// <summary>The label is passed in, not read back: on a second click the button already says
    /// "Copied", and restoring that left it there for good.</summary>
    private static async Task FlashAsync(Button b, string text, string label)
    {
        b.Content = text;
        await Task.Delay(1500);
        b.Content = label;
    }

    private static void LoadPreview(StackPanel host, CleanupTarget t, Button again)
    {
        host.Children.Clear();
        var status = new TextBlock { Text = "Looking…", Style = (Style)AppResources.Get("MutedStyle") };
        host.Children.Add(status);
        var work = DemoData.Active ? Task.FromResult(DemoData.CleanupPreview(t)) : Task.Run(() => CleanupInsights.Preview(t, 15));
        _ = work.ContinueWith(task =>
        {
            host.DispatcherQueue.TryEnqueue(() =>
            {
                if (task.IsFaulted || task.Result.Count == 0)
                {
                    status.Text = task.IsFaulted ? "The file list could not be read." : "No files here.";
                    again.IsEnabled = true;
                    return;
                }
                status.Text = t.ReportOnly
                    ? "The biggest files here. PowerX does not delete them."
                    : "The largest files this would delete. Files a program still has open are skipped.";
                foreach (var f in task.Result)
                {
                    var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 2, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var name = new TextBlock { Text = Path.GetFileName(f.Path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
                    ToolTipService.SetToolTip(name, f.Path);
                    var when = new TextBlock
                    {
                        Text = f.LastWriteUtc.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture), FontSize = 12,
                        Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
                    };
                    var size = new TextBlock { Text = Fmt.Bytes((ulong)f.SizeBytes), Style = (Style)AppResources.Get("NumberStyle"), MinWidth = 64, TextAlignment = TextAlignment.Right };
                    Grid.SetColumn(when, 1); Grid.SetColumn(size, 2);
                    row.Children.Add(name); row.Children.Add(when); row.Children.Add(size);
                    host.Children.Add(row);
                }
            });
        }, TaskScheduler.Default);
    }

    private void UpdateTotals()
    {
        var cleanable = _rows.Where(r => !r.Target.ReportOnly).ToList();
        var tickedRows = cleanable.Where(r => r.Ticked).ToList();
        long sel = tickedRows.Sum(r => r.Target.SizeBytes);
        long all = cleanable.Where(r => r.Target.Measured).Sum(r => r.Target.SizeBytes);
        // Only that group: a report-only row elsewhere (the pnpm store) is not listed there, and
        // counting it named a figure the group's own total did not show.
        long review = _rows.Where(r => r.Target.Group == CleanupGroup.Review && r.Target.Measured).Sum(r => r.Target.SizeBytes);
        int picked = tickedRows.Count;

        foreach (var g in _groups)
        {
            var rows = _rows.Where(r => r.Target.Group == g.Group).ToList();
            bool pending = rows.Any(r => !r.Target.Measured);
            string more = pending && _scanning ? " …" : "";
            long total = rows.Where(r => !r.Target.ReportOnly && r.Target.Measured).Sum(r => r.Target.SizeBytes);
            long groupSel = rows.Where(r => r.Ticked).Sum(r => r.Target.SizeBytes);
            long shown = g.Group == CleanupGroup.Review ? rows.Where(r => r.Target.Measured).Sum(r => r.Target.SizeBytes) : total;
            g.Total.Text = groupSel > 0
                ? $"{Fmt.Bytes((ulong)groupSel)} of {Fmt.Bytes((ulong)shown)} selected{more}"
                : Fmt.Bytes((ulong)shown) + more;

            // Empty state: every location measured and none holds anything. (The component
            // store has no size of its own until analyzed, so it keeps the Review list open.)
            bool empty = !pending && shown == 0 && !rows.Any(r => r.Target.Id == "winsxs");
            g.Empty.Text = rows.Count == 1
                ? "Nothing to clean here right now: the one location in this group is empty."
                : $"Nothing to clean here right now: all {rows.Count} locations in this group are empty.";
            g.Empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            g.List.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        Bar.SetSegments(cleanable.Where(r => r.Target.Measured && r.Target.SizeBytes > 0)
            .Select(r => new Controls.Segment(r.Target.Name, r.Target.SizeBytes, r.Color)).ToList());
        RenderDrive(tickedRows.Select(r => r.Target).ToList());

        if (_scanning)
        {
            TotalText.Text = all == 0 ? "Scanning…" : $"{Fmt.Bytes((ulong)all)} found so far";
            CleanButton.IsEnabled = false;
            return;
        }
        if (CleanupSession.Running && _rows.Count == 0)
        {
            // Back on the page while a run started earlier is still going: no list to show yet.
            TotalText.Text = "Cleaning…";
            SelectedText.Text = "The list is measured again when the cleanup finishes.";
            return;
        }
        // Said here, because this also runs after the failure and read "Nothing to clean up".
        if (_scanError is { } error)
        {
            TotalText.Text = "The scan failed";
            SelectedText.Text = $"{error} Press Rescan to try again.";
            RecommendedButton.IsEnabled = false;
            if (!CleanupSession.Running) CleanButton.IsEnabled = sel > 0;
            return;
        }
        int unmeasured = _rows.Count(r => !r.Target.Measured);
        TotalText.Text = all == 0
            ? (_scanStopped ? "Scan stopped" : "Nothing to clean up right now")
            : $"{Fmt.Bytes((ulong)all)} can be reclaimed" + (_scanStopped && unmeasured > 0 ? " so far" : "");
        SelectedText.Text = (picked == 0
                ? "Tick the locations to clean, or press Select recommended."
                : $"{Fmt.Bytes((ulong)sel)} selected in {picked} location{Fmt.S(picked)}.")
            + (review > 0 ? $" Another {Fmt.Bytes((ulong)review)} is listed under Large items to review." : "")
            + (_scanStopped && unmeasured > 0 ? $" The scan was stopped; {unmeasured} location{Fmt.S(unmeasured)} not measured. Press Rescan to measure everything." : "");
        RecommendedButton.IsEnabled = !CleanupSession.Running && cleanable.Any(r => r.Target.RecommendedDefault && r.Target.SizeBytes > 0 && !r.Blocked && r.Target.Measured);
        if (!CleanupSession.Running) CleanButton.IsEnabled = sel > 0;
    }

    /// <summary>The system drive card: used and free, and how much of the used space the ticked
    /// locations would give back there (a Steam library on another drive does not count).</summary>
    private void RenderDrive(IReadOnlyList<CleanupTarget> ticked)
    {
        if (_drive is not { TotalBytes: > 0 } d)
        {
            DriveCard.Visibility = Visibility.Collapsed;
            return;
        }
        DriveCard.Visibility = Visibility.Visible;
        string letter = d.Root.TrimEnd('\\', '/');
        DriveTitle.Text = letter.Length == 0 ? "System drive" : $"System drive ({letter})";
        long onDrive = Math.Min(CleanupInsights.BytesOnDrive(ticked, d.Root), d.UsedBytes);
        long elsewhere = ticked.Sum(t => t.SizeBytes) - onDrive;
        double usedPct = 100.0 * d.UsedBytes / d.TotalBytes;
        string text = $"{Fmt.Bytes((ulong)d.FreeBytes)} free of {Fmt.Bytes((ulong)d.TotalBytes)} ({usedPct:0}% used).";
        if (onDrive > 0)
            text += $" Cleaning the selection frees about {Fmt.Bytes((ulong)onDrive)} here, leaving {Fmt.Bytes((ulong)(d.FreeBytes + onDrive))} free.";
        if (elsewhere > 0)
            text += $" Another {Fmt.Bytes((ulong)elsewhere)} of the selection is on other drives.";
        DriveText.Text = text;
        SetColumns(DriveUsedColumn, DriveSelectedColumn, DriveFreeColumn, d.UsedBytes - onDrive, onDrive, d.FreeBytes);
        DriveSelectedKey.Visibility = onDrive > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(DriveBar, $"System drive {usedPct:0} percent used, {Fmt.Bytes((ulong)d.FreeBytes)} free"
            + (onDrive > 0 ? $", the selection would free {Fmt.Bytes((ulong)onDrive)}" : ""));
    }

    /// <summary>Proportional widths for a three-part bar (used, gained, free).</summary>
    private static void SetColumns(ColumnDefinition a, ColumnDefinition b, ColumnDefinition c, long x, long y, long z)
    {
        double total = Math.Max(1, (double)x + y + z);
        // Star sizes as shares of 1000, so huge byte counts stay well inside double precision
        // and a tiny but real gain still shows as a sliver.
        a.Width = new GridLength(1000.0 * Math.Max(0, x) / total, GridUnitType.Star);
        b.Width = new GridLength(y > 0 ? Math.Max(4, 1000.0 * y / total) : 0, GridUnitType.Star);
        c.Width = new GridLength(1000.0 * Math.Max(0, z) / total, GridUnitType.Star);
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => _ = ScanAsync();

    private void StorageLink_Click(object sender, RoutedEventArgs e) => App.Window?.Navigate("storage");

    /// <summary>Tick exactly the Recommended set: safe for anyone, nothing that downloads again
    /// or is evidence for a crash.</summary>
    private void Recommended_Click(object sender, RoutedEventArgs e)
    {
        var ids = CleanupInsights.RecommendedIds(_rows.Select(r => r.Target)).ToHashSet();
        foreach (var r in _rows)
            if (r.Check is { IsEnabled: true } c) c.IsChecked = ids.Contains(r.Target.Id);
        UpdateTotals();
    }

    // ---------------------------------------------------------------- clean

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (CleanupSession.Running) { CleanupSession.Stop(); return; }
        if (_scanning) return;
        var picked = _rows.Where(r => r.Ticked && !r.Target.ReportOnly && r.Target.SizeBytes > 0).Select(r => r.Target).ToList();
        if (picked.Count == 0) return;

        CleanButton.IsEnabled = false;   // before the dialog, so a double-click cannot open two
        RescanButton.IsEnabled = false;
        long total = picked.Sum(t => t.SizeBytes);
        var warnings = new List<string>();
        if (picked.Any(t => t.Safety == CleanupSafety.KeepUntilDiagnosed))
            warnings.Add("This includes crash dumps or logs. Crash insights cannot explain a past crash once they are gone.");
        if (picked.Any(t => t.Safety == CleanupSafety.CheckFirst))
            warnings.Add("Windows upgrade leftovers: do not clean them while an update is downloading or waiting for a restart.");
        if (picked.Any(t => t.Safety == CleanupSafety.Redownloads))
            warnings.Add("Some of these are download caches: the app or tool downloads the files again the next time it needs them.");
        var dialog = new ContentDialog
        {
            Title = "Delete the selected files?",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"This permanently deletes about {Fmt.Bytes((ulong)total)} in {picked.Count} location{Fmt.S(picked.Count)}: "
                       + string.Join(", ", picked.Select(p => p.Name)) + ". Files still in use, and temp files changed in the last 24 hours, are left alone."
                       + (warnings.Count > 0 ? "\n\n" + string.Join("\n\n", warnings) : ""),
            },
            PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
        };
        var answer = await Dialogs.ShowAsync(dialog);
        if (answer != ContentDialogResult.Primary || CleanupSession.Running || _scanning)
        {
            RescanButton.IsEnabled = !CleanupSession.Running;
            UpdateTotals();
            return;
        }

        HideResult();
        await CleanupSession.RunAsync(picked);
    }

    private void Session_Changed(object? sender, EventArgs e) => RenderRun();

    private bool _wasRunning;

    private void RenderRun()
    {
        bool running = CleanupSession.Running;
        RunPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.IsEnabled = !running;
        foreach (var r in _rows)
            if (r.Check is { } c) c.IsEnabled = !running && !r.Blocked && r.Target.Measured && r.Target.SizeBytes > 0;
        if (running)
        {
            RecommendedButton.IsEnabled = false;
            // The same button stops the run; once pressed it waits for the current file.
            CleanButton.Content = CleanupSession.Stopping ? "Stopping…" : "Stop";
            CleanButton.IsEnabled = !CleanupSession.Stopping;
            long est = Math.Max(1, CleanupSession.EstimatedTotal);
            int n = Math.Max(1, CleanupSession.Count);
            double byPlace = 100.0 * Math.Max(0, CleanupSession.CurrentIndex - 1) / n;
            RunProgress.Value = Math.Clamp(Math.Max(byPlace, 100.0 * CleanupSession.CurrentFreed / est), 0, 100);
            RunText.Text = CleanupSession.Stopping
                ? $"Stopping after the current file. Freed {Fmt.Bytes((ulong)CleanupSession.CurrentFreed)} so far."
                : (CleanupSession.CurrentName.Length > 0
                    ? $"Cleaning {CleanupSession.CurrentName} ({CleanupSession.CurrentIndex} of {CleanupSession.Count}). "
                    : "Getting ready. ")
                  + $"Freed {Fmt.Bytes((ulong)CleanupSession.CurrentFreed)} so far. It keeps going if you open another page.";
            AutomationProperties.SetName(RunProgress, $"Cleanup {RunProgress.Value:0} percent done");
            _wasRunning = true;
            UpdateTotals();
            return;
        }

        CleanButton.Content = "Clean selected";
        if (_wasRunning && CleanupSession.LastRun is { } run)
        {
            _wasRunning = false;
            ShowResult(run);
            RenderHistory();
            _ = ScanAsync();
        }
        else UpdateTotals();
    }

    // ---------------------------------------------------------------- result

    private void HideResult() => ResultCard.Visibility = Visibility.Collapsed;

    private void ResultClose_Click(object sender, RoutedEventArgs e)
    {
        HideResult();
        CleanupSession.DismissResult();
    }

    /// <summary>The summary of a finished run: what it freed, the free space before and after,
    /// what freed the most, and behind Details every file left alone and why.</summary>
    private void ShowResult(CleanupRun run)
    {
        bool problems = run.Failed > 0 || run.Items.Any(i => i.SkipReason is not null);
        ResultTitle.Text = run.Cancelled
            ? $"Cleanup stopped: freed {Fmt.Bytes((ulong)run.FreedBytes)}"
            : $"Freed {Fmt.Bytes((ulong)run.FreedBytes)}";
        ResultIcon.Glyph = run.Cancelled || problems ? "\uE7BA" : "\uE73E";
        ResultIcon.Foreground = AppResources.Brush(run.Cancelled || problems ? "SystemFillColorCautionBrush" : "SystemFillColorSuccessBrush");
        ResultWhen.Text = $"{run.When.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)} · "
            + $"{run.Items.Count} location{Fmt.S(run.Items.Count)} cleaned · estimated {Fmt.Bytes((ulong)run.EstimatedBytes)}";
        ResultSummary.Text = run.Summary();

        _shownRun = run;
        RenderResultDrive();

        // Biggest wins.
        ResultWins.Children.Clear();
        foreach (var i in run.Items.Where(i => i.FreedBytes > 0).OrderByDescending(i => i.FreedBytes).Take(3))
            ResultWins.Children.Add(NameSizeRow(i.Name, Fmt.Bytes((ulong)i.FreedBytes)));
        ResultWinsPanel.Visibility = ResultWins.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Details: per location, the files left alone (named, up to the first few) and why.
        ResultDetailsList.Children.Clear();
        foreach (var i in run.Items)
        {
            var lines = DetailLines(i);
            if (lines.Count == 0) continue;
            ResultDetailsList.Children.Add(new TextBlock { Text = i.Name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"), FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) });
            foreach (var (text, isPath) in lines)
            {
                var line = new TextBlock
                {
                    Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = isPath,
                    Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
                };
                if (isPath) line.FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace");
                ResultDetailsList.Children.Add(line);
            }
        }
        int detailItems = run.Items.Count(i => DetailLines(i).Count > 0);
        ResultDetails.Header = detailItems == 0 ? "Details" : $"Details: what was left alone and why ({detailItems} location{Fmt.S(detailItems)})";
        ResultDetails.Visibility = detailItems > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultDetails.IsExpanded = false;

        ResultCard.Visibility = Visibility.Visible;
        ResultCard.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = Design.AnimationsEnabled });
    }

    /// <summary>Free space before and after the shown run, on a bar of the whole drive (once the
    /// drive's size is known; the page reads it when it opens).</summary>
    private void RenderResultDrive()
    {
        long total = _drive?.TotalBytes ?? 0;
        if (_shownRun is { FreeBefore: { } before, FreeAfter: { } after } && total > 0)
        {
            long gain = after - before;
            ResultDriveText.Text = $"Free space on the system drive: {Fmt.Bytes((ulong)before)} → {Fmt.Bytes((ulong)after)}"
                + (gain > 0 ? $" (+{Fmt.Bytes((ulong)gain)})." : ". Other programs wrote about as much meanwhile, or the freed files were on another drive.");
            SetColumns(ResultUsedColumn, ResultGainColumn, ResultFreeColumn, total - after, Math.Max(0, gain), Math.Min(before, after));
            ResultDrivePanel.Visibility = Visibility.Visible;
        }
        else ResultDrivePanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>What a location left alone, as lines; a path line is shown in a fixed-width font.</summary>
    private static List<(string Text, bool Path)> DetailLines(CleanupRunItem i)
    {
        var lines = new List<(string, bool)>();
        var problems = i.Problems ?? [];
        foreach (var p in problems) lines.Add(($"{p.Reason}: {p.Path}", true));
        int unnamed = i.Failed - problems.Count;
        if (unnamed > 0) lines.Add(($"… and {unnamed:N0} more file{Fmt.S(unnamed)} that could not be deleted.", false));
        if (i.KeptRecent > 0) lines.Add(($"{i.KeptRecent:N0} file{Fmt.S(i.KeptRecent)} changed in the last 24 hours kept on purpose.", false));
        if (i.SkipReason is { } why) foreach (var l in why.Split('\n')) lines.Add((l, false));
        return lines;
    }

    private static Grid NameSizeRow(string name, string size, string? note = null)
    {
        var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new TextBlock { Text = name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        if (note is not null) ToolTipService.SetToolTip(left, note);
        var right = new TextBlock { Text = size, Style = (Style)AppResources.Get("NumberStyle"), TextAlignment = TextAlignment.Right, MinWidth = 72 };
        Grid.SetColumn(right, 1);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    // ---------------------------------------------------------------- history

    private void HistoryMore_Click(object sender, RoutedEventArgs e)
    {
        _historyShown = _historyShown <= 5 ? 50 : 5;
        RenderHistory();
    }

    /// <summary>The history card: all-time total, then one expandable row per run (date, what was
    /// cleaned, freed against the estimate), each opening to its locations.</summary>
    private void RenderHistory()
    {
        var runs = CleanupSession.History(max: CleanupInsights.MaxHistory);
        HistoryList.Children.Clear();
        HistoryEmpty.Visibility = runs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var totals = CleanupInsights.Totals(runs);
        HistoryTotal.Visibility = runs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (totals.Since is { } since)
            HistoryTotal.Text = $"{Fmt.Bytes((ulong)totals.FreedBytes)} freed in {totals.Runs} cleanup{Fmt.S(totals.Runs)} "
                + (totals.Runs >= CleanupInsights.MaxHistory ? "(the most recent ones kept) " : "")
                + $"since {since.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}.";

        bool first = true;
        foreach (var run in runs.Take(_historyShown))
        {
            if (!first) HistoryList.Children.Add(new Border { Style = (Style)AppResources.Get("RowDividerStyle") });
            first = false;
            HistoryList.Children.Add(HistoryRow(run));
        }
        HistoryMoreButton.Visibility = runs.Count > 5 ? Visibility.Visible : Visibility.Collapsed;
        HistoryMoreButton.Content = _historyShown <= 5 ? $"Show more ({Math.Min(runs.Count, 50) - 5} older)" : "Show fewer";
    }

    private static Expander HistoryRow(CleanupRun run)
    {
        string date = run.When.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture);
        var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var when = new TextBlock
        {
            Text = date, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        };
        string what = (run.Cancelled ? "Stopped · " : "") + string.Join(", ", run.Items.Select(i => i.Name))
            + (run.InUse > 0 ? $" · {run.InUse:N0} in use skipped" : "");
        var whatText = new TextBlock { Text = what, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(whatText, what);
        var freed = new TextBlock
        {
            Text = $"{Fmt.Bytes((ulong)run.FreedBytes)} of {Fmt.Bytes((ulong)run.EstimatedBytes)}",
            Style = (Style)AppResources.Get("NumberStyle"), TextAlignment = TextAlignment.Right, MinWidth = 120,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(whatText, 1); Grid.SetColumn(freed, 2);
        g.Children.Add(when); g.Children.Add(whatText); g.Children.Add(freed);

        // Opened: each location with freed against the estimate and what it left alone.
        var details = new StackPanel { Spacing = 0, Padding = new Thickness(0, 0, 0, 6) };
        foreach (var i in run.Items)
        {
            var notes = new List<string>();
            if (i.InUse > 0) notes.Add($"{i.InUse:N0} in use");
            if (i.Failed - i.InUse > 0) notes.Add($"{i.Failed - i.InUse:N0} protected");
            if (i.KeptRecent > 0) notes.Add($"{i.KeptRecent:N0} recent kept");
            var row = NameSizeRow(i.Name + (notes.Count > 0 ? "  ·  " + string.Join(", ", notes) : ""),
                $"{Fmt.Bytes((ulong)i.FreedBytes)} of {Fmt.Bytes((ulong)i.EstimatedBytes)}",
                i.Problems is { Count: > 0 } p ? string.Join("\n", p.Select(x => $"{x.Reason}: {x.Path}")) : null);
            row.Padding = new Thickness(140, 2, 0, 2);
            details.Children.Add(row);
        }
        if (run.FreeBefore is { } b && run.FreeAfter is { } a)
            details.Children.Add(new TextBlock
            {
                Text = $"Free space on the system drive: {Fmt.Bytes((ulong)b)} → {Fmt.Bytes((ulong)a)}",
                FontSize = 11, Margin = new Thickness(140, 4, 0, 0),
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            });

        var expander = new Expander
        {
            Header = g, Content = details,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0), Padding = new Thickness(0),
        };
        foreach (var key in new[] { "ExpanderHeaderBackground", "ExpanderContentBackground", "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush" })
            expander.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetName(expander, $"{date}{(run.Cancelled ? ", stopped" : "")}, freed {Fmt.Bytes((ulong)run.FreedBytes)} of {Fmt.Bytes((ulong)run.EstimatedBytes)}, "
            + $"{run.Items.Count} location{Fmt.S(run.Items.Count)}");
        return expander;
    }

    // ---------------------------------------------------------------- component store

    private void WinSxs_Changed(object? sender, EventArgs e)
    {
        RenderWinSxs();
        foreach (var r in _rows.Where(r => r.Target.Id == "winsxs")) FillRow(r);
    }
    private void WinSxsAnalyze_Click(object sender, RoutedEventArgs e) => ComponentStoreSession.Analyze();
    private void WinSxsClean_Click(object sender, RoutedEventArgs e) => ComponentStoreSession.StartCleanup();
    private void WinSxsStop_Click(object sender, RoutedEventArgs e) => ComponentStoreSession.Stop();

    /// <summary>Show the session's state: running (bar, percentage, elapsed time), the last
    /// result and how long ago it was measured, and the cleanup's output.</summary>
    private void RenderWinSxs()
    {
        bool analyzing = ComponentStoreSession.Analyzing, cleaning = ComponentStoreSession.Cleaning;
        var result = ComponentStoreSession.LastResult;
        var now = DateTimeOffset.Now;

        if (analyzing)
            SetText(WinSxsText, "Analyzing the component store. DISM usually needs one to several minutes, "
                + "and it keeps going if you leave this page.");
        else if (result is null)
            SetText(WinSxsText, "Not analyzed yet.");
        else
            SetText(WinSxsText, Describe(result));

        string status = "";
        double? pct = null;
        if (ComponentStoreSession.WaitingForDism)
        {
            status = "Waiting for another DISM operation (a repair job or the health check) to finish first.";
        }
        else if (analyzing)
        {
            pct = ComponentStoreSession.Percent;
            status = (pct is { } p ? $"{p:0}% done, " : "Running, ")
                + $"{Fmt.Clock(now - ComponentStoreSession.AnalysisStartedAt)} elapsed";
        }
        else if (cleaning)
        {
            pct = ComponentStoreSession.CleanupPercent;
            status = "Cleaning up: " + (pct is { } p ? $"{p:0}% done, " : "running, ")
                + $"{Fmt.Clock(now - ComponentStoreSession.CleanupStartedAt)} elapsed";
        }
        else if (ComponentStoreSession.AnalysisStopped)
        {
            status = "The analysis was stopped."
                + (result is null ? "" : $" The figures above are from the one before, {Fmt.Ago(now - ComponentStoreSession.LastResultAt)}.");
        }
        else if (result is { Error: not null })
        {
            status = $"Last tried {Fmt.Ago(now - ComponentStoreSession.LastResultAt)}.";
        }
        else if (result is not null)
        {
            status = $"Analyzed {Fmt.Ago(now - ComponentStoreSession.LastResultAt)}"
                + (ComponentStoreSession.CleanedSinceAnalysis ? ", before the last cleanup. Analyze again for current figures." : ".");
        }

        bool running = analyzing || cleaning;
        WinSxsProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        WinSxsProgress.IsIndeterminate = running && pct is null;
        if (pct is { } v) WinSxsProgress.Value = v;
        SetText(WinSxsStatus, status);
        WinSxsStatus.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WinSxsRun.Visibility = running || status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        WinSxsAnalyzeButton.IsEnabled = !running;
        WinSxsCleanButton.IsEnabled = !running && !ComponentStoreSession.CleanedSinceAnalysis
            && result is { Error: null } r && (r.ReclaimablePackages > 0 || r.CleanupRecommended);
        WinSxsStopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        if (ComponentStoreSession.HasCleanupOutput)
        {
            WinSxsOut.Visibility = Visibility.Visible;
            string text = ComponentStoreSession.CleanupOutput;
            if (WinSxsOut.Text != text)
            {
                WinSxsOut.Text = text;
                WinSxsOut.Select(text.Length, 0);
            }
        }
        else WinSxsOut.Visibility = Visibility.Collapsed;

        // Tick every second while something runs (elapsed time), otherwise now and then so that
        // "analyzed N minutes ago" stays true while the page is open.
        if (running || result is not null)
        {
            _winsxsTimer ??= CreateWinSxsTimer();
            var interval = TimeSpan.FromSeconds(running ? 1 : 20);
            if (_winsxsTimer.Interval != interval) _winsxsTimer.Interval = interval;
            if (!_winsxsTimer.IsRunning) _winsxsTimer.Start();
        }
        else _winsxsTimer?.Stop();

        static void SetText(TextBlock block, string text)
        {
            if (block.Text != text) block.Text = text;
        }
    }

    private DispatcherQueueTimer CreateWinSxsTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.IsRepeating = true;
        timer.Tick += (_, _) => RenderWinSxs();
        return timer;
    }

    private static string Describe(ComponentStoreInfo info) =>
        info.Error is not null
            ? "Could not analyze the component store: " + info.Error
            : $"Actual size on disk: {Fmt.Bytes((ulong)info.ActualSizeBytes)} "
              + $"(shared with Windows: {Fmt.Bytes((ulong)info.SharedWithWindowsBytes)}).\n"
              + $"Reclaimable: backups and disabled features {Fmt.Bytes((ulong)info.BackupsAndDisabledBytes)}, "
              + $"cache and temp {Fmt.Bytes((ulong)info.CacheAndTempBytes)}. "
              + $"{info.ReclaimablePackages} superseded package{Fmt.S(info.ReclaimablePackages)}.\n"
              + (info.CleanupRecommended
                  ? "Windows recommends a component cleanup."
                  : "Windows does not think a cleanup is needed right now.")
              + (info.LastCleanup is { } d ? $" Last cleanup {d.LocalDateTime:d}." : "");
}
