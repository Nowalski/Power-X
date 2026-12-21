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
    private string _filter = "";
    private bool _brokenOnly;
    private bool _loaded;

    public StartupPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    /// <summary>Which load is the newest. Each switch flip reloads the list, so two flips in a
    /// row run two loads at once; the older one finishing last used to put the list (and the
    /// switches' idea of what is enabled) back to how it was before the second flip.</summary>
    private int _loadGen;

    private async Task LoadAsync()
    {
        int gen = ++_loadGen;   // the list on screen stays searchable until the new one is in
        RefreshButton.IsEnabled = false;
        List<StartupEntry> entries;
        BootTimeline? boot;
        IReadOnlyList<BootItem> bootItems;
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
                (entries, (boot, bootItems)) = await Task.Run(() =>
                    (StartupProvider.Enumerate().ToList(), BootPerformance.Read()));
            }
        }
        catch (Exception ex)
        {
            App.Log("Startup.Enumerate", ex);
            if (gen != _loadGen) return;
            Summary.Text = "Could not read startup entries: " + ex.Message;
            RefreshButton.IsEnabled = true;
            return;
        }
        if (gen != _loadGen) return;   // a newer load is running and shows its own result
        RefreshButton.IsEnabled = true;
        _entries = entries;
        _bootItems = bootItems;
        int broken = _entries.Count(e => e.Broken);
        Summary.Text = $"{_entries.Count} startup {(_entries.Count == 1 ? "entry" : "entries")} · {_entries.Count(e => e.Enabled)} enabled"
                     + (broken > 0 ? $" · {broken} {(broken == 1 ? "entry points" : "entries point")} at a missing program" : "");
        ShowBootCard(boot);
        _loaded = true;
        Render();
    }

    private void ShowBootCard(BootTimeline? b)
    {
        if (b is null || b.LastBootMs <= 0) { BootCard.Visibility = Visibility.Collapsed; return; }
        BootCard.Visibility = Visibility.Visible;

        double lastS = b.LastBootMs / 1000.0;
        BootHeadline.Text = $"Last boot took {lastS:0.0} s";
        if (b.MainPathMs > 0)
            BootHeadline.Text += $"  ({b.MainPathMs / 1000.0:0.0} s to the desktop)";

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
        BootDetail.Text = string.Join(".   ", parts) + (parts.Count > 0 ? "." : "")
                        + "   From the same data as Task Manager's Startup impact.";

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

        List.Children.Clear();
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
    }

    private Border BuildRow(StartupEntry entry)
    {
        var text = new StackPanel { Spacing = 2 };
        // A WrapPanel, not a horizontal StackPanel: a StackPanel measures at infinite width, so a
        // long name with publisher, "all users", "program missing" and an impact chip ran past the
        // card edge and was clipped. Here chips that do not fit move to a second line, and a name
        // wider than the card wraps instead of being cut off.
        var titleRow = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        titleRow.Children.Add(new TextBlock
        {
            Text = entry.Name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        if (entry.Publisher is not null)
            titleRow.Children.Add(Chip(entry.Publisher, AppResources.Brush("TextFillColorSecondaryBrush")));
        if (entry.RequiresAdmin)
            titleRow.Children.Add(Chip("all users", AppResources.Brush("TextFillColorTertiaryBrush")));
        if (entry.Broken)
            titleRow.Children.Add(Chip("program missing", AppResources.Brush("SystemFillColorCriticalBrush")));
        if (entry.Unavailable)
        {
            var away = Chip("drive or share not connected", AppResources.Brush("SystemFillColorCautionBrush"));
            ToolTipService.SetToolTip(away, "The program is on a drive or network share that is not reachable right now, so PowerX could not check whether it is still there.");
            titleRow.Children.Add(away);
        }
        if (BootFor(entry) is { Impact: not StartupImpact.NotMeasured } b)
        {
            var brush = b.Impact switch
            {
                StartupImpact.High => AppResources.Brush("SystemFillColorCriticalBrush"),
                StartupImpact.Medium => AppResources.Brush("SystemFillColorCautionBrush"),
                _ => AppResources.Brush("TextFillColorSecondaryBrush"),
            };
            titleRow.Children.Add(Chip($"{b.Impact} impact · +{b.DegradationMs / 1000.0:0.0}s at boot", brush));
        }
        text.Children.Add(titleRow);
        text.Children.Add(new TextBlock
        {
            Text = entry.Command, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
        });

        bool canToggle = StartupProvider.CanToggle(entry);
        // MinWidth 0: ToggleSwitch reserves 154 px by default, which left a wide empty gap between
        // "Off" and the "..." button. Its On and Off labels share one cell, so every row's switch
        // is still the same width and the switches line up down the list.
        var toggle = new ToggleSwitch
        {
            IsOn = entry.Enabled, OnContent = "On", OffContent = "Off",
            VerticalAlignment = VerticalAlignment.Center, Tag = entry, IsEnabled = canToggle, MinWidth = 0,
        };
        // Named after the entry: otherwise a screen reader hears only "On" or "Off" for every row.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, entry.Name);
        toggle.Toggled += Toggle_Toggled;
        if (!canToggle)
            text.Children.Add(new TextBlock
            {
                Text = "Runs once at the next sign-in. It cannot be disabled, only removed from the … menu.",
                FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
            });

        var menuBtn = new Button { Content = "…", VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 5, 10, 6) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuBtn, $"More actions for {entry.Name}");
        ToolTipService.SetToolTip(menuBtn, $"More actions for {entry.Name}");
        var flyout = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open file location" };
        open.Click += (_, _) => { var r = StartupProvider.OpenLocation(entry); if (!r.Success) _ = Info("Open location", r.Message); };
        flyout.Items.Add(open);
        if (StartupProvider.CanRemove(entry))
        {
            var remove = new MenuFlyoutItem { Text = "Remove entry" };
            remove.Click += async (_, _) => await RemoveEntry(entry);
            flyout.Items.Add(remove);
        }

        // A delayed entry is switched off by the delay itself, so Undo is offered whatever the
        // switch says; a new delay only for an entry that is on (a switched-off one does not
        // start at sign-in, and delaying it would start it again).
        bool delayed = !Services.DemoData.Active && StartupDelay.CanDelay(entry) && StartupDelay.IsDelayed(entry);
        if (!Services.DemoData.Active && StartupDelay.CanDelay(entry) && (delayed || entry.Enabled))
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            if (delayed)
            {
                var undo = new MenuFlyoutItem { Text = "Remove start-up delay" };
                undo.Click += async (_, _) =>
                {
                    var r = StartupDelay.Undelay(entry);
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
                        var r = StartupDelay.Delay(entry, sec);
                        await Info(r.Success ? "Delay added" : "Could not add the delay",
                            r.Success
                                ? $"\"{entry.Name}\" will now start {sec}s after you sign in. The original entry is disabled; undo from this menu."
                                : r.Message);
                        await LoadAsync();
                    };
                    delaySub.Items.Add(it);
                }
                flyout.Items.Add(delaySub);
            }
        }

        menuBtn.Flyout = flyout;

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 0); Grid.SetColumn(toggle, 1); Grid.SetColumn(menuBtn, 2);
        grid.Children.Add(text); grid.Children.Add(toggle); grid.Children.Add(menuBtn);

        return new Border { Style = (Style)Application.Current.Resources["CardStyle"], Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 3, 0, 3), Child = grid };
    }

    private async void Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: StartupEntry entry } sw) return;
        if (sw.IsOn == entry.Enabled) return;
        // Demo entries carry real names and sources (OneDrive under HKCU Run): a flip here would
        // disable the real entry on this PC behind a list of sample data.
        if (Services.DemoData.Active)
        {
            sw.Toggled -= Toggle_Toggled; sw.IsOn = entry.Enabled; sw.Toggled += Toggle_Toggled;
            return;
        }

        var result = StartupProvider.SetEnabled(entry, sw.IsOn);
        if (!result.Success)
        {
            sw.Toggled -= Toggle_Toggled; sw.IsOn = entry.Enabled; sw.Toggled += Toggle_Toggled;
            await Info("Could not change this entry", result.Message);
            return;
        }
        await LoadAsync();
    }

    private async Task RemoveEntry(StartupEntry entry)
    {
        if (Services.DemoData.Active) return;   // sample data; see Toggle_Toggled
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

        var r = StartupProvider.Remove(entry);
        if (!r.Success) await Info("Could not remove this entry", r.Message);
        await LoadAsync();
    }

    private async Task Info(string title, string? body) => await Services.Dialogs.ShowAsync(new ContentDialog
    {
        Title = title, Content = body ?? "", CloseButtonText = "OK", XamlRoot = XamlRoot,
    });

    private static Border Chip(string text, Brush fg) => new()
    {
        Background = AppResources.Brush("LayerFillColorDefaultBrush"),
        CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = fg },
    };
}
