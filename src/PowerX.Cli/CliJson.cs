using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;
using PowerX.Core.Processes;
using PowerX.Core.Startup;
using PowerX.Core.Telemetry;

namespace PowerX.Cli;

/// <summary>
/// The <c>--json</c> output of the read-only commands. Written with <see cref="Utf8JsonWriter"/>,
/// so strings are always escaped and numbers are always culture-invariant; non-ASCII is written
/// as <c>\uXXXX</c>, so the output survives any console code page or a PowerShell 5.1 pipe.
/// A non-finite number (a counter that divided by zero) is written as 0, never as NaN, which
/// is not JSON. Pure: unit-tested directly.
/// </summary>
internal static class CliJson
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.Default,
    };

    public static string Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Options)) body(w);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>A finite number rounded to <paramref name="decimals"/> places, or 0.</summary>
    public static double Finite(double v, int decimals = 1) =>
        double.IsFinite(v) ? Math.Round(v, decimals, MidpointRounding.AwayFromZero) : 0;

    private static void NumberOrNull(Utf8JsonWriter w, string name, double? value, int decimals = 1)
    {
        if (value is { } v && double.IsFinite(v)) w.WriteNumber(name, Finite(v, decimals)); else w.WriteNull(name);
    }

    /// <summary><c>powerx status --json</c>. A part that could not be measured is null, never 0.</summary>
    public static string Status(SystemInfo info, CpuMetrics? cpu, MemoryMetrics? memory,
        DiskMetrics? disk, GpuMetrics? gpu, NetworkMetrics? network) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteStartObject("system");
        w.WriteString("windows", info.WindowsEdition);
        w.WriteString("version", info.DisplayVersion);
        w.WriteString("build", info.BuildString);
        w.WriteString("architecture", info.Architecture);
        w.WriteString("machine", info.MachineName);
        w.WriteString("processor", info.CpuName);
        w.WriteNumber("logicalProcessors", info.LogicalProcessors);
        w.WriteNumber("memoryBytes", info.TotalPhysicalMemory);
        w.WriteBoolean("elevated", info.IsElevated);
        w.WriteEndObject();

        if (cpu is null) w.WriteNull("cpu");
        else
        {
            w.WriteStartObject("cpu");
            w.WriteNumber("usagePercent", Finite(cpu.TotalUsagePercent));
            w.WriteNumber("kernelPercent", Finite(cpu.KernelUsagePercent));
            w.WriteNumber("processes", cpu.ProcessCount);
            w.WriteNumber("threads", cpu.ThreadCount);
            w.WriteNumber("uptimeSeconds", (long)cpu.Uptime.TotalSeconds);
            w.WriteEndObject();
        }

        if (memory is null) w.WriteNull("memory");
        else
        {
            w.WriteStartObject("memory");
            w.WriteNumber("usedPercent", Finite(memory.UsedPercent));
            w.WriteNumber("usedBytes", memory.InUsePhysical);
            w.WriteNumber("totalBytes", memory.TotalPhysical);
            w.WriteNumber("commitBytes", memory.CommitTotal);
            w.WriteNumber("commitLimitBytes", memory.CommitLimit);
            w.WriteEndObject();
        }

        if (disk is null) w.WriteNull("disks");
        else
        {
            w.WriteStartArray("disks");
            foreach (var d in disk.Disks)
            {
                w.WriteStartObject();
                w.WriteNumber("number", d.Number);
                w.WriteString("drives", d.Drives);
                w.WriteNumber("activePercent", Finite(d.ActivePercent));
                NumberOrNull(w, "readBytesPerSec", d.ReadBytesPerSec, 0);
                NumberOrNull(w, "writeBytesPerSec", d.WriteBytesPerSec, 0);
                NumberOrNull(w, "responseMs", d.ResponseMs, 2);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        if (gpu is null) w.WriteNull("gpu");
        else
        {
            w.WriteStartObject("gpu");
            w.WriteNumber("usagePercent", Finite(gpu.UtilizationPercent));
            w.WriteNumber("dedicatedMemoryUsedBytes", gpu.DedicatedMemoryUsed);
            w.WriteNumber("sharedMemoryUsedBytes", gpu.SharedMemoryUsed);
            w.WriteEndObject();
        }

        if (network is null) w.WriteNull("network");
        else
        {
            w.WriteStartArray("network");
            foreach (var n in network.Interfaces.Where(i => i.IsUp))
            {
                w.WriteStartObject();
                w.WriteString("name", n.Name);
                w.WriteString("type", n.Type);
                w.WriteNumber("receiveBytesPerSec", Finite(n.ReceiveBytesPerSec, 0));
                w.WriteNumber("sendBytesPerSec", Finite(n.SendBytesPerSec, 0));
                w.WriteNumber("linkSpeedBps", n.LinkSpeedBps);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    });

    public static string Processes(ProcessSnapshot snap, IEnumerable<ProcessInfo> rows, string sort) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("sampledAt", snap.Timestamp);
        w.WriteNumber("totalProcesses", snap.TotalProcesses);
        w.WriteNumber("totalThreads", snap.TotalThreads);
        w.WriteString("sort", sort);
        w.WriteStartArray("processes");
        foreach (var p in rows)
        {
            w.WriteStartObject();
            w.WriteNumber("pid", p.Pid);
            w.WriteNumber("parentPid", p.ParentPid);
            w.WriteString("name", p.Name);
            w.WriteNumber("cpuPercent", Finite(p.CpuPercent));
            w.WriteNumber("workingSetBytes", p.WorkingSetBytes);
            w.WriteNumber("privateBytes", p.PrivateBytes);
            w.WriteNumber("ioBytesPerSec", Finite(p.IoBytesPerSec, 0));
            w.WriteNumber("threads", p.ThreadCount);
            w.WriteNumber("handles", p.HandleCount);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string Ports(IEnumerable<NetworkConnection> ports) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteStartArray("ports");
        foreach (var c in ports)
        {
            w.WriteStartObject();
            w.WriteString("protocol", c.Protocol);
            w.WriteString("localAddress", c.LocalAddress);
            w.WriteNumber("localPort", c.LocalPort);
            w.WriteNumber("pid", c.Pid);
            w.WriteString("process", c.ProcessName);
            w.WriteBoolean("reachableFromNetwork", c.Exposed);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string Locks(FileLockReport report) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("path", report.Path);
        w.WriteNumber("filesChecked", report.Checked);
        w.WriteNumber("filesNotChecked", report.NotChecked);
        w.WriteNumber("foldersNotOpened", report.FoldersNotOpened);
        w.WriteBoolean("capped", report.Capped);
        w.WriteStartArray("programs");
        foreach (var h in report.Holders)
        {
            w.WriteStartObject();
            w.WriteNumber("pid", h.Pid);
            w.WriteString("name", h.Name);
            w.WriteString("service", h.Service);
            w.WriteBoolean("critical", h.Critical);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string Reboot(PendingRebootStatus status) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteBoolean("pending", status.Pending);
        w.WriteStartArray("reasons");
        foreach (var r in status.Reasons) w.WriteStringValue(r);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string Sleep(SleepWakeReport report) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteBoolean("requestsRead", report.RequestsRead);
        w.WriteStartArray("requests");
        foreach (var r in report.Requests)
        {
            w.WriteStartObject();
            w.WriteString("category", r.Category);
            w.WriteString("kind", r.Kind.ToString().ToLowerInvariant());
            w.WriteString("requester", r.Requester);
            w.WriteString("name", r.DisplayName);
            if (r.Reason is null) w.WriteNull("reason"); else w.WriteString("reason", r.Reason);
            w.WriteBoolean("blocksSleep", r.BlocksSleep);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteBoolean("wakeTimersRead", report.TimersRead);
        w.WriteStartArray("wakeTimers");
        foreach (var t in report.WakeTimers)
        {
            w.WriteStartObject();
            w.WriteString("kind", t.Kind.ToString().ToLowerInvariant());
            w.WriteString("requester", t.Requester);
            if (t.Expires is null) w.WriteNull("expires"); else w.WriteString("expires", t.Expires);
            if (t.Reason is null) w.WriteNull("reason"); else w.WriteString("reason", t.Reason);
            if (t.TaskPath is null) w.WriteNull("task"); else w.WriteString("task", t.TaskPath);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteBoolean("wakeArmedDevicesRead", report.DevicesRead);
        w.WriteStartArray("wakeArmedDevices");
        foreach (var d in report.WakeArmedDevices) w.WriteStringValue(d);
        w.WriteEndArray();
        w.WriteBoolean("recentWakesRead", report.WakesRead);
        w.WriteBoolean("moreWakes", report.MoreWakes);   // only the newest are listed
        w.WriteStartArray("recentWakes");
        foreach (var e in report.RecentWakes)
        {
            w.WriteStartObject();
            if (e.SleptAt is { } s) w.WriteString("sleptAt", s); else w.WriteNull("sleptAt");
            w.WriteString("wokeAt", e.WokeAt);
            if (e.Source is null) w.WriteNull("source"); else w.WriteString("source", e.Source);
            if (e.TaskPath is null) w.WriteNull("task"); else w.WriteString("task", e.TaskPath);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("notes");
        foreach (var n in report.Notes) w.WriteStringValue(n);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    /// <summary>"VeryOld" → "veryOld": enum values as camelCase JSON strings.</summary>
    internal static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    private static void StringOrNull(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name); else w.WriteString(name, value);
    }

    public static string Autoruns(AutostartHijackReport report) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteStartArray("findings");
        foreach (var f in report.Findings)
        {
            w.WriteStartObject();
            w.WriteString("kind", Camel(f.Kind.ToString()));
            w.WriteString("severity", Camel(f.Severity.ToString()));
            w.WriteString("location", f.Location);
            w.WriteString("valueName", f.ValueName);
            w.WriteString("value", f.Value);
            StringOrNull(w, "target", f.Target);
            w.WriteString("title", f.Title);
            w.WriteString("explanation", f.Explanation);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("checked");
        foreach (var c in report.Checked) w.WriteStringValue(c);
        w.WriteEndArray();
        w.WriteStartArray("errors");
        foreach (var e in report.Errors) w.WriteStringValue(e);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    private static void DateOrNull(Utf8JsonWriter w, string name, DateTimeOffset? value)
    {
        if (value is { } v) w.WriteString(name, v); else w.WriteNull(name);
    }

    /// <summary><c>powerx startup --json</c>: the boot timeline (null without admin rights) and
    /// each entry with the boot impact Windows measured for it (null when not measured).
    /// <paramref name="delayed"/> says which entries PowerX starts later, so "enabled": false alone
    /// is not the whole story; null when that could not be read.</summary>
    public static string Startup(BootTimeline? boot, IEnumerable<(StartupEntry Entry, BootItem? Boot)> rows,
        Func<StartupEntry, bool>? delayed = null) => Write(w =>
    {
        w.WriteStartObject();
        if (boot is null) w.WriteNull("boot");
        else
        {
            w.WriteStartObject("boot");
            w.WriteString("lastBootAt", boot.LastBootWhen);
            w.WriteNumber("lastBootMs", boot.LastBootMs);
            w.WriteNumber("mainPathMs", boot.MainPathMs);
            w.WriteNumber("averageBootMs", boot.AverageBootMs);
            w.WriteBoolean("degraded", boot.Degraded);
            w.WriteEndObject();
        }
        w.WriteStartArray("entries");
        foreach (var (e, b) in rows)
        {
            w.WriteStartObject();
            w.WriteString("name", e.Name);
            w.WriteString("command", e.Command);
            w.WriteString("source", Camel(e.Source.ToString()));
            w.WriteString("sourceLabel", e.SourceLabel);
            w.WriteBoolean("enabled", e.Enabled);
            if (delayed is null) w.WriteNull("delayed"); else w.WriteBoolean("delayed", delayed(e));
            w.WriteBoolean("runOnce", e.IsRunOnce);
            w.WriteBoolean("broken", e.Broken);
            w.WriteBoolean("unavailable", e.Unavailable);   // on a drive or share that is not connected
            StringOrNull(w, "executablePath", e.ExecutablePath);
            StringOrNull(w, "publisher", e.Publisher);
            StringOrNull(w, "taskPath", e.TaskPath);
            if (b is { Impact: not StartupImpact.NotMeasured })
            {
                w.WriteStartObject("bootImpact");
                w.WriteString("impact", Camel(b.Impact.ToString()));
                w.WriteNumber("totalMs", b.TotalMs);
                w.WriteNumber("degradationMs", b.DegradationMs);
                w.WriteEndObject();
            }
            else w.WriteNull("bootImpact");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    /// <summary><c>powerx drivers --json</c>. <c>date</c> is the driver's own date (yyyy-MM-dd) or null.</summary>
    public static string Drivers(IEnumerable<DriverEntry> drivers) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteStartArray("drivers");
        foreach (var d in drivers)
        {
            w.WriteStartObject();
            w.WriteString("device", d.Device);
            w.WriteString("provider", d.Provider);
            w.WriteString("version", d.Version);
            if (d.Date is { } date) w.WriteString("date", date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            else w.WriteNull("date");
            w.WriteString("deviceClass", d.DeviceClass);
            w.WriteString("infName", d.InfName);
            if (d.SignatureKnown) w.WriteBoolean("signed", d.Signed); else w.WriteNull("signed");
            w.WriteNumber("ageYears", d.AgeYears);
            w.WriteString("age", Camel(d.Age.ToString()));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    /// <summary><c>powerx tasks --json</c>.</summary>
    public static string Tasks(IEnumerable<ScheduledTaskInfo> tasks) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteStartArray("tasks");
        foreach (var t in tasks)
        {
            w.WriteStartObject();
            w.WriteString("path", t.Path);
            w.WriteString("name", t.Name);
            w.WriteString("folder", t.Folder);
            w.WriteBoolean("enabled", t.Enabled);
            w.WriteBoolean("hidden", t.Hidden);
            w.WriteString("action", t.Action);
            w.WriteString("author", t.Author);
            w.WriteString("triggers", t.Triggers);
            DateOrNull(w, "lastRun", t.LastRun);
            DateOrNull(w, "nextRun", t.NextRun);
            if (t.LastResult is { } result) w.WriteNumber("lastResult", result);
            else w.WriteNull("lastResult");
            w.WriteString("stance", Camel(t.Stance.ToString()));
            StringOrNull(w, "stanceNote", t.StanceNote);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    /// <summary><c>powerx events --json</c>: every group in the window, not just the 40 the table
    /// shows, with the logs that could not be read and those of which only the newest events count.</summary>
    public static string Events(TimeSpan window, bool includeWarnings, IEnumerable<EventGroup> groups,
        IReadOnlyList<string>? unreadable = null, IReadOnlyList<string>? capped = null) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteNumber("windowHours", (int)Math.Round(window.TotalHours));
        w.WriteBoolean("includeWarnings", includeWarnings);
        w.WriteStartArray("unreadableLogs");
        foreach (var l in unreadable ?? []) w.WriteStringValue(l);
        w.WriteEndArray();
        w.WriteStartArray("cappedLogs");
        foreach (var l in capped ?? []) w.WriteStringValue(l);
        w.WriteEndArray();
        w.WriteStartArray("groups");
        foreach (var g in groups)
        {
            w.WriteStartObject();
            w.WriteString("log", g.Log);
            w.WriteString("provider", g.Provider);
            w.WriteNumber("eventId", g.EventId);
            w.WriteString("level", Camel(g.Level.ToString()));
            w.WriteNumber("count", g.Count);
            w.WriteString("firstSeen", g.FirstSeen);
            w.WriteString("lastSeen", g.LastSeen);
            w.WriteString("sampleMessage", g.SampleMessage);
            StringOrNull(w, "explanation", g.Explanation);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    /// <summary><c>powerx doctor --json</c>: the score, the counts and the items, most impactful first.</summary>
    public static string Doctor(HealthReport report) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("scannedAt", report.When);
        w.WriteBoolean("deep", report.Deep);
        w.WriteNumber("score", report.Score);
        w.WriteNumber("high", report.High);
        w.WriteNumber("medium", report.Medium);
        w.WriteNumber("low", report.Low);
        w.WriteStartArray("notChecked");
        foreach (var n in report.NotChecked) w.WriteStringValue(n);
        w.WriteEndArray();
        w.WriteStartArray("items");
        foreach (var i in report.Items)
        {
            w.WriteStartObject();
            w.WriteString("impact", Camel(i.Impact.ToString()));
            w.WriteString("category", i.Category);
            w.WriteString("title", i.Title);
            w.WriteString("detail", i.Detail);
            StringOrNull(w, "page", i.NavigateTag);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    private static void StorageHeader(Utf8JsonWriter w, StorageTree tree)
    {
        var root = tree.Folder(StorageTree.Root);
        w.WriteString("path", tree.RootPath);
        w.WriteString("scannedAt", tree.ScannedAt);
        w.WriteBoolean("complete", tree.Complete);
        w.WriteNumber("elapsedSeconds", Finite(tree.Elapsed.TotalSeconds, 2));
        w.WriteNumber("sizeBytes", root.Size);
        w.WriteNumber("allocatedBytes", root.Allocated);
        w.WriteNumber("onlineOnlyBytes", root.OnlineOnly);
        w.WriteNumber("files", root.Files);
        w.WriteNumber("folders", root.Folders);
        w.WriteNumber("deniedFolders", tree.DeniedFolders);
        w.WriteNumber("skippedLinks", tree.SkippedLinks);
        w.WriteString("method", tree.Method == StorageScanMethod.Mft ? "mft" : "walk");
        if (tree.FallbackReason is { } why) w.WriteString("fallbackReason", why);
    }

    private static void StorageEntry(Utf8JsonWriter w, StorageTree tree, StorageItem e, long parentSize)
    {
        w.WriteStartObject();
        w.WriteString("name", e.Name);
        w.WriteString("path", tree.PathOf(e));
        w.WriteString("kind", e.IsDirectory ? "folder" : "file");
        w.WriteNumber("sizeBytes", e.Size);
        w.WriteNumber("allocatedBytes", e.Allocated);
        if (e.OnlineOnly > 0) w.WriteNumber("onlineOnlyBytes", e.OnlineOnly);
        if (parentSize > 0) w.WriteNumber("percent", Finite(100.0 * e.Size / parentSize));
        if (e.IsDirectory) { w.WriteNumber("files", e.Files); w.WriteNumber("folders", e.Folders); }
        else w.WriteString("type", Camel(e.Category.ToString()));
        if (e.LastWriteUtc > DateTime.MinValue) w.WriteString("modified", e.LastWriteUtc);
        if (e.Denied) w.WriteBoolean("denied", true);
        w.WriteEndObject();
    }

    public static string StorageChildren(StorageTree tree, int dir, IEnumerable<StorageItem> children) => Write(w =>
    {
        w.WriteStartObject();
        StorageHeader(w, tree);
        long size = tree.Folder(dir).Size;
        w.WriteStartArray("items");
        foreach (var e in children) StorageEntry(w, tree, e, size);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string StorageFiles(StorageTree tree, IEnumerable<StorageItem> files, int? olderThanDays) => Write(w =>
    {
        w.WriteStartObject();
        StorageHeader(w, tree);
        if (olderThanDays is { } d) w.WriteNumber("notModifiedForDays", d);
        w.WriteStartArray("files");
        foreach (var e in files) StorageEntry(w, tree, e, 0);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string StorageTypes(StorageTree tree, IEnumerable<CategoryTotal> types) => Write(w =>
    {
        w.WriteStartObject();
        StorageHeader(w, tree);
        long size = tree.Folder(StorageTree.Root).Size;
        w.WriteStartArray("types");
        foreach (var c in types)
        {
            w.WriteStartObject();
            w.WriteString("type", Camel(c.Category.ToString()));
            w.WriteString("label", c.Label);
            w.WriteNumber("sizeBytes", c.Bytes);
            w.WriteNumber("files", c.Files);
            w.WriteNumber("percent", size > 0 ? Finite(100.0 * c.Bytes / size) : 0);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    public static string StorageDuplicates(StorageTree tree, DuplicateResult result, int top) => Write(w =>
    {
        w.WriteStartObject();
        StorageHeader(w, tree);
        w.WriteBoolean("duplicatesComplete", result.Complete);
        w.WriteNumber("reclaimableBytes", result.Reclaimable);
        w.WriteNumber("unreadableFiles", result.Unreadable);
        w.WriteStartArray("groups");
        foreach (var g in result.Groups.Take(top))
        {
            w.WriteStartObject();
            w.WriteNumber("sizeBytes", g.Size);
            w.WriteNumber("reclaimableBytes", g.Reclaimable);
            w.WriteStartArray("paths");
            foreach (var p in g.Paths) w.WriteStringValue(p);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });
}
