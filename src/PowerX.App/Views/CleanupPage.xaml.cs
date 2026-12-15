using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Views;

/// <summary>
/// Disk cleanup, grouped and explained: what each location is, how safe it is to clear, a preview
/// of the biggest files in it, the estimate against what a run really freed, and a history of
/// runs. The run itself lives in <see cref="CleanupSession"/> and the WinSxS work in
/// <see cref="ComponentStoreSession"/>, so both survive leaving the page.
/// </summary>
public sealed partial class CleanupPage : Page
{
    private static readonly Windows.UI.Color[] Palette =
    [
        Windows.UI.Color.FromArgb(0xFF, 0x4C, 0x8B, 0xF5), Windows.UI.Color.FromArgb(0xFF, 0x33, 0xB0, 0xA6),
        Windows.UI.Color.FromArgb(0xFF, 0xD9, 0xC0, 0x40), Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x8A, 0x3A),
        Windows.UI.Color.FromArgb(0xFF, 0xA9, 0x6B, 0xF0), Windows.UI.Color.FromArgb(0xFF, 0x6C, 0xC0, 0x5A),
        Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x5F, 0x8A), Windows.UI.Color.FromArgb(0xFF, 0x5A, 0xC8, 0xE0),
        Windows.UI.Color.FromArgb(0xFF, 0xC0, 0x8A, 0x5A), Windows.UI.Color.FromArgb(0xFF, 0x8A, 0xC0, 0x40),
        Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x4F, 0x4F), Windows.UI.Color.FromArgb(0xFF, 0x6B, 0x8A, 0xF0),
        Windows.UI.Color.FromArgb(0xFF, 0xB0, 0x60, 0xC8),
    ];

    private sealed class Row
    {
        public required CleanupTarget Target { get; init; }
        public required CheckBox Check { get; init; }
        public required TextBlock Size { get; init; }
        public required TextBlock Note { get; init; }
        public required Windows.UI.Color Color { get; init; }
    }

    private readonly List<Row> _rows = [];
    private bool _scanning;
    private DispatcherQueueTimer? _winsxsTimer;

    public CleanupPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, 1120);
        Design.Show(ResultBar, false);
        Design.CollapseOnClose(ResultBar);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        CleanupSession.Changed += Session_Changed;
        ComponentStoreSession.Changed += WinSxs_Changed;
        RenderWinSxs();
        RenderHistory();
        if (CleanupSession.Running) RenderRun();
        else _ = ScanAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        CleanupSession.Changed -= Session_Changed;
        ComponentStoreSession.Changed -= WinSxs_Changed;
        _winsxsTimer?.Stop();
    }

    // ---------------------------------------------------------------- scan

    private async Task ScanAsync()
    {
        if (_scanning || CleanupSession.Running) return;
        _scanning = true;
        RescanButton.IsEnabled = false;
        CleanButton.IsEnabled = false;
        TotalText.Text = "Scanning…";
        SelectedText.Text = "Measuring each location. Nothing is deleted until you press Clean.";
        try
        {
            var targets = CleanupScanner.BuildTargets();
            // Remember what was ticked, so a rescan after a cleanup does not reset the choice.
            var ticked = _rows.Count == 0
                ? targets.Where(t => t.RecommendedDefault).Select(t => t.Id).ToHashSet()
                : _rows.Where(r => r.Check.IsChecked == true).Select(r => r.Target.Id).ToHashSet();
            BuildRows(targets, ticked);
            // Independent recursive folder walks, measured in parallel.
            await Task.Run(() => Parallel.ForEach(targets, CleanupScanner.Measure));
            foreach (var r in _rows)
            {
                var t = r.Target;
                r.Size.Text = t.Skipped && t.SizeBytes == 0 ? "skipped" : t.FileCount == 0 ? "empty" : Fmt.Bytes((ulong)t.SizeBytes);
                r.Check.IsEnabled = t.SizeBytes > 0;
                if (t.SizeBytes == 0) r.Check.IsChecked = false;
                if (t.SkipReason is { } why) { r.Note.Text = why; r.Note.Visibility = Visibility.Visible; }
                else if (t.FileCount > 0)
                {
                    r.Note.Text = $"{t.FileCount:N0} file{Fmt.S(t.FileCount)}";
                    r.Note.Visibility = Visibility.Visible;
                }
            }
            Bar.SetSegments(_rows.Where(r => r.Target.SizeBytes > 0)
                .Select(r => new Controls.Segment(r.Target.Name, r.Target.SizeBytes, r.Color)).ToList());
        }
        catch (Exception ex)
        {
            App.Log("Cleanup.Scan", ex);
            TotalText.Text = "The scan failed";
            SelectedText.Text = ex.Message;
        }
        finally
        {
            _scanning = false;
            RescanButton.IsEnabled = true;
            UpdateTotals();
        }
    }

    private void BuildRows(IReadOnlyList<CleanupTarget> targets, HashSet<string> ticked)
    {
        _rows.Clear();
        Groups.Children.Clear();
        int colour = 0;
        foreach (var group in targets.GroupBy(t => CleanupInsights.GroupOf(t.Id)).OrderBy(g => g.Key))
        {
            var list = new StackPanel { Spacing = 0 };
            bool first = true;
            foreach (var t in group)
            {
                if (!first) list.Children.Add(new Border { Style = (Style)Application.Current.Resources["RowDividerStyle"] });
                first = false;
                list.Children.Add(BuildRow(t, Palette[colour++ % Palette.Length], ticked.Contains(t.Id)));
            }

            var header = new StackPanel { Spacing = 2 };
            header.Children.Add(new TextBlock { Text = CleanupInsights.GroupName(group.Key), Style = (Style)Application.Current.Resources["SectionHeaderStyle"] });
            header.Children.Add(new TextBlock { Text = CleanupInsights.GroupDescription(group.Key), Style = (Style)Application.Current.Resources["MutedStyle"], TextWrapping = TextWrapping.Wrap });
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(header);
            body.Children.Add(new Border { Style = (Style)Application.Current.Resources["CardDividerStyle"] });
            body.Children.Add(list);
            Groups.Children.Add(new Border { Style = (Style)Application.Current.Resources["CardStyle"], Child = body });
        }
    }

    private FrameworkElement BuildRow(CleanupTarget t, Windows.UI.Color color, bool isChecked)
    {
        var check = new CheckBox { IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Center, MinWidth = 30, IsEnabled = false };
        ToolTipService.SetToolTip(check, t.Name);
        check.Checked += (_, _) => UpdateTotals();
        check.Unchecked += (_, _) => UpdateTotals();

        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center };

        var safety = CleanupInsights.SafetyOf(t.Id);
        var chip = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
            Child = new TextBlock
            {
                Text = CleanupInsights.SafetyLabel(safety), FontSize = 11,
                Foreground = safety == CleanupSafety.KeepUntilDiagnosed
                    ? (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
                    : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            },
        };

        // Wraps, so in a narrow window the safety chip moves under a long name instead of being cut off.
        var title = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        title.Children.Add(new TextBlock { Text = t.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        title.Children.Add(chip);

        var note = new TextBlock
        {
            FontSize = 11, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        };
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(title);
        text.Children.Add(new TextBlock
        {
            Text = t.Description, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        text.Children.Add(note);

        var size = new TextBlock
        {
            Text = "…", Style = (Style)Application.Current.Resources["MonoStyle"], VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 72, TextAlignment = TextAlignment.Right,
        };

        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(dot, 1); Grid.SetColumn(text, 2); Grid.SetColumn(size, 4);
        grid.Children.Add(check); grid.Children.Add(dot); grid.Children.Add(text); grid.Children.Add(size);

        if (!t.IsRecycleBin)
        {
            // A standard outlined Button like every other row action (Startup's "...", Storage's
            // Open, Repair's Run); as a bare link it read as text, not as something to press.
            var preview = new Button { Content = "Preview", VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(preview, "The largest files this would delete");
            preview.Click += (_, _) => ShowPreview(preview, t);
            Grid.SetColumn(preview, 3);
            grid.Children.Add(preview);
        }

        _rows.Add(new Row { Target = t, Check = check, Size = size, Note = note, Color = color });
        return grid;
    }

    private static void ShowPreview(FrameworkElement anchor, CleanupTarget t)
    {
        var list = new StackPanel { Spacing = 2, MinWidth = 420, MaxWidth = 620 };
        list.Children.Add(new TextBlock { Text = $"Largest files in {t.Name}", Style = (Style)Application.Current.Resources["SectionHeaderStyle"] });
        var status = new TextBlock { Text = "Looking…", Style = (Style)Application.Current.Resources["MutedStyle"] };
        list.Children.Add(status);
        var flyout = new Flyout { Content = new ScrollViewer { MaxHeight = 380, Content = list }, Placement = FlyoutPlacementMode.Bottom };
        flyout.ShowAt(anchor);

        _ = Task.Run(() => CleanupInsights.Preview(t, 20)).ContinueWith(task =>
        {
            anchor.DispatcherQueue.TryEnqueue(() =>
            {
                if (task.IsFaulted || task.Result.Count == 0)
                {
                    status.Text = task.IsFaulted ? "The preview could not be read." : "No files here.";
                    return;
                }
                status.Text = "Files a program still has open are skipped when you clean.";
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
                        Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
                    };
                    var size = new TextBlock { Text = Fmt.Bytes((ulong)f.SizeBytes), Style = (Style)Application.Current.Resources["MonoStyle"], MinWidth = 64, TextAlignment = TextAlignment.Right };
                    Grid.SetColumn(when, 1); Grid.SetColumn(size, 2);
                    row.Children.Add(name); row.Children.Add(when); row.Children.Add(size);
                    list.Children.Add(row);
                }
            });
        }, TaskScheduler.Default);
    }

    private void UpdateTotals()
    {
        if (_scanning) return;
        long sel = _rows.Where(r => r.Check.IsChecked == true).Sum(r => r.Target.SizeBytes);
        long all = _rows.Sum(r => r.Target.SizeBytes);
        int picked = _rows.Count(r => r.Check.IsChecked == true);
        TotalText.Text = all == 0 ? "Nothing to clean up right now" : $"{Fmt.Bytes((ulong)all)} can be reclaimed";
        SelectedText.Text = picked == 0
            ? "Tick the locations to clean."
            : $"{Fmt.Bytes((ulong)sel)} selected in {picked} location{Fmt.S(picked)}";
        if (!CleanupSession.Running) CleanButton.IsEnabled = sel > 0;
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => _ = ScanAsync();

    // ---------------------------------------------------------------- clean

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (CleanupSession.Running) { CleanupSession.Stop(); return; }
        var picked = _rows.Where(r => r.Check.IsChecked == true && r.Target.SizeBytes > 0).Select(r => r.Target).ToList();
        if (picked.Count == 0) return;

        CleanButton.IsEnabled = false;   // before the dialog, so a double-click cannot open two
        long total = picked.Sum(t => t.SizeBytes);
        bool diag = picked.Any(t => CleanupInsights.SafetyOf(t.Id) == CleanupSafety.KeepUntilDiagnosed);
        var dialog = new ContentDialog
        {
            Title = "Delete the selected files?",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"This permanently deletes about {Fmt.Bytes((ulong)total)} in {picked.Count} location{Fmt.S(picked.Count)}: "
                       + string.Join(", ", picked.Select(p => p.Name)) + ". Files still in use are skipped."
                       + (diag ? "\n\nThis includes crash dumps or logs. Crash insights cannot explain a past crash once they are gone." : ""),
            },
            PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
        };
        var answer = await Dialogs.ShowAsync(dialog);
        if (answer != ContentDialogResult.Primary) { UpdateTotals(); return; }

        Design.Show(ResultBar, false);
        await CleanupSession.RunAsync(picked);
    }

    private void Session_Changed(object? sender, EventArgs e) => RenderRun();

    private bool _wasRunning;

    private void RenderRun()
    {
        bool running = CleanupSession.Running;
        RunPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.IsEnabled = !running && !_scanning;
        foreach (var r in _rows) r.Check.IsEnabled = !running && r.Target.SizeBytes > 0;
        if (running)
        {
            CleanButton.Content = "Stop";
            CleanButton.IsEnabled = true;
            long est = Math.Max(1, CleanupSession.EstimatedTotal);
            RunProgress.Value = Math.Clamp(100.0 * CleanupSession.CurrentFreed / est, 0, 100);
            RunText.Text = $"Cleaning {CleanupSession.CurrentName}. Freed {Fmt.Bytes((ulong)CleanupSession.CurrentFreed)} so far. "
                         + "It keeps going if you open another page.";
            _wasRunning = true;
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

    private void ShowResult(CleanupRun run)
    {
        var skipped = run.Items.Where(i => i.SkipReason is not null).ToList();
        ResultBar.Title = run.Cancelled ? "Cleanup stopped" : "Cleanup finished";
        ResultBar.Severity = run.Cancelled || skipped.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        ResultBar.Message =
            $"Freed {Fmt.Bytes((ulong)run.FreedBytes)} of the estimated {Fmt.Bytes((ulong)run.EstimatedBytes)}, "
            + $"{run.Deleted:N0} file{Fmt.S(run.Deleted)} deleted."
            + (run.Failed > 0 ? $" {run.Failed:N0} in use or protected, skipped; closing the program that holds them and cleaning again usually frees them." : "")
            + (skipped.Count > 0 ? " " + string.Join(" ", skipped.Select(s => s.SkipReason)) : "");
        Design.Show(ResultBar, true);
    }

    private void RenderHistory()
    {
        var runs = DemoData.Active
            ? (CleanupSession.LastRun is { } r ? [r] : Array.Empty<CleanupRun>())
            : CleanupInsights.History(max: 8);
        HistoryList.Children.Clear();
        HistoryEmpty.Visibility = runs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool first = true;
        foreach (var run in runs)
        {
            if (!first) HistoryList.Children.Add(new Border { Style = (Style)Application.Current.Resources["RowDividerStyle"] });
            first = false;
            var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var when = new TextBlock
            {
                Text = run.When.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture), FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            var what = new TextBlock
            {
                Text = (run.Cancelled ? "Stopped · " : "") + string.Join(", ", run.Items.Select(i => i.Name)),
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(what, string.Join("\n", run.Items.Select(i =>
                $"{i.Name}: freed {Fmt.Bytes((ulong)i.FreedBytes)} of {Fmt.Bytes((ulong)i.EstimatedBytes)}" + (i.Failed > 0 ? $", {i.Failed} skipped" : ""))));
            var freed = new TextBlock
            {
                Text = $"{Fmt.Bytes((ulong)run.FreedBytes)} of {Fmt.Bytes((ulong)run.EstimatedBytes)}",
                Style = (Style)Application.Current.Resources["MonoStyle"],
            };
            Grid.SetColumn(what, 1); Grid.SetColumn(freed, 2);
            g.Children.Add(when); g.Children.Add(what); g.Children.Add(freed);
            HistoryList.Children.Add(g);
        }
    }

    // ---------------------------------------------------------------- component store

    private void WinSxs_Changed(object? sender, EventArgs e) => RenderWinSxs();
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
        WinSxsStopButton.IsEnabled = running;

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
            : $"Actual size on disk: {Fmt.Bytes((ulong)info.ActualSizeBytes)}   "
              + $"(shared with Windows: {Fmt.Bytes((ulong)info.SharedWithWindowsBytes)}).\n"
              + $"Reclaimable: backups and disabled features {Fmt.Bytes((ulong)info.BackupsAndDisabledBytes)}, "
              + $"cache and temp {Fmt.Bytes((ulong)info.CacheAndTempBytes)}. "
              + $"{info.ReclaimablePackages} superseded package{Fmt.S(info.ReclaimablePackages)}.\n"
              + (info.CleanupRecommended
                  ? "Windows recommends a component cleanup."
                  : "Windows does not think a cleanup is needed right now.")
              + (info.LastCleanup is { } d ? $"  Last cleanup {d.LocalDateTime:d}." : "");
}
