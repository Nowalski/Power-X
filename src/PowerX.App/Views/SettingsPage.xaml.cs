using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;

namespace PowerX.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loaded;

    public SettingsPage()
    {
        InitializeComponent();

        PageLayout.LeftCap(this, Root, 900);

        var s = AppSettings.Current;
        StartPageBox.SelectedIndex = Math.Max(0, StartPageBox.Items.Cast<ComboBoxItem>()
            .ToList().FindIndex(i => (string)i.Tag == s.StartPage));
        ThemeBox.SelectedIndex = s.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
        BackdropBox.SelectedIndex = s.Backdrop switch { "Acrylic" => 1, "None" => 2, _ => 0 };
        BuildAccentSwatches(s.Accent);
        IntervalBox.SelectedIndex = s.SamplingMs switch { 500 => 0, 2000 => 2, 5000 => 3, _ => 1 };
        ThrottleSwitch.IsOn = s.BackgroundThrottle;
        ConfirmSwitch.IsOn = s.ConfirmProcessActions;
        AutoUpdateSwitch.IsOn = s.AutoCheckUpdates;
        UpdateCheckStatus.Text = UpdateStatusText(s);

        var info = SystemInfoProvider.Collect();
        var ver = typeof(SettingsPage).Assembly.GetName().Version;
        AboutText.Text = $"PowerX {ver?.ToString(3)} · {(info.IsElevated ? "running as administrator" : "not elevated, some features are off")}";
        AboutRuntime.Text = $"{info.WindowsEdition} build {info.BuildString} · {info.Architecture} · .NET {Environment.Version}";
        _loaded = true;
    }

    private void OpenHistory_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => App.Window?.Navigate("history");

    /// <summary>
    /// The update line under "Check now". A failed check does not count as a check (MainWindow
    /// only stamps LastUpdateCheck on success), so a failure is reported as one, together with
    /// when the last check that did work was.
    /// </summary>
    internal static string UpdateStatusText(AppSettings s)
    {
        bool everOk = s.LastUpdateCheck != DateTimeOffset.MinValue;
        if (s.LastUpdateFailure > s.LastUpdateCheck)
            return $"The last check, {s.LastUpdateFailure.LocalDateTime:g}, failed"
                 + (string.IsNullOrWhiteSpace(s.LastUpdateError) ? "." : $": {s.LastUpdateError.TrimEnd('.')}.")
                 + (everOk ? $" Last successful check {s.LastUpdateCheck.LocalDateTime:g}." : "");
        return everOk ? $"Last checked {s.LastUpdateCheck.LocalDateTime:g}" : "Never checked";
    }

    // Opened through the shell so the browser runs with normal rights, not PowerX's elevated ones.
    private async void OpenProject_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        await OpenUnelevated("https://github.com/Nowalski/Power-X", "Could not open the project page");

    private async void OpenNotices_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        // The viewer for a .md file is usually an editor; it must not inherit PowerX's elevation.
        await OpenUnelevated(File.Exists(path) ? path : "https://github.com/Nowalski/Power-X/blob/main/THIRD-PARTY-NOTICES.md",
            "Could not open the notices");
    }

    /// <summary>Open a link or document with the user's normal rights, and say so if it failed.</summary>
    private async Task OpenUnelevated(string target, string failureTitle)
    {
        var r = PowerX.Core.Processes.ShellLauncher.Open(target);
        if (r.Success) return;
        App.Log("Settings.Open", new InvalidOperationException($"{target}: {r.Message}"));
        try { await Info(failureTitle, $"{target}\n\n{r.Message}"); }
        catch (Exception ex) { App.Log("Settings.Open", ex); }
    }

    private void StartPage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || StartPageBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        AppSettings.Current.StartPage = tag;
        AppSettings.Current.Save();
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded) return;
        var s = AppSettings.Current;
        s.Theme = ThemeBox.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" };
        s.Save();
        App.Window?.ApplyTheme();
    }

    private void Backdrop_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || (BackdropBox.SelectedItem as ComboBoxItem)?.Tag is not string tag) return;
        AppSettings.Current.Backdrop = tag;
        AppSettings.Current.Save();
        App.Window?.ApplyBackdrop();
    }

    private static readonly (string Name, string Hex)[] AccentPresets =
    [
        ("System", "System"),
        ("Violet", "6A4CF5"),
        ("Blue", "2563EB"),
        ("Teal", "0D9488"),
        ("Green", "16A34A"),
        ("Amber", "D97706"),
        ("Rose", "E11D48"),
        ("Slate", "475569"),
    ];

    private void BuildAccentSwatches(string current)
    {
        AccentSwatches.Children.Clear();
        foreach (var (name, hex) in AccentPresets)
        {
            bool selected = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase)
                            || (hex == "System" && (string.IsNullOrWhiteSpace(current) || current.Equals("System", StringComparison.OrdinalIgnoreCase)));

            Brush fill = hex == "System"
                ? (Brush)AppResources.Get("ControlFillColorDefaultBrush")
                : new SolidColorBrush(Hex(hex));

            var dot = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = fill,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = (Brush)AppResources.Get(selected ? "AccentTextFillColorPrimaryBrush" : "CardStrokeColorDefaultBrush"),
            };
            if (hex == "System")
                dot.Child = new TextBlock { Text = "A", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var btn = new Button
            {
                Padding = new Thickness(3),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = dot,
                Tag = hex,
            };
            ToolTipService.SetToolTip(btn, name);
            // Colour-only swatch: give it a spoken name, including which one is current.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, selected ? name + " (selected)" : name);
            btn.Click += Accent_Click;
            AccentSwatches.Children.Add(btn);
        }
    }

    private void Accent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string hex }) return;
        AppSettings.Current.Accent = hex;
        AppSettings.Current.Save();
        // Live: recolours the accent brushes every control already uses (see AccentTheme).
        AccentTheme.Apply();
        var focus = ((Button)sender).FocusState;
        BuildAccentSwatches(hex);
        // The swatches were rebuilt, so the focused one is gone: hand focus to its replacement,
        // or the next Tab press starts again from the top of the page.
        if (AccentSwatches.Children.OfType<Button>().FirstOrDefault(b => (string)b.Tag == hex) is { } again)
            again.Loaded += (_, _) => again.Focus(focus == FocusState.Unfocused ? FocusState.Programmatic : focus);
    }

    private static Windows.UI.Color Hex(string hex)
    {
        var v = uint.Parse(hex, System.Globalization.NumberStyles.HexNumber);
        return Windows.UI.Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    private void Interval_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || (IntervalBox.SelectedItem as ComboBoxItem)?.Tag is not string tag) return;
        var s = AppSettings.Current;
        s.SamplingMs = int.Parse(tag);
        s.Save();
        TelemetryHub.Instance.Interval = TimeSpan.FromMilliseconds(s.SamplingMs);
    }

    private void Throttle_Toggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_loaded) return;
        AppSettings.Current.BackgroundThrottle = ThrottleSwitch.IsOn;
        AppSettings.Current.Save();
        if (!ThrottleSwitch.IsOn) TelemetryHub.Instance.Active = true;
    }

    private void Confirm_Toggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_loaded) return;
        AppSettings.Current.ConfirmProcessActions = ConfirmSwitch.IsOn;
        AppSettings.Current.Save();
    }

    private void AutoUpdate_Toggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_loaded) return;
        AppSettings.Current.AutoCheckUpdates = AutoUpdateSwitch.IsOn;
        AppSettings.Current.Save();
    }

    private async void CheckUpdates_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateCheckStatus.Text = "Checking…";
        try
        {
            if (App.Window is not null) await App.Window.CheckForUpdatesAsync(silent: false);
        }
        catch (Exception ex)
        {
            // Without this the button stayed off and the line said "Checking…" for good.
            App.Log("Settings.CheckUpdates", ex);
        }
        finally
        {
            UpdateCheckStatus.Text = UpdateStatusText(AppSettings.Current);
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void Report_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (Services.DemoData.RefuseChanges()) return;
        ReportButton.IsEnabled = false;
        ReportButton.Content = "Building…";
        string md;
        try
        {
            md = await Task.Run(() => SystemReport.BuildMarkdown());
        }
        catch (Exception ex)
        {
            App.Log("SystemReport", ex);
            await Info("Could not build the report", ex.Message);
            return;
        }
        finally
        {
            ReportButton.IsEnabled = true;
            ReportButton.Content = "Create";
        }

        // No MinWidth: a ContentDialog clamps its content to ContentDialogMaxWidth (548 by
        // default), and the old MinWidth of 560 put the box's right edge and its scrollbar past
        // that, where they were clipped. The dialog is allowed to be wider instead (below), and
        // the box stretches to whatever width the dialog has.
        var box = new TextBox
        {
            Text = md, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), FontSize = 12,
            Height = 420, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);

        var dialog = new ContentDialog
        {
            Title = "System report",
            Content = box,
            PrimaryButtonText = "Save to Desktop",
            SecondaryButtonText = "Copy",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;   // as ProcessesPage.ShowDetails does

        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;   // stay open, so the report can still be read or saved
            Services.Clip.SetText(md);
            dialog.SecondaryButtonText = "Copied";
        };

        if (await Services.Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                $"PowerX-report-{DateTime.Now:yyyy-MM-dd-HHmm}.md");
            // Off the UI thread: Desktop may be a OneDrive folder. Through a new file and a rename,
            // because the name is predictable and a link planted at it would send an elevated write
            // into whatever it points at.
            await Task.Run(() => SafeFile.ReplaceText(path, md));
            // Opened unelevated: the .md viewer is usually an editor, which should not
            // run as administrator just because PowerX does.
            var opened = PowerX.Core.Processes.ShellLauncher.Open(path);
            if (!opened.Success)
                await Info("Report saved", $"Saved to {path}, but it could not be opened: {opened.Message}");
        }
        catch (Exception ex)
        {
            App.Log("SystemReport.Save", ex);
            await Info("Could not save the report", ex.Message);
        }
    }

    private Task Info(string title, string body) => Services.Dialogs.InfoAsync(title, body, XamlRoot);

    private async void OpenLogs_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        // A failure here only shows up in the Open below, which reports it.
        try { Directory.CreateDirectory(AppSettings.LogFolder); }
        catch (Exception ex) { App.Log("OpenLogs", ex); }
        await OpenUnelevated(AppSettings.LogFolder, "Could not open the logs folder");
    }

    private async void RestoreTweaks_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (Services.DemoData.RefuseChanges()) return;
        // The same one-at-a-time rule as the Tweaks page: a profile still applying there would
        // otherwise race this restore over the same registry values. Taken before the question
        // is asked, so a double click cannot run the restore twice either.
        if (!Services.TweakSession.TryBegin("Restoring all PowerX tweaks…"))
        {
            await Info("A tweak change is still running", "Wait for it to finish (see the Tweaks page), then try again.");
            return;
        }
        var trigger = sender as Control;
        if (trigger is not null) trigger.IsEnabled = false;
        try
        {
            var engine = new TweakEngine(TweakCatalog.Default);
            // Reads every tweak's registry values and services, so not on the UI thread.
            var applied = await Task.Run(() => engine.RestoreTargets());
            if (applied.Count == 0)
            {
                await Info("Nothing to restore", "No tweak that PowerX applied is still on. Settings that Windows or another tool turned on are left as they are.");
                return;
            }

            if (!await Services.Dialogs.ConfirmAsync("Restore Windows defaults",
                    $"Revert {applied.Count} applied tweak{Fmt.S(applied.Count)} back to the Windows default?",
                    "Restore", destructive: true, XamlRoot)) return;

            var result = await Task.Run(() => engine.ApplyMany(applied, ChangeAction.Revert));
            string failureDetails = result.Failed > 0
                ? "\n\n" + string.Join("\n", result.Records
                    .Where(r => !r.Success)
                    .Select(r => $"{r.TweakName}: {r.Message ?? "Unknown error."}"))
                : "";
            // No page XamlRoot: the user may be somewhere else by the time it finishes.
            await Services.Dialogs.InfoAsync(result.Failed > 0 ? "Restore finished with failures" : "Restore complete",
                $"{result.Succeeded} reverted, {result.AlreadyConfigured} already default, {result.Failed} failed."
                + (result.Restart.Sentence() is { } needs ? "\n\n" + needs : "")
                + failureDetails);
        }
        catch (Exception ex)
        {
            App.Log("Settings.RestoreTweaks", ex);
            await Info("Could not restore the tweaks", ex.Message);
        }
        finally
        {
            Services.TweakSession.End();
            if (trigger is not null) trigger.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- share this setup

    private nint Hwnd => App.Window is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : 0;

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Services.DemoData.RefuseChanges()) return;
        ExportButton.IsEnabled = false;
        try
        {
            var bundle = await Task.Run(ConfigBundleService.Export);
            if (bundle.AppliedTweaks.Count == 0)
            {
                await Info("Nothing to export", "No PowerX tweaks are currently applied, so there is nothing to share yet.");
                return;
            }

            string? path = Services.NativeFileDialog.SaveFile(Hwnd,
                $"powerx-setup-{DateTime.Now:yyyy-MM-dd}.json", "json", "Save the setup file");
            if (string.IsNullOrEmpty(path)) return;

            // The suggested name is predictable, so no writing through whatever is already there.
            string json = ConfigBundleService.ToJson(bundle);
            await Task.Run(() => SafeFile.ReplaceText(path, json));
            await Info("Exported", $"Saved {bundle.AppliedTweaks.Count} tweak{Fmt.S(bundle.AppliedTweaks.Count)} to\n{path}");
        }
        catch (Exception ex)
        {
            App.Log("Config.Export", ex);
            await Info("Export failed", ex.Message);
        }
        finally { ExportButton.IsEnabled = true; }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (Services.DemoData.RefuseChanges()) return;
        ImportButton.IsEnabled = false;
        try
        {
            string? path = Services.NativeFileDialog.PickFile(Hwnd, "Choose a PowerX setup file");
            if (string.IsNullOrEmpty(path)) return;

            var bundle = ConfigBundleService.FromJson(await File.ReadAllTextAsync(path));
            if (bundle is null) { await Info("Not a setup file", "That file is not a PowerX setup export."); return; }

            // Planning reads the state of every tweak in the file, so it is off the UI thread too.
            var plan = await Task.Run(() => ConfigBundleService.Plan(bundle,
                bundle.RemovedApps.Count == 0 ? [] : new PowerX.Core.Debloat.AppInventory().Enumerate()
                    .Select(a => new InstalledAppLite(a.DisplayName, a.PackageFamilyName, !a.CanRemove))
                    .ToList()));

            if (!plan.AnyAction)
            {
                await Info("Nothing to do",
                    (plan.TweaksAlreadyApplied.Count > 0 && plan.Warnings.Count == 0
                        ? "Every tweak in this setup is already applied here."
                        : "There is nothing in this setup to apply on this PC.")
                    + (plan.Warnings.Count > 0 ? "\n\n" + string.Join("\n", plan.Warnings) : ""));
                return;
            }

            var body = new StackPanel { Spacing = 6 };
            void Section(string title, IReadOnlyList<BundlePlanItem> items)
            {
                if (items.Count == 0) return;
                body.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                foreach (var it in items)
                    body.Children.Add(new TextBlock { Text = "  " + it.Label, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            }
            int normal = plan.TweaksToApply.Count, risky = plan.RiskyTweaks.Count;
            Section($"Apply {normal} tweak{Fmt.S(normal)}", plan.TweaksToApply);
            Section($"Need a separate yes ({risky}): lower a security protection or hard to undo", plan.RiskyTweaks);
            Section($"Already applied ({plan.TweaksAlreadyApplied.Count})", plan.TweaksAlreadyApplied);
            Section($"Review {plan.AppsToRemove.Count} app{Fmt.S(plan.AppsToRemove.Count)} on Debloat. Import leaves apps installed.", plan.AppsToRemove);
            foreach (var w in plan.Warnings)
                body.Children.Add(new TextBlock { Text = w, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)AppResources.Get("SystemFillColorCautionBrush") });

            var dlg = new ContentDialog
            {
                Title = "Import setup",
                Content = new ScrollViewer { Content = body, MaxHeight = 380 },
                // Nothing to apply: one Close button, not a Close beside a Cancel that do the same.
                PrimaryButtonText = risky > 0 ? "Continue" : normal > 0 ? $"Apply {normal} tweak{Fmt.S(normal)}" : "",
                CloseButtonText = normal + risky > 0 ? "Cancel" : "Close",
                DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
            };
            if (await Services.Dialogs.ShowAsync(dlg) != ContentDialogResult.Primary || normal + risky == 0) return;

            // A setup file can come from anyone, so the tweaks that switch off a protection (UAC,
            // Defender, the firewall, SmartScreen...) or are hard to undo get their own dialog:
            // listed by name, applied only when the box is ticked, and Cancel is the default.
            bool includeRisky = false;
            if (risky > 0)
            {
                var list = new StackPanel { Spacing = 6 };
                list.Children.Add(new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"This setup file also turns on {risky} tweak{Fmt.S(risky)} that lower{(risky == 1 ? "s" : "")} a Windows security protection or {(risky == 1 ? "is" : "are")} hard to undo. "
                         + "They are skipped unless you tick the box below. Only apply them if you trust whoever made this file.",
                });
                foreach (var it in plan.RiskyTweaks)
                {
                    list.Children.Add(new TextBlock { Text = it.Label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    list.Children.Add(new TextBlock { Text = it.Detail, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                }
                var agree = new CheckBox { Content = $"Apply {(risky == 1 ? "this tweak" : $"these {risky} tweaks")}" };
                list.Children.Add(agree);
                if (normal > 0)
                    list.Children.Add(new TextBlock
                    {
                        Text = $"Choose “Skip these” to apply only the other {normal} tweak{Fmt.S(normal)}.",
                        TextWrapping = TextWrapping.Wrap,
                    });

                var riskDlg = new ContentDialog
                {
                    Title = "Review higher-risk tweaks",
                    Content = new ScrollViewer { Content = list, MaxHeight = 380 },
                    PrimaryButtonText = $"Apply {normal + risky} tweak{Fmt.S(normal + risky)}",
                    IsPrimaryButtonEnabled = false,
                    SecondaryButtonText = normal > 0 ? "Skip these" : "",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
                };
                agree.Checked += (_, _) => riskDlg.IsPrimaryButtonEnabled = true;
                agree.Unchecked += (_, _) => riskDlg.IsPrimaryButtonEnabled = false;
                var choice = await Services.Dialogs.ShowAsync(riskDlg);
                includeRisky = choice == ContentDialogResult.Primary && agree.IsChecked == true;
                if (!includeRisky && (choice != ContentDialogResult.Secondary || normal == 0)) return;
            }

            if (!Services.TweakSession.TryBegin("Applying an imported setup…"))
            {
                await Info("A tweak change is still running", "Wait for it to finish, then import again.");
                return;
            }
            PowerX.Core.Transactions.TransactionResult result;
            try { result = await Task.Run(() => ConfigBundleService.ApplyTweaks(plan, includeRisky)); }
            finally { Services.TweakSession.End(); }
            string failed = string.Join("\n", result.Records.Where(r => !r.Success)
                .Select(r => $"{r.TweakName}: {r.Message ?? "Unknown error."}"));
            // No page XamlRoot: the user may have left Settings while it applied.
            await Services.Dialogs.InfoAsync(result.Failed > 0 ? "Import finished with failures" : "Import complete",
                $"{result.Succeeded} applied, {result.AlreadyConfigured} already set, {result.Failed} failed."
                + (risky > 0 && !includeRisky ? $"\n\n{risky} tweak{Fmt.S(risky)} that lower{(risky == 1 ? "s" : "")} a protection or {(risky == 1 ? "is" : "are")} hard to undo {(risky == 1 ? "was" : "were")} skipped." : "")
                + (result.Restart.Sentence() is { } needs ? "\n\n" + needs : "")
                + (failed.Length > 0 ? "\n\n" + failed : "")
                + (plan.AppsToRemove.Count > 0 ? $"\n\n{plan.AppsToRemove.Count} app{Fmt.S(plan.AppsToRemove.Count)} can be removed on the Debloat page." : ""));
        }
        catch (Exception ex)
        {
            App.Log("Config.Import", ex);
            await Info("Import failed", ex.Message);
        }
        finally { ImportButton.IsEnabled = true; }
    }
}
