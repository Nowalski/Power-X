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
        CpuSpark.Accent = Color.FromArgb(0xFF, 0x4C, 0x8B, 0xF5);
        MemSpark.Accent = Color.FromArgb(0xFF, 0xA9, 0x6B, 0xF0);
        GpuSpark.Accent = Color.FromArgb(0xFF, 0x3F, 0xB9, 0x50);
        TopProcesses.ItemsSource = _top;
        for (int i = 0; i < TopCount; i++) _top.Add(new NameValueVm());

        var info = SystemInfoProvider.Collect();
        bool showElevationWarning = !info.IsElevated && !DemoData.Active;
        SubHeadline.Text = $"{info.WindowsEdition} · build {info.BuildString} · {info.CpuName} · {Fmt.Bytes(info.TotalPhysicalMemory)} RAM"
                           + (showElevationWarning ? "  ·  not running as administrator" : "");

        BuildQuickActions();
        _ = LoadRecommendationsAsync();
        BuildCustomize();
        ApplyCardVisibility();
        PageLayout.LeftCap(this, Root, 1480);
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
            var parts = new List<string> { $"Up {Fmt.Duration(TimeSpan.FromMilliseconds(Environment.TickCount64))}" };
            if (sysVol is { } vol)
                parts.Add($"{vol.Drive.TrimEnd('\\')} {Fmt.Bytes(vol.FreeBytes)} free of {Fmt.Bytes(vol.TotalBytes)}"
                          + (vol.UsedPercent >= 90 ? " (nearly full, see Cleanup)" : ""));
            if (pending) parts.Add("a restart is pending (see Reliability)");
            Glance.Text = string.Join("  ·  ", parts);
        }
        catch (Exception ex) { App.Log("Home.Glance", ex); }
    }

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
        PinnedPanel.Children.Clear();
        if (App.Window is not { } w) return 0;
        foreach (var c in w.PinnedCommands())
        {
            string text = c.Title.StartsWith("Go to ", StringComparison.Ordinal) ? c.Title[6..] : c.Title;
            var btn = new Button { Content = text, Tag = c.Key };
            btn.Click += async (_, _) =>
            {
                btn.IsEnabled = false;
                try { await w.RunCommand(c.Key); }
                finally { btn.IsEnabled = true; }
            };
            var unpin = new MenuFlyoutItem { Text = "Unpin", Icon = new FontIcon { Glyph = "\uE77A" } };
            unpin.Click += (_, _) => w.TogglePin(c.Key);
            btn.ContextFlyout = new MenuFlyout { Items = { unpin } };
            PinnedPanel.Children.Add(btn);
        }
        return PinnedPanel.Children.Count;
    }

    private void Pins_Changed(object? sender, EventArgs e) => ApplyCardVisibility();

    private void BuildQuickActions()
    {
        QuickActions.Children.Clear();
        AddAction("Restart Explorer", QuickActionsCore.RestartExplorer,
            "Restart Windows Explorer? The taskbar and open Explorer windows will briefly disappear.");
        AddAction("Flush DNS", QuickActionsCore.FlushDns);
        AddAction("Empty Recycle Bin", QuickActionsCore.EmptyRecycleBin,
            "Permanently delete everything in the Recycle Bin?");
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
        var info = SystemInfoProvider.Collect();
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

    private void AddAction(string label, Func<ActionResult> run, string? confirm = null)
    {
        var btn = new Button { Content = label };
        btn.Click += async (_, _) =>
        {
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
                        CloseButtonText = "Close", XamlRoot = XamlRoot,
                    });
            }
            finally { btn.IsEnabled = true; }
        };
        QuickActions.Children.Add(btn);
    }

    private void OpenTweaks_Click(object sender, RoutedEventArgs e) => App.Window?.Navigate("tweaks");

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
        if (App.Window is { } w) w.PinsChanged += Pins_Changed;
        ApplyCardVisibility();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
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
            CpuDetail.Text = $"{cpu.ProcessCount} processes · {cpu.ThreadCount} threads · kernel {cpu.KernelUsagePercent:0.0}% · up {Fmt.Duration(cpu.Uptime)}";
            CpuSpark.SetData(hub.CpuHistory.ToArray(), 100);
        }
        else if (hub.LastCpu is not null)
        {
            CpuGauge.ValueText = "n/a";
            CpuDetail.Text = hub.LastCpu.Detail ?? "CPU data unavailable";
        }

        if (hub.LastMemory?.Value is { } mem)
        {

            MemValue.Text = $"{Fmt.Bytes(mem.InUsePhysical)} / {Fmt.Bytes(mem.TotalPhysical)}";
            MemDetail.Text = $"{mem.UsedPercent:0}% · commit {mem.CommitPercent:0}% · cached {Fmt.Bytes(mem.CachedApprox)}";
            MemSpark.SetData(hub.MemHistory.ToArray(), 100);
        }

        if (hub.LastGpu?.Value is { } gpu)
        {

            GpuValue.Text = $"{gpu.UtilizationPercent,3:0}%";
            GpuDetail.Text = gpu.Engines.Count > 0
                ? $"{gpu.Engines[0].Engine} · VRAM {Fmt.Bytes(gpu.DedicatedMemoryUsed)}"
                : $"VRAM {Fmt.Bytes(gpu.DedicatedMemoryUsed)}";
            GpuSpark.SetData(hub.GpuHistory.ToArray(), 100);
        }
        else if (hub.LastGpu is not null)
        {
            GpuValue.Text = "n/a";
            GpuDetail.Text = "GPU counters unavailable";
        }

        if (hub.LastProcesses is { } snap && _tick++ % ReorderEveryTicks == 0)
        {
            var top = snap.Processes.Where(p => p.Pid > 0)
                .OrderByDescending(p => p.CpuPercent).Take(TopCount).ToList();
            for (int i = 0; i < TopCount; i++)
            {
                if (i < top.Count)
                {
                    _top[i].Name = top[i].Name;
                    _top[i].Value = $"{top[i].CpuPercent,5:0.0}%   {Fmt.Bytes(top[i].WorkingSetBytes)}";
                }
                else { _top[i].Name = ""; _top[i].Value = ""; }
            }
        }
    }

    /// <summary>Detecting every tweak's state reads the registry for each of the ~100 tweaks; that
    /// ran on the UI thread while the first Home page was built inside the main window's
    /// constructor, and again on every visit to Home. It runs on the thread pool now.</summary>
    private async Task LoadRecommendationsAsync()
    {
        List<string> pending;
        try
        {
            pending = await Task.Run(() => new TweakEngine(TweakCatalog.Default).GetAllStatus()
                .Where(s => s.Definition.Recommended && s.State == TweakState.Default)
                .Select(s => $"›  {s.Definition.Name}")
                .ToList());
        }
        catch (Exception ex)
        {
            App.Log("Home.Recommendations", ex);
            return;
        }
        if (pending.Count == 0)
        {
            OpenTweaks.Visibility = Visibility.Collapsed;
            Recommendations.ItemsSource = new List<string> { "No recommended changes outstanding." };
        }
        else
        {
            Recommendations.ItemsSource = pending;
        }
    }
}
