using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        Render();
    }

    private void Render()
    {
        IReadOnlyList<ChangeRecord> records;
        try { records = new ChangeLog().ReadAll(); }
        catch (Exception ex)
        {
            // Runs in the constructor: an unreadable log (locked, access denied) must leave a
            // page that says so, not a navigation that fails into a blank frame.
            App.Log("History.Read", ex);
            Timeline.Children.Clear();
            Timeline.Children.Add(new TextBlock
            {
                Text = "Could not read the change history: " + ex.Message, TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            });
            return;
        }
        Timeline.Children.Clear();

        if (records.Count == 0)
        {
            Timeline.Children.Add(EmptyState());
            return;
        }

        bool firstDay = true;
        foreach (var day in records.OrderByDescending(r => r.Timestamp)
                     .GroupBy(r => r.Timestamp.LocalDateTime.Date))
        {
            // The first day sits right under the page header's rule; later days get room above.
            Timeline.Children.Add(new TextBlock
            {
                // The year only when it is not this one, so last December is not read as this one.
                Text = day.Key.ToString(day.Key.Year == DateTime.Now.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy"),
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                Margin = new Thickness(2, firstDay ? 0 : 12, 0, 0),
            });
            firstDay = false;

            foreach (var r in day)
            {
                Timeline.Children.Add(BuildRow(r));
            }
        }
    }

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

    private static Border BuildRow(ChangeRecord r)
    {
        bool same = r.PreviousState == r.ResultingState;
        var chip = !r.Success ? Design.Chip("Failed", ChipTone.Bad)
            : same ? Design.Chip("No change")
            : r.Action == ChangeAction.Apply ? Design.Chip("Applied", ChipTone.Good)
            : Design.Chip("Restored", ChipTone.Info);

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
