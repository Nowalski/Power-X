using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using Windows.UI;

namespace PowerX.App.Views;

/// <summary>
/// The repair tools and their console. The running job itself lives in
/// <see cref="RepairSession"/>, so leaving the page never stops a repair; this page shows the
/// session's state and re-attaches to it on every visit.
/// </summary>
public sealed partial class RepairPage : Page
{
    private CancellationTokenSource? _memCts;
    private DateTime _memStartedAt;

    /// <summary>Ticks the elapsed time in the console's title bar while the page is shown.</summary>
    private readonly DispatcherQueueTimer _clock;

    public RepairPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        BuildJobs();
        SizeChanged += (_, e) => FitJobs(e.NewSize.Width);
        MemSize.ValueChanged += (_, e) => MemSizeText.Text = $"{(int)e.NewValue} GB";
        long safe = MemoryTest.SafeMaxBytes() / 1024 / 1024 / 1024;
        MemSize.Maximum = Math.Clamp(safe, 1, 32);
        if (MemSize.Value > MemSize.Maximum) MemSize.Value = MemSize.Maximum;

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.IsRepeating = true;
        _clock.Tick += (_, _) => { if (RepairSession.Running) RenderElapsed(); };
        ConsoleRepeater.ElementPrepared += ConsoleRepeater_ElementPrepared;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RepairSession.Changed += Session_Changed;
        RepairSession.OutputChanged += Session_OutputChanged;
        ConsoleRepeater.ItemsSource = RepairSession.Lines;
        _follow = true;
        RenderSession();
        RenderOutput();
        _clock.Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // The repair job carries on without the page (see RepairSession); only the page lets go.
        RepairSession.Changed -= Session_Changed;
        RepairSession.OutputChanged -= Session_OutputChanged;
        // The repeater listens to the session's line list; left attached, the list would keep
        // this page alive for the rest of the app's life.
        ConsoleRepeater.ItemsSource = null;
        _clock.Stop();
        // The memory test only reads and writes its own buffer, and holds gigabytes of RAM while
        // it runs, so it does not outlive the page.
        _memCts?.Cancel();
    }

    // ---------------------------------------------------------------- memory test

    private async void MemStart_Click(object sender, RoutedEventArgs e)
    {
        if (DemoData.RefuseChanges()) return;
        if (_memCts is not null)
        {
            // The second click of a double click on Start lands on the button that now says
            // Stop; it must not end the test it just started.
            if (DateTime.UtcNow - _memStartedAt < TimeSpan.FromMilliseconds(700)) return;
            _memCts.Cancel();
            return;
        }

        // Nothing here changes a size: the progress bar only fades in and out (Opacity), and the
        // status line has a fixed height and trims, with the full text in its tooltip.
        var cts = _memCts = new CancellationTokenSource();
        _memStartedAt = DateTime.UtcNow;
        MemStart.Content = "Stop";
        MemProgress.Value = 0;
        MemProgress.Opacity = 1;
        MemStatus("Starting…");
        MemSize.IsEnabled = MemPasses.IsEnabled = false;

        long bytes = (long)MemSize.Value * 1024 * 1024 * 1024;
        int passes = MemPasses.SelectedIndex switch { 0 => 1, 2 => 4, 3 => 8, _ => 2 };

        var progress = new Progress<MemoryTestProgress>(p =>
        {
            if (cts.IsCancellationRequested) return;
            MemProgress.Value = Math.Clamp(p.Percent, 0, 100);
            MemStatus(p.Pass == 0
                ? $"{p.Phase}… {p.Percent:0}%"
                : $"Pass {p.Pass}/{p.TotalPasses} · {p.Phase} · {p.Percent:0}% · {p.MegabytesPerSecond / 1024:0.0} GB/s");
        });

        try
        {
            var result = await Task.Run(() => MemoryTest.Run(bytes, passes, progress, cts.Token));
            MemStatus(MemResultText(result));
        }
        catch (OutOfMemoryException)
        {
            MemStatus("Could not reserve that much memory right now. Close some programs or pick a smaller size, then try again.");
        }
        catch (Exception ex)
        {
            App.Log("MemoryTest", ex);
            MemStatus("The memory test could not run: " + ex.Message);
        }
        finally
        {
            // Always, so a failure can never leave the card stuck on Stop with its controls off.
            MemProgress.Opacity = 0;
            MemStart.Content = "Start";
            MemSize.IsEnabled = MemPasses.IsEnabled = true;
            _memCts = null;
            cts.Dispose();
        }
    }

    private static string MemResultText(MemoryTestResult r)
    {
        string tested = Fmt.Bytes((ulong)r.BytesTested);
        if (r.Passed && r.BytesTested == 0)
            return "Not enough free memory to test. Close some programs and try again.";
        if (!r.Passed)
            return $"\u2716 {r.Errors.Count} error{Fmt.S(r.Errors.Count)} found. This RAM, or its overclock, is not stable. First at byte offset 0x{r.Errors[0].ByteOffset:X}."
                + (r.Cancelled ? " (Stopped early.)" : "");
        if (r.Cancelled)
            // Finding nothing in a test that was stopped is not a pass; it only covers what ran.
            return r.PassesCompleted == 0
                ? "Stopped before the first pass finished. No result."
                : $"Stopped after {r.PassesCompleted} of {r.Passes} pass{(r.Passes == 1 ? "" : "es")}. No errors in what ran ({tested}, {r.Elapsed:mm\\:ss}).";
        return $"✔ No errors. Tested {tested} over {r.PassesCompleted} pass{(r.PassesCompleted == 1 ? "" : "es")} in {r.Elapsed:mm\\:ss} at {r.AverageMBps / 1024:0.0} GB/s.";
    }

    private void MemStatus(string text)
    {
        MemResult.Text = text;
        // The line trims in a narrow window; the whole text is still there on hover.
        ToolTipService.SetToolTip(MemResult, text);
    }

    // ---------------------------------------------------------------- tools

    /// <summary>The Run button of every job, by job title, to switch them all off while one runs
    /// and to mark the running one.</summary>
    private readonly Dictionary<string, Button> _runButtons = [];

    /// <summary>Where each job's last-result badge goes (and the recommended repair's, by its
    /// title), refilled from <see cref="RepairSession.LastResults"/>.</summary>
    private readonly Dictionary<string, Panel> _badgeSlots = [];

    /// <summary>Each job's icon tile, which takes the accent while that job runs.</summary>
    private readonly Dictionary<string, Border> _tiles = [];

    private const string RecommendedTitle = "Recommended repair";

    private static string CategoryGlyph(string category) => category switch
    {
        "Integrity" => "\uE90F",       // repair
        "Disk" => "\uEDA2",            // hard drive
        "Network" => "\uE968",         // network
        "Windows Update" => "\uE895",  // sync
        "Reports" => "\uE9F9",         // report
        _ => "\uE9D9",                 // diagnostic
    };

    /// <summary>The tool's own icon, from the program it runs; the category's when there is no
    /// better one.</summary>
    private static string JobGlyph(CommandRunner.Job job)
    {
        string file = job.Steps.Count > 0 ? Path.GetFileNameWithoutExtension(job.Steps[0].File).ToLowerInvariant() : "";
        string args = job.Steps.Count > 0 ? job.Steps[0].Arguments : "";
        return file switch
        {
            "sfc" => "\uEA18",                                   // shield
            "dism" => "\uE7B8",                                  // package
            "chkdsk" => "\uEDA2",                                // hard drive
            "cmd" when args.Contains("chkdsk", StringComparison.OrdinalIgnoreCase) => "\uEDA2",
            "ipconfig" => "\uE968",                              // network
            "arp" => "\uE968",
            "netsh" when args.Contains("firewall", StringComparison.OrdinalIgnoreCase) => "\uE72E", // lock
            "netsh" when args.Contains("winhttp", StringComparison.OrdinalIgnoreCase) => "\uE774",  // globe
            "netsh" => "\uE968",
            "wsreset" => "\uE719",                               // store
            "gpupdate" => "\uE713",                              // settings
            "powercfg" when args.Contains("battery", StringComparison.OrdinalIgnoreCase) => "\uE83F", // battery
            "powercfg" => "\uE945",                              // lightning
            "bcdedit" => "\uE7F8",                               // device
            "driverquery" => "\uE950",                           // component
            _ => CategoryGlyph(job.Category),
        };
    }

    /// <summary>
    /// One card per category, with the category's icon and name as its header and its tools as
    /// rows split by the shared row divider (the Settings layout). Each row is a small tool card:
    /// icon, name, what it does, how long it takes, how it went last time, and Run.
    /// </summary>
    private void BuildJobs()
    {
        JobList.Children.Clear();
        _runButtons.Clear();
        _badgeSlots.Clear();
        _tiles.Clear();
        var res = Application.Current.Resources;

        // The recommended repair's own meta line, in the card above.
        RecommendedMeta.Children.Clear();
        RecommendedMeta.Children.Add(Meta("\uE916", "15 to 40 min", "Usually takes 15 to 40 min"));
        var recBadges = new StackPanel { Orientation = Orientation.Horizontal };
        RecommendedMeta.Children.Add(recBadges);
        _badgeSlots[RecommendedTitle] = recBadges;

        foreach (var group in CommandRunner.Jobs.GroupBy(j => j.Category))
        {
            var body = new StackPanel { Spacing = 12 };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            header.Children.Add(new FontIcon { Glyph = CategoryGlyph(group.Key), Style = PageStyle("CategoryIconStyle") });
            header.Children.Add(new TextBlock
            {
                Text = group.Key, Style = (Style)res["BodyStrongTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(new TextBlock
            {
                Text = $"{group.Count()} tool{Fmt.S(group.Count())}", Style = (Style)res["MutedStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            });
            body.Children.Add(header);
            body.Children.Add(new Border { Style = (Style)res["CardDividerStyle"] });

            bool first = true;
            foreach (var job in group)
            {
                if (!first) body.Children.Add(new Border { Style = (Style)res["RowDividerStyle"] });
                first = false;
                body.Children.Add(JobRow(job));
            }

            JobList.Children.Add(new Border { Style = (Style)res["CardStyle"], Child = body });
        }
    }

    /// <summary>
    /// In a small window the tool list gets as much width as the console and its rows drop their
    /// icons: with both, every title and description wrapped to three or four short lines and
    /// only one tool and a half fitted on screen.
    /// </summary>
    private void FitJobs(double pageWidth)
    {
        bool narrow = pageWidth < 900;
        ConsoleColumn.Width = new GridLength(narrow ? 1.1 : 1.4, GridUnitType.Star);
        foreach (var tile in _tiles.Values)
        {
            tile.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            if (tile.Parent is Grid row) row.ColumnSpacing = narrow ? 0 : 12;
        }
        foreach (var run in _runButtons.Values) run.MinWidth = narrow ? 60 : 80;
    }

    /// <summary>One of this page's own styles (see the note on them in RepairPage.xaml).</summary>
    private Style PageStyle(string key) => (Style)Resources[key];

    private Grid JobRow(CommandRunner.Job job)
    {
        var tile = new Border
        {
            Style = PageStyle("ToolTileStyle"),
            Child = new FontIcon { Glyph = JobGlyph(job), Style = PageStyle("ToolIconStyle") },
        };
        _tiles[job.Title] = tile;

        var run = new Button { Content = "Run", VerticalAlignment = VerticalAlignment.Top, MinWidth = 80 };
        AutomationProperties.SetName(run, $"Run {job.Title}");
        run.Click += async (_, _) => await RunJob(job);
        _runButtons[job.Title] = run;

        // Title and Run share the first line; the description and the meta line below take the
        // row's full width, so in a narrow window the text is not squeezed into a thin column
        // between the icon and the button. A Grid, not a horizontal StackPanel: a StackPanel
        // measures the title at infinite width, so it would never wrap.
        var titleRow = new Grid { ColumnSpacing = 12, MinHeight = 32 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(new TextBlock
        {
            Text = job.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(run, 1);
        titleRow.Children.Add(run);

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(titleRow);
        text.Children.Add(new TextBlock { Text = job.Explanation, Style = PageStyle("ToolDescriptionStyle") });

        // How long it takes and whether it changes anything, on one quiet line; how it went last
        // time on its own line under it (only once it has run), so the line never overflows.
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 4, 0, 0) };
        if (job.Estimate is { } estimate) meta.Children.Add(Meta("\uE916", estimate, $"Usually takes {estimate}"));
        if (job.Destructive) meta.Children.Add(Meta("\uE7BA", "Changes system state", "Changes system state, asks first", "CautionIconStyle"));
        text.Children.Add(meta);
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        text.Children.Add(badges);
        _badgeSlots[job.Title] = badges;

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(tile); row.Children.Add(text);
        return row;
    }

    /// <summary>An icon and a few words on a row's quiet meta line: how long it takes ("10 to 20
    /// min"), or that it changes the system.</summary>
    private StackPanel Meta(string glyph, string text, string spokenName, string iconStyle = "MetaIconStyle")
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        p.Children.Add(new FontIcon { Glyph = glyph, Style = PageStyle(iconStyle) });
        p.Children.Add(new TextBlock { Text = text, Style = PageStyle("MetaTextStyle") });
        AutomationProperties.SetName(p, spokenName);
        return p;
    }

    /// <summary>How a job last ended, as an icon and a word on a tinted chip (never colour alone).</summary>
    private Border ResultBadge(RepairSession.JobResult r)
    {
        var (glyph, label, tone) = r.Outcome switch
        {
            CommandRunner.JobOutcome.Succeeded => ("\uE73E", "Succeeded", "Success"),
            CommandRunner.JobOutcome.SucceededWithWarnings => ("\uE7BA", "Warnings", "Caution"),
            CommandRunner.JobOutcome.RestartRecommended => ("\uE777", "Restart needed", "Caution"),
            CommandRunner.JobOutcome.Cancelled => ("\uE71A", "Stopped", "Neutral"),
            _ => ("\uE711", "Failed", "Critical"),
        };
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        p.Children.Add(new FontIcon { Glyph = glyph, Style = PageStyle($"Badge{tone}IconStyle") });
        p.Children.Add(new TextBlock { Text = $"Last run: {label} · {r.FinishedAt:t}", Style = PageStyle("BadgeTextStyle") });
        var badge = new Border { Style = PageStyle($"Badge{tone}Style"), Child = p };
        AutomationProperties.SetName(badge, $"Last run: {label.ToLowerInvariant()} at {r.FinishedAt:t}");
        return badge;
    }

    /// <summary>A confirmation is open; the Run buttons are off for it.</summary>
    private bool _confirming;

    private async void Recommended_Click(object sender, RoutedEventArgs e)
    {
        if (RepairSession.Running || _confirming || DemoData.RefuseChanges()) return;
        // Matched by title, so a rename would otherwise throw straight out of an async void
        // handler and take the app down. RepairJobCatalogTests pins both titles.
        var dism = CommandRunner.Jobs.FirstOrDefault(j => j.Title.Contains("RestoreHealth", StringComparison.Ordinal));
        var sfc = CommandRunner.Jobs.FirstOrDefault(j => j.Title.StartsWith("Scan & repair", StringComparison.Ordinal));
        if (dism is null || sfc is null)
        {
            App.Log("Recommended", new InvalidOperationException("recommended repair jobs not found"));
            return;
        }
        await RepairSession.RunAsync(RecommendedTitle, [dism, sfc]);
    }

    private async Task RunJob(CommandRunner.Job job)
    {
        if (RepairSession.Running || _confirming || DemoData.RefuseChanges()) return;
        if (job.Destructive)
        {
            // Every Run button goes off before the question is asked, so a double click cannot
            // open a second confirmation or start a second job behind the first.
            _confirming = true;
            RenderSession();
            bool go;
            try
            {
                go = await Dialogs.ConfirmAsync(job.Title,
                    $"{job.Explanation}\n\nThis changes system state. Continue?", "Run", destructive: true, XamlRoot);
            }
            finally
            {
                _confirming = false;
                RenderSession();
            }
            if (!go || RepairSession.Running) return;
        }
        await RepairSession.RunAsync(job.Title, [job], job.Title);
    }

    private void Session_Changed(object? sender, EventArgs e) => RenderSession();

    private void Session_OutputChanged(object? sender, EventArgs e) => RenderOutput();

    private void RenderSession()
    {
        bool busy = RepairSession.Running;
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        // The Run button that was just pressed is about to be switched off. Left to itself,
        // focus would jump to the next control that can take it, scrolling the tool list away
        // from the row; Stop is where it belongs while the job runs.
        if (busy && XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is Button focused
            && (focused == RecommendedButton || _runButtons.ContainsValue(focused)))
        {
            StopButton.UpdateLayout();
            StopButton.Focus(FocusState.Programmatic);
        }
        RecommendedButton.IsEnabled = !busy && !_confirming;
        foreach (var (title, button) in _runButtons)
        {
            button.IsEnabled = !busy && !_confirming;
            // The job that is running says so on its own row, so it can be found in the list.
            bool running = busy && title == RepairSession.CurrentJobTitle;
            button.Content = running ? "Running…" : "Run";
            if (_tiles.TryGetValue(title, out var tile))
            {
                tile.Style = PageStyle(running ? "ToolTileRunningStyle" : "ToolTileStyle");
                ((FontIcon)tile.Child).Style = PageStyle(running ? "ToolIconRunningStyle" : "ToolIconStyle");
            }
        }
        foreach (var (title, slot) in _badgeSlots)
        {
            slot.Children.Clear();
            if (RepairSession.LastResults.TryGetValue(title, out var r)) slot.Children.Add(ResultBadge(r));
        }

        // The console's title bar: what runs (and which step of a sequence), its state, the time.
        ConsoleTitle.Text = RepairSession.Title;
        ConsoleSubtitle.Text = busy
            ? RepairSession.CurrentJobTitle is { } step && step != RepairSession.Title ? step : "Running"
            : RepairSession.Current == RepairSession.State.Idle ? "No tool running" : "Last run";
        RenderJump();
        RenderPill(RepairSession.Current);
        RenderElapsed();
        RenderProgress();
        RenderEmpty();
    }

    // ---------------------------------------------------------------- console

    // Line colours on the console's dark surface, in both themes. Each kind also has its own
    // words or marker (✔ ✖ ■, "error"), so colour is never the only signal.
    private static readonly SolidColorBrush LineNormal = new(Color.FromArgb(0xFF, 0xD6, 0xD6, 0xD6));
    private static readonly SolidColorBrush LineHeader = new(Colors.White);
    private static readonly SolidColorBrush LineCommand = new(Color.FromArgb(0xFF, 0x8C, 0xC8, 0xFF));
    private static readonly SolidColorBrush LineSuccess = new(Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F));
    private static readonly SolidColorBrush LineWarning = new(Color.FromArgb(0xFF, 0xF2, 0xC6, 0x61));
    private static readonly SolidColorBrush LineError = new(Color.FromArgb(0xFF, 0xFF, 0x99, 0xA4));
    private static readonly SolidColorBrush LineMuted = new(Color.FromArgb(0xFF, 0x8C, 0x8C, 0x8C));

    private static void ConsoleRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not TextBlock tb || sender.ItemsSourceView is not { } view || args.Index >= view.Count) return;
        if (view.GetAt(args.Index) is not RepairSession.ConsoleLine line) return;
        // An empty line still needs its height, or blank lines between jobs collapse.
        tb.Text = line.Text.Length == 0 ? " " : line.Text;
        tb.Foreground = line.Kind switch
        {
            ConsoleLineKind.Header => LineHeader,
            ConsoleLineKind.Command => LineCommand,
            ConsoleLineKind.Success => LineSuccess,
            ConsoleLineKind.Warning => LineWarning,
            ConsoleLineKind.Error => LineError,
            ConsoleLineKind.Muted => LineMuted,
            _ => LineNormal,
        };
        tb.FontWeight = line.Kind == ConsoleLineKind.Header ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        tb.Margin = line.Kind == ConsoleLineKind.Header && args.Index > 0 ? new Thickness(0, 4, 0, 2) : new Thickness(0);
    }

    /// <summary>Follow new output (auto-scroll). Off once the user scrolls up to read, on again
    /// when they scroll back to the bottom or press Jump to latest.</summary>
    private bool _follow = true;

    /// <summary>Lines that arrived while auto-scroll was paused.</summary>
    private int _unseen;
    private int _lastCount;

    private void ConsoleScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        bool atBottom = ConsoleScroll.VerticalOffset >= ConsoleScroll.ScrollableHeight - 12;
        if (atBottom == _follow) return;
        _follow = atBottom;
        if (_follow) _unseen = 0;
        RenderJump();
    }

    private void RenderOutput()
    {
        int count = RepairSession.Lines.Count;
        if (!_follow && count > _lastCount) _unseen += count - _lastCount;
        if (count == 0) { _follow = true; _unseen = 0; }
        _lastCount = count;

        ConsoleCount.Text = count == 0 ? "" : $"{count:N0} line{Fmt.S(count)}";
        CopyButton.IsEnabled = ClearButton.IsEnabled = count > 0;
        RenderEmpty();
        RenderProgress();
        RenderJump();
        if (_follow) ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        // After the repeater has measured the new lines, or the extent is still the old one.
        ConsoleScroll.UpdateLayout();
        ConsoleScroll.ChangeView(null, ConsoleScroll.ScrollableHeight, null, disableAnimation: true);
    }

    private void RenderJump()
    {
        bool show = !_follow && RepairSession.HasOutput;
        JumpButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        JumpText.Text = _unseen > 0 ? $"{_unseen:N0} new line{Fmt.S(_unseen)}" : "Jump to latest";
        if (show) ConsoleStatus.Text = "Auto-scroll paused · " + RepairSession.Status;
        else ConsoleStatus.Text = RepairSession.Status;
    }

    private void Jump_Click(object sender, RoutedEventArgs e)
    {
        _follow = true;
        _unseen = 0;
        RenderJump();
        ScrollToEnd();
    }

    private void RenderEmpty()
    {
        bool empty = !RepairSession.HasOutput;
        ConsoleEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;
        if (RepairSession.Running)
        {
            ConsoleEmptyTitle.Text = "Waiting for output";
            ConsoleEmptyText.Text = $"{RepairSession.Title} has started. Its output appears here as soon as it prints something.";
        }
        else
        {
            ConsoleEmptyTitle.Text = "Nothing running";
            ConsoleEmptyText.Text = "Pick a tool and press Run. Its output streams here line by line, with errors and warnings highlighted.";
        }
    }

    /// <summary>Indeterminate while a tool runs without saying how far it is, the tool's own
    /// percentage once it does (DISM, SFC, chkdsk), hidden when nothing runs.</summary>
    private void RenderProgress()
    {
        if (!RepairSession.Running)
        {
            RunProgress.IsIndeterminate = false;
            RunProgress.Opacity = 0;
            return;
        }
        RunProgress.Opacity = 1;
        if (RepairSession.Progress is { } p)
        {
            RunProgress.IsIndeterminate = false;
            RunProgress.Value = p;
        }
        else
        {
            RunProgress.IsIndeterminate = true;
        }
        RenderElapsed();
    }

    private void RenderElapsed()
    {
        if (RepairSession.StartedAt is not { } start) { ElapsedText.Text = ""; return; }
        var span = (RepairSession.FinishedAt ?? DateTime.Now) - start;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        string time = span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"mm\:ss");
        ElapsedText.Text = RepairSession.Running && RepairSession.Progress is { } p ? $"{p:0}% · {time}" : time;
    }

    private static readonly Color PillGrey = Color.FromArgb(0xFF, 0xA0, 0xA0, 0xA0);

    private void RenderPill(RepairSession.State state)
    {
        var res = Application.Current.Resources;
        Color running = res.TryGetValue("SystemAccentColorLight2", out var a) && a is Color c ? c : Color.FromArgb(0xFF, 0x60, 0xCD, 0xFF);
        var (label, color) = state switch
        {
            RepairSession.State.Running => ("Running", running),
            RepairSession.State.Succeeded => ("Succeeded", LineSuccess.Color),
            RepairSession.State.Warnings => ("Warnings", LineWarning.Color),
            RepairSession.State.RestartNeeded => ("Restart needed", LineWarning.Color),
            RepairSession.State.Failed => ("Failed", LineError.Color),
            RepairSession.State.Stopped => ("Stopped", PillGrey),
            _ => ("Idle", PillGrey),
        };
        StatusText.Text = label;
        StatusText.Foreground = new SolidColorBrush(color);
        StatusDot.Fill = new SolidColorBrush(color);
        StatusPill.Background = new SolidColorBrush(Color.FromArgb(0x26, color.R, color.G, color.B));
        AutomationProperties.SetName(StatusPill, "Status: " + label);
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!RepairSession.HasOutput || !Services.Clip.SetText(RepairSession.Output)) return;
        // A moment of confirmation on the button itself, then back to the copy icon.
        CopyIcon.Glyph = "\uE73E";
        ToolTipService.SetToolTip(CopyButton, "Copied");
        await Task.Delay(1500);
        CopyIcon.Glyph = "\uE8C8";
        ToolTipService.SetToolTip(CopyButton, "Copy the output");
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => RepairSession.Clear();

    private void Stop_Click(object sender, RoutedEventArgs e) => RepairSession.Stop();
}
