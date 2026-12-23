using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Runtime.Versioning;
using System.Text;

namespace PowerX.Core.Diagnostics;

/// <summary>What kind of power event a <see cref="PowerEvent"/> records.</summary>
public enum PowerEventKind
{
    /// <summary>Windows started (event log service came up, EventLog 6005).</summary>
    Startup,
    /// <summary>Clean shutdown (EventLog 6006).</summary>
    CleanShutdown,
    /// <summary>A restart or shutdown someone or something asked for (User32 1074).</summary>
    RequestedRestart,
    /// <summary>The previous shutdown was unexpected (EventLog 6008).</summary>
    UnexpectedShutdown,
    /// <summary>Rebooted without cleanly shutting down (Kernel-Power 41).</summary>
    KernelPowerLoss,
}

/// <summary>One start, shutdown or restart from the System log.</summary>
public sealed record PowerEvent
{
    public required PowerEventKind Kind { get; init; }
    public required DateTimeOffset When { get; init; }
    /// <summary>For a requested restart: the program that asked (for example "TrustedInstaller.exe").</summary>
    public string? Process { get; init; }
    /// <summary>For a requested restart: Windows' reason text ("Operating System: Service pack (Planned)").</summary>
    public string? Reason { get; init; }
    /// <summary>For a requested restart: "restart" or "power off".</summary>
    public string? Action { get; init; }

    public bool IsProblem => Kind is PowerEventKind.UnexpectedShutdown or PowerEventKind.KernelPowerLoss;
}

/// <summary>The kind of thing a reliability record is about, as Reliability Monitor groups them.</summary>
public enum ReliabilityCategory { AppFailure, WindowsFailure, Install, Update, Driver, Other }

/// <summary>One entry from Windows' Reliability Monitor (Win32_ReliabilityRecords).</summary>
public sealed record ReliabilityRecord
{
    public required DateTimeOffset When { get; init; }
    public required ReliabilityCategory Category { get; init; }
    public required string Source { get; init; }
    public required int EventId { get; init; }
    public string Product { get; init; } = "";
    public string Message { get; init; } = "";
    /// <summary>True for an install or update that failed rather than succeeded.</summary>
    public bool Failed { get; init; }
    /// <summary>The event's raw insertion strings (Win32_ReliabilityRecords.InsertionStrings): the
    /// same data in every display language, unlike <see cref="Message"/>.</summary>
    public IReadOnlyList<string> InsertionStrings { get; init; } = [];
}

/// <summary>Reliability Monitor's daily 1-10 score.</summary>
public sealed record StabilityPoint(DateTimeOffset When, double Index);

public sealed record ReliabilitySummary
{
    public DateTimeOffset? LastBoot { get; init; }
    public TimeSpan Uptime { get; init; }
    public IReadOnlyList<PowerEvent> PowerEvents { get; init; } = [];
    public IReadOnlyList<ReliabilityRecord> Records { get; init; } = [];
    /// <summary>Oldest first, one point per day (the last reading of each day).</summary>
    public IReadOnlyList<StabilityPoint> Stability { get; init; } = [];
    public DateTimeOffset? LastUpdateInstalled { get; init; }
    public string? LastUpdateTitle { get; init; }
    public PendingRebootStatus PendingReboot { get; init; } = PendingRebootStatus.None;
    /// <summary>Why a part came back empty (for example, Reliability Monitor's data collection is
    /// turned off). Shown as-is; never an exception.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>
    /// How many times the PC went down unexpectedly. Windows logs one such incident twice at the
    /// next start, as Kernel-Power 41 and as EventLog 6008, so an "unexpected" entry next to a
    /// power-loss entry is the same shutdown and is not counted again.
    /// </summary>
    public int UnexpectedShutdowns => PowerEvents.Count(e =>
        e.Kind == PowerEventKind.KernelPowerLoss
        || (e.Kind == PowerEventKind.UnexpectedShutdown
            && !PowerEvents.Any(k => k.Kind == PowerEventKind.KernelPowerLoss && (k.When - e.When).Duration() <= TimeSpan.FromMinutes(5))));
    public int AppFailures => Records.Count(r => r.Category == ReliabilityCategory.AppFailure);
    public int WindowsFailures => Records.Count(r => r.Category == ReliabilityCategory.WindowsFailure);
    public int FailedUpdates => Records.Count(r => r.Category == ReliabilityCategory.Update && r.Failed);
    /// <summary>False when the System log's restart history could not be read: the counts and
    /// list from it are then empty without meaning nothing happened.</summary>
    public bool PowerHistoryRead { get; init; } = true;
    /// <summary>False when Reliability Monitor's records could not be read.</summary>
    public bool RecordsRead { get; init; } = true;

    public double? CurrentStability => Stability.Count == 0 ? null : Stability[^1].Index;
}

/// <summary>
/// "Has this PC been stable lately?" in one read-only pass: restart and shutdown history from the
/// System log, Reliability Monitor's records and stability score (WMI), the last installed
/// update, and whether a restart is pending. Everything here is readable without elevation.
/// Each source fails on its own into <see cref="ReliabilitySummary.Notes"/>, never as an exception.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ReliabilityHistory
{
    public static ReliabilitySummary Collect(int days = 30, CancellationToken ct = default)
    {
        var notes = new List<string>();
        DateTimeOffset since = DateTimeOffset.Now.AddDays(-Math.Clamp(days, 1, 365));

        TimeSpan uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        DateTimeOffset lastBoot = DateTimeOffset.Now - uptime;

        // A reader that fails says so with a note.
        var power = ReadPowerEvents(since, notes);
        bool powerRead = notes.Count == 0;
        ct.ThrowIfCancellationRequested();
        int before = notes.Count;
        var records = ReadRecords(since, notes);
        bool recordsRead = notes.Count == before;
        ct.ThrowIfCancellationRequested();
        var stability = ReadStability(since, notes);
        ct.ThrowIfCancellationRequested();

        var lastUpdate = records
            .Where(r => r.Category == ReliabilityCategory.Update && !r.Failed)
            .OrderByDescending(r => r.When)
            .FirstOrDefault();

        PendingRebootStatus pending;
        try { pending = Diagnostics.PendingReboot.Check(); }
        catch (Exception) { pending = PendingRebootStatus.None; }

        return new ReliabilitySummary
        {
            LastBoot = lastBoot,
            Uptime = uptime,
            PowerEvents = power,
            Records = records,
            Stability = stability,
            LastUpdateInstalled = lastUpdate?.When,
            LastUpdateTitle = lastUpdate?.Product,
            PendingReboot = pending,
            Notes = notes,
            PowerHistoryRead = powerRead,
            RecordsRead = recordsRead,
        };
    }

    // ---------------------------------------------------------------- power events (System log)

    private static List<PowerEvent> ReadPowerEvents(DateTimeOffset since, List<string> notes)
    {
        var list = new List<PowerEvent>();
        string iso = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string xpath =
            "*[System[(" +
            "(Provider[@Name='EventLog'] and (EventID=6005 or EventID=6006 or EventID=6008)) or " +
            "(Provider[@Name='User32'] and EventID=1074) or " +
            "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)" +
            $") and TimeCreated[@SystemTime>='{iso}']]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true });
            for (EventRecord? e = reader.ReadEvent(); e is not null && list.Count < 400; e = reader.ReadEvent())
            {
                using (e)
                {
                    try
                    {
                        if (ToPowerEvent(e.ProviderName, e.Id, e.TimeCreated, Props(e)) is { } pe) list.Add(pe);
                    }
                    catch (Exception) { /* one malformed event */ }
                }
            }
        }
        catch (Exception ex)
        {
            notes.Add("The restart history could not be read from the System log (" + ex.Message.Trim() + ").");
        }
        return list;
    }

    private static IReadOnlyList<string> Props(EventRecord e)
    {
        try { return e.Properties.Select(p => p.Value?.ToString() ?? "").ToList(); }
        catch (Exception) { return []; }
    }

    /// <summary>Map one System-log event to a <see cref="PowerEvent"/>. Public for tests.</summary>
    public static PowerEvent? ToPowerEvent(string? provider, int id, DateTime? created, IReadOnlyList<string> props)
    {
        if (created is not { } t) return null;
        var when = new DateTimeOffset(t);
        switch (provider, id)
        {
            case ("EventLog", 6005): return new PowerEvent { Kind = PowerEventKind.Startup, When = when };
            case ("EventLog", 6006): return new PowerEvent { Kind = PowerEventKind.CleanShutdown, When = when };
            case ("EventLog", 6008): return new PowerEvent { Kind = PowerEventKind.UnexpectedShutdown, When = when };
            case ("Microsoft-Windows-Kernel-Power", 41): return new PowerEvent { Kind = PowerEventKind.KernelPowerLoss, When = when };
            case ("User32", 1074):
                // 1074 properties: 0 process (path and PID), 1 computer, 2 reason text, 3 reason code,
                // 4 shutdown type ("restart" / "power off"), 5 comment, 6 user.
                string proc = props.Count > 0 ? props[0] : "";
                int paren = proc.IndexOf(" (", StringComparison.Ordinal);
                if (paren > 0) proc = proc[..paren];
                proc = Path.GetFileName(proc.Trim());
                return new PowerEvent
                {
                    Kind = PowerEventKind.RequestedRestart,
                    When = when,
                    Process = string.IsNullOrWhiteSpace(proc) ? null : proc,
                    Reason = props.Count > 2 && !string.IsNullOrWhiteSpace(props[2]) ? props[2].Trim() : null,
                    Action = props.Count > 4 && !string.IsNullOrWhiteSpace(props[4]) ? props[4].Trim() : null,
                };
            default: return null;
        }
    }

    // ---------------------------------------------------------------- Reliability Monitor (WMI)

    private static List<ReliabilityRecord> ReadRecords(DateTimeOffset since, List<string> notes)
    {
        var list = new List<ReliabilityRecord>();
        try
        {
            string dmtf = ManagementDateTimeConverter.ToDmtfDateTime(since.LocalDateTime);
            using var s = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT TimeGenerated, SourceName, EventIdentifier, ProductName, Message, InsertionStrings FROM Win32_ReliabilityRecords " +
                $"WHERE TimeGenerated >= '{dmtf}'");
            s.Options.Timeout = TimeSpan.FromSeconds(20);
            foreach (ManagementObject o in s.Get())
            {
                using (o)
                {
                    try
                    {
                        if (o["TimeGenerated"] is not string tg) continue;
                        string source = o["SourceName"]?.ToString() ?? "";
                        int id = EventIdOf(o["EventIdentifier"]);
                        string product = TidyProduct(o["ProductName"]?.ToString()?.Trim() ?? "");
                        string message = o["Message"]?.ToString()?.Trim() ?? "";
                        string[] inserts = o["InsertionStrings"] as string[] ?? [];
                        var (cat, failed) = Classify(source, id);
                        failed |= MsiFailed(source, message, inserts, id);
                        list.Add(new ReliabilityRecord
                        {
                            When = new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(tg)),
                            Category = cat,
                            Source = source,
                            EventId = id,
                            Product = product,
                            Message = message.Length > 600 ? message[..600] + "…" : message,
                            Failed = failed,
                            InsertionStrings = inserts,
                        });
                    }
                    catch (Exception) { /* one malformed record */ }
                }
            }
        }
        catch (Exception ex)
        {
            notes.Add("Reliability Monitor's records could not be read (" + ex.Message.Trim() + "). " +
                      "Windows collects them with the RacTask scheduled task; if it is disabled there is nothing to show.");
        }
        // Cap after sorting, not while reading: WMI hands the records over oldest first, so
        // stopping at 1000 kept the oldest ones and dropped the most recent crashes and updates.
        list.Sort((a, b) => b.When.CompareTo(a.When));
        if (list.Count > 1000) list.RemoveRange(1000, list.Count - 1000);
        return list;
    }

    /// <summary>
    /// The useful part of a record's message, for one line under its title. A crash record's
    /// message starts by repeating the program name and version; what tells you something is the
    /// module that faulted and the exception code. Update failures keep their error code.
    /// </summary>
    /// <para>
    /// The message is in the PC's display language, so the fields come from the event's insertion
    /// strings where their position is fixed (Application Error 1000: 3 faulting module, 6
    /// exception code; Windows Update 20: 0 error code), and from the English text only as a
    /// fallback.
    /// </para>
    /// </summary>
    public static string Summarize(ReliabilityRecord r)
    {
        string m = r.Message;
        var ins = r.InsertionStrings;
        if (r.Category == ReliabilityCategory.AppFailure)
        {
            if (r.Source == "Application Error" && r.EventId == 1000 && ins.Count > 3 && !string.IsNullOrWhiteSpace(ins[3]))
            {
                string? exception = ins.Count > 6 ? HexCode(ins[6]) : null;
                return $"Crashed in {ins[3].Trim()}" + (exception is null ? "" : $" ({exception})");
            }
            var module = System.Text.RegularExpressions.Regex.Match(m, @"Faulting module name: ([^,\r\n]+)");
            var code = System.Text.RegularExpressions.Regex.Match(m, @"Exception code: (0x[0-9a-fA-F]+)");
            if (module.Success)
                return $"Crashed in {module.Groups[1].Value.Trim()}" + (code.Success ? $" ({code.Groups[1].Value})" : "");
            if (r.Source == "Application Hang") return "Stopped responding and was closed";
        }
        if (r.Failed)
        {
            string? err = r.Source == "Microsoft-Windows-WindowsUpdateClient" && r.EventId == 20 && ins.Count > 0
                ? HexCode(ins[0]) : null;
            // Any language: the update and Store failure texts carry the code as 0x and 8 digits.
            if (err is null && System.Text.RegularExpressions.Regex.Match(m, @"\b(0x[0-9a-fA-F]{8})\b") is { Success: true } hex)
                err = hex.Groups[1].Value;
            if (err is not null) return "Failed with error " + err + Hint(err);
        }
        int i = m.IndexOfAny(['\r', '\n']);
        return i < 0 ? m : m[..i];
    }

    /// <summary>"c0000005", "0xC0000005" or "-1073741819" as "0x" and 8 hex digits, keeping the
    /// digits' case; null when it is not a 32-bit code. Public to tests.</summary>
    internal static string? HexCode(string raw)
    {
        string t = raw.Trim();
        string digits = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? t[2..] : t;
        bool prefixed = digits.Length != t.Length;
        // Without "0x" only a full 8 digits counts, so a short decimal is not mistaken for hex.
        if ((prefixed ? digits.Length is > 0 and <= 8 : digits.Length == 8) && digits.All(char.IsAsciiHexDigit))
            return "0x" + digits.PadLeft(8, '0');
        if (int.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i) && i < 0)
            return "0x" + unchecked((uint)i).ToString("x8", CultureInfo.InvariantCulture);
        return null;
    }

    private static string Hint(string code) => code.ToLowerInvariant() switch
    {
        "0x80073d02" => ": the app was in use; it usually installs on the next try",
        "0x80070103" => ": the same or a newer driver is already installed, nothing to fix",
        "0x800f0922" => ": often not enough space on the System Reserved partition, or no connection",
        "0x80070002" => ": files were missing from the download; Windows Update usually retries",
        _ => "",
    };

    /// <summary>Microsoft Store updates are named "9NMPJ99VJBWV-Microsoft.YourPhone": drop the
    /// 12-character Store product ID so the row reads "Microsoft.YourPhone". Public for tests.</summary>
    public static string TidyProduct(string product)
    {
        if (product.Length > 13 && product[12] == '-' && product.AsSpan(0, 12).IndexOfAnyExceptInRange('0', 'Z') < 0)
            return product[13..];
        return product;
    }

    /// <summary>
    /// Windows Installer logs installs (1033) and removals (1034) with "... success or error
    /// status: N." in the message rather than as separate failure events, so a failed install
    /// (1603, say) only shows there. 0 is success and 3010 is success with a restart needed.
    /// The status is insertion string 3 of 1033 and 1034 in every language; the English message
    /// is the fallback. Public for tests.
    /// </summary>
    public static bool MsiFailed(string source, string message, IReadOnlyList<string>? insertionStrings = null, int eventId = 0)
    {
        if (source != "MsiInstaller") return false;
        string? status = null;
        if (eventId is 1033 or 1034 && insertionStrings is { Count: > 3 } ins && ins[3].Trim() is { Length: > 0 } s3 && s3.All(char.IsAsciiDigit))
            status = s3;
        if (status is null && System.Text.RegularExpressions.Regex.Match(message, @"status:\s*(\d+)") is { Success: true } m)
            status = m.Groups[1].Value;
        return status is not null and not ("0" or "3010" or "1641");   // 3010 and 1641: installed, restart needed or started
    }

    /// <summary>
    /// The event ID in an EventIdentifier. The upper 16 bits can hold the severity and facility
    /// (0xC0001234); as an int that overflowed and the record was silently left out.
    /// </summary>
    internal static int EventIdOf(object? identifier) =>
        long.TryParse(Convert.ToString(identifier, CultureInfo.InvariantCulture), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id)
            ? (int)(id & 0xFFFF)
            : 0;

    /// <summary>Group a reliability record the way Reliability Monitor's rows do. Public for tests.</summary>
    public static (ReliabilityCategory Category, bool Failed) Classify(string source, int eventId) => (source, eventId) switch
    {
        ("Application Error", _) or ("Application Hang", _) or (".NET Runtime", _) => (ReliabilityCategory.AppFailure, false),
        ("Windows Error Reporting", _) => (ReliabilityCategory.AppFailure, false),
        ("Microsoft-Windows-WindowsUpdateClient", 19) => (ReliabilityCategory.Update, false),
        ("Microsoft-Windows-WindowsUpdateClient", 20) => (ReliabilityCategory.Update, true),
        ("Microsoft-Windows-WindowsUpdateClient", _) => (ReliabilityCategory.Update, false),
        ("MsiInstaller", 11708) => (ReliabilityCategory.Install, true),   // "Installation operation failed"
        ("MsiInstaller", _) => (ReliabilityCategory.Install, false),
        ("Microsoft-Windows-UserPnp", _) or ("Microsoft-Windows-DriverFrameworks-UserMode", _) => (ReliabilityCategory.Driver, false),
        ("EventLog", 6008) or ("Microsoft-Windows-Kernel-Power", _) or ("Microsoft-Windows-WER-SystemErrorReporting", _)
            or ("BugCheck", _) => (ReliabilityCategory.WindowsFailure, false),
        _ => (ReliabilityCategory.Other, false),
    };

    private static List<StabilityPoint> ReadStability(DateTimeOffset since, List<string> notes)
    {
        var byDay = new SortedDictionary<DateTime, StabilityPoint>();
        try
        {
            string dmtf = ManagementDateTimeConverter.ToDmtfDateTime(since.LocalDateTime);
            using var s = new ManagementObjectSearcher(@"root\cimv2",
                $"SELECT TimeGenerated, SystemStabilityIndex FROM Win32_ReliabilityStabilityMetrics WHERE TimeGenerated >= '{dmtf}'");
            s.Options.Timeout = TimeSpan.FromSeconds(20);
            foreach (ManagementObject o in s.Get())
            {
                using (o)
                {
                    try
                    {
                        if (o["TimeGenerated"] is not string tg || o["SystemStabilityIndex"] is null) continue;
                        var when = ManagementDateTimeConverter.ToDateTime(tg);
                        double idx = Convert.ToDouble(o["SystemStabilityIndex"], CultureInfo.InvariantCulture);
                        var day = when.Date;
                        if (!byDay.TryGetValue(day, out var cur) || cur.When < when)
                            byDay[day] = new StabilityPoint(new DateTimeOffset(when), Math.Clamp(idx, 0, 10));
                    }
                    catch (Exception) { }
                }
            }
        }
        catch (Exception ex)
        {
            notes.Add("Reliability Monitor's stability score could not be read (" + ex.Message.Trim() + ").");
        }
        return byDay.Values.ToList();
    }

    // ---------------------------------------------------------------- text report

    public static string FormatReport(ReliabilitySummary s, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.Now;
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"PowerX reliability report, {at:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        if (s.LastBoot is { } lb)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Last start:            {lb:yyyy-MM-dd HH:mm} (up {FormatSpan(s.Uptime)})");
        if (s.CurrentStability is { } st)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Stability index:       {st:0.0} / 10");
        // A count from a source that could not be read is not zero.
        string Count(bool read, int n) => read ? n.ToString(CultureInfo.InvariantCulture) : "could not be read";
        sb.AppendLine("Unexpected shutdowns:  " + Count(s.PowerHistoryRead, s.UnexpectedShutdowns));
        sb.AppendLine("App failures:          " + Count(s.RecordsRead, s.AppFailures));
        sb.AppendLine("Windows failures:      " + Count(s.RecordsRead, s.WindowsFailures));
        sb.AppendLine("Failed updates:        " + Count(s.RecordsRead, s.FailedUpdates));
        sb.AppendLine("Last update installed: " + (s.LastUpdateInstalled is { } lu
            ? lu.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "  " + s.LastUpdateTitle
            : s.RecordsRead ? "none recorded in this period" : "could not be read"));
        sb.AppendLine("Restart pending:       " + (s.PendingReboot.Pending ? "yes" : "no"));
        foreach (var r in s.PendingReboot.Reasons) sb.AppendLine("  - " + r);

        sb.AppendLine();
        sb.AppendLine("Starts, shutdowns and restarts");
        foreach (var e in s.PowerEvents.Take(40))
            sb.AppendLine(CultureInfo.InvariantCulture, $"  {e.When:yyyy-MM-dd HH:mm}  {Describe(e)}");

        sb.AppendLine();
        sb.AppendLine("Reliability Monitor records");
        foreach (var r in s.Records.Take(80))
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"  {r.When:yyyy-MM-dd HH:mm}  {CategoryName(r.Category),-16} {(r.Failed ? "FAILED " : "")}{(r.Product.Length > 0 ? r.Product : r.Source)}");

        foreach (var n in s.Notes) { sb.AppendLine(); sb.AppendLine("Note: " + n); }
        return sb.ToString();
    }

    public static string Describe(PowerEvent e) => e.Kind switch
    {
        PowerEventKind.Startup => "Windows started",
        PowerEventKind.CleanShutdown => "Clean shutdown",
        PowerEventKind.UnexpectedShutdown => "The previous shutdown was unexpected",
        PowerEventKind.KernelPowerLoss => "Restarted without shutting down cleanly (power loss, hard lock or power button)",
        PowerEventKind.RequestedRestart =>
            (e.Action is { Length: > 0 } a ? char.ToUpperInvariant(a[0]) + a[1..] : "Restart") +
            (e.Process is { } p ? " requested by " + p : "") +
            (e.Reason is { } r ? " (" + r + ")" : ""),
        _ => e.Kind.ToString(),
    };

    public static string CategoryName(ReliabilityCategory c) => c switch
    {
        ReliabilityCategory.AppFailure => "App failure",
        ReliabilityCategory.WindowsFailure => "Windows failure",
        ReliabilityCategory.Install => "Install",
        ReliabilityCategory.Update => "Windows Update",
        ReliabilityCategory.Driver => "Driver",
        _ => "Information",
    };

    private static string FormatSpan(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min";
}
