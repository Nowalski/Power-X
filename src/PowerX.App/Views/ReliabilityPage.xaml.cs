using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using Windows.UI;

namespace PowerX.App.Views;

public sealed record ReliabilityRowVm(string When, string Title, string Detail, Brush Dot);

/// <summary>
/// "Has this PC been stable lately?": restart history, Reliability Monitor's records and score,
/// the last update and any pending restart, from <see cref="ReliabilityHistory"/>. Read-only.
/// Cached, so coming back to the page shows the last result at once instead of re-querying WMI.
/// </summary>
public sealed partial class ReliabilityPage : Page
{
    private static readonly SolidColorBrush Bad = new(Color.FromArgb(0xFF, 0xE0, 0x4F, 0x4F));
    private static readonly SolidColorBrush Warn = new(Color.FromArgb(0xFF, 0xE8, 0xA3, 0x3D));
    private static readonly SolidColorBrush Good = new(Color.FromArgb(0xFF, 0x3A, 0xA0, 0x55));
    private static readonly SolidColorBrush Neutral = new(Color.FromArgb(0xFF, 0x2A, 0x9D, 0xB3));
    private static readonly SolidColorBrush Quiet = new(Color.FromArgb(0x66, 0x88, 0x88, 0x88));

    private ReliabilitySummary? _summary;
    private bool _loading;
    private int _days = 30;

    public ReliabilityPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        StabilityChart.Accent = Color.FromArgb(0xFF, 0x3A, 0xA0, 0x55);
        Design.Show(RebootBar, false);
        SizeChanged += (_, e) => FitLists(e.NewSize.Width);
    }

    /// <summary>
    /// The two lists side by side only where each has room for its text. In code, because Windows
    /// evaluates adaptive triggers on a page's root element only: on this inner grid they never
    /// ran, and the small window squeezed every entry into four short lines.
    /// </summary>
    private void FitLists(double pageWidth)
    {
        bool wide = pageWidth >= 1000;
        SecondCol.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Lists.ColumnSpacing = wide ? 16 : 0;
        Grid.SetRow(RecordsCard, wide ? 0 : 1);
        Grid.SetColumn(RecordsCard, wide ? 1 : 0);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (_summary is null) { _ = LoadAsync(); return; }
        // The page is cached and keeps its last result, but "Up for" and "Last update ... ago"
        // count from now: coming back hours later showed the uptime from the first visit (and
        // Copy report copied it). Move the uptime on from the boot time and draw again.
        if (!_loading && _summary.LastBoot is { } boot)
        {
            _summary = _summary with { Uptime = DateTimeOffset.Now - boot };
            Render(_summary);
        }
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        Busy.Visibility = Visibility.Visible;
        RefreshButton.IsEnabled = false;
        DaysBox.IsEnabled = false;
        try
        {
            int days = _days;
            _summary = DemoData.Active
                ? DemoSummary()
                : await Task.Run(() => ReliabilityHistory.Collect(days));
            Render(_summary);
        }
        catch (Exception ex)
        {
            App.Log("Reliability", ex);
            Summary.Text = "The reliability history could not be read: " + ex.Message;
        }
        finally
        {
            _loading = false;
            Busy.Visibility = Visibility.Collapsed;
            RefreshButton.IsEnabled = true;
            DaysBox.IsEnabled = true;
            CopyButton.IsEnabled = _summary is not null;
        }
    }

    private void Render(ReliabilitySummary s)
    {
        bool allRead = s.PowerHistoryRead && s.RecordsRead;
        Summary.Text = !allRead
            ? $"Not all of the last {_days} days' history could be read, so this is not an all-clear. The reasons are at the bottom of the page."
            : s.UnexpectedShutdowns == 0 && s.AppFailures == 0 && s.WindowsFailures == 0 && s.FailedUpdates == 0
            ? $"No crashes, unexpected shutdowns or failed updates in the last {_days} days."
            : $"In the last {_days} days: {Plural(s.UnexpectedShutdowns, "unexpected shutdown")}, "
              + $"{Plural(s.AppFailures, "app failure")}, {Plural(s.WindowsFailures, "Windows failure")} "
              + $"and {Plural(s.FailedUpdates, "failed update")}.";

        Design.Show(RebootBar, s.PendingReboot.Pending);
        RebootBar.Message = s.PendingReboot.Reasons.Count > 1
            ? string.Join("\n", s.PendingReboot.Reasons.Select(r => "\u2022  " + r))
            : string.Join("\n", s.PendingReboot.Reasons);

        Tiles.Children.Clear();
        Tiles.Children.Add(Tile("Up for", FormatSpan(s.Uptime),
            s.LastBoot is { } lb ? "since " + lb.ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture) : "",
            s.Uptime.TotalDays >= 14 ? Warn : null,
            s.Uptime.TotalDays >= 14 ? "Long uptimes are fine, but some updates only finish on a restart. With Fast Startup on, Shut down does not reset this; Restart does (or turn Fast Startup off in Tweaks > Power)." : null));
        Tiles.Children.Add(Tile("Stability", s.CurrentStability is { } st ? $"{st:0.0} / 10" : "n/a",
            s.CurrentStability is null ? "no score recorded" : "Reliability Monitor", s.CurrentStability is < 5 ? Bad : s.CurrentStability is < 8 ? Warn : null));
        // A count from a source that could not be read is "n/a", not 0.
        Tiles.Children.Add(Tile("Unexpected shutdowns", s.PowerHistoryRead ? s.UnexpectedShutdowns.ToString(CultureInfo.CurrentCulture) : "n/a",
            s.PowerHistoryRead ? $"last {_days} days" : "could not be read",
            s.UnexpectedShutdowns > 0 ? Bad : null));
        Tiles.Children.Add(Tile("App failures", s.RecordsRead ? s.AppFailures.ToString(CultureInfo.CurrentCulture) : "n/a",
            s.RecordsRead ? "crashes and hangs" : "could not be read",
            s.AppFailures >= 5 ? Warn : null));
        Tiles.Children.Add(Tile("Last update", s.LastUpdateInstalled is { } lu ? Ago(lu) : s.RecordsRead ? "none" : "n/a",
            s.FailedUpdates > 0 ? Plural(s.FailedUpdates, "failed update")
                : s.LastUpdateInstalled is not null ? "installed by Windows Update"
                : s.RecordsRead ? "no install recorded" : "could not be read",
            null, s.LastUpdateTitle, subWarn: s.FailedUpdates > 0));

        // Stability: one point per day. The chart needs two points to draw a line.
        var pts = s.Stability.Select(p => p.Index).ToArray();
        StabilityChart.Slots = Math.Max(pts.Length, _days);
        StabilityChart.SetData(pts.Length == 1 ? [pts[0], pts[0]] : pts, 10);
        StabilityText.Text = pts.Length == 0
            ? "Windows has not recorded a stability score in this period. Reliability Monitor's data collection may be turned off."
            : StabilityTrend(s.Stability);

        var power = s.PowerEvents.Select(e => new ReliabilityRowVm(
            e.When.ToString("dd MMM HH:mm", CultureInfo.CurrentCulture),
            ReliabilityHistory.Describe(e), "",
            e.IsProblem ? Bad : e.Kind == PowerX.Core.Diagnostics.PowerEventKind.Startup ? Good : Quiet)).ToList();
        PowerList.ItemsSource = power;
        PowerEmpty.Visibility = power.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PowerEmpty.Text = s.PowerHistoryRead ? "No starts or shutdowns were logged in this period."
            : "The restart history could not be read.";

        RenderRecords();

        NotesText.Text = string.Join("\n", s.Notes);
        NotesText.Visibility = s.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderRecords()
    {
        if (_summary is null) return;
        string kind = (KindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "problems";
        // No cap: RecordList is an ItemsRepeater in its own ScrollViewer (MaxHeight 420), so it
        // virtualizes; the 300 it used to stop at hid older records without a word.
        var rows = _summary.Records.Where(r => kind switch
        {
            "problems" => r.Category is ReliabilityCategory.AppFailure or ReliabilityCategory.WindowsFailure || r.Failed,
            "updates" => r.Category == ReliabilityCategory.Update,
            "installs" => r.Category is ReliabilityCategory.Install or ReliabilityCategory.Driver,
            _ => true,
        }).Select(r => new ReliabilityRowVm(
            r.When.ToString("dd MMM HH:mm", CultureInfo.CurrentCulture),
            (r.Failed ? "Failed: " : r is { Source: "MsiInstaller", EventId: 1034 } ? "Removed: " : "")
                + (r.Product.Length > 0 ? r.Product : r.Source),
            ReliabilityHistory.CategoryName(r.Category) + (r.Message.Length > 0 ? " · " + ReliabilityHistory.Summarize(r) : ""),
            r.Category is ReliabilityCategory.AppFailure or ReliabilityCategory.WindowsFailure || r.Failed ? Bad
                : r.Category == ReliabilityCategory.Update ? Good : Neutral)).ToList();
        RecordList.ItemsSource = rows;
        RecordsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecordsEmpty.Text = !_summary.RecordsRead ? "Reliability Monitor's records could not be read."
            : kind == "problems"
            ? "Nothing crashed, hung or failed to install in this period."
            : "No records of this kind in this period.";
    }

    private static string StabilityTrend(IReadOnlyList<StabilityPoint> pts)
    {
        double first = pts[0].Index, last = pts[^1].Index, low = pts.Min(p => p.Index);
        string trend = last - first >= 0.5 ? "improving" : first - last >= 0.5 ? "falling" : "steady";
        var lowDay = pts.First(p => p.Index == low).When;
        return $"Now {last:0.0}, {trend} over the period. Lowest {low:0.0} on {lowDay:d MMM}.";
    }

    private static FrameworkElement Tile(string label, string value, string sub, Brush? accent, string? tooltip = null, bool subWarn = false)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = label, FontSize = 12,
            Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
        });
        var v = new TextBlock { Text = value, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        // The value is text, so it takes the theme's status colour (dark amber and red on a light
        // card) rather than the chart hue, which was too pale to read there.
        if (accent is not null)
            v.Foreground = accent == Bad ? AppResources.Brush("SystemFillColorCriticalBrush")
                : accent == Warn ? AppResources.Brush("SystemFillColorCautionBrush")
                : accent;
        panel.Children.Add(v);
        panel.Children.Add(new TextBlock
        {
            Text = sub, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = AppResources.Brush(subWarn ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush"),
        });
        var card = new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(16, 12, 16, 12),
            Child = panel,
        };
        if (tooltip is { Length: > 0 }) ToolTipService.SetToolTip(card, tooltip);
        return card;
    }

    private static string Plural(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        return d.TotalHours < 1 ? "just now" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : $"{(int)d.TotalDays} d ago";
    }

    private static string FormatSpan(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min";

    private void Kind_Changed(object sender, SelectionChangedEventArgs e) => RenderRecords();

    private void Days_Changed(object sender, SelectionChangedEventArgs e)
    {
        if ((DaysBox.SelectedItem as ComboBoxItem)?.Tag is string tag && int.TryParse(tag, out int d) && d != _days)
        {
            _days = d;
            if (IsLoaded) _ = LoadAsync();
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_summary is null) return;
        bool ok = Services.Clip.SetText(ReliabilityHistory.FormatReport(_summary));
        CopyButton.Content = ok ? "Copied" : "Clipboard busy";
        await Task.Delay(1500);
        CopyButton.Content = "Copy report";
    }

    private void OpenMonitor_Click(object sender, RoutedEventArgs e)
    {
        var r = PowerX.Core.Processes.ShellLauncher.StartUnelevated(Path.Combine(Environment.SystemDirectory, "perfmon.exe"), "/rel");
        if (r.Success) return;
        App.Log("Reliability.Open", new InvalidOperationException(r.Message));
        _ = Dialogs.InfoAsync("Could not open Reliability Monitor", r.Message);
    }

    // ---------------------------------------------------------------- demo data

    private static ReliabilitySummary DemoSummary()
    {
        var now = DateTimeOffset.Now;
        var stab = Enumerable.Range(0, 30).Select(i =>
            new StabilityPoint(now.AddDays(i - 29), Math.Clamp(10 - (i is >= 11 and < 15 ? 3.4 - (i - 11) * 0.4 : 0) - (i > 24 ? 0.6 : 0), 1, 10))).ToList();
        return new ReliabilitySummary
        {
            LastBoot = now.AddHours(-52), Uptime = TimeSpan.FromHours(52),
            Stability = stab,
            LastUpdateInstalled = now.AddHours(-9), LastUpdateTitle = "2026-11 Cumulative Update for Windows 11",
            PowerEvents =
            [
                new() { Kind = PowerEventKind.Startup, When = now.AddHours(-52) },
                new() { Kind = PowerEventKind.CleanShutdown, When = now.AddHours(-52.1) },
                new() { Kind = PowerEventKind.RequestedRestart, When = now.AddHours(-52.2), Process = "TrustedInstaller.exe", Action = "restart", Reason = "Operating System: Upgrade (Planned)" },
                new() { Kind = PowerEventKind.UnexpectedShutdown, When = now.AddDays(-17).AddMinutes(1) },
                new() { Kind = PowerEventKind.Startup, When = now.AddDays(-17) },
                new() { Kind = PowerEventKind.KernelPowerLoss, When = now.AddDays(-17) },
            ],
            Records =
            [
                new() { When = now.AddHours(-9), Category = ReliabilityCategory.Update, Source = "Microsoft-Windows-WindowsUpdateClient", EventId = 19, Product = "2026-11 Cumulative Update for Windows 11" },
                new() { When = now.AddDays(-3), Category = ReliabilityCategory.AppFailure, Source = "Application Error", EventId = 1000, Product = "GameLauncher.exe", Message = "Faulting module nvwgf2umx.dll, exception code 0xc0000005" },
                new() { When = now.AddDays(-6), Category = ReliabilityCategory.Update, Source = "Microsoft-Windows-WindowsUpdateClient", EventId = 20, Product = "Intel - System - 2.4.1.0", Failed = true, Message = "Installation Failure: Windows failed to install the update with error 0x80070103." },
                new() { When = now.AddDays(-17), Category = ReliabilityCategory.WindowsFailure, Source = "EventLog", EventId = 6008, Product = "Unexpected shutdown" },
                new() { When = now.AddDays(-20), Category = ReliabilityCategory.Install, Source = "MsiInstaller", EventId = 1033, Product = "PowerX" },
            ],
        };
    }
}
