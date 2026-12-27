using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;

namespace PowerX.App.Views;

public sealed partial class ToolsPage : Page
{

    private List<EnvVar> _env = [];
    private string _envFilter = "";

    public ToolsPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        BuildShortcuts();
        BuildLearn();
        _ = InitAsync();
    }

    // Give each card at least 560 effective pixels. Use the actual content width so
    // opening the navigation pane and changing display scaling both reflow the pairs.
    private void CardPair_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var grid = (Grid)sender;
        var second = (Border)grid.Children[1];
        bool wide = e.NewSize.Width >= 2 * 560 + grid.ColumnSpacing;
        if ((Grid.GetColumn(second) == 1) == wide) return;
        Grid.SetColumnSpan((Border)grid.Children[0], wide ? 1 : 2);
        Grid.SetColumnSpan(second, wide ? 1 : 2);
        Grid.SetColumn(second, wide ? 1 : 0);
        Grid.SetRow(second, wide ? 0 : 1);
        second.Margin = wide ? new Thickness(0) : new Thickness(0, 16, 0, 0);
    }

    private async Task InitAsync()
    {
        // Each block is independent — one failing must not blank the rest of the page.
        Guard("Windows Update status", RefreshWu);
        Guard("System Restore status", RefreshRestore);
        Guard("environment variables", LoadEnv);
        Guard("pending restart", RefreshRebootState);

        // Three powercfg runs and an event-log query, a few seconds in all: started now and
        // left to finish on its own, so it never holds up the cards below.
        _ = RefreshSleepAsync();

        // process spawn + WMI — off the UI thread so navigating to Tools stays snappy
        try { await RefreshPowerAsync(); }
        catch (Exception ex)
        {
            App.Log("Tools.Power", ex);
            PowerCurrent.Text = "The power plans could not be read: " + ex.Message;
        }
        try { await BuildDisksAsync(); }
        catch (Exception ex)
        {
            App.Log("Tools.Disks", ex);
            DiskList.Children.Clear();
            DiskList.Children.Add(MutedLine("The disks could not be read: " + ex.Message));
        }
        try { await RefreshBatteryAsync(); } catch (Exception ex) { App.Log("Tools.Battery", ex); }
    }

    // ---------------------------------------------------------------- pending restart

    private void RefreshRebootState()
    {
        var status = Services.DemoData.Active ? Services.DemoData.PendingReboot() : PendingReboot.Check();
        Design.Show(RebootBar, status.Pending);
        RebootBar.Message = status.Reasons.Count > 1
            ? string.Join("\n", status.Reasons.Select(r => "\u2022  " + r))
            : string.Join("\n", status.Reasons);
    }

    private void RebootRecheck_Click(object sender, RoutedEventArgs e) => Guard("pending restart", RefreshRebootState);

    private async void RestartNow_Click(object sender, RoutedEventArgs e)
    {
        var confirm = new ContentDialog
        {
            Title = "Restart now?",
            Content = "Windows will close your open apps and restart. Save your work first.",
            PrimaryButtonText = "Restart", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
        };
        if (await Dialogs.ShowAsync(confirm) != ContentDialogResult.Primary || await DemoRefused()) return;
        try
        {
            // By full path, so Windows never searches PowerX's folder or the current directory first.
            Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 5 /d p:0:0")
            { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex)
        {
            App.Log("Tools.Restart", ex);
            await Info("Windows did not restart", ex.Message);
        }
    }

    /// <summary>In demo mode the page shows sample data, and nothing may change the real PC.</summary>
    private async Task<bool> DemoRefused()
    {
        if (!DemoData.Active) return false;
        await Info("Demo mode", "PowerX is showing sample data, so nothing is changed on this PC.");
        return true;
    }

    // ---------------------------------------------------------------- battery

    private async Task RefreshBatteryAsync()
    {
        var info = Services.DemoData.Active ? Services.DemoData.Battery() : await BatteryHealth.ReadAsync();
        if (!info.HasBattery) { BatteryCard.Visibility = Visibility.Collapsed; return; }
        BatteryCard.Visibility = Visibility.Visible;

        string charge = info.OnAcPower
            ? (info.Charging ? $"{info.ChargePercent}%, charging" : $"{info.ChargePercent}%, plugged in")
            : $"{info.ChargePercent}% on battery"
              + (info.EstimatedRuntime is { } rt ? $", about {Fmt.Duration(rt)} left" : "");

        // A new battery (nothing lost) is still "good"; the charge is said once, below.
        BatteryHeadline.Text = info.Health == "unknown" ? "Battery health: unknown"
            : info.WearPercent > 0 ? $"Battery health: {info.Health}, {info.WearPercent}% of original capacity lost"
            : "Battery health: good, no capacity lost";

        var parts = new List<string> { charge };
        if (info.DesignCapacityMwh > 0)
            parts.Add($"full charge holds {info.FullChargeCapacityMwh:N0} mWh of the original {info.DesignCapacityMwh:N0} mWh");
        if (info.CycleCount > 0) parts.Add($"{info.CycleCount} charge cycle{Fmt.S(info.CycleCount)}");
        if (info.FullChargeRuntime is { } fr) parts.Add($"about {Fmt.Duration(fr)} of active use on a full charge");
        if (info.Error is not null) parts.Add(info.Error);
        BatteryDetail.Text = string.Join(" \u00B7 ", parts);
    }

    private async void BatteryRefresh_Click(object sender, RoutedEventArgs e)
    {
        // powercfg takes a few seconds: off meanwhile, so a click is seen to do something and a
        // second one does not start another read.
        BatteryRefresh.IsEnabled = false;
        try { await RefreshBatteryAsync(); }
        catch (Exception ex) { App.Log("Tools.Battery", ex); }
        finally { BatteryRefresh.IsEnabled = true; }
    }

    private async void BatteryReport_Click(object sender, RoutedEventArgs e)
    {
        if (DemoData.RefuseChanges()) return;
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        try
        {
            // A fresh admin-only folder (the user can read it) rather than Documents: Documents
            // can be redirected anywhere through HKCU User Shell Folders, and powercfg runs
            // elevated here, so a fixed name there could be steered onto a system file.
            string? reportDir = PowerX.Core.Diagnostics.DataFolder.NewReportFolder();
            if (reportDir is null)
            {
                await Info("Could not create the battery report",
                    $"PowerX could not prepare a protected folder for it under {PowerX.Core.Diagnostics.DataFolder.ReportsRoot}.");
                return;
            }
            string outPath = System.IO.Path.Combine(reportDir, "PowerX-battery-report.html");
            var startedAtUtc = DateTime.UtcNow;
            int exitCode = -1;
            using (var p = Process.Start(new ProcessStartInfo(
                System.IO.Path.Combine(Environment.SystemDirectory, "powercfg.exe"), $"/batteryreport /output \"{outPath}\"")
            { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (p is not null) { await p.WaitForExitAsync(); exitCode = p.ExitCode; }
            }

            // powercfg exits 0 even when it wrote nothing, and the report from an earlier run is
            // still at the same path, so only a file written by this run counts.
            if (!CommandRunner.IsFresh(outPath, startedAtUtc))
            {
                await Info("No battery report was written",
                    $"powercfg did not write a new report to {outPath}"
                    + (exitCode is not (0 or -1) ? $" (exit code {exitCode})" : "")
                    + ", so there is nothing to open.");
                return;
            }

            // Opened with the user's normal rights, not PowerX's: the browser must not run elevated.
            var opened = ShellLauncher.Open(outPath);
            if (!opened.Success)
                await Info("Could not open the battery report", $"The report was saved to {outPath}.\n\n{opened.Message}");
        }
        catch (Exception ex)
        {
            App.Log("Tools.BatteryReport", ex);
            await Info("Could not create the battery report", ex.Message);
        }
        finally
        {
            if (button is not null) button.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- sleep and wake

    private const int SleepDays = 7;
    private int _sleepGen;

    private void SleepRefresh_Click(object sender, RoutedEventArgs e) => _ = RefreshSleepAsync();

    /// <summary>
    /// What keeps the PC awake, what may wake it and what did, read off the UI thread. A newer
    /// refresh supersedes an older one still running (its result is dropped), and the button is
    /// off while a read runs so a double click does not start two.
    /// </summary>
    private async Task RefreshSleepAsync()
    {
        int gen = ++_sleepGen;
        SleepRefresh.IsEnabled = false;
        SleepStatus.Text = "Reading power requests, wake timers and the wake history…";
        SleepSections.Children.Clear();
        SleepWakeReport report;
        try
        {
            report = Services.DemoData.Active
                ? Services.DemoData.SleepWake()
                : await Task.Run(() => SleepWake.Collect(SleepDays));
        }
        catch (Exception ex)
        {
            App.Log("Tools.SleepWake", ex);
            if (gen != _sleepGen) return;
            SleepRefresh.IsEnabled = true;
            SleepStatus.Text = "PowerX could not read the sleep and wake information. Press Refresh to try again.";
            SleepSections.Children.Add(new Expander
            {
                Header = "View technical details",
                Content = new TextBlock { Text = ex.ToString(), FontSize = 11, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
            return;
        }
        if (gen != _sleepGen) return;
        SleepRefresh.IsEnabled = true;
        RenderSleep(report);
    }

    private void RenderSleep(SleepWakeReport report)
    {
        var blockers = report.SleepBlockers.ToList();
        SleepStatus.Text = report.Summary(SleepDays);

        SleepSections.Children.Clear();

        // Keeping the PC awake now
        var now = SleepSection("Keeping the PC awake now");
        if (!report.RequestsRead)
            now.Children.Add(MutedLine(PrivilegeCheck.IsElevated()
                ? "Windows did not list the active power requests (powercfg /requests failed)."
                : "Windows only lists the active power requests to an app running as administrator. Restart PowerX as administrator to see them."));
        else if (blockers.Count == 0)
            now.Children.Add(MutedLine("Nothing is keeping this PC awake. Windows is free to sleep when it is idle."));
        foreach (var r in blockers)
            now.Children.Add(SleepRow(r.DisplayName, CategoryText(r.Category) + (r.Reason is { } why ? $" · {why}" : ""), r.Requester));

        // Wake timers
        var timers = SleepSection("Wake timers");
        if (!report.TimersRead)
            timers.Children.Add(MutedLine("Windows did not list the wake timers."));
        else if (report.WakeTimers.Count == 0)
            timers.Children.Add(MutedLine("Windows reported no active wake timers."));
        foreach (var t in report.WakeTimers)
            timers.Children.Add(SleepRow(
                t.TaskPath is { } task ? $"Scheduled task {task}" : t.DisplayName,
                t.Expires ?? (t.TaskPath is null ? "" : t.DisplayName),
                t.Reason ?? t.Requester));

        // Devices allowed to wake the PC
        var devices = SleepSection("Devices allowed to wake the PC");
        if (!report.DevicesRead)
            devices.Children.Add(MutedLine("Windows did not list the devices that may wake this PC."));
        else if (report.WakeArmedDevices.Count == 0)
            devices.Children.Add(MutedLine("No device may wake this PC."));
        foreach (var d in report.WakeArmedDevices)
            devices.Children.Add(SleepRow(d, null, d));

        // Recent wakes
        var wakes = SleepSection($"Recent wakes (last {SleepDays} days)");
        if (!report.WakesRead)
            wakes.Children.Add(MutedLine("The wake history could not be read."));
        else if (report.RecentWakes.Count == 0)
            wakes.Children.Add(MutedLine($"No wake events were recorded in the last {SleepDays} days."));
        foreach (var w in report.RecentWakes)
        {
            string source = w.TaskPath is { } task ? $"Scheduled task {task}" : w.Source ?? "Source not recorded by Windows";
            string when = $"{w.WokeAt.LocalDateTime:g}" + (w.Asleep is { } asleep ? $" · after {Fmt.Duration(asleep)} asleep" : "");
            wakes.Children.Add(SleepRow(source, when, w.Source ?? source));
        }

        // Why a part came back empty. The administrator note is already said in its own section.
        foreach (var n in report.Notes)
        {
            if (!report.RequestsRead && n.Contains("/requests", StringComparison.Ordinal)) continue;
            SleepSections.Children.Add(MutedLine(n));
        }
    }

    private static string CategoryText(string category) => category switch
    {
        "DISPLAY" => "keeps the screen on",
        "SYSTEM" => "keeps the PC awake",
        "AWAYMODE" => "away mode (awake with the screen off)",
        "EXECUTION" => "keeps a program running",
        _ => category.ToLowerInvariant(),
    };

    /// <summary>A titled group in the card: the title in the secondary colour, its rows below.</summary>
    private StackPanel SleepSection(string title)
    {
        var rows = new StackPanel { Spacing = 4 };
        SleepSections.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock
                {
                    Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
                },
                rows,
            },
        });
        return rows;
    }

    private static TextBlock MutedLine(string text) =>
        new() { Text = text, Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap };

    /// <summary>One line: a name that trims at narrow widths, a muted detail under it, and the
    /// full text (a device path, a timer's reason) on hover.</summary>
    private static StackPanel SleepRow(string name, string? detail, string tip)
    {
        var title = new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        ToolTipService.SetToolTip(title, tip);
        var row = new StackPanel { Spacing = 0, Children = { title } };
        if (!string.IsNullOrEmpty(detail))
            row.Children.Add(new TextBlock { Text = detail, Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap });
        return row;
    }

    private static void Guard(string what, Action step)
    {
        try { step(); }
        catch (Exception ex) { App.Log($"Tools.{what}", ex); }
    }

    // ---------------------------------------------------------------- windows update

    private void RefreshWu()
    {
        WindowsUpdateStatus st;
        try { st = DemoData.Active ? DemoData.WindowsUpdate() : WindowsUpdateControl.Status(); }
        catch (Exception)
        {
            // Or the card says "Applying..." for good after a change whose result cannot be read.
            WuState.Content = null;
            WuStatus.Text = "The state of Windows Update could not be read.";
            throw;
        }
        (string chip, ChipTone tone, WuStatus.Text) = st.State switch
        {
            WindowsUpdateState.Disabled => ("disabled", ChipTone.Bad, "This PC is not receiving updates."),
            WindowsUpdateState.Paused => ("paused", ChipTone.Caution, $"Updates start again on {st.PausedUntil?.LocalDateTime:d}."),
            _ => ("active", ChipTone.Good, "Updates install normally."),
        };
        WuState.Content = Design.Chip(chip, tone);
        WuDisableButton.IsEnabled = st.State != WindowsUpdateState.Disabled;
        // The way back is the main action only while there is something to go back from.
        WuRestoreButton.Style = (Style)AppResources.Get(
            st.State == WindowsUpdateState.Normal ? "DefaultButtonStyle" : "AccentButtonStyle");
        // A start type Windows applies only at the next boot, or a disabled service still running.
        if (st.RestartNeeded) WuStatus.Text += " " + WindowsUpdateControl.RestartNeededText;
    }

    /// <summary>A Windows Update change (or its confirmation) is under way.</summary>
    private bool _wuBusy;

    /// <summary>
    /// Every Windows Update button off while one change runs, and back on (with the status
    /// re-read) afterwards. A double click on Restore used to run it twice, and the second run
    /// applied Windows' defaults over the settings the first had just put back. They are
    /// switched off before any confirmation is shown, so a double click cannot open two either.
    /// </summary>
    private void SetWuBusy(bool busy)
    {
        _wuBusy = busy;
        if (WuDisableButton.Parent is Panel row)
            foreach (var b in row.Children.OfType<Button>()) b.IsEnabled = !busy;
        if (busy) WuStatus.Text = "Applying…";
        else Guard("windows update", RefreshWu);   // also switches Disable off again when it is disabled already
    }

    private async void WuPause_Click(object sender, RoutedEventArgs e)
    {
        if (_wuBusy || sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out int days)) return;
        if (await DemoRefused()) return;
        SetWuBusy(true);
        try
        {
            var r = await Task.Run(() => WindowsUpdateControl.Pause(days));
            if (!r.Success) await Dialogs.InfoAsync("Pause failed", r.Message, XamlRoot);
        }
        finally { SetWuBusy(false); }
    }

    private async void WuDisable_Click(object sender, RoutedEventArgs e)
    {
        if (_wuBusy || await DemoRefused()) return;
        SetWuBusy(true);
        try
        {
            if (!await Dialogs.ConfirmAsync("Disable Windows Update completely?",
                    "The update services are stopped now, and the machine will not download security and quality updates until you choose Restore. " +
                    "This is a security trade-off. Continue?", "Disable", destructive: true, XamlRoot)) return;
            var (r, restart) = await Task.Run(() => (WindowsUpdateControl.Disable(), WindowsUpdateControl.Status().RestartNeeded));
            if (!r.Success) await Dialogs.InfoAsync("Could not disable Windows Update", r.Message, XamlRoot);
            else await Dialogs.InfoAsync("Windows Update disabled", WindowsUpdateControl.DisabledText(restart, r.Message), XamlRoot);
        }
        finally { SetWuBusy(false); }
    }

    private async void WuRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_wuBusy || await DemoRefused()) return;
        SetWuBusy(true);
        try
        {
            if (!await Dialogs.ConfirmAsync("Restore Windows Update?",
                    "Puts the update services, scheduled tasks and policies back as they were before PowerX disabled them "
                    + "(or to Windows' defaults, if they were turned off some other way), and ends any pause.",
                    "Restore", destructive: false, XamlRoot)) return;
            var (r, restart) = await Task.Run(() => (WindowsUpdateControl.Restore(), WindowsUpdateControl.Status().RestartNeeded));
            if (!r.Success) await Dialogs.InfoAsync("Restore failed", r.Message, XamlRoot);
            else await Dialogs.InfoAsync("Windows Update restored", WindowsUpdateControl.RestoredText(restart, r.Message), XamlRoot);
        }
        finally { SetWuBusy(false); }
    }

    // ---------------------------------------------------------------- system restore

    private void RefreshRestore()
    {
        bool on = DemoData.Active || SystemRestore.IsEnabled();
        RestoreStatus.Text = on
            ? "System Protection is on for this PC."
            : "System Protection appears to be off. Creating a point will try to turn it on.";
    }

    private async void CreateRp_Click(object sender, RoutedEventArgs e)
    {
        if (await DemoRefused()) return;
        CreateRpButton.IsEnabled = false;
        try
        {
            var r = await Task.Run(() => SystemRestore.Create($"PowerX manual point {DateTime.Now:g}"));
            // Creating a point can take a minute and the user may be on another page by now,
            // which Dialogs copes with.
            await Dialogs.InfoAsync(r.Success ? "Restore point created" : "Could not create a restore point",
                (r.Success ? $"{r.Message} You can roll back to it from Windows' System Restore if needed." : r.Message)?.Trim(), XamlRoot);
        }
        finally
        {
            CreateRpButton.IsEnabled = true;
            Guard("restore", RefreshRestore);
        }
    }

    private async void ListRp_Click(object sender, RoutedEventArgs e)
    {
        // Off while the list is read (WMI, up to a few seconds): a second click queued a second dialog.
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        IReadOnlyList<RestorePoint> points;
        try { points = DemoData.Active ? DemoData.RestorePoints() : await Task.Run(() => SystemRestore.List()); }
        catch (Exception ex)
        {
            App.Log("Tools.RestorePoints", ex);
            await Info("Could not read the restore points", ex.Message);
            return;
        }
        finally { if (button is not null) button.IsEnabled = true; }
        var panel = new StackPanel { Spacing = 6, Width = 460 };
        if (points.Count == 0)
            panel.Children.Add(new TextBlock { Text = "No restore points found.", Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") });
        foreach (var p in points.Take(30))
            panel.Children.Add(new TextBlock
            {
                Text = $"{p.Created.LocalDateTime:g} · {p.Type}\n{p.Description}",
                FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
            });

        if (points.Count > 30)
            panel.Children.Add(MutedLine($"and {points.Count - 30} older. System Restore lists them all."));

        var choice = await Dialogs.ShowAsync(new ContentDialog
        {
            Title = "Restore points",
            Content = new ScrollViewer { Content = panel, MaxHeight = 380 },
            PrimaryButtonText = "Open System Restore",
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        });
        if (choice == ContentDialogResult.Primary) await OpenRestoreUi();
    }

    private async void OpenRp_Click(object sender, RoutedEventArgs e) => await OpenRestoreUi();

    private async Task OpenRestoreUi()
    {
        if (DemoData.RefuseChanges()) return;
        var r = SystemRestore.OpenRestoreUi();
        if (!r.Success) await Info("Could not open System Restore", r.Message);
    }

    // ---------------------------------------------------------------- environment variables

    private static IReadOnlyList<EnvVar> ReadEnv() =>
        DemoData.Active ? DemoData.EnvironmentVariables() : EnvironmentVariables.All();

    private static Core.Processes.ActionResult WriteEnv(string name, string? value, bool machine)
    {
        if (!DemoData.Active) return EnvironmentVariables.Set(name, value, machine);
        DemoData.SetEnvironmentVariable(name, value, machine);
        return Core.Processes.ActionResult.Ok;
    }

    private void LoadEnv()
    {
        _env = ReadEnv().ToList();
        EnvSummary.Text = $"{_env.Count(v => !v.Machine)} user · {_env.Count(v => v.Machine)} machine";
        RenderEnv();
    }

    private void EnvFilter_Changed(object sender, TextChangedEventArgs e)
    {
        _envFilter = EnvFilter.Text.Trim();
        RenderEnv();
    }

    /// <summary>The Edit link of each variable shown.</summary>
    private readonly Dictionary<(string Name, bool Machine), HyperlinkButton> _envEdits = [];

    private void RenderEnv()
    {
        var shown = _env.Where(v => _envFilter.Length == 0
            || v.Name.Contains(_envFilter, StringComparison.OrdinalIgnoreCase)
            || v.Value.Contains(_envFilter, StringComparison.OrdinalIgnoreCase));

        var items = new List<UIElement>();
        _envEdits.Clear();
        // No cap: a machine has a few dozen to a couple of hundred variables, few enough to build
        // them all, and the 200 it used to stop at hid the rest without a word.
        foreach (var v in shown)
        {
            var edit = new HyperlinkButton { Content = "Edit", Padding = new Thickness(4, 0, 4, 0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edit, $"Edit {v.Name}");
            edit.Click += async (_, _) => await EditEnv(v);
            _envEdits[(v.Name, v.Machine)] = edit;
            var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 280 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var scope = new TextBlock { Text = v.Machine ? "Machine" : "User", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") };
            var name = new TextBlock { Text = v.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var val = new TextBlock { Text = v.Value, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"), FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace") };
            // PATH and friends run far past the column: the whole value on hover.
            ToolTipService.SetToolTip(val, v.Value);
            ToolTipService.SetToolTip(name, v.Name);
            Grid.SetColumn(name, 1); Grid.SetColumn(val, 2); Grid.SetColumn(edit, 3);
            grid.Children.Add(scope); grid.Children.Add(name); grid.Children.Add(val); grid.Children.Add(edit);
            items.Add(grid);
        }
        if (items.Count == 0)
            items.Add(MutedLine(Fmt.NoMatch("variables", _envFilter, _env.Count)));
        EnvList.ItemsSource = items;
    }

    private async void EnvAdd_Click(object sender, RoutedEventArgs e) => await EditEnv(null);

    private async Task EditEnv(EnvVar? existing)
    {
        // Read again: an installer may have added to Path since the list was drawn, and saving
        // the old text would take that entry out again.
        if (existing is not null)
            existing = EnvironmentVariables.Find(ReadEnv(), existing.Name, existing.Machine) ?? existing;
        var name = new TextBox { Header = "Name", Text = existing?.Name ?? "", IsEnabled = existing is null };
        bool list = existing is not null && EnvironmentVariables.IsListVariable(existing.Name, existing.Value);
        var value = new TextBox
        {
            Header = list ? "Value (one entry per line)" : "Value",
            Text = existing is null ? "" : EnvironmentVariables.ToEditorText(existing.Name, existing.Value),
            AcceptsReturn = true, TextWrapping = list ? TextWrapping.NoWrap : TextWrapping.Wrap,
            Height = list ? 220 : 90,
        };
        if (list) value.FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace");
        ScrollViewer.SetHorizontalScrollBarVisibility(value, ScrollBarVisibility.Auto);
        var scope = new ComboBox { Header = "Scope", Items = { "User", "Machine (all users)" }, SelectedIndex = existing?.Machine == true ? 1 : 0, IsEnabled = existing is null };
        var panel = new StackPanel { Spacing = 10, Width = 460, Children = { name, value, scope } };

        var dialog = new ContentDialog
        {
            Title = existing is null ? "New environment variable" : $"Edit {existing.Name}",
            Content = panel,
            PrimaryButtonText = "Save",
            SecondaryButtonText = existing is null ? "" : "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            IsPrimaryButtonEnabled = existing is not null,
        };
        // Saving without a name only failed after the dialog, and the typed value, were gone.
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;

        var result = await Dialogs.ShowAsync(dialog);
        bool machine = existing?.Machine ?? scope.SelectedIndex == 1;

        if (result == ContentDialogResult.Primary)
        {
            string text = EnvironmentVariables.FromEditorText(value.Text);
            // "Add variable" with a name already in use replaced its value without a word (adding
            // "path" lost the whole Path), and there is no undo.
            if (existing is null && EnvironmentVariables.Find(ReadEnv(), name.Text, machine) is { } taken
                && !await Confirm($"Replace {taken.Name}?",
                    "A variable with this name already exists. Saving replaces its whole value, and there is no undo. "
                    + "To add to it, cancel and press Edit on its row.", "Replace"))
                return;
            string newName = name.Text;
            var r = await Task.Run(() => WriteEnv(newName, text, machine));
            if (!r.Success) await Info("Could not save", r.Message);
        }
        else if (result == ContentDialogResult.Secondary && existing is not null)
        {
            // Delete takes effect at once and there is no undo, and losing Path breaks a lot,
            // so it gets its own confirmation.
            bool sure = await Confirm($"Delete {existing.Name}?",
                (machine ? "This removes the variable for every user on this PC. " : "This removes the variable for your account. ") +
                "Programs started afterwards no longer see it, and there is no undo.", "Delete");
            if (!sure) return;
            var r = await Task.Run(() => WriteEnv(existing.Name, null, machine));
            if (!r.Success) await Info("Could not delete", r.Message);
        }
        else return;

        Guard("environment variables", LoadEnv);
        // The rows were built again, and the link that had the keyboard focus is gone.
        if (existing is not null && IsLoaded)
            FocusReturn.To(_envEdits.TryGetValue((existing.Name, existing.Machine), out var again) ? again : EnvFilter);
    }

    // ---------------------------------------------------------------- shortcuts

    private void BuildShortcuts()
    {
        void Add(Panel row, string label, Action act)
        {
            var b = new Button { Content = label };
            b.Click += (_, _) => { if (DemoData.RefuseChanges()) return; try { act(); } catch (Exception ex) { App.Log("shortcut", ex); _ = Info("Could not open this", ex.Message); } };
            row.Children.Add(b);
        }

        // Settings pages, Windows Security and the user's own folders, with normal rights.
        void Open(string target)
        {
            var r = ShellLauncher.Open(target);
            if (!r.Success) _ = Info("Could not open this", r.Message);
        }

        Add(ShortcutRow1, "Hosts file", () => SystemTools.Run("notepad.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts")));
        // The shell namespace itself, so nothing is created on disk. The old way made a
        // "GodMode.{...}" folder in %TEMP% on every click.
        Add(ShortcutRow1, "God Mode", () => SystemTools.Run("explorer.exe", "shell:::{ED7BA470-8E54-465E-825C-99712043E01C}"));
        Add(ShortcutRow1, "Startup folder", () => Open(Environment.GetFolderPath(Environment.SpecialFolder.Startup)));
        Add(ShortcutRow1, "Temp folder", () => Open(Path.GetTempPath()));
        Add(ShortcutRow1, "SoftwareDistribution", () => SystemTools.Run("explorer.exe", Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download")));
        Add(ShortcutRow1, "Fonts", () => SystemTools.Run("explorer.exe", "shell:fonts"));

        Add(ShortcutRow2, "Event Viewer", () => SystemTools.OpenConsole("eventvwr.msc"));
        Add(ShortcutRow2, "Reliability Monitor", () => SystemTools.Run("perfmon.exe", "/rel"));
        Add(ShortcutRow2, "Resource Monitor", () => SystemTools.Run("resmon.exe"));
        Add(ShortcutRow2, "Performance Monitor", () => SystemTools.Run("perfmon.exe"));
        Add(ShortcutRow2, "DirectX Diagnostics", () => SystemTools.Run("dxdiag.exe"));
        Add(ShortcutRow2, "System Info", () => SystemTools.Run("msinfo32.exe"));
        Add(ShortcutRow2, "Memory Diagnostic", () => SystemTools.Run("MdSched.exe"));

        Add(ShortcutRow3, "Device Manager", () => SystemTools.OpenConsole("devmgmt.msc"));
        Add(ShortcutRow3, "Services", () => SystemTools.OpenConsole("services.msc"));
        Add(ShortcutRow3, "Task Scheduler", () => SystemTools.OpenConsole("taskschd.msc"));
        Add(ShortcutRow3, "Disk Management", () => SystemTools.OpenConsole("diskmgmt.msc"));
        // Home editions have neither the Group Policy editor nor the Local Users and Groups
        // snap-in; there the buttons only opened an "MMC could not create the snap-in" error.
        bool home = IsHomeEdition();
        if (!home) Add(ShortcutRow3, "Group Policy", () => SystemTools.OpenConsole("gpedit.msc"));
        Add(ShortcutRow3, "Registry Editor", () => SystemTools.Run("regedit.exe"));
        if (!home) Add(ShortcutRow3, "Local Users & Groups", () => SystemTools.OpenConsole("lusrmgr.msc"));
        Add(ShortcutRow3, "Programs & Features", () => SystemTools.Run("control.exe", "appwiz.cpl"));
        Add(ShortcutRow3, "Optional Features", () => SystemTools.Run("optionalfeatures.exe"));
        Add(ShortcutRow3, "Advanced system properties", () => SystemTools.Run("SystemPropertiesAdvanced.exe"));

        Add(ShortcutRow4, "Windows Update", () => Open("ms-settings:windowsupdate"));
        Add(ShortcutRow4, "Startup apps", () => Open("ms-settings:startupapps"));
        Add(ShortcutRow4, "Storage Sense", () => Open("ms-settings:storagesense"));
        Add(ShortcutRow4, "Privacy dashboard", () => Open("ms-settings:privacy"));
        Add(ShortcutRow4, "Graphics settings", () => Open("ms-settings:display-advancedgraphics"));
        Add(ShortcutRow4, "For developers", () => Open("ms-settings:developers"));
        Add(ShortcutRow4, "Windows Security", () => Open("windowsdefender:"));
    }

    /// <summary>Windows Home (Core, Core N, Core Single Language, Core Country Specific), read
    /// from EditionID, which is what Windows itself keys these features on.</summary>
    private static bool IsHomeEdition()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("EditionID") is string edition
                && edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    private void BuildLearn()
    {
        (string Title, string Body)[] notes =
        [
            ("\"Gamer tweaks\" rarely help",
             "Disabling services, forcing power plans and registry \"FPS boosts\" shared on forums almost never produce a measurable, repeatable frame-rate gain on a healthy modern PC. The reliable wins are: fewer startup and background apps, current GPU drivers, adequate free disk space and RAM, and per-game graphics settings. PowerX only ships tweaks with a stated rationale."),
            ("Telemetry vs. security updates",
             "You can reduce diagnostic data (Settings > Privacy) and remove advertising IDs without touching security. Turning off Windows Update, Defender, SmartScreen or the firewall is a different category. It removes protection, not spying. PowerX labels those as security trade-offs and never puts them in a default profile."),
            ("Debloat safely",
             "Removing a Store app is reversible: reinstall it from the Store or winget. Removing shell components, capabilities or Features on Demand can break Windows in ways that need an in-place repair install. PowerX's debloat list is Store and consumer apps only and never pre-selects anything."),
            ("Restore points are not backups",
             "System Restore snapshots system files and the registry, not your documents. Keep a real file backup (File History, an external drive, or cloud sync) as well. Create a restore point before driver updates or a batch of tweaks."),
            ("Page file / virtual memory",
             "Leave it on system managed. A fixed size or a disabled page file can cause crashes when RAM fills, and gives no speed benefit on SSDs. More physical RAM is the real fix for heavy multitasking."),
            ("SSD optimization",
             "Modern Windows already sends TRIM to SSDs and does not defragment them. Third-party SSD optimizers that disable prefetch, superfetch or the page file can make things slower. The one useful habit is keeping 10 to 15% of the drive free."),
        ];

        foreach (var (title, body) in notes)
        {
            var sp = new StackPanel { Spacing = 2 };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            sp.Children.Add(new TextBlock
            {
                Text = body, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            });
            LearnList.Children.Add(sp);
        }
    }

    // ---------------------------------------------------------------- power

    private async Task RefreshPowerAsync()
    {
        var plans = DemoData.Active ? DemoData.PowerPlans() : await Task.Run(PowerPlans.List);
        var active = plans.FirstOrDefault(p => p.Active);
        ShowOtherPlans(PowerPlans.Others(plans));
        PowerCurrent.Text = active is null
            ? "Windows did not say which power plan is active."
            : $"Current plan: {active.Name}";
        // The plan in use looks chosen. A plan of the PC maker's or the user's own matches none
        // of the four; the line above still names it.
        BalancedPlan.IsChecked = active?.Id == PowerPlans.Balanced;
        HighPerfPlan.IsChecked = active?.Id == PowerPlans.HighPerformance;
        SaverPlan.IsChecked = active?.Id == PowerPlans.PowerSaver;
        UltimatePlan.IsChecked = active is not null
            && (active.Id == PowerPlans.PowerXUltimatePerformance || active.Id == PowerPlans.UltimatePerformanceTemplate
                || active.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A button for each plan beyond the four: the PC maker's or the user's own.</summary>
    private void ShowOtherPlans(IReadOnlyList<PowerPlan> others)
    {
        var shown = PlanRow.Children.OfType<ToggleButton>().Where(b => b.Tag is Guid).ToList();
        // Rebuilt only when the set changes, so the button just pressed keeps the keyboard focus.
        if (!shown.Select(b => (Guid)b.Tag).SequenceEqual(others.Select(p => p.Id)))
        {
            foreach (var b in shown) PlanRow.Children.Remove(b);
            foreach (var plan in others)
            {
                var id = plan.Id;
                var button = new ToggleButton { Content = plan.Name, Tag = id, AllowFocusWhenDisabled = true };
                button.Click += async (_, _) => await ChangePlan(() => (null, id));
                PlanRow.Children.Add(button);
            }
        }
        foreach (var b in PlanRow.Children.OfType<ToggleButton>())
            if (b.Tag is Guid id) b.IsChecked = others.Any(p => p.Id == id && p.Active);
    }

    private async void Balanced_Click(object s, RoutedEventArgs e) => await ChangePlan(() => (null, PowerPlans.Balanced));
    private async void HighPerf_Click(object s, RoutedEventArgs e) => await ChangePlan(() => (null, PowerPlans.HighPerformance));
    private async void Saver_Click(object s, RoutedEventArgs e) => await ChangePlan(() => (null, PowerPlans.PowerSaver));

    private async void Ultimate_Click(object s, RoutedEventArgs e) => await ChangePlan(() =>
    {
        var (result, id) = PowerPlans.EnsureUltimatePerformance();
        return (id is null ? result.Message ?? "Could not create the plan." : null, id ?? Guid.Empty);
    });

    /// <summary>
    /// Switch to the plan <paramref name="find"/> names (or report its error). The four buttons
    /// are off while it runs: two quick clicks ran two powercfg calls whose order decided the
    /// plan, and a second click on Ultimate tried to create the same plan twice. Whatever
    /// happened, the buttons end up showing the plan Windows says is active, not the one clicked.
    /// </summary>
    private async Task ChangePlan(Func<(string? Error, Guid Id)> find)
    {
        if (await DemoRefused())
        {
            await RefreshPowerAsync();   // the pressed button does not stay pressed
            return;
        }
        foreach (var b in PlanRow.Children.OfType<Control>()) b.IsEnabled = false;
        string? error;
        try
        {
            error = await Task.Run(() =>
            {
                var (problem, id) = find();
                if (problem is not null) return problem;
                var r = PowerPlans.Activate(id);
                return r.Success ? null : r.Message ?? "Windows did not switch to that plan.";
            });
            await RefreshPowerAsync();
        }
        catch (Exception ex)
        {
            App.Log("Tools.PowerPlan", ex);
            error = ex.Message;
        }
        finally
        {
            foreach (var b in PlanRow.Children.OfType<Control>()) b.IsEnabled = true;
        }
        if (error is not null) await Info("The power plan was not changed", error);
    }

    // ---------------------------------------------------------------- disks

    private async Task BuildDisksAsync()
    {
        DiskList.Children.Add(new TextBlock { Text = "Reading disks…", Style = (Style)AppResources.Get("MutedStyle") });
        var (volumes, disks) = DemoData.Active
            ? (DemoData.Volumes(), DemoData.PhysicalDisks())
            : await Task.Run(() => (StorageInfo.Volumes(), StorageInfo.PhysicalDisks()));
        DiskList.Children.Clear();

        foreach (var d in disks)
        {
            // ShrinkRow: a long model name trims and the health label stays visible.
            var head = new Controls.ShrinkRow { Spacing = 8 };
            var diskName = new TextBlock
            {
                Text = d.Name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Controls.ShrinkRow.SetShrinkOrder(diskName, 1);
            Controls.ShrinkRow.SetShrinkMin(diskName, 80);
            ToolTipService.SetToolTip(diskName, d.Name);
            head.Children.Add(diskName);
            head.Children.Add(Design.Chip(d.Health == "Unknown" ? "health unknown" : d.Health.ToLowerInvariant(), d.Health switch
            {
                "Healthy" => ChipTone.Good,
                "Warning" => ChipTone.Caution,
                "Unhealthy" => ChipTone.Bad,
                _ => ChipTone.Neutral,
            }));

            var sp = new StackPanel { Spacing = 2 };
            sp.Children.Add(head);
            var facts = new List<string> { Fmt.Bytes(d.SizeBytes) };
            facts.AddRange(new[] { d.MediaType, d.BusType }.Where(t => !string.IsNullOrWhiteSpace(t) && t != "Unknown").Distinct());
            if (d.TemperatureC is { } tC) facts.Add($"{tC} °C");
            if (d.WearPercent is { } w) facts.Add($"{w}% endurance used");
            string detail = string.Join(" · ", facts);
            sp.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") });
            DiskList.Children.Add(sp);
        }

        // The drives above and the space on them below are two lists; a rule keeps them apart.
        if (disks.Count > 0 && volumes.Count > 0)
            DiskList.Children.Add(new Border { Style = (Style)AppResources.Get("RowDividerStyle") });

        foreach (var v in volumes)
        {
            // Disk's colour, then amber and red as the drive fills up, like every disk bar.
            var bar = new ProgressBar
            {
                Minimum = 0, Maximum = 100, Value = v.UsedPercent, Margin = new Thickness(0, 2, 0, 0),
                Foreground = Design.LoadBrush(ResourceKind.Disk, v.UsedPercent),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, $"{v.Drive} {v.UsedPercent:0} percent used");
            var sp = new StackPanel { Spacing = 2 };
            // In the dark theme the amber of a drive that fills up is the disk colour itself, so the
            // bar alone looked the same at 36% and at 87%. The label says it, as colour never may alone.
            var line = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 2 };
            line.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", new[] { $"{v.Drive} {v.Label}".Trim(), v.FileSystem, $"{Fmt.Bytes(v.FreeBytes)} free of {Fmt.Bytes(v.TotalBytes)}" }
                    .Where(t => !string.IsNullOrWhiteSpace(t))),
                FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            });
            if (v.UsedPercent >= 75)
                line.Children.Add(v.UsedPercent >= 90 ? Design.Chip("nearly full", ChipTone.Bad) : Design.Chip("getting full", ChipTone.Caution));
            sp.Children.Add(line);
            sp.Children.Add(bar);
            DiskList.Children.Add(sp);
        }

        if (DiskList.Children.Count == 0)
            DiskList.Children.Add(new TextBlock { Text = "No disk information is available.", Style = (Style)AppResources.Get("MutedStyle") });
    }

    private void DiskMgmt_Click(object sender, RoutedEventArgs e)
    {
        if (DemoData.RefuseChanges()) return;
        try { SystemTools.OpenConsole("diskmgmt.msc"); }
        catch (Exception ex) { App.Log("DiskMgmt", ex); _ = Info("Could not open Disk Management", ex.Message); }
    }

    // ---------------------------------------------------------------- helpers

    private Task<bool> Confirm(string title, string body, string primary = "Continue") =>
        Dialogs.ConfirmAsync(title, body, primary, destructive: true, XamlRoot);

    private Task Info(string title, string? body) => Dialogs.InfoAsync(title, body, XamlRoot);
}
