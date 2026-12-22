using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class HealthCheckPage : Page
{
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _scannedOnce;

    public HealthCheckPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        Loaded += (_, _) => { if (!_scannedOnce) { _scannedOnce = true; _ = ScanAsync(); } };
    }

    /// <summary>Scan, or stop the scan that is running.</summary>
    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) { _ = ScanAsync(); return; }
        if (_cts is { IsCancellationRequested: false } running)
        {
            running.Cancel();
            ScanHeadline.Text = "Stopping…";
        }
    }

    private async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        var cts = _cts = new CancellationTokenSource();

        // The button stays enabled as Stop: a deep scan takes up to a minute, and disabling the
        // button under the keyboard focus sent the focus elsewhere on the page.
        ScanButton.Content = "Stop";
        DeepToggle.IsEnabled = false;
        ScanHeadline.Text = "Scanning…";
        ScanDetail.Text = DeepToggle.IsChecked == true
            ? "This includes the component-store analysis, which can take up to a minute."
            : "Usually a few seconds.";

        try
        {
            HealthReport report = Services.DemoData.Active
                ? Services.DemoData.HealthReport()
                : await HealthCheck.ScanAsync(DeepToggle.IsChecked == true, cts.Token);
            if (cts.IsCancellationRequested) { ShowStopped(); return; }
            _report = report;
            Render(report);
        }
        catch (OperationCanceledException) { ShowStopped(); }
        catch (Exception ex)
        {
            App.Log("HealthCheck.Scan", ex);
            ScanHeadline.Text = "Could not finish the scan";
            ScanDetail.Text = ex.Message;
        }
        finally
        {
            ScanButton.Content = _report is null ? "Scan my PC" : "Scan again";
            DeepToggle.IsEnabled = true;
            _busy = false;
        }
    }

    private HealthReport? _report;

    /// <summary>After Stop: what the last finished scan found, if there was one, is still listed.</summary>
    private void ShowStopped()
    {
        ScanHeadline.Text = "Scan stopped";
        ScanDetail.Text = _report is { } r
            ? $"The score and the list are from {r.When.LocalDateTime:ddd d MMM, HH:mm}."
            : "Nothing was checked. Press Scan my PC to start again.";
    }

    private void Render(HealthReport report)
    {
        ScoreText.Text = report.Score.ToString();
        ScoreText.Foreground = (Brush)AppResources.Get(report.Score switch
        {
            >= 85 => "SystemFillColorSuccessBrush",
            >= 60 => "SystemFillColorCautionBrush",
            _ => "SystemFillColorCriticalBrush",
        });

        ScanHeadline.Text = report.Items.Count == 0
            ? (report.NotChecked.Count == 0 ? "Nothing to report" : "Nothing found, but not everything could be checked")
            : $"{report.Items.Count} item{(report.Items.Count == 1 ? "" : "s")} worth a look "
              + $"({report.High} high, {report.Medium} medium, {report.Low} low impact)";
        ScanDetail.Text = $"Scanned {report.When.LocalDateTime:ddd d MMM, HH:mm}"
                         + (report.Deep ? "  ·  included the component store" : "");

        List.Children.Clear();
        if (report.NotChecked.Count > 0)
            List.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Title = "Not checked",
                Message = $"PowerX could not read: {string.Join(", ", report.NotChecked)}. The score does not cover {(report.NotChecked.Count == 1 ? "it" : "them")}.",
            });
        if (report.Items.Count == 0 && report.NotChecked.Count == 0)
        {
            List.Children.Add(new TextBlock
            {
                Text = "Nothing outstanding in any of PowerX's checks. That is a good sign, though it does not mean the machine is perfect, only that nothing here needs attention right now.",
                Style = (Style)AppResources.Get("MutedStyle"),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var group in report.Items.GroupBy(i => i.Impact).OrderBy(g => g.Key))
        {
            List.Children.Add(new TextBlock
            {
                Text = $"{ImpactHeading(group.Key)}  ({group.Count()})",
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                Margin = new Thickness(2, 10, 0, 2),
            });
            foreach (var item in group) List.Children.Add(BuildRow(item));
        }
    }

    private Border BuildRow(Recommendation r)
    {
        var brush = (Brush)AppResources.Get(r.Impact switch
        {
            RecommendationImpact.High => "SystemFillColorCriticalBrush",
            RecommendationImpact.Medium => "SystemFillColorCautionBrush",
            _ => "TextFillColorSecondaryBrush",
        });

        var text = new StackPanel { Spacing = 2 };
        // A ShrinkRow, not a horizontal StackPanel: the StackPanel measured the title at infinite
        // width, so its ellipsis never applied and a long title pushed the category chip off the row.
        var head = new Controls.ShrinkRow { Spacing = 8 };
        var title = new TextBlock
        {
            Text = r.Title, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(title, r.Title);
        Controls.ShrinkRow.SetShrinkOrder(title, 1);
        Controls.ShrinkRow.SetShrinkMin(title, 80);
        head.Children.Add(title);
        head.Children.Add(Design.Chip(r.Category));
        text.Children.Add(head);
        text.Children.Add(new TextBlock
        {
            Text = r.Detail, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bar = new Border { Background = brush, CornerRadius = new CornerRadius(3) };
        Grid.SetColumn(bar, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(bar);
        grid.Children.Add(text);

        if (r.NavigateTag is not null)
        {
            var go = new Button { Content = r.NavigateLabel ?? "Go to page", VerticalAlignment = VerticalAlignment.Center, Tag = r.NavigateTag };
            // Named after its item too: a screen reader otherwise hears "Open Tools" several times over.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(go, $"{go.Content}: {r.Title}");
            go.Click += (s, _) => App.Window?.Navigate((string)((Button)s).Tag);
            Grid.SetColumn(go, 2);
            grid.Children.Add(go);
        }

        return new Border { Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(12, 10, 12, 11), Child = grid };
    }

    private static string ImpactHeading(RecommendationImpact i) => i switch
    {
        RecommendationImpact.High => "Worth doing soon",
        RecommendationImpact.Medium => "Worth a look",
        _ => "Minor",
    };
}
