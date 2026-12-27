using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Startup;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class TasksPage : Page
{
    private IReadOnlyList<ScheduledTaskInfo> _all = [];
    private string _filter = "";
    private bool _reviewedOnly;
    private bool _loaded;

    /// <summary>One row of the list. The first row of a group carries the group's heading.</summary>
    private sealed record TaskItem
    {
        public required ScheduledTaskInfo Task { get; set; }
        public string? Heading { get; init; }

        /// <summary>What a screen reader calls the row.</summary>
        public override string ToString() => Task.Name;
    }

    private System.Collections.ObjectModel.ObservableCollection<TaskItem> _items = [];

    /// <summary>Tasks being switched, and what their switch shows meanwhile. Windows is asked off the
    /// UI thread, so the row can be clicked again, or built again, before the answer is in.</summary>
    private readonly Dictionary<string, bool> _changing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The switch last built for each task, by path.</summary>
    private readonly Dictionary<string, ToggleSwitch> _switches = new(StringComparer.OrdinalIgnoreCase);

    public TasksPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _typing.Tick += (_, _) => { _typing.Stop(); if (_loaded) Render(); };
        _ = LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _filter = Filter.Text.Trim();
        // A few hundred tasks: the list is filtered and sorted again when the typing pauses
        // rather than on every letter.
        _typing.Stop();
        _typing.Start();
    }

    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private void Filter_Toggled(object sender, RoutedEventArgs e) { _reviewedOnly = ReviewedOnly.IsChecked == true; if (_loaded) Render(); }

    /// <summary>Which load is the newest. A switch flipped during a load starts another, and the
    /// older one finishing last must not put the list (and the switches' idea of what is enabled)
    /// back to how it was before the flip.</summary>
    private int _loadGen;

    /// <summary>The newest load has not finished yet.</summary>
    private bool _loading;

    private async Task LoadAsync()
    {
        int gen = ++_loadGen;
        _loading = true;   // the list on screen stays searchable until the new one is in
        RefreshButton.IsEnabled = false;
        Summary.Text = "Reading the Task Scheduler…";
        IReadOnlyList<ScheduledTaskInfo> tasks;
        try
        {
            tasks = Services.DemoData.Active
                ? Services.DemoData.ScheduledTasks()
                : await Task.Run(TaskInventory.Enumerate);
        }
        catch (Exception ex)
        {
            App.Log("Tasks.Load", ex);
            if (gen != _loadGen) return;
            _loading = false;
            Summary.Text = "Could not read scheduled tasks: " + ex.Message;
            RefreshButton.IsEnabled = true;
            return;
        }
        if (gen != _loadGen) return;   // a newer load is running and shows its own result
        if (tasks.Count == 0)
        {
            // Every Windows has scheduled tasks, so none means they could not be read.
            _loading = false;
            Summary.Text = "Windows' Task Scheduler did not give its list of tasks. Try Rescan.";
            RefreshButton.IsEnabled = true;
            return;
        }
        _loading = false;
        RefreshButton.IsEnabled = true;
        _all = tasks;
        _loaded = true;
        Render(keepPlace: true);
    }

    private void UpdateSummary()
    {
        int telemetry = _all.Count(t => t.Stance == TaskStance.Telemetry && t.Enabled);
        Summary.Text = $"{_all.Count} task{Fmt.S(_all.Count)}, {_all.Count(t => t.Enabled)} enabled."
                     + (telemetry > 0 ? $" {telemetry} enabled telemetry task{Fmt.S(telemetry)} you can turn off." : "");
    }

    /// <param name="keepPlace">After a rescan: rows that are still the same stay as they are, and
    /// the list where it was scrolled to. It used to go back to the top.</param>
    private void Render(bool keepPlace = false)
    {
        // Searching during a rescan must not take away the line that says one is running.
        if (!_loading) UpdateSummary();

        IEnumerable<ScheduledTaskInfo> shown = _all;
        if (_reviewedOnly) shown = shown.Where(t => t.Stance != TaskStance.Unreviewed);
        if (_filter.Length > 0)
            shown = shown.Where(t =>
                t.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                t.Path.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                t.Action.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        var items = new List<TaskItem>();
        var order = new[] { TaskStance.Telemetry, TaskStance.Optional, TaskStance.Unreviewed, TaskStance.KeepSystem };
        foreach (var stance in order)
        {
            var group = shown.Where(t => t.Stance == stance)
                             .OrderBy(t => t.Folder, StringComparer.OrdinalIgnoreCase)
                             .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                             .ToList();
            for (int i = 0; i < group.Count; i++)
                items.Add(new TaskItem { Task = group[i], Heading = i == 0 ? $"{StanceHeading(stance)}  ({group.Count})" : null });
        }
        if (keepPlace && List.ItemsSource is not null) ListSync.Sync(_items, items);
        else
        {
            _switches.Clear();
            List.ItemsSource = _items = new(items);
        }
        EmptyText.Text = Fmt.NoMatch("tasks", _filter, _all.Count, "No scheduled tasks were found. Press Rescan to read them again.", _reviewedOnly ? "turn off Reviewed only" : null);
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not StackPanel holder) return;
        args.Handled = true;
        // Built new each time, never re-bound: a recycled switch given another task's state would
        // raise Toggled and switch a task the user did not touch.
        holder.Children.Clear();
        if (args.InRecycleQueue || args.Item is not TaskItem item) return;
        if (item.Heading is { } heading)
            holder.Children.Add(new TextBlock
            {
                Text = heading,
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                Margin = new Thickness(2, 12, 0, 2),
            });
        holder.Children.Add(BuildRow(item.Task));
    }

    private Border BuildRow(ScheduledTaskInfo t)
    {
        var text = new StackPanel { Spacing = 2 };

        // A ShrinkRow, not a horizontal StackPanel: the StackPanel measured everything at infinite
        // width, so in a narrow window the stance chip was cut off ("telemet") while the name
        // could never trim. Now the name and chips keep their full width while they fit; when
        // they do not, the folder path trims first (the name and stance say what the task is; the
        // folder only says where it lives), then disappears, and only then does the name trim.
        // The stance and "hidden" chips are never cut.
        var titleRow = new Controls.ShrinkRow { Spacing = 8 };
        var name = new TextBlock
        {
            Text = t.Name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,   // the style wraps; this line must trim instead
        };
        Controls.ShrinkRow.SetShrinkOrder(name, 2);
        Controls.ShrinkRow.SetShrinkMin(name, 80);
        titleRow.Children.Add(name);
        ToolTipService.SetToolTip(name, t.Path);
        // Most third-party tasks sit in the root folder, and its whole name is a lone backslash.
        if (t.Folder.Trim('\\').Length > 0)
        {
            var folder = new TextBlock
            {
                Text = t.Folder, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
            };
            Controls.ShrinkRow.SetShrinkOrder(folder, 1);
            titleRow.Children.Add(folder);
        }
        if (t.Stance != TaskStance.Unreviewed)
            titleRow.Children.Add(Design.Chip(StanceTag(t.Stance),
                t.Stance == TaskStance.Telemetry ? ChipTone.Caution : ChipTone.Neutral));
        if (t.Hidden)
            titleRow.Children.Add(Design.Chip("Hidden"));
        text.Children.Add(titleRow);

        if (!string.IsNullOrWhiteSpace(t.StanceNote))
            text.Children.Add(new TextBlock
            {
                Text = t.StanceNote, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            });

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(t.Triggers)) meta.Add(t.Triggers);
        // The SCHED_S_* codes are successes, not failures. Printing a bare "0x41301" next to a
        // run time reads like an error when it only means the task is still running, so the
        // documented informational ones are spelled out and only a real failure keeps its code.
        if (t.LastRun is { } lr) meta.Add($"last ran {lr.LocalDateTime:d}{ResultNote(t.LastResult)}");
        text.Children.Add(new TextBlock
        {
            Text = string.Join("  ·  ", meta.Prepend(t.Action.Length > 0 ? t.Action : "Runs a component, not a program file")),
            FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
        });

        bool canToggle = t.Stance != TaskStance.KeepSystem;
        // MinWidth 0: ToggleSwitch reserves 154 px by default, which left a wide empty gap between
        // "On" and the card edge. Its On and Off labels share one cell, so every row's switch is
        // still the same width and the switches line up down the list.
        var toggle = new ToggleSwitch
        {
            IsOn = _changing.TryGetValue(t.Path, out bool wanted) ? wanted : t.Enabled, OnContent = "On", OffContent = "Off", IsEnabled = canToggle,
            VerticalAlignment = VerticalAlignment.Center, Tag = t, MinWidth = 0,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, t.Name);
        toggle.Toggled += Toggle_Toggled;
        _switches[t.Path] = toggle;

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 0); Grid.SetColumn(toggle, 1);
        grid.Children.Add(text); grid.Children.Add(toggle);

        return new Border { Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(14, 10, 14, 10), Child = grid };
    }

    private async void Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: ScheduledTaskInfo t } sw) return;
        // The change before this one is still being made: the switch stays where that one put it.
        if (_changing.TryGetValue(t.Path, out bool busy)) { if (sw.IsOn != busy) sw.IsOn = busy; return; }
        if (sw.IsOn == t.Enabled) return;
        if (DemoData.RefuseChanges())
        {
            sw.Toggled -= Toggle_Toggled; sw.IsOn = t.Enabled; sw.Toggled += Toggle_Toggled;
            return;
        }

        bool on = sw.IsOn;
        _changing[t.Path] = on;
        PowerX.Core.Processes.ActionResult r;
        try { r = await Task.Run(() => ScheduledTasks.SetEnabled(t.Path, on)); }
        catch (Exception ex)
        {
            App.Log("Tasks.Change", ex);
            r = PowerX.Core.Processes.ActionResult.Fail(ex.Message);
        }
        finally { _changing.Remove(t.Path); }

        // Scrolling, a search or a rescan may have built the row again meanwhile.
        var shown = _switches.GetValueOrDefault(t.Path, sw);
        if (!r.Success)
        {
            if (shown.Tag is ScheduledTaskInfo now) shown.IsOn = now.Enabled;
            await Services.Dialogs.ShowAsync(new ContentDialog
            {
                Title = "Could not change this task", Content = r.Message ?? "Unknown error.",
                CloseButtonText = "OK", XamlRoot = XamlRoot,
            });
            return;
        }

        // Only this row changed, so it is updated where it is: rebuilding the list took the
        // keyboard focus off the switch and read every task again.
        var changed = (_all.FirstOrDefault(x => x.Path == t.Path) ?? t) with { Enabled = on };
        shown.Tag = changed;
        shown.IsOn = on;
        _all = _all.Select(x => x.Path == t.Path ? changed : x).ToList();
        // The row is built again from this when it scrolls back into view.
        foreach (var item in _items)
            if (item.Task.Path == t.Path) item.Task = changed;
        if (_loading) await LoadAsync();   // the running rescan may have read it before the change
        else UpdateSummary();
    }

    // Exceptions (a file held open by Excel, a folder that cannot be written) are reported
    // in a dialog by CsvExport, not swallowed here.
    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await Services.CsvExport.SaveAsync("Tasks", "powerx-scheduled-tasks.csv", "Save the task list",
            ["Path", "Name", "Enabled", "Stance", "Triggers", "Action", "LastRun"],
            () => _all.Select(t => (IReadOnlyList<string>)[
                t.Path, t.Name, t.Enabled ? "yes" : "no", t.Stance.ToString(), t.Triggers, t.Action,
                t.LastRun?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            ]));

    /// <summary>The documented SCHED_S_* results are informational successes, so they are spelled
    /// out; 0 is a clean run and needs no note at all; anything else really is a failure and keeps
    /// its code so it can be looked up.</summary>
    private static string ResultNote(int? lastResult) => lastResult switch
    {
        null => " (result unavailable)",
        0 => "",
        0x00041300 => " (ready)",
        0x00041301 => " (still running)",
        0x00041302 => " (task disabled)",
        0x00041303 => "",                       // has not run: no run time is shown anyway
        0x00041304 => " (no more runs scheduled)",
        0x00041305 => " (not scheduled)",
        0x00041306 => " (was ended)",
        0x00041307 => " (no valid triggers)",
        0x00041308 => " (waiting on an event)",
        _ => $" (failed, 0x{lastResult:X8})",
    };

    private static string StanceHeading(TaskStance s) => s switch
    {
        TaskStance.Telemetry => "Telemetry and reporting",
        TaskStance.Optional => "Third-party updaters and helpers",
        TaskStance.Unreviewed => "Everything else",
        TaskStance.KeepSystem => "Windows needs these (cannot be switched off here)",
        _ => s.ToString(),
    };

    private static string StanceTag(TaskStance s) => s switch
    {
        TaskStance.Telemetry => "Telemetry",
        TaskStance.Optional => "Optional",
        TaskStance.KeepSystem => "Leave alone",
        _ => "",
    };
}
