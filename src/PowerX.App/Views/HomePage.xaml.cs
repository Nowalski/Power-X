using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using PowerX.Core.Tweaks;
using QuickActionsCore = PowerX.Core.Diagnostics.QuickActions;

namespace PowerX.App.Views;

public sealed partial class HomePage : Page
{
    private const int TopCount = 6;
    private const int ReorderEveryTicks = 3;

    private readonly ObservableCollection<NameValueVm> _top = [];
    private IDisposable? _subscription;
    private int _tick;

    public HomePage()
    {
        InitializeComponent();
        // Until the history has filled up it is drawn at the right edge, not stretched over the chart.
        CpuSpark.Slots = MemSpark.Slots = GpuSpark.Slots = TelemetryHub.HistoryCapacity;
        CpuSpark.Resource = ResourceKind.Cpu;
        MemSpark.Resource = ResourceKind.Memory;
        GpuSpark.Resource = ResourceKind.Gpu;
        TopProcesses.ItemsSource = _top;
        for (int i = 0; i < TopCount; i++) _top.Add(new NameValueVm());

        var info = DemoData.Active ? DemoData.PcInfo(SystemInfoProvider.Collect()) : SystemInfoProvider.Collect();
        bool showElevationWarning = !info.IsElevated && !DemoData.Active;
        SubHeadline.Text = $"{info.WindowsEdition} · build {info.BuildString} · {info.CpuName} · {Fmt.Bytes(info.TotalPhysicalMemory)} RAM"
                           + (showElevationWarning ? "  ·  not running as administrator" : "");

        BuildQuickActions();
        _ = LoadRecommendationsAsync();
        BuildCustomize();
        ApplyCardVisibility();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        // Not in demo mode, which exists for screenshots of a typical day, not a first launch.
        Design.Show(WelcomeBar, !AppSettings.Current.WelcomeDone && !DemoData.Active);
        Design.CollapseOnClose(WelcomeBar);
        _ = LoadGlanceAsync();
        // The first Home page is built inside MainWindow's constructor, before App.Window is set,
        // so the pinned card and its subscription are (re)done once the page is on screen.
        Loaded += (_, _) =>
        {
            if (App.Window is { } w) { w.PinsChanged -= Pins_Changed; w.PinsChanged += Pins_Changed; }
            ApplyCardVisibility();
        };
    }

    // ---------------------------------------------------------------- at a glance

    /// <summary>One line under the title with what is worth knowing before anything else: how
    /// long since the last restart, whether one is pending, and how full the system drive is.</summary>
    private async Task LoadGlanceAsync()
    {
        try
        {
            var (pending, sysVol) = DemoData.Active
                ? (false, (VolumeInfo?)new VolumeInfo { Drive = @"C:\", Label = "Local Disk", FileSystem = "NTFS", TotalBytes = 1_000_000_000_000, FreeBytes = 412_000_000_000 })
                : await Task.Run(() =>
                {
                    bool p = PendingReboot.Check().Pending;
                    string sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
                    var v = StorageInfo.Volumes().FirstOrDefault(x => x.Drive.Equals(sysDrive, StringComparison.OrdinalIgnoreCase));
                    return (p, v);
                });
            var parts = new List<string>();
            if (sysVol is { } vol)
                parts.Add($"{vol.Drive.TrimEnd('\\')} {Fmt.Bytes(vol.FreeBytes)} free of {Fmt.Bytes(vol.TotalBytes)}"
                          + (vol.UsedPercent >= 90 ? " (nearly full, see Cleanup)" : ""));
            if (pending) parts.Add("a restart is pending (see Reliability)");
            _glance = string.Concat(parts.Select(p => "  ·  " + p));
            ShowGlance();
        }
        catch (Exception ex) { App.Log("Home.Glance", ex); }
    }

    private string _glance = "";

    /// <summary>The uptime, kept current by each sample, and what <see cref="LoadGlanceAsync"/> found.</summary>
    private void ShowGlance() =>
        Glance.Text = $"Up {Fmt.Duration(TelemetryHub.Instance.LastCpu?.Value?.Uptime ?? TimeSpan.FromMilliseconds(Environment.TickCount64))}{_glance}";

    // ---------------------------------------------------------------- welcome

    private void Welcome_Close(InfoBar sender, object args)
    {
        AppSettings.Current.WelcomeDone = true;
        AppSettings.Current.Save();
    }

    private void WelcomeHealth_Click(object sender, RoutedEventArgs e)
    {
        Design.Show(WelcomeBar, false);
        Welcome_Close(WelcomeBar, e);
        App.Window?.Navigate("health");
    }

    // ---------------------------------------------------------------- customizable cards

    private static readonly (string Key, string Label)[] CardKeys =
    [
        ("pinned", "Pinned"), ("actions", "Quick actions"), ("cpu", "CPU"),
        ("tiles", "Memory and GPU"), ("bottom", "Top processes and recommendations"),
    ];

    private FrameworkElement CardFor(string key) => key switch
    {
        "pinned" => PinnedCard,
        "actions" => ActionsCard,
        "cpu" => CpuCard,
        "tiles" => TileGrid,
        _ => BottomGrid,
    };

    private void BuildCustomize()
    {
        foreach (var (key, label) in CardKeys)
        {
            var box = new CheckBox { Content = label, IsChecked = !AppSettings.Current.HiddenHomeCards.Contains(key), MinWidth = 0 };
            box.Click += (_, _) =>
            {
                var hidden = AppSettings.Current.HiddenHomeCards;
                hidden.Remove(key);
                if (box.IsChecked != true) hidden.Add(key);
                AppSettings.Current.Save();
                ApplyCardVisibility();
            };
            CustomizePanel.Children.Add(box);
        }
    }

    private void ApplyCardVisibility()
    {
        var hidden = AppSettings.Current.HiddenHomeCards;
        foreach (var (key, _) in CardKeys)
        {
            bool show = !hidden.Contains(key);
            if (key == "pinned") show = show && RenderPinned() > 0;
            CardFor(key).Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Buttons for the palette commands the user pinned. Returns how many.</summary>
    private int RenderPinned()
    {
        // Built again after a pinned tweak has run (its label changes): the keyboard stays on it.
        var focused = PinnedPanel.Children.OfType<Button>().FirstOrDefault(b => b.FocusState != FocusState.Unfocused);
        var state = focused?.FocusState ?? FocusState.Unfocused;
        PinnedPanel.Children.Clear();
        if (App.Window is not { } w) return 0;
        foreach (var c in w.PinnedCommands())
        {
            string text = c.Title.StartsWith("Go to ", StringComparison.Ordinal) ? c.Title[6..] : c.Title;
            var btn = new Button { Content = text, Tag = c.Key, AllowFocusWhenDisabled = true };
            btn.Click += async (_, _) =>
            {
                btn.IsEnabled = false;
                try { await w.Execute(c); }
                finally { btn.IsEnabled = true; }
            };
            var unpin = new MenuFlyoutItem { Text = "Unpin", Icon = new FontIcon { Glyph = "\uE77A" } };
            unpin.Click += (_, _) => w.TogglePin(c.Key);
            btn.ContextFlyout = new MenuFlyout { Items = { unpin } };
            PinnedPanel.Children.Add(btn);
            if (focused?.Tag is string key && key == c.Key) FocusReturn.To(btn, state);
        }
        return PinnedPanel.Children.Count;
    }

    private void Pins_Changed(object? sender, EventArgs e) => ApplyCardVisibility();

    private void BuildQuickActions()
    {
        QuickActions.Children.Clear();
        AddAction("Restart Explorer", QuickActionsCore.RestartExplorer,
            "Restart Windows Explorer? The taskbar and open Explorer windows will briefly disappear.");
        AddAction("Flush DNS", QuickActionsCore.FlushDns, done: "DNS flushed ✓");
        AddAction("Empty Recycle Bin", QuickActionsCore.EmptyRecycleBin,
            "Permanently delete everything in the Recycle Bin?", done: "Emptied ✓");
        AddAction("Windows Update", () => QuickActionsCore.OpenSettings("ms-settings:windowsupdate"));
        AddAction("Startup apps", () => QuickActionsCore.OpenSettings("ms-settings:startupapps"));
        AddCopySystemInfo();
    }

    /// <summary>
    /// Copies a short plain-text spec sheet (Windows, CPU, memory, GPU, uptime) for pasting into
    /// a forum post or a support chat. No machine name or user name: it is meant to be shared.
    /// </summary>
    private void AddCopySystemInfo()
    {
        var btn = new Button { Content = "Copy system info" };
        ToolTipService.SetToolTip(btn, "Copy Windows, CPU, memory, GPU and uptime as text, for a forum post or support chat. No machine or user name.");
        btn.Click += async (_, _) =>
        {
            bool ok = Services.Clip.SetText(SystemInfoText());
            btn.Content = ok ? "Copied ✓" : "Clipboard busy, try again";
            await Task.Delay(1800);
            btn.Content = "Copy system info";
        };
        QuickActions.Children.Add(btn);
    }

    internal static string SystemInfoText()
    {
        var info = DemoData.Active ? DemoData.PcInfo(SystemInfoProvider.Collect()) : SystemInfoProvider.Collect();
        var hub = TelemetryHub.Instance;
        var sb = new System.Text.StringBuilder();
        string version = string.IsNullOrEmpty(info.DisplayVersion) ? "" : $" {info.DisplayVersion}";
        sb.AppendLine($"OS:      {info.WindowsEdition}{version} (build {info.BuildString}, {info.Architecture})");
        sb.AppendLine($"CPU:     {info.CpuName} ({info.LogicalProcessors} logical processors)");
        sb.AppendLine($"Memory:  {Fmt.Bytes(info.TotalPhysicalMemory)}");
        foreach (var gpu in hub.GpuAdapters)
        {
            string vram = gpu.DedicatedMemoryTotal > 0 ? $", {Fmt.Bytes(gpu.DedicatedMemoryTotal)} VRAM" : "";
            string driver = string.IsNullOrEmpty(gpu.DriverVersion) ? "" : $", driver {gpu.DriverVersion}";
            sb.AppendLine($"GPU:     {gpu.Name}{vram}{driver}");
        }
        if (hub.LastCpu?.Value is { } cpu)
            sb.AppendLine($"Uptime:  {Fmt.Duration(cpu.Uptime)}");
        var v = typeof(HomePage).Assembly.GetName().Version;
        sb.Append($"(PowerX {v?.ToString(3)})");
        return sb.ToString();
    }

    /// <param name="done">Shown on the button for a moment afterwards, for an action whose effect
    /// cannot be seen on screen.</param>
    private void AddAction(string label, Func<ActionResult> run, string? confirm = null, string? done = null)
    {
        // Off while it runs, but still focused: Windows would move the keyboard to the next button,
        // and a second Enter on Flush DNS asked to empty the Recycle Bin.
        var btn = new Button { Content = label, AllowFocusWhenDisabled = true };
        btn.Click += async (_, _) =>
        {
            if (DemoData.RefuseChanges()) return;
            // Disabled before the confirmation, so a double-click cannot open two dialogs or run
            // the action twice.
            btn.IsEnabled = false;
            try
            {
                if (confirm is not null)
                {
                    var ok = await Dialogs.ShowAsync(new ContentDialog
                    {
                        Title = label, Content = confirm,
                        PrimaryButtonText = "Continue", CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
                    });
                    if (ok != ContentDialogResult.Primary) return;
                }

                var result = await Task.Run(run);
                if (!result.Success)
                    await Dialogs.ShowAsync(new ContentDialog
                    {
                        Title = $"{label} failed", Content = result.Message ?? "Unknown error.",
                        CloseButtonText = "OK", XamlRoot = XamlRoot,
                    });
                else if (done is not null)
                {
                    btn.MinWidth = btn.ActualWidth;   // so the buttons after it do not shift
                    btn.Content = done;
                    await Task.Delay(1800);
                }
            }
            finally { btn.Content = label; btn.IsEnabled = true; }
        };
        QuickActions.Children.Add(btn);
    }

    private void OpenTweaks_Click(object sender, RoutedEventArgs e) => App.Window?.Navigate("tweaks");

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ProcessVisuals.Instance.Changed += Visuals_Changed;
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
        if (App.Window is { } w) w.PinsChanged += Pins_Changed;
        ApplyCardVisibility();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ProcessVisuals.Instance.Changed -= Visuals_Changed;
        _subscription?.Dispose();
        if (App.Window is { } w) w.PinsChanged -= Pins_Changed;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var hub = TelemetryHub.Instance;

        if (hub.LastCpu?.Value is { } cpu)
        {
            CpuGauge.Value = cpu.TotalUsagePercent;
            CpuGauge.ValueText = $"{cpu.TotalUsagePercent:0}%";
            CpuDetail.Text = $"{cpu.ProcessCount:N0} processes · {cpu.ThreadCount:N0} threads · kernel {cpu.KernelUsagePercent:0.0}%";
            CpuSpark.SetData(hub.CpuHistory.ToArray(), 100);
        }
        else if (hub.LastCpu is not null)
        {
            CpuGauge.Value = 0;   // no arc left over from the last sample
            CpuGauge.ValueText = "n/a";
            CpuDetail.Text = hub.LastCpu.Detail ?? "CPU data unavailable";
        }

        if (_glance.Length > 0) ShowGlance();

        if (hub.LastMemory?.Value is { } mem)
        {
            MemValue.Text = $"{Fmt.Bytes(mem.InUsePhysical)} / {Fmt.Bytes(mem.TotalPhysical)}";
            MemDetail.Text = $"{mem.UsedPercent:0}% · commit {mem.CommitPercent:0}% · cached {Fmt.Bytes(mem.CachedApprox)}";
            MemSpark.SetData(hub.MemHistory.ToArray(), 100);
        }
        else if (hub.LastMemory is not null)
        {
            MemValue.Text = "n/a";
            MemDetail.Text = "Memory data unavailable";
        }

        if (hub.LastGpu?.Value is { } gpu)
        {
            GpuValue.Text = $"{gpu.UtilizationPercent:0}%";
            // The GPU page's words: an engine's name alone read as busy when everything was idle.
            // Without "busiest: ", which would widen this tile's text and put its chart out of line.
            string busiest = GpuEngineList.Busiest(gpu.Engines).Replace("busiest: ", "");
            string memory = GpuPage.MemoryText(gpu.DedicatedMemoryUsed, 0, gpu.SharedMemoryUsed);
            GpuDetail.Text = busiest.Length > 0 ? $"{busiest} · {memory}" : memory;
            GpuSpark.SetData(hub.GpuHistory.ToArray(), 100);
        }
        else if (hub.LastGpu is not null)
        {
            GpuValue.Text = "n/a";
            GpuDetail.Text = "GPU counters unavailable";
        }

        if (_tick++ % ReorderEveryTicks == 0) RenderTop();
    }

    /// <summary>Friendly names load in the background: show them as they arrive.</summary>
    private void Visuals_Changed(object? sender, EventArgs e) => RenderTop();

    /// <summary>
    /// The busiest programs, with one line per program as the Processes page shows them: a browser's
    /// or an editor's many processes used to take several of the six lines under the same name.
    /// </summary>
    private void RenderTop()
    {
        if (TelemetryHub.Instance.LastProcesses is not { } snap) return;
        var top = snap.Processes.Where(p => p.Pid > 0)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Main: g.First(), Count: g.Count(), Cpu: g.Sum(p => p.CpuPercent),
                          Mem: g.Aggregate(0UL, (sum, p) => sum + p.WorkingSetBytes)))
            .OrderByDescending(g => g.Cpu).ThenByDescending(g => g.Mem)
            .Take(TopCount).ToList();
        var visuals = ProcessVisuals.Instance;
        visuals.Prune(snap.Processes);
        for (int i = 0; i < TopCount; i++)
        {
            if (i >= top.Count) { _top[i].Name = _top[i].Value = _top[i].Value2 = ""; continue; }
            var (main, count, cpu, mem) = top[i];
            string name = visuals.DisplayName(main.Name, visuals.PathOf(main));
            _top[i].Name = count > 1 ? $"{name} ({count})" : name;
            _top[i].Value = $"{cpu:0.0}%";
            _top[i].Value2 = Fmt.Bytes(mem);
        }
    }

    /// <summary>Detecting every tweak's state reads the registry for each of the ~100 tweaks; that
    /// ran on the UI thread while the first Home page was built inside the main window's
    /// constructor, and again on every visit to Home. It runs on the thread pool now.</summary>
    private async Task LoadRecommendationsAsync()
    {
        Recommendations.ItemsSource = new List<string> { "Checking your settings…" };
        List<string> pending;
        try
        {
            pending = (await TweakSession.DetectAsync())
                .Where(s => s.Definition.Recommended && HealthCheck.IsOutstanding(s.State))
                .Select(s => $"›  {s.Definition.Name}")
                .ToList();
        }
        catch (Exception ex)
        {
            App.Log("Home.Recommendations", ex);
            Recommendations.ItemsSource = new List<string> { "Your settings could not be checked. The Tweaks page shows each one." };
            return;
        }
        if (pending.Count == 0)
        {
            Recommendations.ItemsSource = new List<string> { "No recommended changes outstanding." };
            return;
        }
        // As many as the list beside it has lines; the link says how many there are in all.
        Recommendations.ItemsSource = pending.Take(TopCount).ToList();
        OpenTweaks.Content = pending.Count > TopCount ? $"Review all {pending.Count} in Tweaks →" : "Review in Tweaks →";
        OpenTweaks.Visibility = Visibility.Visible;
    }
}
