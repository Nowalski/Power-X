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
        PageLayout.LeftCap(this, Root, 1000);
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

        IReadOnlyList<CrashInsight> insights;
        try
        {
            insights = Services.DemoData.Active
                ? Services.DemoData.Crashes()
                : await Task.Run(() => CrashScanner.Scan(opt), cts.Token);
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

        if (insights.Count == 0)
        {
            Summary.Text = $"No crashes, hangs or stop errors recorded in the last {days} days.";
            List.Children.Add(Note("Nothing to report. That's the good outcome."));
            return;
        }

        Summary.Text = $"{insights.Count} event{(insights.Count == 1 ? "" : "s")} in the last {days} days · "
            + string.Join(" · ", insights.GroupBy(i => i.Kind)
                .Select(g => $"{g.Count()} {KindWord(g.Key, g.Count() != 1)}"));

        foreach (var i in insights)
            List.Children.Add(BuildCard(i));
    }

    private Border BuildCard(CrashInsight i)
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
        header.Children.Add(Chip(KindWord(i.Kind), KindBrush(i.Kind)));
        header.Children.Add(Chip(ConfWord(i.Confidence), ConfBrush(i.Confidence)));
        header.Children.Add(new TextBlock
        {
            Text = i.When.LocalDateTime.ToString("ddd d MMM, HH:mm"),
            FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
        });

        var body = new StackPanel { Spacing = 10, Margin = new Thickness(0, 6, 0, 2) };
        AddSection(body, "Observed facts", i.Facts);
        AddSection(body, "Likely cause", i.LikelyCauses);
        AddSection(body, "What you can try", i.Remediation);
        AddSection(body, "Still missing", i.Missing, tertiary: true);

        if (i.ArtifactPath is { } path)
        {
            var open = new Button { Content = "Open the report folder", Margin = new Thickness(0, 4, 0, 0) };
            open.Click += (_, _) =>
            {
                try
                {
                    var target = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
                    var r = PowerX.Core.Processes.ShellLauncher.Open(target);
                    if (!r.Success) App.Log("Crash.OpenFolder", new InvalidOperationException(r.Message));
                }
                catch (Exception ex) { App.Log("Crash.OpenFolder", ex); }
            };
            body.Children.Add(open);
        }
        body.Children.Add(new TextBlock
        {
            Text = $"Source: {i.Source}. PowerX did not download symbols, open a dump in a debugger, or upload anything.",
            FontSize = 11, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
        });

        var expander = new Expander
        {
            Header = header,
            Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = i.Confidence >= CrashConfidence.Moderate,
        };
        return new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(6, 0, 6, 0),
            Child = expander,
        };
    }

    private static void AddSection(StackPanel host, string title, IReadOnlyList<string> lines, bool tertiary = false)
    {
        if (lines.Count == 0) return;
        host.Children.Add(new TextBlock
        {
            Text = title, FontSize = 12,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });
        foreach (var l in lines)
            host.Children.Add(new TextBlock
            {
                Text = (l.StartsWith("  ") ? "" : "•  ") + l.Trim(),
                FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(l.StartsWith("  ") ? 14 : 0, 0, 0, 0),
                Foreground = tertiary
                    ? (Brush)AppResources.Get("TextFillColorTertiaryBrush")
                    : (Brush)AppResources.Get("TextFillColorPrimaryBrush"),
            });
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

    private Border Chip(string text, Brush fg) => new()
    {
        Background = (Brush)AppResources.Get("LayerFillColorDefaultBrush"),
        CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = fg },
    };

    private static Brush KindBrush(CrashKind k) => (Brush)AppResources.Get(
        k == CrashKind.Bugcheck ? "SystemFillColorCriticalBrush"
        : k == CrashKind.AppHang ? "SystemFillColorCautionBrush"
        : "TextFillColorSecondaryBrush");

    private static Brush ConfBrush(CrashConfidence c) => (Brush)AppResources.Get(
        c == CrashConfidence.High ? "SystemFillColorSuccessBrush"
        : c == CrashConfidence.Moderate ? "SystemFillColorCautionBrush"
        : "TextFillColorTertiaryBrush");
}
