using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using PowerX.Core.Telemetry;

namespace PowerX.Core.Diagnostics;

public enum DefenderMode { NotAvailable, Normal, Passive, EdrBlock, Disabled }

public sealed record DefenderStatus
{
    public DefenderMode Mode { get; init; } = DefenderMode.NotAvailable;
    public string ModeText { get; init; } = "unknown";
    public bool RealTimeProtection { get; init; }
    public bool CloudProtection { get; init; }
    public bool BehaviorMonitor { get; init; }
    public bool TamperProtection { get; init; }
    public bool NetworkProtection { get; init; }
    public string PuaProtection { get; init; } = "unknown";
    public string SignatureVersion { get; init; } = "";
    public DateTimeOffset? SignatureUpdated { get; init; }
    public int SignatureAgeDays { get; init; }
    public DateTimeOffset? LastQuickScan { get; init; }
    public DateTimeOffset? LastFullScan { get; init; }
    public int ExclusionCount { get; init; }
    public string? Detail { get; init; }

    /// <summary>
    /// Name of another antivirus that Windows Security Center reports as switched on, or null when
    /// there is none or it could not be asked (Windows Server has no Security Center).
    /// </summary>
    public string? OtherAntivirus { get; init; }

    /// <summary>True when the machine has no active real-time antivirus at all.</summary>
    public bool Unprotected => OtherAntivirus is null
        && (Mode == DefenderMode.Disabled || (Mode == DefenderMode.Normal && !RealTimeProtection));
}

public enum DefenderThreatState { Unknown, Detected, Cleaned, Quarantined, Removed, Allowed, Blocked, ActionFailed }

public sealed record DefenderThreat
{
    public required string Name { get; init; }
    public required string Severity { get; init; }       // Low / Moderate / High / Severe
    public required DateTimeOffset When { get; init; }
    public required DefenderThreatState State { get; init; }
    public bool Active { get; init; }
    public bool DidExecute { get; init; }
    public string? Resource { get; init; }               // the file / path involved
}

/// <summary>
/// Reads Microsoft Defender's own status and history through its WMI provider, and can start a
/// Defender scan. PowerX is not an antivirus: this surfaces the protection that is already on the
/// machine, it does not replace it. Read-only except for <see cref="RunScanAsync"/>, which just
/// launches the built-in scanner.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Defender
{
    private const string Namespace = @"\\.\root\Microsoft\Windows\Defender";

    public static DefenderStatus Status()
    {
        try
        {
            var scope = new ManagementScope(Namespace);
            scope.Connect();

            ManagementBaseObject? s = null, p = null;
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_MpComputerStatus")))
                foreach (ManagementBaseObject o in q.Get()) { s = o; break; }
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_MpPreference")))
                foreach (ManagementBaseObject o in q.Get()) { p = o; break; }

            if (s is null)
                return NoStatus(ActiveThirdParty(SecurityCenterProducts()), "The Defender status provider returned nothing. Another antivirus may be managing protection.");

            string runningMode = s["AMRunningMode"]?.ToString() ?? "Normal";
            bool rtp = Bool(s["RealTimeProtectionEnabled"]);
            var mode = runningMode switch
            {
                var m when m.Contains("Passive", StringComparison.OrdinalIgnoreCase) => DefenderMode.Passive,
                var m when m.Contains("EDR", StringComparison.OrdinalIgnoreCase) => DefenderMode.EdrBlock,
                _ when !Bool(s["AMServiceEnabled"]) || !Bool(s["AntivirusEnabled"]) => DefenderMode.Disabled,
                _ => DefenderMode.Normal,
            };

            int exclusions = 0;
            if (p is not null)
                foreach (var k in (string[])["ExclusionPath", "ExclusionExtension", "ExclusionProcess"])
                    if (p[k] is string[] arr) exclusions += CountExclusions(arr);

            // Defender turns itself off, not just passive, when another antivirus registers on a
            // machine that is not enrolled in Defender for Endpoint. That PC is protected.
            string? other = mode == DefenderMode.Disabled || !rtp ? ActiveThirdParty(SecurityCenterProducts()) : null;

            return new DefenderStatus
            {
                Mode = mode,
                OtherAntivirus = other,
                ModeText = mode switch
                {
                    DefenderMode.Normal => "Microsoft Defender is the active antivirus",
                    DefenderMode.Passive => "Microsoft Defender is in passive mode (another antivirus is primary)",
                    DefenderMode.EdrBlock => "Microsoft Defender is in EDR block mode",
                    DefenderMode.Disabled when other is not null => $"{other} is the active antivirus, so Microsoft Defender is off",
                    DefenderMode.Disabled => "Microsoft Defender antivirus is turned off",
                    _ => "unknown",
                },
                RealTimeProtection = rtp,
                // Only MAPS is cloud protection. IOAV is the scan of downloads and attachments, and
                // counting it showed cloud protection as on for people who had switched it off.
                CloudProtection = p is not null && ToUInt(p["MAPSReporting"]) > 0,
                BehaviorMonitor = Bool(s["BehaviorMonitorEnabled"]),
                TamperProtection = Bool(s["IsTamperProtected"]),
                NetworkProtection = Bool(s["NISEnabled"]),
                PuaProtection = p is null ? "unknown" : ToUInt(p["PUAProtection"]) switch { 1 => "on", 2 => "audit", _ => "off" },
                SignatureVersion = s["AntivirusSignatureVersion"]?.ToString() ?? "",
                SignatureUpdated = Wmi(s["AntivirusSignatureLastUpdated"]),
                SignatureAgeDays = AgeDays(ToUInt(s["AntivirusSignatureAge"])),
                LastQuickScan = Wmi(s["QuickScanEndTime"]),
                LastFullScan = Wmi(s["FullScanEndTime"]),
                ExclusionCount = exclusions,
            };
        }
        catch (Exception ex)
        {
            return NoStatus(ActiveThirdParty(SecurityCenterProducts()), $"Could not read Defender status: {ex.Message}");
        }
    }

    /// <summary>
    /// Defender gave no status. That is normal where another antivirus switched its service off or
    /// it was removed, and Windows Security Center still knows which one guards the PC.
    /// </summary>
    internal static DefenderStatus NoStatus(string? other, string detail) => other is null
        ? new DefenderStatus { Detail = detail }
        : new DefenderStatus
        {
            OtherAntivirus = other,
            ModeText = $"{other} is the active antivirus",
            Detail = $"{other} is the active antivirus, so Microsoft Defender gives no status.",
        };

    /// <summary>Without administrator rights each list holds one line instead of the exclusions
    /// ("N/A: Must be an administrator to view exclusions"), which was counted as one.</summary>
    internal static int CountExclusions(string[] entries) =>
        entries.Count(e => !e.StartsWith("N/A:", StringComparison.OrdinalIgnoreCase));

    /// <summary>Defender reports 0xFFFFFFFF or 65535 when it never had definitions; as an int that became -1.</summary>
    internal static int AgeDays(uint reported) => (int)Math.Min(reported, 65535);

    /// <summary>
    /// The first product other than Defender whose Security Center state says it is switched on.
    /// The second byte of productState is the scanner state: 0x10 on, 0x00 off, 0x20 snoozed, 0x30 expired.
    /// </summary>
    internal static string? ActiveThirdParty(IEnumerable<(string Name, string Id, uint State)> products) =>
        products
            .Where(p => !p.Id.Equals("{D68DDC3A-831F-4FAE-9E44-DA132C1ACF46}", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(p.Name)
                        && (p.State & 0xF000) == 0x1000)
            .Select(p => p.Name.Trim())
            .FirstOrDefault();

    private static List<(string Name, string Id, uint State)> SecurityCenterProducts()
    {
        var result = new List<(string, string, uint)>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\SecurityCenter2");
            scope.Connect();
            using var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT displayName, instanceGuid, productState FROM AntiVirusProduct"));
            foreach (ManagementBaseObject o in q.Get())
                using (o)
                    result.Add((o["displayName"]?.ToString() ?? "", o["instanceGuid"]?.ToString() ?? "", ToUInt(o["productState"])));
        }
        catch (Exception) { /* Server has no Security Center: the Defender state alone decides */ }
        return result;
    }

    public static IReadOnlyList<DefenderThreat> ThreatHistory(int max = 100) =>
        ReadThreatHistory(max).Value ?? [];

    /// <summary>The threat history, or "unavailable" when Defender could not be asked. An empty
    /// list means Defender answered and has nothing recorded.</summary>
    public static ProviderResult<IReadOnlyList<DefenderThreat>> ReadThreatHistory(int max = 100)
    {
        var result = new List<DefenderThreat>();
        try
        {
            var scope = new ManagementScope(Namespace);
            scope.Connect();

            var threats = new Dictionary<ulong, (string name, string sev, bool active, bool exec)>();
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_MpThreat")))
                foreach (ManagementBaseObject o in q.Get())
                    threats[ToU64(o["ThreatID"])] = (
                        o["ThreatName"]?.ToString() ?? "Unknown threat",
                        ToUInt(o["SeverityID"]) switch { 1 => "Low", 2 => "Moderate", 4 => "High", 5 => "Severe", _ => "Unknown" },
                        Bool(o["IsActive"]),
                        Bool(o["DidThreatExecute"]));

            using var d = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_MpThreatDetection"));
            foreach (ManagementBaseObject o in d.Get())
            {
                ulong id = ToU64(o["ThreatID"]);
                threats.TryGetValue(id, out var t);
                var res = o["Resources"] as string[];
                result.Add(new DefenderThreat
                {
                    Name = t.name ?? $"Threat {id}",
                    Severity = t.sev ?? "Unknown",
                    When = Wmi(o["InitialDetectionTime"]) ?? Wmi(o["LastThreatStatusChangeTime"]) ?? DateTimeOffset.MinValue,
                    State = ToUInt(o["ThreatStatusID"]) switch
                    {
                        1 => DefenderThreatState.Detected,
                        2 => DefenderThreatState.Cleaned,
                        3 => DefenderThreatState.Quarantined,
                        4 => DefenderThreatState.Removed,
                        5 => DefenderThreatState.Allowed,
                        6 => DefenderThreatState.Blocked,
                        >= 102 => DefenderThreatState.ActionFailed,
                        _ => DefenderThreatState.Unknown,
                    },
                    Active = t.active,
                    DidExecute = t.exec,
                    Resource = CleanResource(res is { Length: > 0 } ? res[0] : o["ProcessName"]?.ToString()),
                });
            }
        }
        catch (Exception ex)
        {
            return ProviderResult<IReadOnlyList<DefenderThreat>>.NotAvailable(ex.Message);
        }
        return ProviderResult<IReadOnlyList<DefenderThreat>>.Ok(result.OrderByDescending(t => t.When).Take(max).ToList());
    }

    /// <summary>Launch a Defender scan and stream MpCmdRun's output. The token kills the scanner.</summary>
    public static async Task<int> RunScanAsync(bool full, Action<string> onLine, CancellationToken ct = default)
    {
        string? exe = ResolveMpCmdRun();
        if (exe is null)
        {
            onLine("MpCmdRun.exe was not found. Defender may not be installed on this machine.");
            return -1;
        }

        onLine(full ? "Starting a full Defender scan. This can take a long time." : "Starting a quick Defender scan.");
        using var p = new Process
        {
            StartInfo = new ProcessStartInfo(exe, $"-Scan -ScanType {(full ? 2 : 1)}")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            },
            EnableRaisingEvents = true,
        };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onLine(e.Data); };

        try
        {
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync(ct);
            onLine(ScanEndLine(p.ExitCode));
            return p.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* ignore */ }
            try
            {
                // Waited for without blocking: this runs on the caller's thread, which is the UI
                // thread when Stop was pressed, and a blocking wait froze the window for up to 5 s.
                using var cancel = Process.Start(new ProcessStartInfo(exe, "-Scan -CancelScan")
                { UseShellExecute = false, CreateNoWindow = true });
                if (cancel is not null)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await cancel.WaitForExitAsync(limit.Token); }
                    catch (OperationCanceledException) { /* it carries on by itself */ }
                }
            }
            catch { /* ignore */ }
            onLine("Scan cancelled.");
            return -1;
        }
        catch (Exception ex)
        {
            onLine($"Could not run the scan: {ex.Message}");
            return -1;
        }
    }

    /// <summary>MpCmdRun exits 2 both when it found something it could not deal with by itself
    /// and when the scan failed; "exited with code 2" told nobody either.</summary>
    internal static string ScanEndLine(int code) => code switch
    {
        0 => "Scan finished. No further action needed if nothing was reported above.",
        2 => "Defender found something that needs your attention, or the scan could not finish (code 2). Read the lines above and the threats below, or open Windows Security.",
        _ => $"Scan exited with code {code}.",
    };

    private static string? ResolveMpCmdRun()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string stub = Path.Combine(pf, "Windows Defender", "MpCmdRun.exe");
        if (File.Exists(stub)) return stub;

        // The active copy lives under a versioned Platform folder.
        string platform = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows Defender", "Platform");
        if (Directory.Exists(platform))
        {
            var newest = new DirectoryInfo(platform).GetDirectories()
                .OrderByDescending(d => Version.TryParse(d.Name, out var v) ? v : new Version(0, 0))
                .ThenByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            string p = Path.Combine(newest?.FullName ?? "", "MpCmdRun.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string? CleanResource(string? r)
    {
        if (string.IsNullOrWhiteSpace(r)) return null;
        // Defender prefixes with "file:_" / "containerfile:_" / "webfile:_" etc.
        int i = r.IndexOf(":_", StringComparison.Ordinal);
        return i >= 0 ? r[(i + 2)..] : r;
    }

    private static bool Bool(object? o) => o is bool b && b;
    private static uint ToUInt(object? o) => o is null ? 0 : uint.TryParse(o.ToString(), out var v) ? v : 0;
    private static ulong ToU64(object? o) => o is null ? 0 : ulong.TryParse(o.ToString(), out var v) ? v : 0;

    private static DateTimeOffset? Wmi(object? o)
    {
        if (o is null) return null;
        try { return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(o.ToString())); }
        catch { return null; }
    }
}
