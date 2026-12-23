using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed record DriverVm(string Device, string Meta, string Version, string Flag)
{
    internal ChipTone Tone { get; init; }

    /// <summary>A new label each time: rows are recycled, and an element can only sit in one of them.</summary>
    public UIElement? Label => Flag.Length > 0 ? Design.Chip(Flag, Tone) : null;
}

public sealed partial class DriversPage : Page
{
    private IReadOnlyList<DriverEntry> _all = [];
    private string _filter = "";
    private bool _oldOnly;
    private bool _loaded;
    /// <summary>Why the list is empty or incomplete, as Windows reported it.</summary>
    private string? _problem;

    public DriversPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void Filter_Changed(object sender, TextChangedEventArgs e) { _filter = Filter.Text.Trim(); if (_loaded) Render(); }
    private void OldOnly_Click(object sender, RoutedEventArgs e) { _oldOnly = OldOnly.IsChecked == true; if (_loaded) Render(); }

    private async Task LoadAsync()
    {
        RefreshButton.IsEnabled = false;
        Summary.Text = "Reading the driver inventory…";
        try
        {
            if (Services.DemoData.Active) (_all, _problem) = (Services.DemoData.Drivers(), null);
            else
            {
                var read = await DriverInventory.ReadAsync();
                (_all, _problem) = (read.Value ?? [], read.Detail);
            }
        }
        catch (Exception ex)
        {
            App.Log("Drivers.Load", ex);
            Summary.Text = "Could not read the driver inventory: " + ex.Message;
            return;
        }
        finally { RefreshButton.IsEnabled = true; }
        _loaded = true;
        Render();
    }

    private void Render()
    {
        ExportButton.IsEnabled = _all.Count > 0;
        int old = _all.Count(d => d.Age is DriverAge.Old or DriverAge.VeryOld);
        // "0 drivers, none look stale" would pass a failed query off as good news.
        Summary.Text = _all.Count == 0 ? "Windows returned no driver information. Try Rescan." + (_problem is null ? "" : " (" + _problem + ")")
                     : $"{_all.Count} driver{Fmt.S(_all.Count)}, {_all.Count(d => !d.IsInbox)} from a third party."
                     + (old > 0 ? $" {old} {(old == 1 ? "is" : "are")} three years old or more." : " None look stale.")
                     + " PowerX never installs a driver; check the vendor if one is flagged."
                     + (_problem is null ? "" : " " + _problem);

        IEnumerable<DriverEntry> shown = _all;
        if (_oldOnly) shown = shown.Where(d => d.Age is DriverAge.Old or DriverAge.VeryOld);
        if (_filter.Length > 0)
            shown = shown.Where(d =>
                d.Device.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                d.Provider.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                d.DeviceClass.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                ClassName(d.DeviceClass).Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                d.Version.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        var rows = shown.Select(d =>
        {
            // "unsigned" is not repeated here: the red label beside the name already says it (it
            // takes the place of the age), and the date below still shows how old it is.
            string meta = string.Join(" \u00B7 ", new[]
            {
                string.IsNullOrEmpty(d.Provider) ? null : d.Provider,
                string.IsNullOrEmpty(d.DeviceClass) ? null : ClassName(d.DeviceClass),
                d.ReleaseDate is { } dt ? dt.LocalDateTime.ToString("MMM yyyy") : null,
            }.Where(x => x is not null));

            var (flag, tone) = d.Age switch
            {
                DriverAge.VeryOld => ($"{d.AgeYears} years old", ChipTone.Bad),
                DriverAge.Old => ($"{d.AgeYears} years old", ChipTone.Caution),
                _ => ("", ChipTone.Neutral),
            };
            if (d.Unsigned) (flag, tone) = ("unsigned", ChipTone.Bad);

            return new DriverVm(d.Device, meta, d.Version, flag) { Tone = tone };
        }).ToList();
        List.ItemsSource = rows;

        EmptyText.Text = Fmt.NoMatch("drivers", _filter, _all.Count, null, _oldOnly ? "turn off Old only" : null);
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Device Manager's name for a setup class; the class itself when it is not a common one.</summary>
    private static string ClassName(string setupClass) => setupClass.ToLowerInvariant() switch
    {
        "display" => "Graphics",
        "net" => "Network",
        "media" => "Sound",
        "audioendpoint" => "Audio device",
        "scsiadapter" or "hdc" => "Storage controller",
        "diskdrive" => "Disk",
        "hidclass" => "Input device",
        "keyboard" => "Keyboard",
        "mouse" => "Mouse",
        "monitor" => "Monitor",
        "system" => "System device",
        "usb" => "USB",
        "bluetooth" => "Bluetooth",
        "camera" or "image" => "Camera",
        "printer" or "printqueue" => "Printer",
        "processor" => "Processor",
        "firmware" => "Firmware",
        "securitydevices" => "Security device",
        "softwaredevice" => "Software device",
        "softwarecomponent" => "Software component",
        "volume" => "Volume",
        "battery" => "Battery",
        "computer" => "Computer",
        _ => setupClass,
    };

    // Exceptions (a file held open by Excel, a folder that cannot be written) are reported
    // in a dialog by CsvExport, not swallowed here.
    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await Services.CsvExport.SaveAsync("Drivers", "powerx-drivers.csv", "Save the driver list",
            ["Device", "Provider", "DeviceClass", "Version", "Date", "Signed", "AgeYears"],
            () => _all.Select(d => (IReadOnlyList<string>)[
                d.Device, d.Provider, d.DeviceClass, d.Version,
                d.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", !d.SignatureKnown ? "unknown" : d.Signed ? "yes" : "no",
                d.AgeYears.ToString(CultureInfo.InvariantCulture),
            ]));
}
