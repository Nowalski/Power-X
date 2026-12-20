using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;

namespace PowerX.App.Views;

/// <summary>
/// Disk cleanup, grouped and explained: what each location is, how safe it is to clear, a preview
/// of the biggest files in it, the estimate against what a run really freed, and a history of
/// runs. Locations are measured in parallel and each row fills in as soon as its folder is
/// done. Large items PowerX does not delete (Windows.old, the hibernation file, restore points,
/// old downloads) are listed with an explanation and a button to the right tool. The run itself
/// lives in <see cref="CleanupSession"/> and the WinSxS work in <see cref="ComponentStoreSession"/>,
/// so both survive leaving the page.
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
        /// <summary>Null for a report-only location, which cannot be ticked.</summary>
        public CheckBox? Check { get; init; }
        public required TextBlock Size { get; init; }
        public required TextBlock Note { get; init; }
        public required Windows.UI.Color Color { get; init; }
        public bool Ticked => Check?.IsChecked == true;
    }

    private sealed class GroupView
    {
        public required CleanupGroup Group { get; init; }
        public required TextBlock Total { get; init; }
    }

    private readonly List<Row> _rows = [];
    private readonly List<GroupView> _groups = [];
    private bool _scanning;
    private int _scanned;
    private CancellationTokenSource? _scanCts;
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
        // A scan is cheap to redo and the page rescans on return; stop walking folders for nobody.
        _scanCts?.Cancel();
    }

    // ---------------------------------------------------------------- scan

    private async Task ScanAsync()
    {
        if (_scanning || CleanupSession.Running) return;
        _scanning = true;
        _scanned = 0;
        using var cts = new CancellationTokenSource();
        _scanCts = cts;
        RescanButton.IsEnabled = false;
        CleanButton.IsEnabled = false;
        RecommendedButton.IsEnabled = false;
        TotalText.Text = "Scanning…";
        SelectedText.Text = "Measuring each location. Nothing is deleted until you press Clean.";
        try
        {
            var targets = DemoData.Active ? DemoData.CleanupTargets() : await Task.Run(() => CleanupScanner.BuildTargets());
            if (DemoData.Active) foreach (var t in targets) t.Measured = false;
            // Remember what was ticked, so a rescan after a cleanup does not reset the choice.
            var ticked = _rows.Count == 0
                ? targets.Where(t => t.RecommendedDefault && !t.ReportOnly).Select(t => t.Id).ToHashSet()
                : _rows.Where(r => r.Ticked).Select(r => r.Target.Id).ToHashSet();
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
            TotalText.Text = "The scan failed";
            SelectedText.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts)) _scanCts = null;
            _scanning = false;
            ScanPanel.Visibility = Visibility.Collapsed;
            RescanButton.IsEnabled = !CleanupSession.Running;
            foreach (var r in _rows) FillRow(r);
            UpdateTotals();
        }
    }

    private void ShowScanProgress(int total)
    {
        ScanPanel.Visibility = Visibility.Visible;
        ScanProgress.Value = total == 0 ? 100 : 100.0 * _scanned / total;
        ScanText.Text = $"Measured {_scanned} of {total} location{Fmt.S(total)}. Rows fill in as each one finishes.";
    }

    private void BuildRows(IReadOnlyList<CleanupTarget> targets, HashSet<string> ticked)
    {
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
            title.Children.Add(new TextBlock { Text = CleanupInsights.GroupName(group.Key), Style = (Style)AppResources.Get("SectionHeaderStyle") });
            title.Children.Add(new TextBlock { Text = CleanupInsights.GroupDescription(group.Key), Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap });
            var total = new TextBlock
            {
                Style = (Style)AppResources.Get("MonoStyle"), VerticalAlignment = VerticalAlignment.Top, TextAlignment = TextAlignment.Right,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"), Text = "…",
            };
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(total, 1);
            header.Children.Add(title);
            header.Children.Add(total);
            _groups.Add(new GroupView { Group = group.Key, Total = total });

            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(header);
            body.Children.Add(new Border { Style = (Style)AppResources.Get("CardDividerStyle") });
            body.Children.Add(list);
            Groups.Children.Add(new Border { Style = (Style)AppResources.Get("CardStyle"), Child = body });
        }
    }

    private static Border Chip(string text, Brush foreground) => new()
    {
        CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
        Background = (Brush)AppResources.Get("LayerFillColorDefaultBrush"),
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = foreground },
    };

    private static Brush SafetyBrush(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => (Brush)AppResources.Get("SystemFillColorSuccessBrush"),
        CleanupSafety.KeepUntilDiagnosed or CleanupSafety.CheckFirst => (Brush)AppResources.Get("SystemFillColorCautionBrush"),
        _ => (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
    };

    private FrameworkElement BuildRow(CleanupTarget t, Windows.UI.Color color, bool isChecked)
    {
        CheckBox? check = null;
        if (!t.ReportOnly)
        {
            check = new CheckBox { IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Center, MinWidth = 30, IsEnabled = false };
            ToolTipService.SetToolTip(check, t.Name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, t.Name);
            check.Checked += (_, _) => UpdateTotals();
            check.Unchecked += (_, _) => UpdateTotals();
        }

        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center,
            Fill = t.ReportOnly ? (Brush)AppResources.Get("TextFillColorTertiaryBrush") : new SolidColorBrush(color),
        };

        // Wraps, so in a narrow window the chips move under a long name instead of being cut off.
        var title = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        title.Children.Add(new TextBlock { Text = t.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        title.Children.Add(Chip(CleanupInsights.SafetyLabel(t.Safety), SafetyBrush(t.Safety)));
        if (t.NeedsAdmin) title.Children.Add(Chip("Admin", (Brush)AppResources.Get("TextFillColorTertiaryBrush")));

        var note = new TextBlock
        {
            FontSize = 11, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(note);

        var size = new TextBlock
        {
            Text = "…", Style = (Style)AppResources.Get("MonoStyle"), VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 72, TextAlignment = TextAlignment.Right,
        };
        if (t.ReportOnly) size.Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush");

        var header = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140 });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(dot, 1); Grid.SetColumn(text, 2); Grid.SetColumn(size, 3);
        if (check is not null) header.Children.Add(check);
        header.Children.Add(dot); header.Children.Add(text); header.Children.Add(size);

        // The details: what it deletes and what that costs, the folders, the tool for a
        // report-only item, and the largest files (read when first opened).
        var details = new StackPanel { Spacing = 8, Padding = new Thickness(42, 0, 0, 4) };
        details.Children.Add(new TextBlock
        {
            Text = t.Description, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });
        if (t.Paths.Count > 0)
        {
            var where = new TextBlock
            {
                Text = (t.Paths.Count == 1 ? "Location: " : "Locations: ") + string.Join("\n", t.Paths.Take(8))
                    + (t.Paths.Count > 8 ? $"\n… and {t.Paths.Count - 8} more" : "")
                    + (t.FilePattern != "*" ? $"\nOnly files named {t.FilePattern}." : ""),
                FontSize = 11, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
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
        if (!t.IsRecycleBin && t.Paths.Count > 0)
        {
            var preview = new Button { Content = "Show largest files" };
            ToolTipService.SetToolTip(preview, t.ReportOnly ? "The biggest files here" : "The largest files this would delete");
            preview.Click += (_, _) => { preview.IsEnabled = false; LoadPreview(previewHost, t); };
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(expander, t.Name);

        _rows.Add(new Row { Target = t, Check = check, Size = size, Note = note, Color = color });
        return expander;
    }

    /// <summary>Show a row's measured size, files and notes (or "…" while its folder is still being walked).</summary>
    private void FillRow(Row r)
    {
        var t = r.Target;
        if (!t.Measured) { r.Size.Text = "…"; return; }
        if (t.Id == "winsxs")
        {
            r.Size.Text = ComponentStoreSession.LastResult is { Error: null } cs
                ? Fmt.Bytes((ulong)(cs.BackupsAndDisabledBytes + cs.CacheAndTempBytes))
                : "analyze";
        }
        else r.Size.Text = t.Skipped && t.SizeBytes == 0 ? "skipped" : t.SizeBytes == 0 ? "empty" : Fmt.Bytes((ulong)t.SizeBytes);
        if (r.Check is { } c)
        {
            c.IsEnabled = t.SizeBytes > 0 && !CleanupSession.Running;
            if (t.SizeBytes == 0) c.IsChecked = false;
        }

        var lines = new List<string>();
        if (t.FileCount > 0 && !t.IsShadowStorage) lines.Add($"{t.FileCount:N0} file{Fmt.S(t.FileCount)}");
        if (t.Detail is { } d) lines.Add(d);
        string summary = string.Join(" · ", lines);
        if (t.SkipReason is { } why) summary = summary.Length == 0 ? why : summary + "\n" + why;
        r.Note.Text = summary;
        r.Note.Visibility = summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RunAction(Button button, CleanupAction act)
    {
        try
        {
            switch (act.Kind)
            {
                case CleanupActionKind.CopyCommand:
                    if (PowerX.App.Services.Clip.SetText(act.Target)) _ = FlashAsync(button, "Copied");
                    break;
                case CleanupActionKind.ComponentStore:
                    WinSxsCard.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = Design.AnimationsEnabled });
                    if (ComponentStoreSession.LastResult is null && !ComponentStoreSession.Busy && !DemoData.Active) ComponentStoreSession.Analyze();
                    break;
                case CleanupActionKind.Settings:
                case CleanupActionKind.Folder:
                    if (DemoData.Active) break;
                    var r = ShellLauncher.Open(act.Target);
                    if (!r.Success) App.Log("Cleanup.Action", new InvalidOperationException(r.Message));
                    break;
                case CleanupActionKind.Tool:
                    if (DemoData.Active) break;
                    // System tools by full path (from the catalogue), started like the other
                    // Windows tools PowerX opens. Disk Cleanup needs the rights PowerX already has
                    // to offer "Previous Windows installation(s)".
                    Process.Start(new ProcessStartInfo(act.Target, act.Arguments ?? "") { UseShellExecute = false })?.Dispose();
                    break;
            }
        }
        catch (Exception ex) { App.Log("Cleanup.Action", ex); }
    }

    private static async Task FlashAsync(Button b, string text)
    {
        object old = b.Content;
        b.Content = text;
        await Task.Delay(1500);
        b.Content = old;
    }

    private static void LoadPreview(StackPanel host, CleanupTarget t)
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
                        Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
                    };
                    var size = new TextBlock { Text = Fmt.Bytes((ulong)f.SizeBytes), Style = (Style)AppResources.Get("MonoStyle"), MinWidth = 64, TextAlignment = TextAlignment.Right };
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
        long sel = cleanable.Where(r => r.Ticked).Sum(r => r.Target.SizeBytes);
        long all = cleanable.Sum(r => r.Target.SizeBytes);
        long review = _rows.Where(r => r.Target.ReportOnly).Sum(r => r.Target.SizeBytes);
        int picked = cleanable.Count(r => r.Ticked);

        foreach (var g in _groups)
        {
            var rows = _rows.Where(r => r.Target.Group == g.Group).ToList();
            bool pending = _scanning && rows.Any(r => !r.Target.Measured);
            long total = rows.Where(r => !r.Target.ReportOnly).Sum(r => r.Target.SizeBytes);
            long groupSel = rows.Where(r => r.Ticked).Sum(r => r.Target.SizeBytes);
            g.Total.Text = g.Group == CleanupGroup.Review
                ? Fmt.Bytes((ulong)rows.Sum(r => r.Target.SizeBytes)) + (pending ? " …" : "")
                : Fmt.Bytes((ulong)total) + (pending ? " …" : "") + (groupSel > 0 ? $"\n{Fmt.Bytes((ulong)groupSel)} selected" : "");
        }

        Bar.SetSegments(cleanable.Where(r => r.Target.SizeBytes > 0)
            .Select(r => new Controls.Segment(r.Target.Name, r.Target.SizeBytes, r.Color)).ToList());

        if (_scanning)
        {
            TotalText.Text = all == 0 ? "Scanning…" : $"{Fmt.Bytes((ulong)all)} found so far";
            CleanButton.IsEnabled = false;
            return;
        }
        TotalText.Text = all == 0 ? "Nothing to clean up right now" : $"{Fmt.Bytes((ulong)all)} can be reclaimed";
        SelectedText.Text = (picked == 0
                ? "Tick the locations to clean, or press Select recommended."
                : $"{Fmt.Bytes((ulong)sel)} selected in {picked} location{Fmt.S(picked)}.")
            + (review > 0 ? $" Another {Fmt.Bytes((ulong)review)} is listed under Large items to review." : "");
        RecommendedButton.IsEnabled = !CleanupSession.Running && cleanable.Any(r => r.Target.RecommendedDefault && r.Target.SizeBytes > 0);
        if (!CleanupSession.Running) CleanButton.IsEnabled = sel > 0;
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => _ = ScanAsync();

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
        foreach (var r in _rows)
            if (r.Check is { } c) c.IsEnabled = !running && r.Target.SizeBytes > 0;
        if (running)
        {
            RecommendedButton.IsEnabled = false;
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
        ResultBar.Title = run.Cancelled ? "Cleanup stopped" : $"Freed {Fmt.Bytes((ulong)run.FreedBytes)}";
        ResultBar.Severity = run.Cancelled || skipped.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        var best = run.Items.Where(i => i.FreedBytes > 0).OrderByDescending(i => i.FreedBytes).Take(3)
            .Select(i => $"{i.Name} {Fmt.Bytes((ulong)i.FreedBytes)}").ToList();
        ResultBar.Message = run.Summary()
            + (best.Count > 0 ? " Most from: " + string.Join(", ", best) + "." : "")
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
            if (!first) HistoryList.Children.Add(new Border { Style = (Style)AppResources.Get("RowDividerStyle") });
            first = false;
            var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var when = new TextBlock
            {
                Text = run.When.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture), FontSize = 12,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            };
            var what = new TextBlock
            {
                Text = (run.Cancelled ? "Stopped · " : "") + string.Join(", ", run.Items.Select(i => i.Name)),
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(what, string.Join("\n", run.Items.Select(i =>
                $"{i.Name}: freed {Fmt.Bytes((ulong)i.FreedBytes)} of {Fmt.Bytes((ulong)i.EstimatedBytes)}"
                + (i.InUse > 0 ? $", {i.InUse} in use" : "")
                + (i.Failed - i.InUse > 0 ? $", {i.Failed - i.InUse} protected" : ""))));
            var freed = new TextBlock
            {
                Text = $"{Fmt.Bytes((ulong)run.FreedBytes)} of {Fmt.Bytes((ulong)run.EstimatedBytes)}",
                Style = (Style)AppResources.Get("MonoStyle"),
            };
            Grid.SetColumn(what, 1); Grid.SetColumn(freed, 2);
            g.Children.Add(when); g.Children.Add(what); g.Children.Add(freed);
            HistoryList.Children.Add(g);
        }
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
