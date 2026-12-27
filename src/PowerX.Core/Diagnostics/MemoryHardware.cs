using System.Management;
using PowerX.Core.Interop;

namespace PowerX.Core.Diagnostics;

public sealed record MemoryModule
{
    public required string Slot { get; init; }
    public string BankLabel { get; init; } = "";
    public required ulong CapacityBytes { get; init; }
    public required int SpeedMtps { get; init; }          // rated (Speed)
    public required int ConfiguredSpeedMtps { get; init; } // actually running (ConfiguredClockSpeed)
    public required string Type { get; init; }             // DDR4 / DDR5 / …
    public required string FormFactor { get; init; }       // DIMM / SODIMM
    public required string Manufacturer { get; init; }
    public required string PartNumber { get; init; }
}

public sealed record MemoryHardware
{
    public required ulong TotalPhysicalBytes { get; init; }
    public required int SlotsTotal { get; init; }
    public int SlotsUsed => Modules.Count;
    public required ulong MaxCapacityBytes { get; init; }
    public IReadOnlyList<MemoryModule> Modules { get; init; } = [];

    /// <summary>Speed the sticks are actually running at (min of configured speeds), in MT/s.</summary>
    public int EffectiveSpeedMtps => Modules.Count == 0
        ? 0
        : Modules.Min(m => m.ConfiguredSpeedMtps > 0 ? m.ConfiguredSpeedMtps : m.SpeedMtps);

    public string DominantType => Modules
        .GroupBy(m => m.Type)
        .OrderByDescending(g => g.Count())
        .Select(g => g.Key)
        .FirstOrDefault() ?? "Unknown";

    /// <summary>WMI query — a few hundred ms. Call off the UI thread.</summary>
    public static MemoryHardware Query()
    {
        // The installed size comes from the SMBIOS tables, which some virtual machines and boards
        // fill in badly; the call then fails and this used to show 0 bytes of memory.
        ulong total = SystemInfoNative.GetPhysicallyInstalledSystemMemory(out ulong installedKb) ? installedKb * 1024 : 0;
        if (total == 0)
        {
            var mem = new Kernel32.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Kernel32.MEMORYSTATUSEX>() };
            if (Kernel32.GlobalMemoryStatusEx(ref mem)) total = mem.ullTotalPhys;   // what Windows can use
        }
        int slotsTotal = 0;
        ulong maxCapacity = 0;
        var modules = new List<MemoryModule>();

        try
        {
            using (var arr = new ManagementObjectSearcher(
                "SELECT MemoryDevices, MaxCapacityEx, MaxCapacity FROM Win32_PhysicalMemoryArray"))
            {
                foreach (var o in arr.Get())
                {
                    slotsTotal += ToInt(o["MemoryDevices"]);
                    ulong maxEx = ToUlong(o["MaxCapacityEx"]);          // KB
                    ulong maxLegacy = ToUlong(o["MaxCapacity"]);        // KB
                    maxCapacity += (maxEx > 0 ? maxEx : maxLegacy) * 1024UL;
                }
            }

            using var mem = new ManagementObjectSearcher(
                "SELECT DeviceLocator, BankLabel, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, MemoryType, FormFactor, Manufacturer, PartNumber FROM Win32_PhysicalMemory");
            foreach (var o in mem.Get())
            {
                modules.Add(new MemoryModule
                {
                    Slot = (o["DeviceLocator"]?.ToString() ?? o["BankLabel"]?.ToString() ?? "?").Trim(),
                    BankLabel = (o["BankLabel"]?.ToString() ?? "").Trim(),
                    CapacityBytes = ToUlong(o["Capacity"]),
                    SpeedMtps = ToInt(o["Speed"]),
                    ConfiguredSpeedMtps = ToInt(o["ConfiguredClockSpeed"]),
                    Type = MemoryTypeName(ToInt(o["SMBIOSMemoryType"]), ToInt(o["MemoryType"])),
                    FormFactor = FormFactorName(ToInt(o["FormFactor"])),
                    Manufacturer = (o["Manufacturer"]?.ToString() ?? "").Trim(),
                    PartNumber = (o["PartNumber"]?.ToString() ?? "").Trim(),
                });
            }
        }
        catch (Exception)
        {
            // WMI unavailable, stopped (a COMException) or a repository issue — return what we have (at least the total).
        }

        if (slotsTotal < modules.Count) slotsTotal = modules.Count;

        // Some boards report the same DeviceLocator (e.g. "DIMM 1") for every stick. Disambiguate
        // with the bank label when it is unique, otherwise number the slots.
        if (modules.Select(m => m.Slot).Distinct(StringComparer.OrdinalIgnoreCase).Count() < modules.Count)
        {
            var banks = modules.Select(m => m.BankLabel).ToList();
            bool useBank = banks.All(b => !string.IsNullOrWhiteSpace(b))
                           && banks.Distinct(StringComparer.OrdinalIgnoreCase).Count() == modules.Count;
            for (int i = 0; i < modules.Count; i++)
                modules[i] = modules[i] with { Slot = useBank ? banks[i] : $"Slot {i + 1}" };
        }

        return new MemoryHardware
        {
            TotalPhysicalBytes = total,
            SlotsTotal = slotsTotal,
            MaxCapacityBytes = maxCapacity,
            Modules = modules.OrderBy(m => m.Slot, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    /// <summary>0 for a number that does not fit: firmware can report an unknown speed as 0xFFFFFFFF,
    /// and that one field took every module with it.</summary>
    internal static int ToInt(object? v) =>
        long.TryParse(v?.ToString(), out long n) && n is > 0 and <= int.MaxValue ? (int)n : 0;
    private static ulong ToUlong(object? v) => v is null ? 0 : Convert.ToUInt64(v);

    // SMBIOS memory type (preferred) then the legacy Win32 MemoryType.
    private static string MemoryTypeName(int smbios, int legacy) => smbios switch
    {
        26 => "DDR4",
        34 => "DDR5",
        35 => "LPDDR5",   // SMBIOS 0x23; 0x22 is DDR5
        30 => "LPDDR4",   // SMBIOS 0x1E: most current laptops, used to show as "Type 30"
        29 => "LPDDR3",
        24 => "DDR3",
        21 => "DDR2",
        _ => legacy switch
        {
            20 => "DDR",
            21 => "DDR2",
            24 => "DDR3",
            26 => "DDR4",
            _ => smbios > 0 ? $"Type {smbios}" : "Unknown",
        },
    };

    private static string FormFactorName(int ff) => ff switch
    {
        8 => "DIMM",
        12 => "SODIMM",
        13 => "SRIMM",
        _ => "Unknown",
    };
}
