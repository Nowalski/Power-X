using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Crash;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class CrashPage : Page
{
    private bool _loaded;
    private int _scanGen;

    /// <summary>The scan in progress. A new scan cancels it: changing the range or ticking
    /// "dumps" twice used to leave every superseded scan running to the end (reading dumps,
    /// sometimes for many seconds) with nobody waiting for the result.</summary>
    private CancellationTokenSource? _scanCts;

    public CrashPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        _loaded = true;
        _ = ScanAsync();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e) => _scanCts?.Cancel();

    private void Range_Changed(object sender, SelectionChangedEventArgs e) { if (_loaded) _ = ScanAsync(); }
    private void Dumps_Changed(object sender, RoutedEventArgs e) { if (_loaded) _ = ScanAsync(); }
    private void Rescan_Click(object sender, RoutedEventArgs e) => _ = ScanAsync();

    private async Task ScanAsync()
    {
        int gen = ++_scanGen;   // supersede any scan still running
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        RescanButton.IsEnabled = false;
        Summary.Text = "Scanning what Windows recorded…";
        List.Children.Clear();

        int days = RangeBox.SelectedIndex switch { 0 => 7, 2 => 90, _ => 30 };
        bool dumps = DumpsBox.IsChecked == true;

        var opt = new CrashScanner.ScanOptions
        {
            Window = TimeSpan.FromDays(days),
            ReadDumps = dumps,
            IncludeMachineStore = dumps || PrivilegeCheck.IsElevated(),
            Max = 80,
            Cancel = cts.Token,
        };

        CrashScan scan;
        try
        {
            scan = Services.DemoData.Active
                // Newest first, as the scan returns them: the newest report is the one that opens.
                ? new CrashScan([.. Services.DemoData.Crashes().OrderByDescending(c => c.When)])
                : await Task.Run(() => CrashScanner.ScanWithGaps(opt), cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;   // a newer scan took over
        }
        catch (Exception ex)
        {
            App.Log("CrashScan", ex);
            if (gen != _scanGen) return;
            Summary.Text = "Could not read crash history: " + ex.Message;
            RescanButton.IsEnabled = true;
            return;
        }

        finally
        {
            if (_scanCts == cts) _scanCts = null;
            cts.Dispose();
        }

        if (gen != _scanGen) return;   // a newer scan started while this one ran
        RescanButton.IsEnabled = true;

        if (dumps && !PrivilegeCheck.IsElevated())
            List.Children.Add(Note("Run PowerX as administrator to read the machine crash store and inspect dumps. Showing the reports visible to your account only."));

        var insights = scan.Insights;
        if (scan.Note is { } gap)
            List.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = "Not everything was read", Message = gap });

        if (insights.Count == 0 && scan.Note is not null)
        {
            Summary.Text = $"No crashes found in the last {days} days in what could be read.";
            return;
        }
        if (insights.Count == 0)
        {
            Summary.Text = $"No crashes, hangs or stop errors recorded in the last {days} days.";
            List.Children.Add(Note("Nothing to report. That's the good outcome."));
            return;
        }

        // At the scan's cap these are only the newest, and the counts beside them are too.
        string total = insights.Count >= opt.Max
            ? $"The newest {insights.Count} events"
            : $"{insights.Count} event{(insights.Count == 1 ? "" : "s")}";
        Summary.Text = $"{total} in the last {days} days · "
            + string.Join(" · ", insights.GroupBy(i => i.Kind)
                .Select(g => $"{g.Count()} {KindWord(g.Key, g.Count() != 1)}"));

        // Only the newest report opens by itself: with every confident one open, a bad month was
        // pages of small print before the second crash came into view.
        for (int n = 0; n < insights.Count; n++)
            List.Children.Add(BuildCard(insights[n], open: n == 0));
    }

    private Expander BuildCard(CrashInsight i, bool open)
    {
        // A WrapPanel, as on Startup: a horizontal StackPanel measured a long subject (a full
        // module path, a stop code with its driver) at infinite width, so it was cut off at the
        // card edge and took the chips and the time with it. Now they move to a second line.
        var header = new Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new TextBlock
        {
            Text = i.Subject,
            Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(Design.Chip(KindWord(i.Kind), KindTone(i.Kind)));
        // How sure PowerX is says nothing good or bad about the crash, so it takes no colour.
        header.Children.Add(Design.Chip(ConfWord(i.Confidence)));
        header.Children.Add(new TextBlock
        {
            Text = i.When.LocalDateTime.ToString("ddd d MMM, HH:mm"),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });

        var body = new StackPanel { Spacing = 16 };
        AddSection(body, "Observed facts", i.Facts);
        AddSection(body, "Likely cause", i.LikelyCauses);
        AddSection(body, "What you can try", i.Remediation);
        AddSection(body, "Still missing", i.Missing, muted: true);

        if (i.ArtifactPath is { } path)
        {
            var folder = new Button { Content = "Open the report folder" };
            folder.Click += (_, _) =>
            {
                try
                {
                    var target = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
                    var r = PowerX.Core.Processes.ShellLauncher.Open(target);
                    if (!r.Success) throw new InvalidOperationException(r.Message);
                }
                catch (Exception ex)
                {
                    App.Log("Crash.OpenFolder", ex);
                    _ = Services.Dialogs.InfoAsync("Could not open the report folder", $"{path}\n\n{ex.Message}");
                }
            };
            body.Children.Add(folder);
        }
        body.Children.Add(new TextBlock
        {
            Text = $"Source: {i.Source}", FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });

        // The Expander is the card: wrapped in a second card, it showed as a box inside a box.
        var expander = new Expander
        {
            Header = header,
            Content = body,
            Padding = new Thickness(16, 14, 16, 16),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = open,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(expander,
            $"{i.Subject}, {KindWord(i.Kind)}, {ConfWord(i.Confidence)}, {i.When.LocalDateTime:g}");
        return expander;
    }

    private static void AddSection(StackPanel host, string title, IReadOnlyList<string> lines, bool muted = false)
    {
        if (lines.Count == 0) return;
        var section = new StackPanel { Spacing = 4 };
        section.Children.Add(new TextBlock
        {
            Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });
        var brush = (Brush)AppResources.Get(muted ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        foreach (var l in lines)
        {
            // Two columns, so a wrapped line continues under its text and not under the bullet.
            // An indented line belongs to the one above it (a stack frame) and has no bullet.
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (!l.StartsWith("  "))
                row.Children.Add(new TextBlock { Text = "\u2022", FontSize = 12, Foreground = brush });
            var text = new TextBlock { Text = l.Trim(), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = brush };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            section.Children.Add(row);
        }
        host.Children.Add(section);
    }

    private TextBlock Note(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 0, 4),
        Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
    };

    private static string KindWord(CrashKind k, bool plural = false)
    {
        string s = k switch
        {
            CrashKind.Bugcheck => "stop error",
            CrashKind.AppHang => "hang",
            CrashKind.ManagedException => ".NET crash",
            CrashKind.LiveKernelReport => "kernel reset",
            _ => "crash",
        };
        if (!plural) return s;
        return s.EndsWith("crash") ? s + "es" : s + "s";
    }

    private static string ConfWord(CrashConfidence c) => c switch
    {
        CrashConfidence.High => "high confidence",
        CrashConfidence.Moderate => "moderate confidence",
        CrashConfidence.Low => "low confidence",
        _ => "insufficient evidence",
    };

    private static ChipTone KindTone(CrashKind k) => k switch
    {
        CrashKind.Bugcheck => ChipTone.Bad,
        CrashKind.AppHang => ChipTone.Caution,
        _ => ChipTone.Neutral,
    };
}
