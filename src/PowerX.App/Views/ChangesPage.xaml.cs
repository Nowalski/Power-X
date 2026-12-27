using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class ChangesPage : Page
{
    private List<(DateTimeOffset When, string Path)> _snapshots = [];
    private bool _loading;

    public ChangesPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    /// <summary>The page is cached, so without this it kept offering the snapshots of its first
    /// visit: one taken in the background since then did not show until PowerX was restarted.</summary>
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        if (_loading || Services.DemoData.Active) return;
        try
        {
            // With none listed (the first visit's load failed) any snapshot at all is news.
            if (SystemSnapshot.List() is [var newest, ..] && (_snapshots.Count == 0 || newest.Path != _snapshots[0].Path))
                _ = LoadAsync();
        }
        catch (Exception ex) { App.Log("Changes.Navigate", ex); }
    }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            if (Services.DemoData.Active)
            {
                RenderDiff(Services.DemoData.SnapshotDiff());
                Summary.Text = "Comparing this week against last week.";
                FromBox.Items.Clear(); FromBox.Items.Add("7 days ago"); FromBox.SelectedIndex = 0;
                ToBox.Items.Clear(); ToBox.Items.Add("Today"); ToBox.SelectedIndex = 0;
                _loading = false;
                return;
            }

            // First run: no snapshot yet, so take one to serve as a baseline.
            await Task.Run(() => SystemSnapshot.CaptureIfStale(TimeSpan.FromHours(20)));
            _snapshots = SystemSnapshot.List().ToList();

            FromBox.Items.Clear();
            ToBox.Items.Clear();
            foreach (var s in _snapshots)
            {
                FromBox.Items.Add(Label(s.When));
                ToBox.Items.Add(Label(s.When));
            }

            if (_snapshots.Count < 2)
            {
                Summary.Text = _snapshots.Count == 1
                    ? "First snapshot taken. Check back in a day or two, or make a change and take another snapshot to see a comparison."
                    : "No snapshots yet.";
                ShowNote("The differences between two snapshots appear here. Take snapshot now adds one.");
                if (ToBox.Items.Count > 0) ToBox.SelectedIndex = 0;
                if (FromBox.Items.Count > 0) FromBox.SelectedIndex = 0;
                _loading = false;
                return;
            }

            ToBox.SelectedIndex = 0;                                   // newest
            FromBox.SelectedIndex = Math.Min(_snapshots.Count - 1, PickBaseline());
            _loading = false;
            Compare();
        }
        catch (Exception ex)
        {
            App.Log("Changes.Load", ex);
            Summary.Text = "Could not read snapshots: " + ex.Message;
            _loading = false;
        }
    }

    private int PickBaseline()
    {
        // Prefer the newest snapshot that is at least ~a day older than the latest.
        var newest = _snapshots[0].When;
        for (int i = 1; i < _snapshots.Count; i++)
            if (newest - _snapshots[i].When >= TimeSpan.FromHours(20)) return i;
        return _snapshots.Count - 1;
    }

    private static string Label(DateTimeOffset when)
    {
        var ago = DateTimeOffset.Now - when;
        return $"{when.LocalDateTime:ddd d MMM, HH:mm} ({Fmt.Ago(ago)})";
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) Compare();
    }

    private void Compare()
    {
        int from = FromBox.SelectedIndex, to = ToBox.SelectedIndex;
        if (from < 0 || to < 0 || from >= _snapshots.Count || to >= _snapshots.Count) return;
        // Whatever happens below, the rows on screen belong to the pair picked before.
        List.Children.Clear();
        if (from == to)
        {
            Summary.Text = "Both sides are the same snapshot. Pick two different ones to compare.";
            return;
        }

        try
        {
            var a = SystemSnapshot.Load(_snapshots[from].Path);
            var b = SystemSnapshot.Load(_snapshots[to].Path);
            if (a is null || b is null) { Summary.Text = "One of the snapshots could not be read."; return; }

            if (a.TakenAt > b.TakenAt) (a, b) = (b, a);   // Diff wants older then newer
            RenderDiff(SystemSnapshot.Diff(a, b));
        }
        catch (Exception ex)
        {
            App.Log("Changes.Compare", ex);
            Summary.Text = "Could not compare these snapshots: " + ex.Message;
        }
    }

    private void RenderDiff(SnapshotDiff diff)
    {
        List.Children.Clear();
        int n = diff.Changes.Count;
        // What one side could not read was never compared, so it must not count as unchanged.
        var skipped = diff.NotCompared;
        string gap = skipped.Count == 0 ? ""
            : $"Not compared, because one of the snapshots could not read them, or not all of them: {string.Join(", ", skipped.Select(c => CategoryName(c)))}.";
        Summary.Text = (n == 0
            ? skipped.Count == 0 ? "No configuration changes between these two snapshots."
                                 : "No changes in what could be compared."
            : $"{n} change{(n == 1 ? "" : "s")} between {Stamp(diff.FromWhen, diff)} and {Stamp(diff.ToWhen, diff)}.")
            + (gap.Length > 0 ? " " + gap : "");

        if (n == 0)
        {
            ShowNote(skipped.Count == 0
                ? "Startup entries, scheduled tasks, services, programs, drivers and tweaks all match."
                : "Everything that could be compared matches.");
            return;
        }

        foreach (var group in diff.Changes.GroupBy(c => c.Category))
        {
            List.Children.Add(new TextBlock
            {
                Text = $"{CategoryName(group.Key)} ({group.Count()})",
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                Margin = new Thickness(0, List.Children.Count == 0 ? 0 : 8, 0, 0),
            });
            foreach (var c in group)
                List.Children.Add(BuildRow(c));
        }
    }

    /// <summary>The day, with the time when both snapshots are from the same one.</summary>
    private static string Stamp(DateTimeOffset when, SnapshotDiff diff) =>
        when.LocalDateTime.ToString(diff.FromWhen.LocalDateTime.Date == diff.ToWhen.LocalDateTime.Date ? "ddd d MMM HH:mm" : "ddd d MMM");

    private void ShowNote(string text)
    {
        List.Children.Clear();
        List.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)AppResources.Get("MutedStyle"),
        });
    }

    private Border BuildRow(SnapshotChange c)
    {
        var (glyph, brush, verb, tone) = c.Kind switch
        {
            ChangeKind.Added => ("", (Brush)AppResources.Get("SystemFillColorSuccessBrush"), "added", ChipTone.Good),
            ChangeKind.Removed => ("", (Brush)AppResources.Get("SystemFillColorCriticalBrush"), "removed", ChipTone.Bad),
            _ => ("", (Brush)AppResources.Get("SystemFillColorAttentionBrush"), "changed", ChipTone.Info),
        };

        var text = new StackPanel { Spacing = 2 };
        var label = new TextBlock
        {
            Text = c.Label,
            Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(label, c.Label);
        text.Children.Add(label);
        // Before and after are often full command lines or install paths: one trimmed line,
        // the whole value on hover, instead of a line cut off at the card edge.
        var detail = new TextBlock
        {
            Text = c.Kind switch
            {
                ChangeKind.Added => $"now {c.After}",
                ChangeKind.Removed => $"was {c.Before}",
                _ => $"{c.Before} \u2192 {c.After}",
            },
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        };
        ToolTipService.SetToolTip(detail, detail.Text);
        text.Children.Add(detail);

        var icon = new FontIcon
        {
            Glyph = glyph, FontSize = 15, Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        var chip = Design.Chip(verb, tone);
        Grid.SetColumn(chip, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(chip);

        return new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(16, 12, 16, 12),
            Child = grid,
        };
    }

    private static string CategoryName(SnapshotCategory c) => c switch
    {
        SnapshotCategory.Startup => "Startup entries",
        SnapshotCategory.ScheduledTask => "Scheduled tasks",
        SnapshotCategory.Service => "Services",
        SnapshotCategory.Program => "Installed programs",
        SnapshotCategory.Driver => "Drivers",
        SnapshotCategory.Tweak => "PowerX tweaks",
        _ => c.ToString(),
    };

    private async void Snap_Click(object sender, RoutedEventArgs e)
    {
        if (Services.DemoData.RefuseChanges()) return;
        SnapButton.IsEnabled = false;
        SnapButton.Content = "Taking snapshot…";
        try
        {
            await Task.Run(() => SystemSnapshot.Save(SystemSnapshot.Capture()));
            await LoadAsync();
        }
        catch (Exception ex)
        {
            App.Log("Changes.Snap", ex);
            Summary.Text = "Could not take a snapshot: " + ex.Message;
        }
        finally
        {
            SnapButton.IsEnabled = true;
            SnapButton.Content = "Take snapshot now";
        }
    }
}
