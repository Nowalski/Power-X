using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Xml.Linq;

namespace PowerX.Core.Startup;

public enum StartupImpact { NotMeasured, Low, Medium, High }
public enum BootItemKind { App, Service, Driver }

/// <summary>One thing Windows flagged as slowing a recent start-up.</summary>
public sealed record BootItem
{
    public required string Name { get; init; }
    public string? Path { get; init; }
    public required BootItemKind Kind { get; init; }
    public required int TotalMs { get; init; }        // how long the item took
    public required int DegradationMs { get; init; }  // how much of that was slower than usual
    public required DateTimeOffset When { get; init; }

    public StartupImpact Impact => DegradationMs switch
    {
        >= 1000 => StartupImpact.High,
        >= 300 => StartupImpact.Medium,
        > 0 => StartupImpact.Low,
        _ => StartupImpact.NotMeasured,
    };
}

public sealed record BootRecord(DateTimeOffset When, int TotalMs, int MainPathMs);

public sealed record BootTimeline
{
    public required DateTimeOffset LastBootWhen { get; init; }
    public required int LastBootMs { get; init; }
    public required int MainPathMs { get; init; }        // the part you actually wait for
    public int AverageBootMs { get; init; }              // mean of the recent boots
    public int StartupAppCount { get; init; }
    public bool Degraded { get; init; }                  // this boot was flagged slower than usual

    /// <summary>Recent boots, newest first, for a trend line.</summary>
    public IReadOnlyList<BootRecord> Recent { get; init; } = [];

    public int FastestBootMs => Recent.Count > 0 ? Recent.Min(b => b.TotalMs) : LastBootMs;
    public int SlowestBootMs => Recent.Count > 0 ? Recent.Max(b => b.TotalMs) : LastBootMs;
}

/// <summary>
/// Reads the boot-performance data Windows records in
/// <c>Microsoft-Windows-Diagnostics-Performance/Operational</c> — the same source as Task
/// Manager's "Startup impact". That log needs administrator rights to read; without them this
/// returns an empty result rather than throwing. Read-only.
/// </summary>
[SupportedOSPlatform("windows")]
public static class BootPerformance
{
    private const string Log = "Microsoft-Windows-Diagnostics-Performance/Operational";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>
    /// The boot item Windows measured for a startup entry, or null: matched on the program file
    /// name, then the entry name, then the publisher (Windows names an app by its file
    /// description, which is often the publisher's product name). Shared by the Startup page and
    /// <c>powerx startup</c> so both show the same impact for the same entry.
    /// </summary>
    public static BootItem? MatchEntry(IReadOnlyList<BootItem> items, StartupEntry entry)
    {
        if (items.Count == 0) return null;
        string? exe = entry.ExecutablePath is { } p ? System.IO.Path.GetFileName(p) : null;
        // Update.exe and script hosts are one file name shared by many programs (every Squirrel
        // app has its own Update.exe), so for those only the whole path says it is this one:
        // Slack's entry used to carry the boot impact Windows measured for Discord's.
        bool shared = exe is not null && SharedFileNames.Contains(exe);
        return items.FirstOrDefault(b =>
            (exe is not null && b.Path is { } bp && (shared
                ? string.Equals(bp, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                : string.Equals(System.IO.Path.GetFileName(bp), exe, StringComparison.OrdinalIgnoreCase))) ||
            b.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase) ||
            (entry.Publisher is not null && b.Name.Equals(entry.Publisher, StringComparison.OrdinalIgnoreCase)));
    }

    private static readonly HashSet<string> SharedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "update.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe",
        "rundll32.exe", "conhost.exe", "java.exe", "javaw.exe",
    };

    public static (BootTimeline? Timeline, IReadOnlyList<BootItem> Items) Read(int recentBoots = 12)
    {
        try
        {
            return Parse(ReadEvents(), recentBoots);
        }
        catch (Exception)
        {
            return (null, []);   // log missing, access denied, or unreadable on this OS
        }
    }

    private static IEnumerable<(int Id, string Xml, DateTimeOffset When)> ReadEvents()
    {
        var q = new EventLogQuery(Log, PathType.LogName,
            "*[System[(EventID=100 or EventID=101 or EventID=102 or EventID=103)]]")
        { ReverseDirection = true };
        using var reader = new EventLogReader(q);
        for (EventRecord? e = SafeRead(reader); e is not null; e = SafeRead(reader))
        {
            using (e)
            {
                string xml;
                try { xml = e.ToXml(); }
                catch { continue; }
                var when = new DateTimeOffset(e.TimeCreated?.ToUniversalTime() ?? DateTime.UtcNow, TimeSpan.Zero);
                yield return (e.Id, xml, when);
            }
        }
    }

    internal static (BootTimeline? Timeline, IReadOnlyList<BootItem> Items) Parse(
        IEnumerable<(int Id, string Xml, DateTimeOffset When)> events, int recentBoots)
    {
        var boots = new List<(DateTimeOffset when, int total, int main, int apps, bool degraded)>();
        var items = new List<BootItem>();
        int bootsSeen = 0;

        foreach (var (id, xml, when) in events)
        {
            // Newest first, and each boot's 101-103 detail events are newer than its 100 marker,
            // so they come before it here. Once the marker of the last wanted boot has been read,
            // everything after belongs to older boots: stop. (">" used to take one boot too many,
            // and its slow apps with it.)
            if (bootsSeen >= recentBoots || items.Count >= 400) break;

            XElement? data;
            try { data = XElement.Parse(xml).Element(Ns + "EventData"); }
            catch { continue; }
            if (data is null) continue;

            string D(string name) => data.Elements(Ns + "Data")
                .FirstOrDefault(x => (string?)x.Attribute("Name") == name)?.Value ?? "";
            int V(string name) => int.TryParse(D(name), out var v) ? v : 0;

            switch (id)
            {
                case 100:
                    bootsSeen++;
                    boots.Add((when, V("BootTime"), V("MainPathBootTime"), V("BootNumStartupApps"),
                               D("BootIsDegradation") is "true" or "1"));
                    break;
                case 101 when bootsSeen <= recentBoots:
                    AddItem(items, D("Name"), D("Path"), BootItemKind.App, V("TotalTime"), V("DegradationTime"), when);
                    break;
                case 102 when bootsSeen <= recentBoots:
                    AddItem(items, D("Name"), D("Path"), BootItemKind.Driver, V("TotalTime"), V("DegradationTime"), when);
                    break;
                case 103 when bootsSeen <= recentBoots:
                    // Service events carry TotalTime like the app and driver ones; "Duration" is
                    // still read first in case a Windows build names it that way.
                    AddItem(items, D("Name"), null, BootItemKind.Service,
                        V("Duration") is > 0 and var d ? d : V("TotalTime"), V("DegradationTime"), when);
                    break;
            }
        }

        var deduped = items
            .GroupBy(i => (i.Name.ToLowerInvariant(), i.Kind))
            .Select(g => g.OrderByDescending(i => i.When).First())
            .OrderByDescending(i => i.DegradationMs)
            .ToList();

        if (boots.Count == 0) return (null, deduped);

        var latest = boots[0];   // ReverseDirection => newest first
        var withTotals = boots.Where(b => b.total > 0).Select(b => b.total).ToList();
        return (new BootTimeline
        {
            LastBootWhen = latest.when,
            LastBootMs = latest.total,
            MainPathMs = latest.main,
            AverageBootMs = withTotals.Count > 0 ? (int)withTotals.Average() : 0,
            StartupAppCount = latest.apps,
            Degraded = latest.degraded,
            Recent = boots.Where(b => b.total > 0)
                          .Select(b => new BootRecord(b.when, b.total, b.main))
                          .ToList(),
        }, deduped);
    }

    private static void AddItem(List<BootItem> into, string name, string? path, BootItemKind kind, int total, int degradation, DateTimeOffset when)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        into.Add(new BootItem
        {
            Name = name.Trim(), Path = string.IsNullOrWhiteSpace(path) ? null : path.Trim(),
            Kind = kind, TotalMs = total, DegradationMs = degradation, When = when,
        });
    }

    private static EventRecord? SafeRead(EventLogReader reader)
    {
        try { return reader.ReadEvent(); }
        catch (Exception) { return null; }
    }
}
