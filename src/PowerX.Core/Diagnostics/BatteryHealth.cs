using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;

namespace PowerX.Core.Diagnostics;

public sealed record BatteryInfo
{
    public bool HasBattery { get; init; }
    public string? Name { get; init; }
    public string? Manufacturer { get; init; }
    public string? Chemistry { get; init; }

    public long DesignCapacityMwh { get; init; }
    public long FullChargeCapacityMwh { get; init; }
    public int CycleCount { get; init; }

    /// <summary>0-100. How much of the original capacity the battery has lost.</summary>
    public int WearPercent =>
        DesignCapacityMwh > 0 && FullChargeCapacityMwh > 0
            ? Math.Clamp((int)Math.Round(100.0 * (DesignCapacityMwh - FullChargeCapacityMwh) / DesignCapacityMwh), 0, 100)
            : 0;

    // live state
    public int ChargePercent { get; init; }
    public bool OnAcPower { get; init; }
    public bool Charging { get; init; }
    public TimeSpan? EstimatedRuntime { get; init; }

    /// <summary>Active-use runtime at full charge, from the battery report's most recent estimate.</summary>
    public TimeSpan? FullChargeRuntime { get; init; }

    public string? Error { get; init; }

    public string Health => WearPercent switch
    {
        0 when FullChargeCapacityMwh == 0 || DesignCapacityMwh == 0 => "unknown",
        <= 15 => "good",
        <= 30 => "fair",
        <= 50 => "worn",
        _ => "poor",
    };
}

/// <summary>
/// Battery wear, cycle count and runtime from <c>powercfg /batteryreport</c>, plus live charge
/// state from <c>GetSystemPowerStatus</c>. Read-only. On a desktop with no battery
/// <see cref="Read"/> returns <see cref="BatteryInfo.HasBattery"/> = false.
/// </summary>
[SupportedOSPlatform("windows")]
public static class BatteryHealth
{
    public static async Task<BatteryInfo> ReadAsync(CancellationToken ct = default)
    {
        var live = LivePowerState();
        if (!HasBatteryDevice())
            return new BatteryInfo { HasBattery = false };

        try
        {
            string tmp = Path.Combine(Path.GetTempPath(), $"powerx-battery-{Guid.NewGuid():N}.xml");
            try
            {
                // By full path, so Windows never searches PowerX's folder or the current directory first.
                using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), $"/batteryreport /xml /output \"{tmp}\"")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                }))
                {
                    if (p is not null)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        try
                        {
                            await p.WaitForExitAsync(timeout.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            // Timed out or cancelled: do not leave powercfg running behind us.
                            try { p.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
                            // Only the caller's cancellation is a cancellation. The 30 s limit
                            // used to surface as one too, so a slow report looked like the user
                            // had cancelled and no error was shown.
                            if (ct.IsCancellationRequested) throw;
                            return live with { HasBattery = true, Error = "powercfg did not finish the battery report within 30 seconds." };
                        }
                    }
                }

                if (!File.Exists(tmp))
                    return live with { HasBattery = true, Error = "powercfg did not produce a battery report." };

                return ParseReport(await File.ReadAllTextAsync(tmp, ct)) with
                {
                    HasBattery = true,
                    ChargePercent = live.ChargePercent,
                    OnAcPower = live.OnAcPower,
                    Charging = live.Charging,
                    EstimatedRuntime = live.EstimatedRuntime,
                };
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return live with { HasBattery = true, Error = ex.Message };
        }
    }

    internal static BatteryInfo ParseReport(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return new BatteryInfo { HasBattery = true, Error = "The battery report could not be parsed." }; }

        XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
        var batteries = doc.Descendants(ns + "Battery").ToList();
        var battery = batteries.FirstOrDefault();

        long L(XElement? e, string name) => long.TryParse((string?)e?.Element(ns + name), out var v) ? v : 0;
        int I(XElement? e, string name) => int.TryParse((string?)e?.Element(ns + name), out var v) ? v : 0;

        // A laptop with two batteries (many ThinkPads) lists both. Reading only the first gave
        // the health of half the pack: the wear is the pack's, so add the capacities up. One
        // battery with an unknown capacity makes the total unknown rather than too small.
        long Total(string name)
        {
            if (batteries.Count <= 1) return L(battery, name);
            var each = batteries.Select(b => L(b, name)).ToList();
            return each.Any(v => v <= 0) ? 0 : each.Sum();
        }
        long design = Total("DesignCapacity");
        long full = Total("FullChargeCapacity");

        // The report's runtime estimates carry an ActiveRuntime as an ISO-8601 duration
        // ("PT4H49M0S") or a clock string ("4:49:00"). Take the most recent non-empty one.
        TimeSpan? atFull = doc.Descendants(ns + "RuntimeEstimate")
            .Select(e => (string?)e.Attribute("ActiveRuntime"))
            .Reverse()
            .Select(ParseDuration)
            .FirstOrDefault(t => t is not null);

        return new BatteryInfo
        {
            HasBattery = true,
            Name = batteries.Count > 1
                ? string.Join(" + ", batteries.Select(b => ((string?)b.Element(ns + "Id"))?.Trim()).Where(n => !string.IsNullOrEmpty(n)))
                : (string?)battery?.Element(ns + "Id"),
            Manufacturer = (string?)battery?.Element(ns + "Manufacturer"),
            Chemistry = (string?)battery?.Element(ns + "Chemistry"),
            DesignCapacityMwh = design,
            FullChargeCapacityMwh = full,
            CycleCount = batteries.Count == 0 ? 0 : batteries.Max(b => I(b, "CycleCount")),
            FullChargeRuntime = atFull,
        };
    }

    private static TimeSpan? ParseDuration(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        try
        {
            var t = s.StartsWith('P') ? System.Xml.XmlConvert.ToTimeSpan(s) : TimeSpan.Parse(s);
            return t > TimeSpan.Zero ? t : null;
        }
        catch (Exception) { return null; }
    }

    private static bool HasBatteryDevice()
    {
        if (!GetSystemPowerStatus(out var s)) return false;
        // BatteryFlag 128 = "no system battery"; 255 = unknown.
        return s.BatteryFlag != 128 && s.BatteryFlag != 255;
    }

    private static BatteryInfo LivePowerState()
    {
        if (!GetSystemPowerStatus(out var s)) return new BatteryInfo();
        TimeSpan? runtime = s.BatteryLifeTime is not uint.MaxValue and > 0
            ? TimeSpan.FromSeconds(s.BatteryLifeTime) : null;
        return new BatteryInfo
        {
            ChargePercent = s.BatteryLifePercent is <= 100 ? s.BatteryLifePercent : 0,
            OnAcPower = s.ACLineStatus == 1,
            Charging = (s.BatteryFlag & 8) != 0,
            EstimatedRuntime = runtime,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}
