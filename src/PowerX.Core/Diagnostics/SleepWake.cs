using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PowerX.Core.Diagnostics;

/// <summary>Who holds a power request or a wake timer, as powercfg labels it.</summary>
public enum PowerRequesterKind { Process, Service, Driver, Other }

/// <summary>
/// One active power request from <c>powercfg /requests</c>: something that is keeping the
/// screen on or the PC awake right now.
/// </summary>
public sealed record PowerRequest
{
    /// <summary>powercfg's category: DISPLAY, SYSTEM, AWAYMODE, EXECUTION, PERFBOOST, ACTIVELOCKSCREEN.</summary>
    public required string Category { get; init; }
    public required PowerRequesterKind Kind { get; init; }
    /// <summary>The raw requester text (a device path, a service, a driver and its hardware id).</summary>
    public required string Requester { get; init; }
    /// <summary>The reason the requester gave, when it gave one ("Playing audio").</summary>
    public string? Reason { get; init; }

    /// <summary>A short name for a list: "msedge.exe", "svchost.exe (wuauserv)", a driver's name.</summary>
    public string DisplayName => SleepWake.ShortName(Kind, Requester);

    /// <summary>True for the categories that stop Windows going to sleep on its own.</summary>
    public bool BlocksSleep => Category is "DISPLAY" or "SYSTEM" or "AWAYMODE" or "EXECUTION";
}

/// <summary>One armed wake timer from <c>powercfg /waketimers</c>.</summary>
public sealed record WakeTimer
{
    public required PowerRequesterKind Kind { get; init; }
    public required string Requester { get; init; }
    /// <summary>When it fires, as powercfg wrote it (localised, so kept as text).</summary>
    public string? Expires { get; init; }
    public string? Reason { get; init; }
    /// <summary>The scheduled task that asked to wake the PC, when the reason names one.</summary>
    public string? TaskPath { get; init; }

    public string DisplayName => SleepWake.ShortName(Kind, Requester);
}

/// <summary>One return from sleep or hibernation (Power-Troubleshooter event 1).</summary>
public sealed record WakeEvent
{
    public DateTimeOffset? SleptAt { get; init; }
    public required DateTimeOffset WokeAt { get; init; }
    /// <summary>What Windows says woke the PC: a device name, "Power Button", a timer's reason.
    /// Null when Windows did not record one.</summary>
    public string? Source { get; init; }
    /// <summary>The scheduled task behind a timer wake, when the source names one.</summary>
    public string? TaskPath { get; init; }
    public TimeSpan? Asleep => SleptAt is { } s && WokeAt > s ? WokeAt - s : null;
}

public sealed record SleepWakeReport
{
    public IReadOnlyList<PowerRequest> Requests { get; init; } = [];
    /// <summary>False when <c>powercfg /requests</c> could not run (it needs administrator rights).</summary>
    public bool RequestsRead { get; init; }
    public IReadOnlyList<WakeTimer> WakeTimers { get; init; } = [];
    /// <summary>Devices allowed to wake the PC (<c>powercfg /devicequery wake_armed</c>).</summary>
    public IReadOnlyList<string> WakeArmedDevices { get; init; } = [];
    /// <summary>Most recent first.</summary>
    public IReadOnlyList<WakeEvent> RecentWakes { get; init; } = [];
    /// <summary>False when that part could not be read, so an empty list is not "none".</summary>
    public bool TimersRead { get; init; } = true;
    public bool DevicesRead { get; init; } = true;
    public bool WakesRead { get; init; } = true;
    /// <summary>There were more wakes in the period than <see cref="RecentWakes"/> holds.</summary>
    public bool MoreWakes { get; init; }
    /// <summary>Why a part came back empty. Shown as-is; never an exception.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public IEnumerable<PowerRequest> SleepBlockers => Requests.Where(r => r.BlocksSleep);

    /// <summary>The one-line count above the details. A part that could not be read says so
    /// instead of counting as zero.</summary>
    public string Summary(int days)
    {
        static string S(int n) => n == 1 ? "" : "s";
        int blockers = SleepBlockers.Count();
        var parts = new List<string>
        {
            !RequestsRead ? "Power requests could not be read"
                : blockers == 0 ? "Nothing is keeping this PC awake"
                : $"{blockers} thing{S(blockers)} keeping this PC awake",
            !TimersRead ? "wake timers could not be read" : $"{WakeTimers.Count} wake timer{S(WakeTimers.Count)}",
            !WakesRead ? "the wake history could not be read"
                : $"{RecentWakes.Count}{(MoreWakes ? " or more" : "")} wake{(RecentWakes.Count == 1 && !MoreWakes ? "" : "s")} in the last {days} days",
        };
        return string.Join(" · ", parts) + ".";
    }
}

/// <summary>
/// "Why won't my PC sleep?" and "what woke it up?" in one read-only pass: the active power
/// requests, the armed wake timers and the devices allowed to wake the PC (all from
/// <c>powercfg</c>), and the recent wake history Windows logs in the System log. Nothing here
/// changes a setting; the parsers are pure and tested on sample output.
/// </summary>
public static partial class SleepWake
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    [SupportedOSPlatform("windows")]
    public static SleepWakeReport Collect(int days = 14, int maxWakes = 20)
    {
        var notes = new List<string>();
        string powercfg = Path.Combine(Environment.SystemDirectory, "powercfg.exe");

        IReadOnlyList<PowerRequest> requests = [];
        bool requestsRead = false;
        try
        {
            var r = ProcessRunner.Run(powercfg, "/requests", 10_000);
            if (r.Ok) { requests = ParseRequests(r.Output); requestsRead = true; }
            else notes.Add("The active power requests could not be read (powercfg /requests needs administrator rights).");
        }
        catch (Exception ex) { notes.Add("powercfg /requests failed (" + ex.Message.Trim() + ")."); }

        IReadOnlyList<WakeTimer> timers = [];
        bool timersRead = false;
        try
        {
            var r = ProcessRunner.Run(powercfg, "/waketimers", 10_000);
            if (r.Ok) { timers = ParseWakeTimers(r.Output); timersRead = true; }
            else notes.Add("The wake timers could not be read (powercfg /waketimers).");
        }
        catch (Exception ex) { notes.Add("powercfg /waketimers failed (" + ex.Message.Trim() + ")."); }

        IReadOnlyList<string> armed = [];
        bool devicesRead = false;
        try
        {
            var r = ProcessRunner.Run(powercfg, "/devicequery wake_armed", 10_000);
            if (r.Ok) { armed = ParseDeviceList(r.Output); devicesRead = true; }
            else notes.Add("The devices allowed to wake the PC could not be read (powercfg /devicequery).");
        }
        catch (Exception ex) { notes.Add("powercfg /devicequery failed (" + ex.Message.Trim() + ")."); }

        var (wakes, wakesRead, moreWakes) = ReadWakes(days, maxWakes, notes);
        return new SleepWakeReport
        {
            Requests = requests,
            RequestsRead = requestsRead,
            WakeTimers = timers,
            WakeArmedDevices = armed,
            RecentWakes = wakes,
            TimersRead = timersRead,
            DevicesRead = devicesRead,
            WakesRead = wakesRead,
            MoreWakes = moreWakes,
            Notes = notes,
        };
    }

    [SupportedOSPlatform("windows")]
    private static (List<WakeEvent> Wakes, bool Read, bool More) ReadWakes(int days, int max, List<string> notes)
    {
        var list = new List<WakeEvent>();
        bool read = true, more = false;
        string iso = DateTime.UtcNow.AddDays(-Math.Clamp(days, 1, 365))
            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string xpath = "*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1 " +
                       $"and TimeCreated[@SystemTime>='{iso}']]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true });
            for (EventRecord? e = reader.ReadEvent(); e is not null; e = reader.ReadEvent())
            {
                using (e)
                {
                    if (list.Count >= max) { more = true; break; }
                    try
                    {
                        string? description = null;
                        try { description = e.FormatDescription(); } catch (Exception) { /* no message DLL */ }
                        if (ParseWakeEvent(e.ToXml(), e.TimeCreated, description) is { } w) list.Add(w);
                    }
                    catch (Exception) { /* one malformed event */ }
                }
            }
        }
        catch (Exception ex)
        {
            read = false;
            notes.Add("The wake history could not be read from the System log (" + ex.Message.Trim() + ").");
        }
        return (list, read, more);
    }

    // ------------------------------------------------------------------ parsers (pure)

    [GeneratedRegex(@"^(?<cat>[A-Z]+):\s*$")]
    private static partial Regex CategoryLine();

    [GeneratedRegex(@"\[(?<kind>[A-Z]+)\]\s*(?<rest>.*)$")]
    private static partial Regex RequesterTag();

    [GeneratedRegex(@"^(?<path>.+?\.(?:exe|sys|dll))(?:\s*\((?<svc>[^)]+)\))?", RegexOptions.IgnoreCase)]
    private static partial Regex ImageWithService();

    // A quoted task path: 'NT TASK\Microsoft\Windows\UpdateOrchestrator\Reboot' or '\Microsoft\...'.
    [GeneratedRegex(@"'(?<task>[^']*\\[^']+)'")]
    private static partial Regex QuotedTask();

    /// <summary>
    /// Parse <c>powercfg /requests</c>. The category headers and the bracketed requester types are
    /// the same on every Windows language; the "None." under an empty category is localised, so it
    /// is never matched: a category simply has no bracketed line.
    /// </summary>
    public static IReadOnlyList<PowerRequest> ParseRequests(string output)
    {
        var list = new List<PowerRequest>();
        string? category = null;
        PowerRequest? pending = null;
        var reason = new List<string>();

        void Flush()
        {
            if (pending is not null)
                list.Add(pending with { Reason = reason.Count == 0 ? null : string.Join(" ", reason) });
            pending = null;
            reason.Clear();
        }

        foreach (string raw in Lines(output))
        {
            string line = raw.Trim();
            if (line.Length == 0) { Flush(); continue; }

            var cat = CategoryLine().Match(line);
            if (cat.Success) { Flush(); category = cat.Groups["cat"].Value; continue; }
            if (category is null) continue;

            var tag = RequesterTag().Match(line);
            if (tag.Success && line.StartsWith('['))
            {
                Flush();
                pending = new PowerRequest
                {
                    Category = category,
                    Kind = KindOf(tag.Groups["kind"].Value),
                    Requester = tag.Groups["rest"].Value.Trim(),
                };
                continue;
            }
            if (pending is not null) reason.Add(line);
        }
        Flush();
        return list;
    }

    /// <summary>
    /// Parse <c>powercfg /waketimers</c>. Each timer starts with a line holding a bracketed requester
    /// type ("Timer set by [SERVICE] ...svchost.exe (SystemEventsBroker) expires at ..."); the indented
    /// lines after it carry the reason. The surrounding words are localised, so only the bracket,
    /// the image path and a quoted task path are relied on.
    /// </summary>
    public static IReadOnlyList<WakeTimer> ParseWakeTimers(string output)
    {
        var list = new List<WakeTimer>();
        WakeTimer? pending = null;
        var reason = new List<string>();

        void Flush()
        {
            if (pending is null) return;
            string? text = reason.Count == 0 ? null : string.Join(" ", reason);
            if (text is not null)
            {
                int colon = text.IndexOf(':');
                // "Reason: Windows will execute ..." — drop the (localised) label before the colon,
                // unless the colon is part of a path or a time.
                if (colon > 0 && colon < 20 && !text[..colon].Contains('\\')) text = text[(colon + 1)..].Trim();
            }
            string? task = text is null ? null : TaskFrom(text);
            list.Add(pending with { Reason = text, TaskPath = task });
            pending = null;
            reason.Clear();
        }

        foreach (string raw in Lines(output))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            var tag = RequesterTag().Match(line);
            if (tag.Success)
            {
                Flush();
                string rest = tag.Groups["rest"].Value.Trim();
                string requester = rest;
                string? expires = null;
                var image = ImageWithService().Match(rest);
                if (image.Success)
                {
                    requester = image.Value.Trim();
                    string after = rest[image.Length..].Trim().TrimEnd('.');
                    expires = after.Length == 0 ? null : after;
                }
                pending = new WakeTimer { Kind = KindOf(tag.Groups["kind"].Value), Requester = requester, Expires = expires };
                continue;
            }
            if (pending is not null) reason.Add(line);
        }
        Flush();
        return list;
    }

    /// <summary>
    /// Parse <c>powercfg /devicequery wake_armed</c>: one device name per line, or a single
    /// "NONE" when nothing may wake the PC.
    /// </summary>
    public static IReadOnlyList<string> ParseDeviceList(string output)
    {
        var devices = Lines(output)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (devices.Count == 1 && devices[0].Equals("NONE", StringComparison.OrdinalIgnoreCase)) return [];
        return devices;
    }

    /// <summary>
    /// Map one Power-Troubleshooter event 1 to a <see cref="WakeEvent"/>, from the event's named
    /// data (SleepTime, WakeTime, WakeSourceText). When the source text is empty the last line of
    /// the rendered message ("Wake Source: Power Button") is used instead.
    /// </summary>
    public static WakeEvent? ParseWakeEvent(string xml, DateTime? created, string? description = null)
    {
        XElement? data;
        try { data = XElement.Parse(xml).Element(Ns + "EventData"); }
        catch (Exception) { return null; }

        string? Field(string name) => data?.Elements(Ns + "Data")
            .FirstOrDefault(d => (string?)d.Attribute("Name") == name)?.Value?.Trim();

        // The log writes nine fractional digits ("07:00:59.391706600Z"); .NET parses at most seven.
        DateTimeOffset? Time(string name) =>
            Field(name) is { } v &&
            DateTimeOffset.TryParse(LongFraction().Replace(v, "$1"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var t) && t.Year > 1601 ? t.ToLocalTime() : null;

        DateTimeOffset? woke = Time("WakeTime") ?? (created is { } c ? new DateTimeOffset(c) : null);
        if (woke is null) return null;

        string? source = Field("WakeSourceText");
        if (string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(description))
        {
            string last = Lines(description).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
            int colon = last.IndexOf(':');
            if (colon > 0) source = last[(colon + 1)..].Trim();
        }
        if (string.IsNullOrWhiteSpace(source)) source = null;

        return new WakeEvent
        {
            SleptAt = Time("SleepTime"),
            WokeAt = woke.Value,
            Source = source,
            TaskPath = source is null ? null : TaskFrom(source),
        };
    }

    /// <summary>A short name for a requester: an image file name (with its service), or a driver's name.</summary>
    public static string ShortName(PowerRequesterKind kind, string requester)
    {
        string r = requester.Trim();
        if (r.Length == 0) return r;
        var image = ImageWithService().Match(r);
        if (image.Success)
        {
            string file = Path.GetFileName(image.Groups["path"].Value.Replace('\\', '/'));
            return image.Groups["svc"].Success ? $"{file} ({image.Groups["svc"].Value})" : file;
        }
        if (kind == PowerRequesterKind.Driver)
        {
            // "Realtek High Definition Audio (HDAUDIO\FUNC_01&...)": the hardware id is noise in a list.
            int paren = r.LastIndexOf(" (", StringComparison.Ordinal);
            if (paren > 0 && r.EndsWith(')') && r[paren..].Contains('\\')) return r[..paren].Trim();
        }
        return r;
    }

    private static string? TaskFrom(string text)
    {
        var m = QuotedTask().Match(text);
        if (!m.Success) return null;
        string task = m.Groups["task"].Value.Trim();
        // "NT TASK\Microsoft\Windows\..." is how the scheduler names a task's security principal;
        // the Task Scheduler path is the part after it.
        if (task.StartsWith("NT TASK", StringComparison.OrdinalIgnoreCase)) task = task[7..];
        return task.StartsWith('\\') ? task : "\\" + task;
    }

    private static PowerRequesterKind KindOf(string tag) => tag.ToUpperInvariant() switch
    {
        "PROCESS" => PowerRequesterKind.Process,
        "SERVICE" => PowerRequesterKind.Service,
        "DRIVER" => PowerRequesterKind.Driver,
        _ => PowerRequesterKind.Other,
    };

    [GeneratedRegex(@"(\.\d{7})\d+")]
    private static partial Regex LongFraction();

    private static string[] Lines(string s) => s.Replace("\r\n", "\n").Split('\n');
}
