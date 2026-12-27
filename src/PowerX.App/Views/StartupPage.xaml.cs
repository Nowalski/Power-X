using PowerX.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Startup;

namespace PowerX.App.Views;

public sealed partial class StartupPage : Page
{
    private List<StartupEntry> _entries = [];
    private IReadOnlyList<BootItem> _bootItems = [];

    /// <summary>Delay tasks from the same scan as the entries. Null means the folder was unreadable.</summary>
    private HashSet<string>? _delayed = [];

    /// <summary>The switch and the menu button of each row on screen, by <see cref="Key"/>.</summary>
    private readonly Dictionary<string, (ToggleSwitch Switch, Button More)> _rows = [];

    /// <summary>Entries with a change under way, and what their switch shows meanwhile. The change runs
    /// off the UI thread, so the row can be used again, or built again, before it has finished.</summary>
    private readonly Dictionary<string, bool> _changing = [];

    private static string Key(StartupEntry e) => $"{e.Source}|{e.TaskPath}|{e.Name}";

    private string _filter = "";
    private bool _brokenOnly;
    private bool _loaded;

    public StartupPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    /// <summary>Which load is the newest. A switch flipped during a load starts another, and the
    /// older one finishing last must not put the list (and the switches' idea of what is enabled)
    /// back to how it was before the flip.</summary>
    private int _loadGen;

    /// <summary>The newest load has not finished yet.</summary>
    private bool _loading;

    private async Task LoadAsync()
    {
        int gen = ++_loadGen;
        _loading = true;        // the list on screen stays searchable until the new one is in
        RefreshButton.IsEnabled = false;
        List<StartupEntry> entries;
        BootTimeline? boot;
        IReadOnlyList<BootItem> bootItems;
        HashSet<string>? delayed = [];
        try
        {
            if (Services.DemoData.Active)
            {
                entries = Services.DemoData.StartupEntries().ToList();
                boot = Services.DemoData.BootTimeline();
                bootItems = Services.DemoData.BootItems();
            }
            else
            {
                (entries, (boot, bootItems), delayed) = await Task.Run(() =>
                {
                    var read = StartupProvider.Enumerate().ToList();
                    // A delay can outlive the program. Include missing programs so it can still be removed.
                    var delays = StartupDelay.ReadDelayed(read);
                    return (read, BootPerformance.Read(), delays.Value?.Select(Key).ToHashSet());
                });
            }
        }
        catch (Exception ex)
        {
            App.Log("Startup.Enumerate", ex);
            if (gen != _loadGen) return;
            _loading = false;
            Summary.Text = "Could not read startup entries: " + ex.Message;
            RefreshButton.IsEnabled = true;
            return;
        }
        if (gen != _loadGen) return;   // a newer load is running and shows its own result
        _loading = false;
        RefreshButton.IsEnabled = true;
        _entries = entries;
        _bootItems = bootItems;
        _delayed = delayed;
        UpdateSummary();
        ShowBootCard(boot);
        _loaded = true;
        Render();
    }

    private void UpdateSummary()
    {
        int broken = _entries.Count(e => e.Broken);
        Summary.Text = $"{_entries.Count} startup {(_entries.Count == 1 ? "entry" : "entries")} · {_entries.Count(e => e.Enabled)} enabled"
                     + (broken > 0 ? $" · {broken} {(broken == 1 ? "entry points" : "entries point")} at a missing program" : "")
                     + (_delayed is null ? " · Could not check startup delays. Rescan before changing registry entries." : "");
    }

    private void ShowBootCard(BootTimeline? b)
    {
        if (b is null || b.LastBootMs <= 0) { BootCard.Visibility = Visibility.Collapsed; return; }
        BootCard.Visibility = Visibility.Visible;

        double lastS = b.LastBootMs / 1000.0;
        BootHeadline.Text = $"Last boot took {lastS:0.0} s";
        if (b.MainPathMs > 0)
            BootHeadline.Text += $" ({b.MainPathMs / 1000.0:0.0} s to the desktop)";

        var parts = new List<string>();
        if (b.AverageBootMs > 0)
        {
            double avgS = b.AverageBootMs / 1000.0;
            double delta = lastS - avgS;
            parts.Add(Math.Abs(delta) < 1.5
                ? $"about the same as your recent average ({avgS:0.0} s)"
                : delta > 0 ? $"{delta:0.0} s slower than your recent average" : $"{-delta:0.0} s faster than your recent average");
        }
        if (b.StartupAppCount > 0) parts.Add($"{b.StartupAppCount} startup app{Fmt.S(b.StartupAppCount)}");
        if (b.Degraded) parts.Add("Windows flagged this boot as slower than usual");
        BootDetail.Text = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..] + ". "))
                        + "From the same data as Task Manager's Startup impact.";

        ShowBootTrend(b);
    }

    private void ShowBootTrend(BootTimeline b)
    {
        BootTrend.Children.Clear();
        var recent = b.Recent.Take(14).Reverse().ToList();   // oldest -> newest, left -> right
        if (recent.Count < 3) { BootTrendPanel.Visibility = Visibility.Collapsed; return; }
        BootTrendPanel.Visibility = Visibility.Visible;

        int max = recent.Max(r => r.TotalMs);
        int min = recent.Min(r => r.TotalMs);
        var slow = AppResources.Brush("SystemFillColorCautionBrush");
        var fast = AppResources.Brush("SystemFillColorSuccessBrush");
        var mid = AppResources.Brush("AccentFillColorDefaultBrush");

        foreach (var r in recent)
        {
            double h = max > 0 ? 8 + 38.0 * r.TotalMs / max : 8;
            BootTrend.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = 6,
                Height = h,
                RadiusX = 2, RadiusY = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                Fill = r.TotalMs == max ? slow : r.TotalMs == min ? fast : mid,
                Opacity = 0.9,
            });
        }
        BootTrendLabel.Text = $"last {recent.Count} boots · {min / 1000.0:0.0} to {max / 1000.0:0.0} s";
    }

    private BootItem? BootFor(StartupEntry e) => BootPerformance.MatchEntry(_bootItems, e);

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _filter = Filter.Text.Trim();
        if (_loaded) Render();
    }

    private void BrokenOnly_Click(object sender, RoutedEventArgs e)
    {
        _brokenOnly = BrokenOnly.IsChecked == true;
        if (_loaded) Render();
    }

    private void Render()
    {
        var shown = _entries.AsEnumerable();
        if (_brokenOnly) shown = shown.Where(e => e.Broken);
        if (_filter.Length > 0)
            shown = shown.Where(e =>
                e.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                e.Command.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                (e.Publisher?.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false));

        // Rescan, a delay or a removal rebuilds the rows. When the keyboard was on one of their
        // controls, put it back on the same entry afterwards instead of losing it to the page.
        object? focused = XamlRoot is { } root ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) : null;
        var (focusKey, onMore) = _rows
            .Where(r => ReferenceEquals(r.Value.Switch, focused) || ReferenceEquals(r.Value.More, focused))
            .Select(r => ((string?)r.Key, ReferenceEquals(r.Value.More, focused)))
            .FirstOrDefault();
        var focusState = (focused as Control)?.FocusState ?? FocusState.Unfocused;

        int focusAt = focusKey is null ? -1 : _rows.Keys.ToList().IndexOf(focusKey);
        List.Children.Clear();
        _rows.Clear();
        foreach (var group in shown.GroupBy(e => e.SourceLabel).OrderBy(g => g.Key))
        {
            List.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)Application.Current.Resources["SectionHeaderStyle"],
                Margin = new Thickness(2, 12, 0, 2),
            });
            foreach (var entry in group.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                List.Children.Add(BuildRow(entry));
        }
        if (List.Children.Count == 0)
            List.Children.Add(new TextBlock { Text = Fmt.NoMatch("startup entries", _filter, _entries.Count, "No startup entries were found.", _brokenOnly ? "turn off Missing programs only" : null), TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MutedStyle"], Margin = new Thickness(2, 8, 0, 0) });

        if (focusKey is not null && focusState != FocusState.Unfocused && _rows.Count > 0)
        {
            // An entry that was just removed: the one that took its place.
            if (!_rows.TryGetValue(focusKey, out var again))
                again = _rows.Values.ElementAt(Math.Clamp(focusAt, 0, _rows.Count - 1));
            Control target = onMore || !again.Switch.IsEnabled ? again.More : again.Switch;
            FocusReturn.To(target, focusState);
        }
    }

    private Border BuildRow(StartupEntry entry)
    {
        var text = new StackPanel { Spacing = 2 };
        // A WrapPanel, not a horizontal StackPanel: a StackPanel measures at infinite width, so a
        // long name with "Program missing" and an impact chip ran past the card edge and was
        // clipped. Here chips that do not fit move to a second line, and a name
        // wider than the card wraps instead of being cut off.
        var titleRow = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        titleRow.Children.Add(new TextBlock
        {
            Text = entry.Name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(entry.Publisher))
            titleRow.Children.Add(new TextBlock
            {
                Text = entry.Publisher, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
            });
        // "All users" is not repeated here: the heading over the group already says it.
        if (entry.Broken)
            titleRow.Children.Add(Design.Chip("Program missing", ChipTone.Bad));
        if (entry.Unavailable)
        {
            var away = Design.Chip("Drive or share not connected", ChipTone.Caution);
            ToolTipService.SetToolTip(away, "The program is on a drive or network share that is not reachable right now, so PowerX could not check whether it is still there.");
            titleRow.Children.Add(away);
        }
        if (_delayed?.Contains(Key(entry)) == true)
        {
            // The switch reads Off, because the delay replaces the entry; say that it still starts.
            var later = Design.Chip("Starts after a delay", ChipTone.Info);
            ToolTipService.SetToolTip(later, "PowerX starts this program a little after sign-in through a scheduled task, so the entry itself is off. Remove the delay from the More menu.");
            titleRow.Children.Add(later);
        }
        if (BootFor(entry) is { Impact: not StartupImpact.NotMeasured } b)
        {
            titleRow.Children.Add(Design.Chip($"{b.Impact} impact · +{b.DegradationMs / 1000.0:0.0} s at boot",
                b.Impact == StartupImpact.High ? ChipTone.Caution : ChipTone.Neutral));
        }
        text.Children.Add(titleRow);
        if (!string.IsNullOrWhiteSpace(entry.Command))
        {
            var command = new TextBlock
            {
                Text = entry.Command, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
            };
            ToolTipService.SetToolTip(command, entry.Command);
            text.Children.Add(command);
        }

        bool canToggle = StartupProvider.CanToggle(entry);
        // MinWidth 0: ToggleSwitch reserves 154 px by default, which left a wide empty gap between
        // "Off" and the "..." button. Its On and Off labels share one cell, so every row's switch
        // is still the same width and the switches line up down the list.
        var toggle = new ToggleSwitch
        {
            IsOn = _changing.TryGetValue(Key(entry), out bool wanted) ? wanted : entry.Enabled, OnContent = "On", OffContent = "Off",
            VerticalAlignment = VerticalAlignment.Center, Tag = entry,
            IsEnabled = canToggle && (!entry.IsRun || _delayed is not null), MinWidth = 0,
        };
        // Named after the entry: otherwise a screen reader hears only "On" or "Off" for every row.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, entry.Name);
        toggle.Toggled += Toggle_Toggled;
        if (!canToggle)
            text.Children.Add(new TextBlock
            {
                Text = entry.IsRunOnce
                    ? "Runs once at the next sign-in. It cannot be disabled, only removed from the More menu."
                    : "Windows needs this task. PowerX leaves it unchanged.",
                FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
            });

        var menuBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
            VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 5, 8, 5),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuBtn, $"More actions for {entry.Name}");
        ToolTipService.SetToolTip(menuBtn, "More");
        var flyout = new MenuFlyout();
        FillMenu(flyout, entry);
        menuBtn.Flyout = flyout;
        _rows[Key(entry)] = (toggle, menuBtn);

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 0); Grid.SetColumn(toggle, 1); Grid.SetColumn(menuBtn, 2);
        grid.Children.Add(text); grid.Children.Add(toggle); grid.Children.Add(menuBtn);

        return new Border { Style = (Style)Application.Current.Resources["CardStyle"], Padding = new Thickness(14, 10, 14, 10), Child = grid };
    }

    private void FillMenu(MenuFlyout flyout, StartupEntry entry)
    {
        flyout.Items.Clear();
        bool delayed = _delayed?.Contains(Key(entry)) == true;
        // Only where there is a location to open: for a scheduled task, or a program that is
        // missing, the item could only answer "No file location available".
        if (entry.Source is StartupSource.StartupFolderUser or StartupSource.StartupFolderCommon
            || !string.IsNullOrEmpty(entry.ExecutablePath))
        {
            var open = new MenuFlyoutItem { Text = "Open file location" };
            // Off the UI thread: it looks for the file first, which can wait on a share that is gone.
            open.Click += async (_, _) =>
            {
                var r = await Task.Run(() => StartupProvider.OpenLocation(entry));
                if (!r.Success) await Info("Open location", r.Message);
            };
            flyout.Items.Add(open);
        }
        if (!string.IsNullOrWhiteSpace(entry.Command))
        {
            var copy = new MenuFlyoutItem { Text = "Copy command" };
            copy.Click += (_, _) => Services.Clip.SetText(entry.Command);
            flyout.Items.Add(copy);
        }
        if (entry.IsRun && _delayed is null) return;
        // Removing the value of a delayed entry would leave its delay task behind.
        if (!delayed && StartupProvider.CanRemove(entry))
        {
            var remove = new MenuFlyoutItem { Text = "Remove entry" };
            remove.Click += async (_, _) => await RemoveEntry(entry);
            flyout.Items.Add(remove);
        }

        // A delayed entry is switched off by the delay itself, so Undo is offered whatever the
        // switch says; a new delay only for an entry that is on (a switched-off one does not
        // start at sign-in, and delaying it would start it again).
        // ResolveExe already checked the path during the scan. Delay checks it again on use.
        // Avoid hitting a network share on the UI thread on every keystroke in Search.
        if (!Services.DemoData.Active && (delayed || (entry.Enabled && entry.IsRun && !string.IsNullOrEmpty(entry.ExecutablePath))))
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            if (delayed)
            {
                var undo = new MenuFlyoutItem { Text = "Remove start-up delay" };
                undo.Click += async (_, _) =>
                {
                    if (await ChangeAsync(entry, entry.Enabled, () => StartupDelay.Undelay(entry)) is not { } r) return;
                    if (!r.Success) await Info("Could not remove the delay", r.Message);
                    await LoadAsync();
                };
                flyout.Items.Add(undo);
            }
            else
            {
                var delaySub = new MenuFlyoutSubItem { Text = "Delay after sign-in" };
                foreach (var (label, secs) in new[] { ("30 seconds", 30), ("1 minute", 60), ("2 minutes", 120), ("3 minutes", 180) })
                {
                    var it = new MenuFlyoutItem { Text = label, Tag = secs };
                    it.Click += async (s, _) =>
                    {
                        int sec = (int)((MenuFlyoutItem)s).Tag;
                        if (await ChangeAsync(entry, entry.Enabled, () => StartupDelay.Delay(entry, sec)) is not { } r) return;
                        await Info(r.Success ? "Delay added" : "Could not add the delay",
                            r.Success
                                ? $"\"{entry.Name}\" will now start {sec} seconds after you sign in. The original entry is disabled; undo from this menu."
                                : r.Message);
                        await LoadAsync();
                    };
                    delaySub.Items.Add(it);
                }
                flyout.Items.Add(delaySub);
            }
        }

    }

    private async void Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: StartupEntry entry } sw) return;
        string key = Key(entry);
        // The change before this one is still being made: the switch stays where that one put it.
        if (_changing.TryGetValue(key, out bool busy)) { if (sw.IsOn != busy) sw.IsOn = busy; return; }
        if (sw.IsOn == entry.Enabled) return;
        // Demo entries carry real names and sources (OneDrive under HKCU Run): a flip here would
        // disable the real entry on this PC behind a list of sample data.
        if ((entry.IsRun && _delayed is null) || DemoData.RefuseChanges())
        {
            sw.Toggled -= Toggle_Toggled; sw.IsOn = entry.Enabled; sw.Toggled += Toggle_Toggled;
            return;
        }

        // Switching a delayed entry on has to take its delay task away too, or the program starts
        // twice at every sign-in: once from the entry and once from the task.
        bool on = sw.IsOn;
        bool endsDelay = on && _delayed?.Contains(key) == true;
        if (await ChangeAsync(entry, on, () => endsDelay ? StartupDelay.Undelay(entry) : StartupProvider.SetEnabled(entry, on)) is not { } result) return;

        // A search or a rescan may have built the row again meanwhile: go by what is there now.
        var shown = _rows.TryGetValue(key, out var row) ? row.Switch : sw;
        if (!result.Success)
        {
            if (shown.Tag is StartupEntry now) shown.IsOn = now.Enabled;
            await Info("Could not change this entry", result.Message);
            if (endsDelay) await LoadAsync();   // the delay may be gone although the entry is still off
            return;
        }

        // Only this row changed, so it is updated where it is: rebuilding the list took the
        // keyboard focus off the switch and read every location again.
        int at = _entries.FindIndex(x => Key(x) == key);
        var changed = (at >= 0 ? _entries[at] : entry) with { Enabled = on };
        shown.Tag = changed;
        shown.IsOn = on;
        if (endsDelay)
        {
            // The label and the menu of the row change with it.
            await LoadAsync();
            return;
        }
        if (at >= 0) _entries[at] = changed;
        // A delay is only offered for an entry that is on, so the menu follows the switch.
        if (row.More?.Flyout is MenuFlyout menu) FillMenu(menu, changed);
        UpdateSummary();
        // A rescan already running may have read this entry before the change.
        if (_loading) await LoadAsync();
    }

    /// <summary>Makes one change to an entry off the UI thread: Task Scheduler can take a while to
    /// answer. Null when a change to the same entry is still running, and nothing was done.</summary>
    private async Task<PowerX.Core.Processes.ActionResult?> ChangeAsync(StartupEntry entry, bool shown,
        Func<PowerX.Core.Processes.ActionResult> change)
    {
        string key = Key(entry);
        if (!_changing.TryAdd(key, shown)) return null;
        try { return await Task.Run(change); }
        catch (Exception ex)
        {
            App.Log("Startup.Change", ex);
            return PowerX.Core.Processes.ActionResult.Fail(ex.Message);
        }
        finally { _changing.Remove(key); }
    }

    private async Task RemoveEntry(StartupEntry entry)
    {
        if (DemoData.RefuseChanges()) return;   // sample data; see Toggle_Toggled
        string body = entry.Broken
            ? $"\"{entry.Command}\" does not exist on this PC, so this entry cannot run anyway. Removing it deletes the registry value. "
              + "PowerX saves a copy under HKCU\\SOFTWARE\\PowerX\\RemovedRunOnce so you can put it back by hand."
            : "This deletes the RunOnce value so it won't run at the next sign-in. "
              + "PowerX saves a copy under HKCU\\SOFTWARE\\PowerX\\RemovedRunOnce so you can put it back by hand.";
        var confirm = new ContentDialog
        {
            Title = $"Remove {entry.Name}?",
            Content = body,
            PrimaryButtonText = "Remove", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
        };
        if (await Services.Dialogs.ShowAsync(confirm) != ContentDialogResult.Primary) return;

        if (await ChangeAsync(entry, entry.Enabled, () => StartupProvider.Remove(entry)) is not { } r) return;
        if (!r.Success) await Info("Could not remove this entry", r.Message);
        await LoadAsync();
    }

    private async Task Info(string title, string? body) => await Services.Dialogs.ShowAsync(new ContentDialog
    {
        Title = title, Content = body ?? "", CloseButtonText = "OK", XamlRoot = XamlRoot,
    });
}
