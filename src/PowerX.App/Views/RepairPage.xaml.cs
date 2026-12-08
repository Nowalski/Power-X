using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;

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

    public RepairPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        BuildJobs();
        MemSize.ValueChanged += (_, e) => MemSizeText.Text = $"{(int)e.NewValue} GB";
        long safe = MemoryTest.SafeMaxBytes() / 1024 / 1024 / 1024;
        MemSize.Maximum = Math.Clamp(safe, 1, 32);
        if (MemSize.Value > MemSize.Maximum) MemSize.Value = MemSize.Maximum;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RepairSession.Changed += Session_Changed;
        RepairSession.OutputChanged += Session_OutputChanged;
        RenderSession();
        RenderOutput();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // The repair job carries on without the page (see RepairSession); only the page lets go.
        RepairSession.Changed -= Session_Changed;
        RepairSession.OutputChanged -= Session_OutputChanged;
        // The memory test only reads and writes its own buffer, and holds gigabytes of RAM while
        // it runs, so it does not outlive the page.
        _memCts?.Cancel();
    }

    // ---------------------------------------------------------------- memory test

    private async void MemStart_Click(object sender, RoutedEventArgs e)
    {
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
            return $"x {r.Errors.Count} error{Fmt.S(r.Errors.Count)} found. This RAM, or its overclock, is not stable. First at byte offset 0x{r.Errors[0].ByteOffset:X}."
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

    // ---------------------------------------------------------------- jobs

    /// <summary>The Run button of every job, by job title, to switch them all off while one runs
    /// and to mark the running one.</summary>
    private readonly Dictionary<string, Button> _runButtons = [];

    private static string CategoryGlyph(string category) => category switch
    {
        "Integrity" => "",       // wrench
        "Disk" => "",            // hard drive
        "Network" => "",         // network
        "Windows Update" => "",  // sync
        "Reports" => "",         // report
        _ => "",                 // pulse
    };

    /// <summary>
    /// One card per category, with the category's icon and name as its header and the jobs as
    /// rows split by the shared row divider (the Settings layout). Each job was its own card
    /// before, which made a long, busy column of near-identical boxes.
    /// </summary>
    private void BuildJobs()
    {
        JobList.Children.Clear();
        _runButtons.Clear();
        var res = Application.Current.Resources;
        foreach (var group in CommandRunner.Jobs.GroupBy(j => j.Category))
        {
            var body = new StackPanel { Spacing = 12 };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            header.Children.Add(new FontIcon
            {
                Glyph = CategoryGlyph(group.Key), FontSize = 16, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)res["AccentTextFillColorPrimaryBrush"],
            });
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

                var run = new Button { Content = "Run", VerticalAlignment = VerticalAlignment.Center, MinWidth = 72 };
                run.Click += async (_, _) => await RunJob(job, run);
                _runButtons[job.Title] = run;

                var text = new StackPanel { Spacing = 2 };
                // A Grid, not a horizontal StackPanel: a StackPanel measures the title at infinite
                // width, so in a narrow window the title never wraps and the whole row (description
                // included) is laid out wider than its column and clipped.
                var titleRow = new Grid { ColumnSpacing = 8 };
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                titleRow.Children.Add(new TextBlock { Text = job.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                if (job.Destructive)
                {
                    var chip = Chip("changes system state", (Brush)res["SystemFillColorCautionBrush"]);
                    chip.VerticalAlignment = VerticalAlignment.Top;
                    Grid.SetColumn(chip, 1);
                    titleRow.Children.Add(chip);
                }
                text.Children.Add(titleRow);
                text.Children.Add(new TextBlock { Text = job.Explanation, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)res["TextFillColorSecondaryBrush"] });

                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(text, 0); Grid.SetColumn(run, 1);
                row.Children.Add(text); row.Children.Add(run);
                body.Children.Add(row);
            }

            JobList.Children.Add(new Border { Style = (Style)res["CardStyle"], Child = body });
        }
    }

    /// <summary>A confirmation is open; the Run buttons are off for it.</summary>
    private bool _confirming;

    private async void Recommended_Click(object sender, RoutedEventArgs e)
    {
        if (RepairSession.Running || _confirming) return;
        // Matched by title, so a rename would otherwise throw straight out of an async void
        // handler and take the app down. RepairJobCatalogTests pins both titles.
        var dism = CommandRunner.Jobs.FirstOrDefault(j => j.Title.Contains("RestoreHealth", StringComparison.Ordinal));
        var sfc = CommandRunner.Jobs.FirstOrDefault(j => j.Title.StartsWith("Scan & repair", StringComparison.Ordinal));
        if (dism is null || sfc is null)
        {
            App.Log("Recommended", new InvalidOperationException("recommended repair jobs not found"));
            return;
        }
        await RepairSession.RunAsync("Recommended repair", [dism, sfc]);
    }

    private async Task RunJob(CommandRunner.Job job, Button trigger)
    {
        if (RepairSession.Running || _confirming) return;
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
        RunSpinner.IsActive = busy;
        StopButton.IsEnabled = busy;
        RecommendedButton.IsEnabled = !busy && !_confirming;
        ConsoleTitle.Text = RepairSession.Title;
        ConsoleStatus.Text = RepairSession.Status;
        foreach (var (title, button) in _runButtons)
        {
            button.IsEnabled = !busy && !_confirming;
            // The job that is running says so on its own row, so it can be found in the list.
            button.Content = busy && title == RepairSession.ActiveJobTitle ? "Running…" : "Run";
        }
    }

    private void RenderOutput()
    {
        OutputBox.Text = RepairSession.Output;
        OutputBox.Select(OutputBox.Text.Length, 0);
        ConsoleHint.Visibility = RepairSession.HasOutput ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => RepairSession.Clear();

    private void Stop_Click(object sender, RoutedEventArgs e) => RepairSession.Stop();

    private static Border Chip(string text, Brush fg) => new()
    {
        Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
        CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = fg },
    };
}
