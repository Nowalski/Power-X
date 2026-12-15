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
        PageLayout.LeftCap(this, Root, 1120);
        _ = LoadAsync();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    protected override void OnNavigatedFrom(NavigationEventArgs e) => _subscription?.Dispose();

    private void OnTick(object? sender, EventArgs e)
    {
        if (_tick++ % RefreshEveryTicks != 0) return;
        _ = LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private bool _loading;

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        RefreshButton.IsEnabled = false;
        try
        {
            var report = DemoData.Active ? DemoData.ThermalReport() : await Task.Run(ThermalInfo.Read);
            Render(report);
        }
        catch (Exception ex)
        {
            App.Log("Temperatures.Load", ex);
            Summary.Text = "Could not read temperatures: " + ex.Message;
        }
        finally
        {
            _loading = false;
            RefreshButton.IsEnabled = true;
        }
    }

    private void Render(ThermalReport report)
    {
        UnsupportedCard.Visibility = report.AcpiThermalZoneSupported ? Visibility.Collapsed : Visibility.Visible;

        Summary.Text = report.Readings.Count == 0
            ? "Nothing readable on this machine, see the note below."
            : $"{report.Readings.Count} reading{(report.Readings.Count == 1 ? "" : "s")} from what Windows exposes: "
              + (report.AcpiThermalZoneSupported ? "ACPI thermal zones and " : "") + "per-disk sensors.";

        var normal = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        var caution = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
        var critical = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];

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
            string range = $"low {low:0} °C · high {high:0} °C since {Since:HH:mm}";
            string detail = string.IsNullOrEmpty(r.Detail) ? range : r.Detail + "  ·  " + range;
            rows.Add(new TempVm(
                r.Name,
                r.Category == ThermalCategory.Disk ? "Disk" : "System",
                detail,
                Visibility.Visible,
                r.TemperatureC.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture),   // the template adds the unit
                r.TemperatureC switch
                {
                    >= 75 => critical,
                    >= 55 => caution,
                    _ => normal,
                }));
        }
        if (List.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<TempVm>) List.ItemsSource = _rows;
        ListSync.Sync(_rows, rows);
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<TempVm> _rows = [];
    private static readonly Dictionary<string, (double Low, double High)> SessionRange = [];
    private static readonly DateTimeOffset Since = DateTimeOffset.Now;
}
