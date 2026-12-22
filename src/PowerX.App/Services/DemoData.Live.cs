using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;

namespace PowerX.App.Services;

/// <summary>Sample data for disk activity, GPU use per process, windows and files in use.</summary>
internal static partial class DemoData
{
    /// <summary>A minute of heavy work about 20 minutes before the start, for the hour view.</summary>
    private static bool Spike(long tick) => tick is >= -1260 and < -1200;

    public static DiskMetrics Disk(long tick)
    {
        double active = Math.Clamp(Wave(tick, 11, 8, 17, 0.1) + Wave(tick, 0, 7, 5.3, 0.6) + (Spike(tick) ? 55 : 0), 1, 100);
        double second = Math.Clamp(Wave(tick, 1, 3, 29, 0.4), 0, 100);
        return new DiskMetrics(
        [
            new DiskUsage
            {
                Number = 0, Drives = "C:", ActivePercent = active, ReadBytesPerSec = active * 1_350_000, WriteBytesPerSec = active * 610_000,
                ResponseMs = 0.2 + active / 90, QueueLength = Math.Round(active / 25),
            },
            new DiskUsage
            {
                Number = 1, Drives = "D:", ActivePercent = second, ReadBytesPerSec = second * 900_000, WriteBytesPerSec = 0,
                ResponseMs = second > 0 ? 0.4 : null, QueueLength = 0,
            },
        ], DateTimeOffset.Now);
    }

    public static IReadOnlyList<PhysicalDiskInfo> PhysicalDisks() =>
    [
        new() { Number = 0, Name = "Samsung SSD 990 PRO 1TB", MediaType = "SSD", BusType = "NVMe", SizeBytes = 1_000_204_886_016, Health = "Healthy" },
        new() { Number = 1, Name = "WD Blue SN580 2TB", MediaType = "SSD", BusType = "NVMe", SizeBytes = 2_000_398_934_016, Health = "Healthy" },
    ];

    /// <summary>Which sample programs draw, as a share of the graphics card's load.</summary>
    private static IEnumerable<KeyValuePair<int, double>> GpuShares(double total)
    {
        (string Name, double Share)[] shares =
            [("obs64.exe", 0.46), ("dwm.exe", 0.22), ("chrome.exe", 0.14), ("Code.exe", 0.05), ("Discord.exe", 0.03)];
        foreach (var (name, share) in shares)
            if (Pids.TryGetValue(name, out int pid)) yield return new(pid, total * share);
    }

    // The first process with each name. The sample list never changes, so neither do the IDs.
    private static Dictionary<string, int> Pids => _pids ??= Processes(0).Processes
        .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Pid, StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, int>? _pids;

    public static WindowScan Windows(IEnumerable<ProcessInfo> processes)
    {
        var apps = processes.Where(p => ProcessVisuals.DemoAppNames.Contains(p.Name)).ToList();
        return new WindowScan(apps.Select(p => p.Pid).ToHashSet(),
            apps.Where(p => p.Name == "EpicGamesLauncher.exe").Select(p => p.Pid).ToHashSet());
    }

    public static FileLockReport FileLocks(string path) => new(path, false, 1, false, 0,
    [
        new FileLockHolder(9312, 0, "Microsoft Word", null, false),
        new FileLockHolder(5120, 0, "Windows Search", "WSearch", false),
    ]);
}
