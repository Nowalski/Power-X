using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Views;

public sealed partial class EventLogPage : Page
{
    private IReadOnlyList<EventGroup> _all = [];
    private string _filter = "";
    private bool _loaded;

    /// <summary>Set once the XAML is built, so the window box's initial selection does not start
    /// a load of its own. Not <see cref="_loaded"/>: that is false while a load runs and after one
    /// failed, and Refresh, the window box and Warnings used to do nothing at all then.</summary>
    private bool _ready;

    /// <summary>Which load is the newest. A load overtaken by another (the window changed while
    /// it ran) drops its result instead of showing the old window's events under the new one.</summary>
    private int _loadGen;

    public EventLogPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ready = true;
        _ = LoadAsync();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) { _filter = Filter.Text.Trim(); if (_loaded) Render(); }
    private void Reload(object sender, RoutedEventArgs e) { if (_ready) _ = LoadAsync(); }
    private void Reload(object sender, SelectionChangedEventArgs e) { if (_ready) _ = LoadAsync(); }

    private async Task LoadAsync()
    {
        int gen = ++_loadGen;
        _loaded = false;
        RefreshButton.IsEnabled = false;
        Summary.Text = "Reading the event logs…";
        var window = WindowBox.SelectedIndex switch { 0 => TimeSpan.FromHours(24), 2 => TimeSpan.FromDays(30), _ => TimeSpan.FromDays(7) };
        bool warnings = WarnToggle.IsChecked == true;

        IReadOnlyList<EventGroup> groups;
        try
        {
            groups = Services.DemoData.Active
                ? Services.DemoData.EventGroups()
                : await EventLogBrowser.ReadAsync(window, warnings);
        }
        catch (Exception ex)
        {
            App.Log("EventLog.Load", ex);
            if (gen != _loadGen) return;
            Summary.Text = "Could not read the event logs: " + ex.Message;
            RefreshButton.IsEnabled = true;
            return;
        }
        if (gen != _loadGen) return;   // a newer load is running and shows its own result
        RefreshButton.IsEnabled = true;
        _all = groups;
        _loaded = true;
        Render();
    }

    private void Render()
    {
        int crit = _all.Count(g => g.Level == EventLevel2.Critical);
        int err = _all.Count(g => g.Level == EventLevel2.Error);
        // Only name the levels that actually occurred, and pluralise properly, the way the other
        // summary lines in the app do. "0 critical, 12 error source(s)" read like a template.
        var parts = new List<string>();
        if (crit > 0) parts.Add($"{crit} critical");
        if (err > 0) parts.Add($"{err} {(err == 1 ? "error" : "errors")}");
        Summary.Text = _all.Count == 0
            ? "Nothing logged in this window. That is a good sign."
            : $"{_all.Count} distinct {(_all.Count == 1 ? "entry" : "entries")}"
              + (parts.Count > 0 ? $": {string.Join(", ", parts)}" : "")
              + ". Grouped by source and id, most frequent first.";

        IEnumerable<EventGroup> shown = _all;
        if (_filter.Length > 0)
            shown = shown.Where(g =>
                g.Provider.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                g.SampleMessage.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                g.EventId.ToString(CultureInfo.InvariantCulture).Contains(_filter) ||
                g.Log.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                (g.Explanation?.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false));

        // Rows are built cards in a plain panel, so a 30-day window with warnings stops at the
        // first 400; say so instead of letting the list look complete.
        const int MaxRows = 400;
        var list = shown.ToList();
        List.Children.Clear();
        foreach (var g in list.Take(MaxRows))
            List.Children.Add(BuildRow(g));
        if (list.Count > MaxRows)
            List.Children.Add(new TextBlock
            {
                Text = $"Showing the first {MaxRows} of {list.Count}. Search to narrow the list, or use Export CSV for all of them.",
                Style = (Style)Application.Current.Resources["MutedStyle"], TextWrapping = TextWrapping.Wrap,
            });
        if (List.Children.Count == 0)
            List.Children.Add(new TextBlock { Text = "No entries match.", Style = (Style)Application.Current.Resources["MutedStyle"] });
    }

    private Border BuildRow(EventGroup g)
    {
        var (levelText, brush) = g.Level switch
        {
            EventLevel2.Critical => ("critical", (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"]),
            EventLevel2.Error => ("error", (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"]),
            _ => ("warning", (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]),
        };

        var text = new StackPanel { Spacing = 2 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock
        {
            Text = g.Provider, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        head.Children.Add(Chip($"id {g.EventId}", (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"]));
        head.Children.Add(Chip(levelText, brush));
        head.Children.Add(Chip($"x{g.Count}", (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]));
        head.Children.Add(Chip(g.Log.ToLowerInvariant(), (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"]));
        text.Children.Add(head);

        if (g.Explanation is { } why)
            text.Children.Add(new TextBlock
            {
                Text = why, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
            });
        else if (!string.IsNullOrWhiteSpace(g.SampleMessage))
            text.Children.Add(new TextBlock
            {
                Text = g.SampleMessage, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });

        text.Children.Add(new TextBlock
        {
            Text = g.Count == 1
                ? $"{g.LastSeen.LocalDateTime:g}"
                : $"{g.Count} times, {g.FirstSeen.LocalDateTime:d} to {g.LastSeen.LocalDateTime:g}",
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        });

        return new Border { Style = (Style)Application.Current.Resources["CardStyle"], Margin = new Thickness(0, 3, 0, 3), Child = text };
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            nint hwnd = App.Window is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : 0;
            string? path = Services.NativeFileDialog.SaveFile(hwnd, "powerx-event-log.csv", "csv", "Save the event log summary");
            if (string.IsNullOrEmpty(path)) return;

            Services.CsvExport.Write(path,
                ["Log", "Provider", "EventId", "Level", "Count", "FirstSeen", "LastSeen", "Message"],
                _all.Select(g => (IReadOnlyList<string>)[
                    g.Log, g.Provider, g.EventId.ToString(), g.Level.ToString(), g.Count.ToString(),
                    // Invariant: ':' in a format is the culture's time separator, and a culture
                    // with another calendar would write a different year into the file.
                    g.FirstSeen.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    g.LastSeen.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    g.Explanation ?? g.SampleMessage,
                ]));
        }
        catch (Exception ex) { App.Log("EventLog.Export", ex); }
    }

    private static Border Chip(string text, Brush fg) => new()
    {
        Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
        CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = fg },
    };
}
