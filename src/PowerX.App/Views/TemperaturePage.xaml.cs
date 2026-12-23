using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Views;

public sealed record TempVm(string Name, string Category, string Detail, Visibility DetailVisible, string Value, Brush ValueBrush);

public sealed partial class TemperaturePage : Page
{
    private IDisposable? _subscription;
    private int _tick;
    private const int RefreshEveryTicks = 8;   // temperatures don't need a 1-second cadence

    public TemperaturePage()
    {
        InitializeComponent();
        // The same cap as the CPU, Memory and GPU pages beside it: a reading's name and its value
        // were otherwise 3000 px apart in a maximized ultrawide window.
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        _ = LoadAsync();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // The page is kept between visits: read again at once, not up to eight samples from now
        // with the readings of the last visit on screen.
        _tick = 0;
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _subscription?.Dispose();

    private void OnTick(object? sender, EventArgs e)
    {
        if (_tick++ % RefreshEveryTicks != 0) return;
        _ = LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;   // a reading is already on its way
        // Only the click disables the button. The automatic refresh used to as well, every few
        // seconds, and took keyboard focus away from it each time.
        bool focused = RefreshButton.FocusState != FocusState.Unfocused;
        RefreshButton.IsEnabled = false;
        await LoadAsync();
        RefreshButton.IsEnabled = true;
        if (focused) RefreshButton.Focus(FocusState.Programmatic);
    }

    private bool _loading;

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var report = DemoData.Active ? DemoData.ThermalReport() : await Task.Run(ThermalInfo.Read);
            Render(report);
        }
        catch (Exception ex)
        {
            App.Log("Temperatures.Load", ex);
            Summary.Text = "Could not read temperatures: " + ex.Message;
            if (_rows.Count == 0) ListEmpty.Text = "Press Refresh to try again.";
        }
        finally
        {
            _loading = false;
        }
    }

    private void Render(ThermalReport report)
    {
        UnsupportedCard.Visibility = report.AcpiThermalZoneSupported ? Visibility.Collapsed : Visibility.Visible;

        Summary.Text = report.Readings.Count == 0
            ? report.AcpiThermalZoneSupported
                ? "No sensor returned a reading."
                : "Nothing readable on this machine, see the note below."
            : $"{report.Readings.Count} reading{(report.Readings.Count == 1 ? "" : "s")} from what Windows exposes: "
              + (report.AcpiThermalZoneSupported ? "ACPI thermal zones and " : "") + "per-disk sensors.";
        ListEmpty.Text = "No readings on this machine.";
        ListEmpty.Visibility = report.Readings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var normal = (Brush)AppResources.Get("TextFillColorPrimaryBrush");
        var caution = (Brush)AppResources.Get("SystemFillColorCautionBrush");
        var critical = (Brush)AppResources.Get("SystemFillColorCriticalBrush");

        var rows = new List<TempVm>();
        foreach (var r in report.Readings)
        {
            // Lowest and highest seen since PowerX started, per sensor. Kept in a static so they
            // survive leaving the page; the reading itself is only a snapshot every few seconds.
            string key = r.Category + "|" + r.Name;
            var (low, high) = SessionRange.TryGetValue(key, out var lh)
                ? (Math.Min(lh.Low, r.TemperatureC), Math.Max(lh.High, r.TemperatureC))
                : (r.TemperatureC, r.TemperatureC);
            SessionRange[key] = (low, high);
            string range = $"low {low:0} °C · high {high:0} °C since {PowerX.Core.Telemetry.ChartMath.SinceText(Since, DateTimeOffset.Now)}";
            // The word goes with the colour, so the state does not depend on telling two colours
            // apart.
            string state = ThermalReadings.Level(r.Category, r.Detail, r.TemperatureC);
            string detail = string.Join("  ·  ", new[] { state, r.Detail, range }.Where(s => s.Length > 0));
            rows.Add(new TempVm(
                r.Name,
                r.Category == ThermalCategory.Disk ? "Disk" : "System",
                detail,
                Visibility.Visible,
                r.TemperatureC.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture),   // the template adds the unit
                state switch { "Hot" => critical, "Warm" => caution, _ => normal }));
        }
        if (List.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<TempVm>) List.ItemsSource = _rows;
        ListSync.Sync(_rows, rows);
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<TempVm> _rows = [];
    private static readonly Dictionary<string, (double Low, double High)> SessionRange = [];
    private static readonly DateTimeOffset Since = DateTimeOffset.Now;
}
