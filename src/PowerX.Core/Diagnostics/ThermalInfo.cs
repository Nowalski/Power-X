using System.Management;
using System.Runtime.Versioning;

namespace PowerX.Core.Diagnostics;

public enum ThermalCategory { System, Disk }

public sealed record ThermalReading
{
    public required string Name { get; init; }
    public required ThermalCategory Category { get; init; }
    public required double TemperatureC { get; init; }
    /// <summary>Extra context for the row, e.g. a disk's bus type.</summary>
    public string Detail { get; init; } = "";
}

/// <summary>Judgements about temperature readings that need no hardware.</summary>
public static class ThermalReadings
{
    /// <summary>
    /// Numbers readings that share a name, "Name (1)", "Name (2)": two disks of the same model
    /// were two rows nobody could tell apart, sharing one session low and high. The numbers follow
    /// the order given, so pass the order Windows lists them in, not one sorted by temperature.
    /// </summary>
    public static IReadOnlyList<ThermalReading> NumberDuplicates(IReadOnlyList<ThermalReading> readings)
    {
        var total = readings.GroupBy(r => (r.Category, r.Name)).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<(ThermalCategory, string), int>();
        var result = new List<ThermalReading>(readings.Count);
        foreach (var r in readings)
        {
            var key = (r.Category, r.Name);
            if (total[key] == 1) { result.Add(r); continue; }
            int n = seen[key] = seen.GetValueOrDefault(key) + 1;
            result.Add(r with { Name = $"{r.Name} ({n})" });
        }
        return result;
    }

    /// <summary>
    /// "Hot", "Warm" or nothing. NVMe drives run warmer than other disks by design, and a firmware
    /// thermal zone on a laptop often idles in the 50s and 60s, which is not warm for it.
    /// </summary>
    public static string Level(ThermalCategory category, string detail, double celsius)
    {
        var (warm, hot) = category == ThermalCategory.System ? (75, 90)
            : detail.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ? (70, 80)
            : (55, 75);
        return celsius >= hot ? "Hot" : celsius >= warm ? "Warm" : "";
    }
}

public sealed record ThermalReport
{
    public required IReadOnlyList<ThermalReading> Readings { get; init; }
    /// <summary>True if this machine exposes ACPI thermal-zone data at all (most desktops do not —
    /// it depends entirely on what the motherboard firmware chooses to report). When false, the
    /// absence of a CPU/system reading is not a bug: Windows has no built-in API for it without
    /// that firmware support, and PowerX does not reach for a vendor SDK or a kernel driver to
    /// work around that (same reasoning as GPU temperature — see docs/DECISIONS.md).</summary>
    public required bool AcpiThermalZoneSupported { get; init; }
}

/// <summary>
/// Every temperature reading PowerX can get from a public, in-box Windows API: ACPI thermal
/// zones (<c>MSAcpi_ThermalZoneTemperature</c>, <c>root\WMI</c>, with
/// <c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c> tried as a second, best-effort
/// source over the same underlying data if the first comes back empty — mainly laptops; most
/// desktop motherboards do not populate either) and per-disk temperature (already read by
/// <see cref="StorageInfo.PhysicalDisks"/> from the storage reliability counters). CPU package and
/// GPU temperature are not exposed by any in-box Windows API — reading them needs a vendor SDK
/// (NVAPI, ADL, a CPU vendor tool) or a kernel driver, neither of which PowerX uses, so they are
/// honestly left out rather than faked or fetched via an undocumented path.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ThermalInfo
{
    public static ThermalReport Read()
    {
        var readings = new List<ThermalReading>();
        bool acpiSupported = TryReadAcpiThermalZones(readings);
        // MSAcpi_ThermalZoneTemperature reports zero instances on most desktops (this dev machine
        // included). Win32_PerfFormattedData_Counters_ThermalZoneInformation is a second, separate
        // WMI provider over the same underlying ACPI thermal-zone data; whether a given machine's
        // firmware/driver stack populates one, both, or neither is not consistent, so only try this
        // once the primary class came back empty. Cheap and harmless when it is also empty.
        if (!acpiSupported)
            acpiSupported = TryReadPerfCounterThermalZones(readings);

        try
        {
            foreach (var d in StorageInfo.PhysicalDisks())
                if (d.TemperatureC is { } t)
                    readings.Add(new ThermalReading { Name = d.Name, Category = ThermalCategory.Disk, TemperatureC = t, Detail = d.BusType });
        }
        catch (Exception) { /* one source failing should not blank the report */ }

        return new ThermalReport
        {
            Readings = ThermalReadings.NumberDuplicates(readings)
                .OrderBy(r => r.Category).ThenByDescending(r => r.TemperatureC).ToList(),
            AcpiThermalZoneSupported = acpiSupported,
        };
    }

    private static bool TryReadAcpiThermalZones(List<ThermalReading> readings)
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = s.Get();
            bool any = false;
            foreach (var o in results)
            {
                if (o["CurrentTemperature"] is not { } raw) continue;
                // Tenths of a Kelvin, per the ACPI spec this class wraps.
                double celsius = Convert.ToDouble(raw) / 10.0 - 273.15;
                if (celsius is < -50 or > 150) continue;   // implausible — a broken/placeholder sensor
                // Counted only once a usable reading is found, as in the fallback below: zones
                // that are all placeholders used to count as support, so the fallback source was
                // never tried and the page showed no system temperature at all.
                any = true;
                string name = o["InstanceName"]?.ToString() ?? "Thermal zone";
                readings.Add(new ThermalReading { Name = CleanZoneName(name), Category = ThermalCategory.System, TemperatureC = celsius });
            }
            return any;
        }
        catch (ManagementException) { return false; }
        catch (Exception) { return false; }
    }

    // Second-attempt source: the ThermalZoneInformation perf-counter set, another WMI view over
    // the same ACPI thermal zone data (root\cimv2, no special scope needed). Its Temperature is
    // whole Kelvin (not tenths, unlike MSAcpi_ThermalZoneTemperature) per Microsoft's published
    // counter description. Only reached when the primary class returned no instances.
    private static bool TryReadPerfCounterThermalZones(List<ThermalReading> readings)
    {
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT Name, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var results = s.Get();
            bool any = false;
            foreach (var o in results)
            {
                if (o["Temperature"] is not { } raw) continue;
                double celsius = Convert.ToDouble(raw) - 273.15;
                if (celsius is < -50 or > 150) continue;   // implausible — a broken/placeholder sensor
                any = true;
                string? name = o["Name"]?.ToString()?.Trim();
                readings.Add(new ThermalReading
                {
                    Name = string.IsNullOrEmpty(name) ? "Thermal zone" : name,
                    Category = ThermalCategory.System,
                    TemperatureC = celsius,
                });
            }
            return any;
        }
        catch (ManagementException) { return false; }
        catch (Exception) { return false; }
    }

    // ACPI instance names look like "ACPI\ThermalZone\TZ00_0" — show just the zone id.
    private static string CleanZoneName(string instanceName)
    {
        int i = instanceName.LastIndexOf('\\');
        string tail = i >= 0 ? instanceName[(i + 1)..] : instanceName;
        int underscore = tail.IndexOf('_');
        string zone = underscore > 0 ? tail[..underscore] : tail;
        return $"Thermal zone {zone}";
    }
}
