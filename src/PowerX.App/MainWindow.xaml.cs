using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PowerX.App.Services;
using PowerX.App.Views;

namespace PowerX.App;

public sealed partial class MainWindow : Window
{
    private bool _windowVisible = true;

    /// <summary>Tells the telemetry hub whether anyone can see the window: shown and not minimised.</summary>
    private void ApplyHubVisibility()
    {
        bool minimized = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
        {
            State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized,
        };
        bool shown = _windowVisible && !minimized;
        var hub = TelemetryHub.Instance;
        if (hub.Visible != shown) hub.Visible = shown;
        if (AppSettings.Current.BackgroundThrottle && hub.Active != shown)
            hub.Active = shown;
    }

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Title = "PowerX";
        try { AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "PowerX.ico")); }
        catch (Exception ex) { App.Log("SetIcon", ex); }

        var v = typeof(MainWindow).Assembly.GetName().Version;
        FooterVersion.Text = $"PowerX {v?.ToString(3)}";
        FooterElevation.Text = PowerX.Core.Diagnostics.PrivilegeCheck.IsElevated() || Services.DemoData.Active
            ? "Administrator" : "⚠ Not elevated";

        // Code-side resource lookups resolve for this root's theme (see AppResources).
        if (Content is FrameworkElement root) AppResources.Attach(root);
        AppResources.Changed += ApplyCaptionColors;
        // The version lines do not fit the collapsed pane, which showed their first letters only.
        Nav.PaneClosing += (_, _) => PaneFooterText.Visibility = Visibility.Collapsed;
        Nav.PaneOpening += (_, _) => PaneFooterText.Visibility = Visibility.Visible;
        ApplyTheme();
        ApplyBackdrop();
        var s = AppSettings.Current;
        TelemetryHub.Instance.Interval = TimeSpan.FromMilliseconds(Math.Clamp(s.SamplingMs, 250, 10_000));
        TelemetryHub.Instance.Start();

        // The hub stops raising Updated (no chart or list redraws) while the window cannot be seen,
        // and samples more slowly with Background throttle on; history keeps filling either way.
        // Minimised is watched on the AppWindow too, not only through VisibilityChanged, so a
        // minimised window never goes on redrawing every page on each tick.
        VisibilityChanged += (_, e) => { _windowVisible = e.Visible; ApplyHubVisibility(); };
        AppWindow.Changed += (_, _) => ApplyHubVisibility();

        Closed += (_, _) =>
        {
            // A QA run that forced its start page must not become the user's "last page".
            if (Environment.GetEnvironmentVariable("POWERX_START_PAGE") is null)
                AppSettings.Current.LastPage = _currentTag;
            SavePlacement();
            TelemetryHub.Instance.Shutdown();
            // The kernel ETW session outlives the process if nobody stops it.
            NetworkUsageSession.Shutdown();
        };

        AppWindow.Closing += AppWindow_Closing;
        ContentFrame.AddHandler(UIElement.KeyDownEvent,
            new Microsoft.UI.Xaml.Input.KeyEventHandler(ContentFrame_KeyDown), handledEventsToo: true);
        // The mouse's back and forward buttons, over any control (some mark the press as handled).
        Content.AddHandler(UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(Root_PointerPressed), handledEventsToo: true);

        // QA helpers: POWERX_WINDOW_SIZE=1900x1100 opens the window at that size;
        // POWERX_START_PAGE=network lands on that page instead of Home.
        if (Environment.GetEnvironmentVariable("POWERX_WINDOW_SIZE") is { } size &&
            size.Split('x') is [var ws, var hs] &&
            int.TryParse(ws, out var winW) && int.TryParse(hs, out var winH))
        {
            _qaSize = new Windows.Graphics.SizeInt32(winW, winH);
            try { AppWindow.Resize(_qaSize.Value); } catch { }
        }
        else
        {
            RestorePlacement();
        }
        TrackPlacement();
        ((FrameworkElement)Content).Loaded += (_, _) => { ApplyMinimumSize(); ApplyCaptionColors(); };

        var startPage = (Environment.GetEnvironmentVariable("POWERX_START_PAGE") ?? StartPageFromSettings())
            ?.Trim().ToLowerInvariant();
        // Select once the pane (including Settings) exists. Building Home first starts
        // drive and tweak scans even when the user asked to open a different page.
        Nav.Loaded += OpenStartPage;
        void OpenStartPage(object sender, RoutedEventArgs e)
        {
            Nav.Loaded -= OpenStartPage;
            Navigate(startPage ?? "home");
            if (Nav.SelectedItem is null) Navigate("home");
            // Left alone, the focus starts on the first control of the window: opened with the
            // keyboard, PowerX came up with a thick frame around the menu button.
            (Nav.SelectedItem as Control)?.Focus(FocusState.Pointer);
            _trail = new(_currentTag);
            UpdateTrailButtons();
        }

        if (AppSettings.Current.AutoCheckUpdates &&
            (DateTimeOffset.UtcNow - AppSettings.Current.LastUpdateCheck).TotalHours > 20)
        {
            _ = CheckForUpdatesAsync(silent: true);
        }

        // Keep a rolling daily configuration snapshot so the "What changed" page has history.
        if (!Services.DemoData.Active)
            _ = Task.Run(() =>
            {
                try { PowerX.Core.Diagnostics.SystemSnapshot.CaptureIfStale(TimeSpan.FromHours(20)); }
                catch (Exception ex) { App.Log("Snapshot", ex); }
            });
    }

    /// <summary>The navigation tag of the page on screen; remembered on close for "Last page used".</summary>
    private string _currentTag = "home";

    // ---- back and forward ----

    private PowerX.Core.Appearance.PageTrail _trail = new("home");

    private void ShowVisited(string tag)
    {
        _currentTag = tag;
        _trail.Visit(tag);
        UpdateTrailButtons();
    }

    private void UpdateTrailButtons()
    {
        if (BackButton is null || ForwardButton is null) return;   // the XAML is still loading
        BackButton.IsEnabled = _trail.CanGoBack;
        ForwardButton.IsEnabled = _trail.CanGoForward;
    }

    private void Step(bool back)
    {
        if (PaletteOverlay.Visibility == Visibility.Visible || DialogOpen()) return;
        if ((back ? _trail.Back() : _trail.Forward()) is { } tag) Navigate(tag);
        UpdateTrailButtons();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Step(back: true);
    private void Forward_Click(object sender, RoutedEventArgs e) => Step(back: false);

    /// <summary>Alt+Left and Alt+Right.</summary>
    private void Step_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Step(back: sender.Key == Windows.System.VirtualKey.Left);
    }

    private void Root_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(null).Properties;
        if (!p.IsXButton1Pressed && !p.IsXButton2Pressed) return;
        e.Handled = true;
        Step(back: p.IsXButton1Pressed);
    }

    private static string StartPageFromSettings()
    {
        var s = AppSettings.Current;
        return s.StartPage == "last" ? (string.IsNullOrEmpty(s.LastPage) ? "home" : s.LastPage) : s.StartPage;
    }

    /// <summary>The user already agreed to close with work still running (or the updater is
    /// closing the window), so the next close goes through without asking.</summary>
    private bool _closeConfirmed;

    private bool _askingToClose;

    /// <summary>What is still running that closing the window would end, or null.</summary>
    private static string? RunningWork()
    {
        var work = new List<string>();
        if (RepairSession.Running) work.Add($"the repair job \"{RepairSession.Title}\"");
        if (DebloatSession.Running) work.Add("app removal");
        if (CleanupSession.Running) work.Add("the disk cleanup");
        if (TweakSession.Busy) work.Add("the tweak changes being applied");
        if (ComponentStoreSession.Busy) work.Add(ComponentStoreSession.Cleaning ? "the component store cleanup" : "the component store analysis");
        if (DefenderScanSession.Running) work.Add(DefenderScanSession.Full ? "the full Defender scan" : "the quick Defender scan");
        if (StorageSession.Recycling is not null) work.Add("the move to the Recycle Bin");
        return work.Count == 0 ? null : string.Join(" and ", work);
    }

    /// <summary>
    /// Closing the window ends the process, and with it any DISM, SFC or Defender scan PowerX
    /// started: a repair stopped half way. Ask first, with Cancel as the default.
    /// </summary>
    private async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed || RunningWork() is not { } work) return;
        args.Cancel = true;
        if (_askingToClose) return;   // the X pressed again: the question is already up (or waiting its turn)
        _askingToClose = true;
        bool close = await Dialogs.ConfirmAsync("Close PowerX?",
            $"Closing now stops {work}. A repair stopped half way may need to be run again.",
            "Close anyway", destructive: true);
        _askingToClose = false;
        if (!close) return;
        _closeConfirmed = true;
        Close();
    }

    private string? _updateUrl;
    private PowerX.Core.Diagnostics.UpdateCheckResult? _update;

    public async Task CheckForUpdatesAsync(bool silent)
    {
        if (DemoData.Active)
        {
            if (!silent) DemoData.RefuseChanges();
            return;
        }
        var current = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 1, 0);
        var result = await PowerX.Core.Diagnostics.UpdateChecker.CheckAsync(current);

        // Only a check that worked counts as a check. Stamping a failed one (no network, say)
        // held off the silent retry for 20 hours and let Settings say "Last checked" for a check
        // that never happened.
        var s = AppSettings.Current;
        if (result.Error is null)
        {
            s.LastUpdateCheck = DateTimeOffset.UtcNow;
            s.LastUpdateError = "";
        }
        else
        {
            s.LastUpdateFailure = DateTimeOffset.UtcNow;
            s.LastUpdateError = result.Error;
        }
        s.Save();

        if (result.UpdateAvailable && result.Latest is not null)
        {
            if (silent && AppSettings.Current.DismissedUpdateVersion == result.Latest.ToString()) return;
            _update = result;
            // Only the project's own pages on github.com; anything else in the manifest falls
            // back to the releases page.
            _updateUrl = PowerX.Core.Diagnostics.UpdateChecker.SafeReleasePage(result.DownloadUrl);
            UpdateBar.Message = $"PowerX {result.Latest} is available (you have {current.ToString(3)}). {result.Notes}";
            UpdateInstallButton.Visibility = result.HasVerifiedInstaller ? Visibility.Visible : Visibility.Collapsed;
            UpdateBar.IsOpen = true;
        }
        else if (!silent)
        {
            await Dialogs.InfoAsync(result.Error is null ? "You're up to date" : "Update check failed",
                result.Error ?? $"PowerX {current.ToString(3)} is the latest version.", Content.XamlRoot);
        }
    }

    private void UpdateBar_Open(object sender, RoutedEventArgs e)
    {
        try
        {
            var r = PowerX.Core.Processes.ShellLauncher.Open(PowerX.Core.Diagnostics.UpdateChecker.SafeReleasePage(_updateUrl));
            if (!r.Success) App.Log("UpdateOpen", new InvalidOperationException(r.Message));
        }
        catch (Exception ex) { App.Log("UpdateOpen", ex); }
    }

    private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        // One update throughout: a check run from Settings meanwhile replaces _update.
        if (_update is not { HasVerifiedInstaller: true } update) return;

        UpdateInstallButton.IsEnabled = false;
        UpdateReleasesButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;

        var progress = new Progress<double>(p => UpdateProgress.Value = p);
        var dl = await PowerX.Core.Diagnostics.UpdateInstaller.DownloadVerifiedAsync(update, progress);

        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateInstallButton.IsEnabled = true;
        UpdateReleasesButton.IsEnabled = true;

        if (!dl.Ok || dl.Path is null)
        {
            await Dialogs.InfoAsync("Download failed", dl.Error ?? "The update could not be downloaded.", Content.XamlRoot);
            return;
        }

        string running = RunningWork() is { } work ? $"\n\nThis stops {work}. Choose Later to let it finish first." : "";
        var go = await Dialogs.ShowAsync(new ContentDialog
        {
            Title = $"Install PowerX {update.Latest}?",
            Content = "The installer is verified (SHA-256 matches the manifest). PowerX will close so it "
                    + "can update in place; Windows will ask for administrator rights." + running,
            PrimaryButtonText = "Install now", CloseButtonText = "Later",
            DefaultButton = running.Length > 0 ? ContentDialogButton.Close : ContentDialogButton.Primary, XamlRoot = Content.XamlRoot,
        });
        if (go != ContentDialogResult.Primary) return;

        var launch = PowerX.Core.Diagnostics.UpdateInstaller.Launch(dl.Path, update.InstallerSha256 ?? "");
        if (launch.Success)
        {
            // Close, not Application.Exit: Exit skipped the Closed handler, so the window's
            // placement and last page were never saved and the telemetry and ETW sessions were
            // never stopped. Exit afterwards still makes sure the process ends for the installer.
            _closeConfirmed = true;
            Close();
            Application.Current.Exit();
        }
        else
            await Dialogs.InfoAsync("Could not start the installer", launch.Message ?? "Unknown error.", Content.XamlRoot);
    }

    private void UpdateBar_Close(InfoBar sender, object args)
    {
        // Remember the dismissal so we don't nag about this same version again. Stored exactly as
        // the silent check compares it (result.Latest.ToString()): the version used to be scraped
        // out of the message with an x.y.z pattern, so a manifest version of "0.2" was never
        // remembered and "0.1.29.0" was stored as "0.1.29", and the bar came back every launch.
        if (_update?.Latest is { } latest)
        {
            AppSettings.Current.DismissedUpdateVersion = latest.ToString();
            AppSettings.Current.Save();
        }
    }

    /// <summary>Select a nav item by tag (used by in-page links, e.g. Home → Tweaks).</summary>
    public void Navigate(string tag)
    {
        // Settings is the NavigationView's own footer item, not one of MenuItems.
        var target = tag == "settings"
            ? Nav.SettingsItem as NavigationViewItem
            : Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string?)i.Tag == tag);
        if (target is null) return;
        // SelectionChanged runs inside this assignment; the flag tells it the change came from code.
        _selectingFromCode = true;
        try { Nav.SelectedItem = target; }
        finally { _selectingFromCode = false; }
    }

    public void ApplyTheme()
    {
        if (Content is FrameworkElement root)
        {
            // QA helper: POWERX_THEME=Light or Dark shows that theme for this run only, without
            // touching the saved setting (screenshots of both themes).
            root.RequestedTheme = (Environment.GetEnvironmentVariable("POWERX_THEME") ?? AppSettings.Current.Theme) switch
            {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }
        ApplyCaptionColors();
    }

    /// <summary>
    /// The minimise, maximise and close buttons are drawn by Windows in Windows' theme, not in the
    /// one PowerX shows: with Windows light and PowerX dark they were black on near black. Coloured
    /// here for the theme on screen; in high contrast they go back to Windows' own colours.
    /// </summary>
    private void ApplyCaptionColors()
    {
        try
        {
            if (Content is not FrameworkElement root || !Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported()) return;
            var bar = AppWindow.TitleBar;
            if (AppResources.HighContrast)
            {
                bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = null;
                bar.ButtonInactiveForegroundColor = bar.ButtonHoverBackgroundColor = bar.ButtonPressedBackgroundColor = null;
                return;
            }
            // Fluent's text and subtle fill colours for each theme.
            byte v = root.ActualTheme == ElementTheme.Light ? (byte)0x00 : (byte)0xFF;
            var text = root.ActualTheme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A) : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = text;
            bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A);
            bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x18, v, v, v);
            bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0x10, v, v, v);
        }
        catch (Exception ex) { App.Log("CaptionColors", ex); }
    }

    public void ApplyBackdrop()
    {
        // Mica needs Windows 11, and neither material works without the compositor effects (a
        // remote session, or transparency effects turned off). An unsupported backdrop leaves
        // the window unpainted, so fall back from Mica to acrylic to a solid background.
        string wanted = AppSettings.Current.Backdrop;
        if (wanted is not ("Acrylic" or "None") && !Supported(Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported))
            wanted = "Acrylic";
        if (wanted == "Acrylic" && !Supported(Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported))
            wanted = "None";

        bool solid = wanted == "None";
        SystemBackdrop = wanted switch
        {
            "Acrylic" => new DesktopAcrylicBackdrop(),
            "None" => null,
            _ => new MicaBackdrop(),
        };
        // With no system backdrop the root would be unpainted — give it an opaque
        // theme background. With Mica/Acrylic it must stay transparent to show through.
        if (Content is Panel rootPanel)
            rootPanel.Background = solid
                ? (Brush)AppResources.Get("ApplicationPageBackgroundThemeBrush")
                : null;
    }

    private static bool Supported(Func<bool> check)
    {
        try { return check(); }
        catch (Exception ex) { App.Log("Backdrop", ex); return false; }
    }

    /// <summary>Set by <see cref="Navigate"/> so the selection it causes is scrolled to the middle of the pane.</summary>
    private bool _selectingFromCode;

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // A selection made from code (Ctrl+K, Ctrl+1..6, a link on a page, the start page setting)
        // can be an item scrolled out of the pane; bring it into view so the highlight is visible.
        // Low priority, after layout: at startup the container has not been arranged yet. An item
        // selected from code is centred in the pane (scrolling "just enough" left the first row cut
        // in half under the search box); a click only scrolls if the item isn't fully visible, so
        // the list doesn't move under the pointer.
        bool fromCode = _selectingFromCode;
        // An item below the fold may not have a realized container yet.
        var item = args.SelectedItemContainer as NavigationViewItem ?? args.SelectedItem as NavigationViewItem;
        if (item is { } container)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (fromCode)
                    container.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
                else
                    container.StartBringIntoView();
            });

        if (args.IsSettingsSelected)
        {
            ShowVisited("settings");
            ContentFrame.Navigate(typeof(SettingsPage), null, new EntranceNavigationTransitionInfo());
            return;
        }

        if (item?.Tag is not string tag) return;
        ShowVisited(tag);
        var page = tag switch
        {
            "home" => typeof(HomePage),
            "health" => typeof(HealthCheckPage),
            "processes" => typeof(ProcessesPage),
            "cpu" => typeof(CpuPage),
            "memory" => typeof(MemoryPage),
            "disk" => typeof(DiskPage),
            "gpu" => typeof(GpuPage),
            "temps" => typeof(TemperaturePage),
            "network" => typeof(NetworkPage),
            "firewall" => typeof(FirewallPage),
            "startup" => typeof(StartupPage),
            "tasks" => typeof(TasksPage),
            "services" => typeof(ServicesPage),
            "drivers" => typeof(DriversPage),
            "events" => typeof(EventLogPage),
            "programs" => typeof(ProgramsPage),
            "tweaks" => typeof(TweaksPage),
            "debloat" => typeof(DebloatPage),
            "repair" => typeof(RepairPage),
            "crashes" => typeof(CrashPage),
            "security" => typeof(SecurityPage),
            "tools" => typeof(ToolsPage),
            "storage" => typeof(StoragePage),
            "reliability" => typeof(ReliabilityPage),
            "cleanup" => typeof(CleanupPage),
            "changes" => typeof(ChangesPage),
            "history" => typeof(HistoryPage),
            _ => typeof(HomePage),
        };

        try
        {
            if (ContentFrame.CurrentSourcePageType != page)
                ContentFrame.Navigate(page, null, new EntranceNavigationTransitionInfo());
        }
        catch (Exception ex)
        {
            App.Log("Navigate", ex);
        }
    }
}
