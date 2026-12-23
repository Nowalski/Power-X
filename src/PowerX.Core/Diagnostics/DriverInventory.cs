using System.Management;
using System.Runtime.Versioning;
using PowerX.Core.Telemetry;

namespace PowerX.Core.Diagnostics;

public sealed record DriverEntry
{
    public required string Device { get; init; }
    public required string Version { get; init; }
    public DateTimeOffset? Date { get; init; }
    public string Provider { get; init; } = "";
    public string DeviceClass { get; init; } = "";
    public string InfName { get; init; } = "";
    public bool Signed { get; init; }
    /// <summary>False when Windows did not say either way; <see cref="Signed"/> is then not a
    /// reading.</summary>
    public bool SignatureKnown { get; init; } = true;

    /// <summary>Windows says this driver is not signed. Not the same as "not Signed".</summary>
    public bool Unsigned => SignatureKnown && !Signed;

    /// <summary>The driver's date, or null when it says nothing about its age: Intel dates its
    /// chipset drivers 18 July 1968 on purpose, so that any real driver outranks them. They were
    /// flagged "58 years old" on most Intel PCs.</summary>
    public DateTimeOffset? ReleaseDate => Date is { Year: >= 1990 } d ? d : null;

    public int AgeYears => ReleaseDate is { } d ? (int)((DateTimeOffset.Now - d).TotalDays / 365.25) : 0;

    /// <summary>How stale the driver is, for a flag in the UI. Microsoft's own inbox drivers are
    /// dated deliberately old and are not a problem, so they are never flagged.</summary>
    public DriverAge Age =>
        ReleaseDate is null ? DriverAge.Unknown
        : IsInbox ? DriverAge.Current
        : AgeYears >= 5 ? DriverAge.VeryOld
        : AgeYears >= 3 ? DriverAge.Old
        : DriverAge.Current;

    public bool IsInbox => Provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase);
}

public enum DriverAge { Unknown, Current, Old, VeryOld }

/// <summary>
/// Read-only inventory of the third-party and inbox drivers Windows has loaded, from
/// <c>Win32_PnPSignedDriver</c>. It flags drivers that are several years old so you can check the
/// vendor for a newer one. PowerX never downloads or installs a driver — same stance as the
/// updater (D-017).
/// </summary>
[SupportedOSPlatform("windows")]
public static class DriverInventory
{
    public static async Task<ProviderResult<IReadOnlyList<DriverEntry>>> ReadAsync(CancellationToken ct = default)
        => await Task.Run(ReadWithStatus, ct);

    public static IReadOnlyList<DriverEntry> Read() => ReadWithStatus().Value ?? [];

    /// <summary>The drivers, or "unavailable" when the query failed. <c>Approximate</c> when it
    /// stopped part way.</summary>
    public static ProviderResult<IReadOnlyList<DriverEntry>> ReadWithStatus()
    {
        var list = new List<DriverEntry>();
        string? failure = null;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceName, DriverVersion, DriverDate, DriverProviderName, DeviceClass, InfName, IsSigned "
                + "FROM Win32_PnPSignedDriver WHERE DeviceName IS NOT NULL");
            using var found = searcher.Get();
            foreach (ManagementBaseObject o in found)
            {
                using var item = o;
                string? device = o["DeviceName"]?.ToString();
                string? version = o["DriverVersion"]?.ToString();
                if (string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(version)) continue;

                DateTimeOffset? date = null;
                if (o["DriverDate"] is string dt && dt.Length >= 8)
                {
                    try { date = new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(dt)); }
                    catch { }
                }

                list.Add(new DriverEntry
                {
                    Device = device.Trim(),
                    Version = version.Trim(),
                    Date = date,
                    Provider = o["DriverProviderName"]?.ToString()?.Trim() ?? "",
                    DeviceClass = o["DeviceClass"]?.ToString()?.Trim() ?? "",
                    InfName = o["InfName"]?.ToString()?.Trim() ?? "",
                    Signed = o["IsSigned"] is true,
                    SignatureKnown = o["IsSigned"] is bool,
                });
            }
        }
        catch (Exception ex)
        {
            if (list.Count == 0) return ProviderResult<IReadOnlyList<DriverEntry>>.NotAvailable(ex.Message);
            failure = "The list stopped part way, so some drivers are missing.";
        }

        // One physical driver package often binds to many devices; collapse to the newest per (device, provider).
        IReadOnlyList<DriverEntry> newest = list
            .GroupBy(d => (d.Device.ToLowerInvariant(), d.Provider.ToLowerInvariant()))
            .Select(g => g.OrderByDescending(d => d.Date ?? DateTimeOffset.MinValue).First())
            .OrderBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Device, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return failure is null
            ? ProviderResult<IReadOnlyList<DriverEntry>>.Ok(newest)
            : ProviderResult<IReadOnlyList<DriverEntry>>.Approximate(newest, failure);
    }
}
