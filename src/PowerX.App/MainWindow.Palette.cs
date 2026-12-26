using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PowerX.App.Services;
using PowerX.Core.Appearance;
using PowerX.Core.Diagnostics;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Windows.System;
using QuickActionsCore = PowerX.Core.Diagnostics.QuickActions;

namespace PowerX.App;

/// <summary>One entry in the command palette. <paramref name="Key"/> is stable across sessions
/// (a tweak's title flips between Apply and Revert, its key does not), so pins and recents are
/// stored by key.</summary>
public sealed record PaletteCommand(string Key, string Title, string Category, Func<Task> Run, string Keywords = "")
{
    /// <summary>The page's icon from the sidebar, or one for the kind of command.</summary>
    public string Glyph { get; init; } = "";
    public bool Pinned => AppSettings.Current.PinnedCommands.Contains(Key);
    public string PinGlyph => Pinned ? "" : "";   // filled / outline star
    public string PinTip => Pinned ? "Unpin" : "Pin to the top of this list and to Home";
    /// <summary>The group label shown on the right: Pinned / Recent win over the category.</summary>
    public string Badge { get; init; } = "";
    public string Shown => Badge.Length > 0 ? Badge : Category;

    /// <summary>What a screen reader calls the row: a list item is named by its data's text, and a
    /// record's own is all of its fields.</summary>
    public override string ToString() => $"{Title}, {Shown}";
}

public sealed partial class MainWindow
{
    private List<PaletteCommand>? _commands;

    private List<PaletteCommand> Commands => _commands ??= BuildCommands();

    // The recommended tweaks and whether each is applied, from the latest detection; null until
    // the first one finishes. Detecting reads the registry for each of ~100 tweaks, which ran on
    // the UI thread every time the palette opened (and on every Home visit with pins). It runs on
    // the thread pool now, as on Home, and the tweak commands follow when it finishes.
    private List<(TweakDefinition Def, bool On)>? _recommendedTweaks;
    private int _tweakDetectSeq, _tweakAppliedSeq;

    /// <summary>Detects the recommended tweaks' states off the UI thread. Returns true when the
    /// result differs from what the commands were built from (the commands are then rebuilt on
    /// next use). A detection that finishes after a newer one has been applied is dropped.</summary>
    private async Task<bool> RefreshTweakStatesAsync()
    {
        int seq = ++_tweakDetectSeq;
        List<(TweakDefinition Def, bool On)> fresh;
        try
        {
            fresh = (await TweakSession.DetectAsync())
                .Where(s => s.Definition.Recommended)
                .Select(s => (s.Definition, s.State == TweakState.Applied))
                .ToList();
        }
        catch (Exception ex)
        {
            App.Log("Palette.Tweaks", ex);
            return false;
        }
        if (seq < _tweakAppliedSeq) return false;
        _tweakAppliedSeq = seq;
        bool changed = _recommendedTweaks is null
            || !_recommendedTweaks.Select(t => (t.Def.Id, t.On)).SequenceEqual(fresh.Select(t => (t.Def.Id, t.On)));
        _recommendedTweaks = fresh;
        if (changed) _commands = null;
        return changed;
    }

    /// <summary>Refreshes the tweak states and, when a label changed, the open palette's list (the
    /// highlighted command stays highlighted) and Home's pinned buttons.</summary>
    private async Task RefreshTweakCommandsAsync()
    {
        if (!await RefreshTweakStatesAsync()) return;
        if (PaletteOverlay.Visibility == Visibility.Visible)
        {
            string? key = (PaletteList.SelectedItem as PaletteCommand)?.Key;
            FilterPalette(PaletteBox.Text);
            if (key is not null && PaletteList.ItemsSource is List<PaletteCommand> shown)
            {
                int i = shown.FindIndex(c => c.Key == key);
                if (i >= 0) PaletteList.SelectedIndex = i;
            }
        }
        PinsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every page, as (title, tag, extra search words). Also used for the Home page's pins.</summary>
    internal static readonly (string Title, string Tag, string Keywords)[] Pages =
    [
        ("Home", "home", "overview dashboard"), ("Health check", "health", "scan problems"),
        ("Processes", "processes", "task manager kill end"), ("CPU", "cpu", "processor cores"),
        ("Memory", "memory", "ram"), ("Disk", "disk", "drive ssd read write activity"), ("GPU", "gpu", "graphics video vram"),
        ("Temperatures", "temps", "thermal heat"), ("Network", "network", "ping dns connections adapters ports"),
        ("Reliability", "reliability", "stability uptime restarts shutdowns updates reliability monitor"),
        ("Crash insights", "crashes", "bsod blue screen dump"), ("Event log", "events", "errors warnings"),
        ("Drivers", "drivers", "devices"), ("What changed", "changes", "snapshot diff"),
        ("Startup", "startup", "boot autostart"), ("Scheduled tasks", "tasks", "task scheduler"),
        ("Services", "services", "service"), ("Tweaks", "tweaks", "optimize privacy"),
        ("Debloat", "debloat", "remove apps"), ("Change history", "history", "undo revert log"),
        ("Programs", "programs", "uninstall installed apps"), ("Firewall", "firewall", "rules ports"),
        ("Security", "security", "defender antivirus"), ("Tools", "tools", "power plan windows update restore point battery file in use locked"),
        ("Cleanup", "cleanup", "disk temp cache free space winsxs junk"), ("Storage explorer", "storage", "disk space large files"),
        ("Repair", "repair", "diagnostics sfc dism chkdsk fix memory test"), ("Settings", "settings", "preferences theme"),
    ];

    private List<PaletteCommand> BuildCommands()
    {
        var list = new List<PaletteCommand>();
        var icons = Nav.MenuItems.OfType<NavigationViewItem>()
            .Where(i => i.Tag is string && i.Icon is FontIcon)
            .ToDictionary(i => (string)i.Tag, i => ((FontIcon)i.Icon).Glyph);
        const string gear = "\uE713", bolt = "\uE945";

        foreach (var (title, tag, keywords) in Pages)
            list.Add(new("nav:" + tag, $"Go to {title}", "Page", () => { Navigate(tag); return Task.CompletedTask; }, keywords) { Glyph = icons.GetValueOrDefault(tag, gear) });

        void Act(string key, string title, Func<PowerX.Core.Processes.ActionResult> run, string keywords = "") =>
            list.Add(new("act:" + key, title, "Action", async () =>
            {
                if (DemoData.RefuseChanges()) return;
                var r = await Task.Run(run);
                if (!r.Success) await Toast($"{title} failed", r.Message);
            }, keywords) { Glyph = bolt });

        Act("explorer", "Restart Explorer", QuickActionsCore.RestartExplorer, "taskbar frozen");
        Act("dns", "Flush DNS cache", QuickActionsCore.FlushDns, "network");
        list.Add(new("act:recycle", "Empty Recycle Bin", "Action", async () =>
        {
            if (DemoData.RefuseChanges()) return;
            if (!await Confirm("Empty Recycle Bin?", "Everything in the Recycle Bin is deleted permanently.", "Empty")) return;
            var r = await Task.Run(QuickActionsCore.EmptyRecycleBin);
            if (!r.Success) await Toast("Empty Recycle Bin failed", r.Message);
        }, "trash delete") { Glyph = bolt });
        void Settings(string key, string title, string uri, string keywords = "") =>
            list.Add(new("set:" + key, title, "Windows settings", async () =>
            {
                // Through ShellLauncher itself: QuickActions.OpenSettings takes ms-settings: links
                // only, so "Open Windows Security" was refused, and as its answer was not looked at
                // the command did nothing at all.
                var r = await Task.Run(() => PowerX.Core.Processes.ShellLauncher.Open(uri));
                if (!r.Success) await Toast($"{title} failed", r.Message);
            }, keywords) { Glyph = gear });
        Settings("wu", "Open Windows Update", "ms-settings:windowsupdate", "patch");
        Settings("startup", "Open Startup apps settings", "ms-settings:startupapps", "boot");
        Settings("apps", "Open Installed apps", "ms-settings:appsfeatures", "uninstall programs");
        Settings("power", "Open Power & battery settings", "ms-settings:powersleep", "sleep energy");
        Settings("storage", "Open Storage settings", "ms-settings:storagesense", "disk space storage sense");
        Settings("display", "Open Display settings", "ms-settings:display", "monitor resolution scale");
        Settings("sound", "Open Sound settings", "ms-settings:sound", "audio");
        Settings("defender", "Open Windows Security", "windowsdefender:", "antivirus");
        list.Add(new("act:sysinfo", "Copy system info", "Action", async () =>
        {
            if (!Services.Clip.SetText(Views.HomePage.SystemInfoText()))
                await Toast("Copy system info failed", "Another app is holding the clipboard. Try again.");
        }, "specs clipboard") { Glyph = bolt });
        list.Add(new("act:fileuse", "Find what is using a file", "Action", () => { Navigate("tools"); return Task.CompletedTask; }, "locked in use open cannot delete unlock handle") { Glyph = bolt });
        list.Add(new("act:updates", "Check for PowerX updates", "Action", () => CheckForUpdatesAsync(silent: false), "version") { Glyph = bolt });

        // toggle recommended tweaks straight from the palette (states detected off the UI thread)
        foreach (var (def, applied) in _recommendedTweaks ?? Enumerable.Empty<(TweakDefinition Def, bool On)>())
        {
            bool on = applied;
            list.Add(new("tweak:" + def.Id, $"{(on ? "Revert" : "Apply")} tweak: {def.Name}", "Tweak", async () =>
            {
                if (DemoData.RefuseChanges()) return;
                // The label was decided when the list was built; the tweak may have been changed
                // on the Tweaks page since. Act on its state now (a pinned button on Home runs this
                // too), so "Apply" never re-applies an applied tweak.
                var current = await Task.Run(() => new TweakEngine(TweakCatalog.Default).GetAllStatus()
                    .FirstOrDefault(x => x.Definition.Id == def.Id));
                if (current is not null) on = current.State == TweakState.Applied;
                // One tweak change at a time across the app (a profile may be applying on Tweaks).
                if (!TweakSession.TryBegin($"{(on ? "Reverting" : "Applying")} {def.Name}"))
                {
                    await Toast("A tweak change is still running", "Wait for it to finish on the Tweaks page, then try again.");
                    return;
                }
                try
                {
                    var rec = await Task.Run(() => new TweakEngine(TweakCatalog.Default)
                        .Execute(def.Id, on ? ChangeAction.Revert : ChangeAction.Apply));
                    if (!rec.Success) await Toast("Tweak failed", rec.Message);
                }
                finally { TweakSession.End(); }
                await RefreshTweakStatesAsync();
                _commands = null; // rebuild so the label flips
                // Home's pinned buttons too: run from there, the button went on saying "Apply"
                // for a tweak it had just applied.
                PinsChanged?.Invoke(this, EventArgs.Empty);
            }) { Glyph = icons.GetValueOrDefault("tweaks", gear) });
        }

        return list;
    }

    /// <summary>The pinned commands, in pin order, for the Home page.</summary>
    internal IReadOnlyList<PaletteCommand> PinnedCommands()
    {
        // Rebuilt, as when the palette opens: a pinned tweak's "Apply" or "Revert" label was
        // otherwise the one from whenever the list was last built, from before a change on the
        // Tweaks page or in Settings.
        // The tweak states are re-detected off the UI thread; if a label changed, PinsChanged
        // fires and Home asks again.
        // Only when a tweak is pinned: no other command's label depends on them.
        _commands = null;
        if (AppSettings.Current.PinnedCommands.Any(k => k.StartsWith("tweak:", StringComparison.Ordinal)))
            _ = RefreshTweakCommandsAsync();
        var byKey = Commands.ToDictionary(c => c.Key);
        return AppSettings.Current.PinnedCommands.Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
    }

    /// <summary>Run a command by key (Home's pinned buttons).</summary>
    internal Task RunCommand(string key) =>
        Commands.FirstOrDefault(c => c.Key == key) is { } c ? Execute(c) : Task.CompletedTask;

    private void Palette_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (DialogOpen()) return;   // it would open behind the dialog
        TogglePalette();
    }

    private void Palette_Click(object sender, RoutedEventArgs e) => TogglePalette();

    /// <summary>Ctrl+F: put the cursor in the page's own search or filter box, the way Explorer
    /// and Task Manager do. Pages name that box "Filter" (or "ConnFilter", "EnvFilter").</summary>
    private void Find_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (PaletteOverlay.Visibility == Visibility.Visible || DialogOpen()) return;
        if (ContentFrame.Content is not FrameworkElement page) return;
        if (FindFilterBox(page) is { } box)
        {
            box.Focus(FocusState.Keyboard);
            box.SelectAll();
            args.Handled = true;
        }
    }

    private static TextBox? FindFilterBox(DependencyObject root)
    {
        int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is TextBox { IsEnabled: true, Visibility: Visibility.Visible } tb && IsFilterBox(tb))
                return tb;
            if (FindFilterBox(child) is { } found) return found;
        }
        return null;
    }

    private static bool IsFilterBox(TextBox tb) =>
        tb.Name.EndsWith("Filter", StringComparison.Ordinal) || tb.Name == "Search";

    /// <summary>Escape in a page's search or filter box clears it, the way Explorer's search box
    /// does, for every page at once. Hooked on the frame, so the palette (a sibling overlay) and
    /// dialogs (popups) never route their keys through here; an empty box lets the key go on.
    /// Registered with handledEventsToo, as a TextBox may mark keys it has seen as handled.</summary>
    private void ContentFrame_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        if (PaletteOverlay.Visibility == Visibility.Visible) return;
        if (e.OriginalSource is not TextBox { IsReadOnly: false } tb || !IsFilterBox(tb) || tb.Text.Length == 0) return;
        tb.Text = "";   // raises TextChanged, so the page re-filters through its usual handler
        e.Handled = true;
    }

    /// <summary>The window's shortcuts still arrive while a dialog is up; nothing behind it should move.</summary>
    private bool DialogOpen() =>
        Content?.XamlRoot is { } root && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Any(p => p.Child is ContentDialog);

    /// <summary>F5: the page's own Refresh or Rescan button, the way Explorer and browsers
    /// reload. Pressed through the button (its automation peer), so a page that disables the
    /// button while it is busy is not asked to load twice, and pages without one ignore the key.</summary>
    private void Refresh_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Not behind a dialog: the page would reload under a question about what is on it.
        if (PaletteOverlay.Visibility == Visibility.Visible || DialogOpen()) return;
        if (ContentFrame.Content is not FrameworkElement page) return;
        if (FindRefreshButton(page) is { } button)
        {
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button).Invoke();
            args.Handled = true;
        }
    }

    private static Button? FindRefreshButton(DependencyObject root)
    {
        int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Button { IsEnabled: true, Visibility: Visibility.Visible } b &&
                (b.Name == "RefreshButton" || b.Name == "RescanButton"))
                return b;
            if (FindRefreshButton(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>Ctrl+1 to Ctrl+6: the first page of each sidebar group.</summary>
    private void Jump_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        string? tag = sender.Key switch
        {
            VirtualKey.Number1 => "home",
            VirtualKey.Number2 => "processes",
            VirtualKey.Number3 => "reliability",
            VirtualKey.Number4 => "startup",
            VirtualKey.Number5 => "programs",
            VirtualKey.Number6 => "cleanup",
            _ => null,
        };
        if (tag is null) return;
        args.Handled = true;
        if (DialogOpen()) return;
        // Pressed with the palette open (its box has the focus), the page changed behind the
        // overlay, which stayed up over it.
        ClosePalette();
        Navigate(tag);
    }

    /// <summary>Clicking the sidebar's search box opens the palette. Tabbing onto it does not: the
    /// palette opened on every pass, so the keyboard could not get past the box to the pages below
    /// it. There, typing or Enter opens it.</summary>
    private void PaletteEntry_GotFocus(object sender, RoutedEventArgs e)
    {
        if ((e.OriginalSource as Control)?.FocusState == FocusState.Keyboard) return;
        OpenPalette();
    }

    private void PaletteEntry_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (sender.Text.Length == 0) return;   // also our own clearing below
        string typed = sender.Text;
        sender.Text = "";
        OpenPalette(typed);
    }

    private void PaletteEntry_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => OpenPalette();

    private void TogglePalette()
    {
        if (PaletteOverlay.Visibility == Visibility.Visible) ClosePalette();
        else OpenPalette();
    }

    private Control? _focusBeforePalette;
    private FocusState _focusStateBefore;

    private void OpenPalette(string text = "")
    {
        if (PaletteOverlay.Visibility == Visibility.Visible) return;
        _focusBeforePalette = Content.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        // Opened from the sidebar's search box: going back there would open it again.
        if (_focusBeforePalette is { } f && IsInside(f, PaletteEntry)) _focusBeforePalette = null;
        _focusStateBefore = _focusBeforePalette?.FocusState ?? FocusState.Unfocused;
        PaletteOverlay.Visibility = Visibility.Visible;
        _commands = null;   // rebuild: tweak labels follow changes made elsewhere since the last open
        PaletteBox.Text = text;
        PaletteBox.Select(text.Length, 0);
        FilterPalette(text);
        PaletteBox.Focus(FocusState.Programmatic);
        _ = RefreshTweakCommandsAsync();
    }

    /// <summary>Hide the palette and put the keyboard focus back where it was, or on the current
    /// page's sidebar entry. Left to itself it went to whatever comes first in the window.</summary>
    private void ClosePalette()
    {
        if (PaletteOverlay.Visibility == Visibility.Collapsed) return;
        // A focus frame only where there was one: after typing, "programmatic" focus draws it too,
        // and a control nobody had tabbed to lit up.
        var state = _focusStateBefore == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Pointer;
        // Before hiding, or XAML moves the focus on its own first.
        if (_focusBeforePalette?.Focus(state) != true)
            (Nav.SelectedItem as Control)?.Focus(state);
        _focusBeforePalette = null;
        PaletteOverlay.Visibility = Visibility.Collapsed;
    }

    private static bool IsInside(DependencyObject? child, DependencyObject ancestor)
    {
        for (; child is not null; child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(child))
            if (ReferenceEquals(child, ancestor)) return true;
        return false;
    }

    private void PaletteOverlay_Tapped(object sender, TappedRoutedEventArgs e) => ClosePalette();

    /// <summary>Escape closes the palette wherever the focus is inside it. Only the search box
    /// listened, so after clicking a row or its pin, Escape did nothing.</summary>
    private void PaletteOverlay_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        ClosePalette();
        e.Handled = true;
    }

    private void PaletteCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true; // don't close when clicking inside

    private void PaletteBox_TextChanged(object sender, TextChangedEventArgs e) => FilterPalette(PaletteBox.Text);

    private void FilterPalette(string term)
    {
        term = term.Trim();
        var s = AppSettings.Current;
        List<PaletteCommand> shown;
        if (term.Length == 0)
        {
            // Empty box: pinned first, then recently used, then everything else in its usual order.
            var byKey = Commands.ToDictionary(c => c.Key);
            var pinned = s.PinnedCommands.Where(byKey.ContainsKey).Select(k => byKey[k] with { Badge = "Pinned" });
            var recent = s.RecentCommands.Where(k => byKey.ContainsKey(k) && !s.PinnedCommands.Contains(k))
                .Take(5).Select(k => byKey[k] with { Badge = "Recent" });
            var head = pinned.Concat(recent).ToList();
            var headKeys = head.Select(c => c.Key).ToHashSet();
            shown = head.Concat(Commands.Where(c => !headKeys.Contains(c.Key))).Take(60).ToList();
        }
        else
        {
            shown = Commands
                .Select(c => (c, score: PaletteMatch.Score(term, c.Title, c.Category + " " + c.Keywords)
                                     + (c.Pinned ? 3 : 0) + (s.RecentCommands.Contains(c.Key) ? 2 : 0)))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .Take(40)
                .Select(x => x.c)
                .ToList();
        }
        PaletteList.ItemsSource = shown;
        PaletteEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (PaletteList.Items.Count > 0) PaletteList.SelectedIndex = 0;
    }

    private void PaletteBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool any = PaletteList.Items.Count > 0;   // "No match": nothing to move through
        switch (e.Key)
        {
            case VirtualKey.Escape:
                ClosePalette();
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                if (PaletteList.SelectedItem is PaletteCommand c) _ = Execute(c);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                if (any)
                {
                    PaletteList.SelectedIndex = Math.Min(PaletteList.SelectedIndex + 1, PaletteList.Items.Count - 1);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                    AnnounceSelected();
                }
                e.Handled = true;
                break;
            case VirtualKey.Up:
                if (any)
                {
                    PaletteList.SelectedIndex = Math.Max(PaletteList.SelectedIndex - 1, 0);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                    AnnounceSelected();
                }
                e.Handled = true;
                break;
        }
    }

    /// <summary>The focus stays in the search box while the arrow keys move through the list, so a
    /// screen reader said nothing about which command Enter would run.</summary>
    private void AnnounceSelected()
    {
        if (PaletteList.SelectedItem is not PaletteCommand c) return;
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(PaletteBox)?.RaiseNotificationEvent(
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, c.ToString(), "PaletteSelection");
    }

    private void PaletteList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PaletteCommand c) _ = Execute(c);
    }

    private void PalettePin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key }) return;
        TogglePin(key);
        FilterPalette(PaletteBox.Text);
        PaletteBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Pin or unpin a command (Home's pinned card listens through <see cref="PinsChanged"/>).</summary>
    internal void TogglePin(string key)
    {
        var s = AppSettings.Current;
        if (!s.PinnedCommands.Remove(key)) s.PinnedCommands.Add(key);
        s.Save();
        PinsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal event EventHandler? PinsChanged;

    private async Task Execute(PaletteCommand c)
    {
        ClosePalette();
        var s = AppSettings.Current;
        s.RecentCommands.Remove(c.Key);
        s.RecentCommands.Insert(0, c.Key);
        if (s.RecentCommands.Count > 12) s.RecentCommands.RemoveRange(12, s.RecentCommands.Count - 12);
        s.Save();
        try { await c.Run(); }
        catch (Exception ex)
        {
            App.Log("Palette", ex);
            await Toast($"{c.Title} failed", ex.Message);
        }
    }

    private async Task Toast(string title, string? body) => await Dialogs.ShowAsync(new ContentDialog
    {
        Title = title, Content = body ?? "", CloseButtonText = "OK", XamlRoot = Content.XamlRoot,
    });

    private async Task<bool> Confirm(string title, string body, string primary) =>
        await Dialogs.ShowAsync(new ContentDialog
        {
            Title = title, Content = body, PrimaryButtonText = primary, CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = Content.XamlRoot,
        }) == ContentDialogResult.Primary;
}
