using System.Management;

namespace PowerX.Core.Diagnostics;

public sealed record PhysicalDiskInfo
{
    public required string Name { get; init; }
    /// <summary>The number Disk Management and the performance counters use; null when Windows gives none.</summary>
    public int? Number { get; init; }
    public required string MediaType { get; init; }   // SSD / HDD / SCM / Unknown
    public required string BusType { get; init; }      // NVMe / SATA / USB / …
    public required ulong SizeBytes { get; init; }
    public required string Health { get; init; }       // Healthy / Warning / Unhealthy / Unknown
    public int? TemperatureC { get; init; }
    public int? WearPercent { get; init; }             // SSD used-endurance, if reported
}

public sealed record VolumeInfo
{
    public required string Drive { get; init; }        // "C:\"
    public required string Label { get; init; }
    public required string FileSystem { get; init; }
    public required ulong TotalBytes { get; init; }
    public required ulong FreeBytes { get; init; }
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * (TotalBytes - FreeBytes) / TotalBytes;
}

public static class StorageInfo
{
    public static IReadOnlyList<VolumeInfo> Volumes()
    {
        var list = new List<VolumeInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            // The type first: asking a mapped network drive whose server is gone if it is ready can
            // hold this up for many seconds, for a drive that is not listed anyway.
            if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
            try
            {
                list.Add(new VolumeInfo
                {
                    Drive = d.Name,
                    Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                    FileSystem = d.DriveFormat,
                    TotalBytes = (ulong)d.TotalSize,
                    FreeBytes = (ulong)d.TotalFreeSpace,
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* transient, or locked by BitLocker */ }
        }
        return list;
    }

    public static IReadOnlyList<PhysicalDiskInfo> PhysicalDisks()
    {
        var list = new List<PhysicalDiskInfo>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();
            // ObjectId must be in the SELECT list even though it is never read directly below:
            // GetRelated() needs the key property populated on the object to resolve the
            // association, and dropping it makes GetRelated throw.
            using var s = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT ObjectId, DeviceId, FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject o in s.Get())
            {
                string name = o["FriendlyName"]?.ToString()?.Trim() ?? "Disk";
                var rel = ReadReliability(o);
                list.Add(new PhysicalDiskInfo
                {
                    Name = name,
                    Number = int.TryParse(o["DeviceId"]?.ToString(), out int number) ? number : null,
                    MediaType = ToInt(o["MediaType"]) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Unknown" },
                    BusType = BusName(ToInt(o["BusType"])),
                    SizeBytes = ToULong(o["Size"]),
                    Health = HealthText(o["HealthStatus"]),
                    TemperatureC = rel.Temp > 0 ? rel.Temp : null,
                    WearPercent = rel.Wear >= 0 ? rel.Wear : null,
                });
            }
        }
        // Also COMException, which a stopped WMI service gives: it took the volumes the caller lists
        // next to the disks with it.
        catch (Exception) { /* Storage namespace unavailable; the disks read so far are kept */ }
        return list;
    }

    // Reads this exact disk's own reliability counters via its live WMI association. Matching
    // this way (instead of joining a separate query back by FriendlyName) matters because two
    // drives can share an identical FriendlyName -- e.g. two of the same NVMe model in one
    // machine -- in which case a name-keyed lookup silently collapses them onto one reading.
    // Confirmed on a dev machine with 2x identical Samsung 990 PRO 4TB: the old FriendlyName-keyed
    // version reported the same temperature for both drives; this reports each drive's own.
    private static (int Temp, int Wear) ReadReliability(ManagementObject disk)
    {
        try
        {
            foreach (ManagementObject rc in disk.GetRelated("MSFT_StorageReliabilityCounter"))
            {
                int temp = ToInt(rc["Temperature"]);
                int wear = rc["Wear"] is not null ? ToInt(rc["Wear"]) : -1;
                return (temp, wear);
            }
        }
        catch (Exception) { /* no counters for this disk */ }
        return (0, -1);
    }

    /// <summary>The STORAGE_BUS_TYPE values (ntddstor.h).</summary>
    internal static string BusName(int b) => b switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "1394", 5 => "SSA", 6 => "Fibre Channel",
        7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
        14 => "Virtual", 15 => "File-backed virtual", 16 => "Storage Spaces", 17 => "NVMe", 19 => "UFS", _ => "Unknown",
    };

    /// <summary>MSFT_PhysicalDisk.HealthStatus in words. 0 is "Healthy", so a disk that reports no
    /// status at all must not be read as 0.</summary>
    internal static string HealthText(object? status) => status is null ? "Unknown" : ToInt(status) switch
    {
        0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown",
    };

    private static int ToInt(object? v) => v is null ? 0 : Convert.ToInt32(v);
    private static ulong ToULong(object? v) => v is null ? 0 : Convert.ToUInt64(v);
}
