using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class HistoryPage : Page
{
    /// <summary>Rows are plain panel children, all of them built, and a full history is thousands.</summary>
    private const int PageSize = 200;

    private int _limit = PageSize;

    public HistoryPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    /// <summary>A tweak can also change while this page is open (Ctrl+K, a profile still being
    /// applied): show it when it is done.</summary>
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        TweakSession.Changed += Session_Changed;
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e) =>
        TweakSession.Changed -= Session_Changed;

    private void Session_Changed(object? sender, EventArgs e)
    {
        if (!TweakSession.Busy && !_undoing) _ = LoadAsync();
    }

    /// <summary>This page's own Undo reloads by itself, and only when something was changed.</summary>
    private bool _undoing;

    private List<ChangeRecord> _newest = [];
    private HashSet<ChangeRecord> _undoable = new(ReferenceEqualityComparer.Instance);
    private int _loadGen;

    /// <summary>Read the log, and what can still be undone (the registry and services for every
    /// tweak), off the UI thread.</summary>
    private async Task LoadAsync()
    {
        int gen = ++_loadGen;
        List<ChangeRecord> newest;
        HashSet<ChangeRecord> undoable;
        try
        {
            (newest, undoable) = await Task.Run(() =>
            {
                var history = DemoData.Active ? DemoData.TweakHistory() : new ChangeLog().ReadAll();
                return (history.OrderByDescending(r => r.Timestamp).ToList(), UndoableRecords(history));
            });
        }
        catch (Exception ex)
        {
            // An unreadable log (locked, access denied) must leave a page that says so.
            App.Log("History.Read", ex);
            if (gen != _loadGen) return;
            Timeline.Children.Clear();
            Timeline.Children.Add(new TextBlock
            {
                Text = "Could not read the change history: " + ex.Message, TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            });
            return;
        }
        if (gen != _loadGen) return;
        (_newest, _undoable) = (newest, undoable);
        Render();
    }

    private void Render()
    {
        Timeline.Children.Clear();
        if (_newest.Count == 0) Timeline.Children.Add(EmptyState());
        else AppendRows(0);
    }

    /// <summary>Add the rows from <paramref name="from"/> up to the limit, under their days, and
    /// the button for the ones after that.</summary>
    private void AppendRows(int from)
    {
        DateTime? last = from > 0 ? _newest[from - 1].Timestamp.LocalDateTime.Date : null;
        foreach (var r in _newest.Take(_limit).Skip(from))
        {
            var day = r.Timestamp.LocalDateTime.Date;
            if (day != last)
            {
                // The first day sits right under the page header's rule; later days get room above.
                Timeline.Children.Add(new TextBlock
                {
                    // The year only when it is not this one, so last December is not read as this one.
                    Text = day.ToString(day.Year == DateTime.Now.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy"),
                    Style = (Style)AppResources.Get("SectionHeaderStyle"),
                    Margin = new Thickness(2, last is null ? 0 : 12, 0, 0),
                });
                last = day;
            }
            Timeline.Children.Add(BuildRow(r, _undoable.Contains(r) ? Undo_Click : null));
        }

        if (_newest.Count <= _limit) return;
        var more = new Button
        {
            Content = $"Show older changes ({_newest.Count - _limit:N0} more)",
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
        };
        more.Click += (_, _) =>
        {
            // Added below what is there, so the list does not jump back to the top.
            int shown = _limit;
            bool keyboard = more.FocusState == FocusState.Keyboard;
            Timeline.Children.Remove(more);
            _limit += PageSize;
            int at = Timeline.Children.Count;
            AppendRows(shown);
            if (keyboard && Timeline.Children.Count > at && Timeline.Children[^1] is Button next)
                next.Loaded += (_, _) => next.Focus(FocusState.Keyboard);
        };
        Timeline.Children.Add(more);
    }

    /// <summary>The row that offers Undo for each tweak PowerX applied and that is still on: the
    /// latest one that turned it on. By reference, since two records can be equal.</summary>
    private static HashSet<ChangeRecord> UndoableRecords(IReadOnlyList<ChangeRecord> history)
    {
        var rows = new HashSet<ChangeRecord>(ReferenceEqualityComparer.Instance);
        if (DemoData.Active || history.Count == 0) return rows;
        try
        {
            rows.UnionWith(new TweakEngine(TweakCatalog.Default).RestoreRecords(history));
        }
        catch (Exception ex) { App.Log("History.Undoable", ex); }   // the list still shows
        return rows;
    }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } button) return;
        var engine = new TweakEngine(TweakCatalog.Default);
        if (engine.Find(id) is not { } def) return;
        // The same one-at-a-time rule as the Tweaks page, taken before the question is asked.
        if (!TweakSession.TryBegin($"Restoring {def.Name}…"))
        {
            await Dialogs.InfoAsync("A tweak change is still running", "Wait for it to finish (see the Tweaks page), then try again.", XamlRoot);
            return;
        }
        int row = UndoButtons().IndexOf(button);
        bool focused = button.FocusState != FocusState.Unfocused;
        button.IsEnabled = false;
        _undoing = true;
        ChangeRecord? result = null;
        try
        {
            if (!await Dialogs.ConfirmAsync("Undo this change?",
                    $"{def.Name} goes back to the Windows default.", "Undo", destructive: false, XamlRoot)) return;
            result = await Task.Run(() => engine.Execute(id, ChangeAction.Revert, expectedState: TweakState.Applied));
        }
        catch (Exception ex)
        {
            App.Log("History.Undo", ex);
            await Dialogs.InfoAsync("Could not undo the change", ex.Message);
        }
        finally
        {
            TweakSession.End();
            _undoing = false;
            button.IsEnabled = true;
        }
        if (result is null) return;
        await LoadAsync();
        if (!result.Success)
            await Dialogs.InfoAsync("Change finished with an issue", result.Message ?? "Unknown error.");
        else if (def.Restart != RestartScope.None)
            await Dialogs.InfoAsync("Restart required", def.Restart.Sentence());
        // The list was built again and the row pressed has no Undo any more: on to the next one.
        // Not when the user has moved on to another page meanwhile.
        if (focused && IsLoaded && UndoButtons() is { Count: > 0 } left)
            FocusReturn.To(left[Math.Clamp(row, 0, left.Count - 1)]);
    }

    private List<Button> UndoButtons() =>
        Timeline.Children.OfType<Border>().Select(b => b.Child).OfType<Grid>()
            .SelectMany(g => g.Children.OfType<Button>()).Where(b => b.Tag is string).ToList();

    /// <summary>What will be here and where to start, instead of one line on an empty page.</summary>
    private static Border EmptyState()
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "No changes yet", Style = (Style)AppResources.Get("BodyStrongTextBlockStyle") });
        text.Children.Add(new TextBlock
        {
            Text = "Every tweak you switch on or off, and every profile you apply, is listed here with its state before and after.",
            Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap,
        });
        var open = new Button { Content = "Open Tweaks", VerticalAlignment = VerticalAlignment.Center };
        open.Click += (_, _) => App.Window?.Navigate("tweaks");

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon
        {
            Glyph = "\uE81C", FontSize = 20, VerticalAlignment = VerticalAlignment.Center,
            Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(open, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(open);
        return new Border { Style = (Style)AppResources.Get("CardStyle"), Child = grid };
    }

    private static Border BuildRow(ChangeRecord r, RoutedEventHandler? undo)
    {
        bool same = r.PreviousState == r.ResultingState;
        var chip = !r.Success ? Design.Chip("Failed", ChipTone.Bad)
            : same ? Design.Chip("No change")
            : r.Action == ChangeAction.Apply ? Design.Chip("Applied", ChipTone.Good)
            : Design.Chip("Restored");

        var time = new TextBlock
        {
            Text = $"{r.Timestamp.LocalDateTime:HH:mm}", VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0), FontSize = 12,
            Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
        };

        var title = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        title.Children.Add(new TextBlock
        {
            Text = r.TweakName, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        title.Children.Add(chip);

        string attempt = r.Action == ChangeAction.Apply ? "Could not be applied" : "Could not be restored";
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(title);
        text.Children.Add(new TextBlock
        {
            Text = r.Success
                ? (same ? $"It was already {StateText(r.ResultingState)}" : $"From {StateText(r.PreviousState)} to {StateText(r.ResultingState)}")
                : string.IsNullOrWhiteSpace(r.Message) ? $"{attempt}. No reason was recorded." : $"{attempt}: {r.Message}",
            // Failure messages are often a full sentence or two; without wrapping they ran past
            // the card edge and were cut off.
            TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
        });
        text.Children.Add(new TextBlock
        {
            Text = $"{r.TweakId}  ·  Windows build {r.WindowsBuild}  ·  session {r.SessionId}",
            FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
        });

        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(time);
        grid.Children.Add(text);
        if (undo is not null)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var button = new Button { Content = "Undo", Tag = r.TweakId, VerticalAlignment = VerticalAlignment.Center, AllowFocusWhenDisabled = true };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Undo {r.TweakName}");
            button.Click += undo;
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }
        return new Border
        {
            Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(14, 10, 14, 10), Child = grid,
        };
    }

    /// <summary>The recorded state names (TweakState) in words.</summary>
    private static string StateText(string state) => state switch
    {
        nameof(TweakState.Default) => "the Windows default",
        nameof(TweakState.Applied) => "applied",
        nameof(TweakState.Custom) => "partly set",
        nameof(TweakState.NotApplicable) => "not available on this PC",
        _ => "an unknown state",
    };
}
