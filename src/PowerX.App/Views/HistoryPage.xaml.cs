using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Transactions;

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
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            return;
        }
        Timeline.Children.Clear();

        if (records.Count == 0)
        {
            Timeline.Children.Add(new TextBlock
            {
                Text = "No changes recorded yet. Changes you make in Tweaks appear here.",
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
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
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                Margin = new Thickness(0, firstDay ? 0 : 12, 0, 0),
            });
            firstDay = false;

            foreach (var r in day)
            {
                var card = new Border
                {
                    Style = (Style)Application.Current.Resources["CardStyle"],
                    Child = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = $"{r.Timestamp.LocalDateTime:HH:mm}  ·  {r.Action}  {r.TweakName}",
                                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                                TextWrapping = TextWrapping.Wrap,
                            },
                            new TextBlock
                            {
                                Text = r.Success
                                    ? (r.PreviousState == r.ResultingState
                                        ? $"No change, already {r.ResultingState}"
                                        : $"{r.PreviousState} → {r.ResultingState}")
                                    : string.IsNullOrWhiteSpace(r.Message) ? "Failed" : $"Failed: {r.Message}",
                                // Failure messages are often a full sentence or two; without
                                // wrapping they ran past the card edge and were cut off.
                                TextWrapping = TextWrapping.Wrap,
                                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                            },
                            new TextBlock
                            {
                                Text = $"{r.TweakId}  ·  build {r.WindowsBuild}  ·  session {r.SessionId}",
                                FontSize = 11,
                                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
                            },
                        },
                    },
                };
                Timeline.Children.Add(card);
            }
        }
    }
}
