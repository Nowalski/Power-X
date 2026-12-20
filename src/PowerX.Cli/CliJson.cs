using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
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
        w.WriteStartArray("wakeArmedDevices");
        foreach (var d in report.WakeArmedDevices) w.WriteStringValue(d);
        w.WriteEndArray();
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
}
