using System.Net;

namespace PowerX.Core.Diagnostics;

/// <summary>One host name mapped to an address by the hosts file.</summary>
public sealed record HostsEntry(string Address, string Host, int Line)
{
    /// <summary>Mapped to a loopback or null address: the name is blocked, not sent elsewhere.</summary>
    public bool IsBlock => HostsFile.IsBlockAddress(Address);
}

public enum HostsFindingKind
{
    /// <summary>A well-known site is sent to another server: the classic malware / phishing hijack.</summary>
    Redirect,
    /// <summary>A security vendor's site is blocked: malware does this to stop removal tools updating.</summary>
    SecurityBlocked,
    /// <summary>Windows Update, Defender updates or activation is blocked; updates will fail.</summary>
    UpdatesBlocked,
}

public sealed record HostsFinding(HostsFindingKind Kind, HostsEntry Entry);

public sealed record HostsReport
{
    public required string Path { get; init; }
    public bool Readable { get; init; }
    public IReadOnlyList<HostsEntry> Entries { get; init; } = [];
    public IReadOnlyList<HostsFinding> Findings { get; init; } = [];
    public string? Error { get; init; }

    public int Blocked => Entries.Count(e => e.IsBlock);
    public int Redirected => Entries.Count(e => !e.IsBlock);
}

/// <summary>
/// Reads the Windows hosts file and points out the entries that matter: a well-known site
/// (Microsoft, Google, a bank-grade login, a security vendor) sent to some other server, a
/// security vendor's site blocked, or Windows Update / Defender / activation blocked. A long
/// ad-block list is normal and is only counted. Read-only: PowerX never edits the file
/// (the Tools page opens it in Notepad).
/// </summary>
public static class HostsFile
{
    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");

    // Matched as the domain itself or any sub-domain ("login.microsoftonline.com").
    private static readonly string[] WellKnown =
    [
        "microsoft.com", "microsoftonline.com", "live.com", "office.com", "outlook.com", "windows.com",
        "windowsupdate.com", "bing.com", "msn.com", "skype.com", "xbox.com", "github.com",
        "google.com", "gmail.com", "youtube.com", "apple.com", "icloud.com", "amazon.com",
        "facebook.com", "instagram.com", "paypal.com", "steampowered.com", "steamcommunity.com",
        "discord.com", "x.com", "twitter.com", "wikipedia.org",
    ];

    private static readonly string[] SecurityVendors =
    [
        "virustotal.com", "malwarebytes.com", "kaspersky.com", "eset.com", "avast.com", "avg.com",
        "norton.com", "mcafee.com", "bitdefender.com", "sophos.com", "trendmicro.com", "f-secure.com",
        "emsisoft.com", "hitmanpro.com", "safebrowsing.googleapis.com", "smartscreen.microsoft.com",
        "smartscreen-prod.microsoft.com", "wdcp.microsoft.com", "wdcpalt.microsoft.com",
    ];

    private static readonly string[] UpdateHosts =
    [
        "windowsupdate.com", "windowsupdate.microsoft.com", "update.microsoft.com",
        "delivery.mp.microsoft.com", "dl.delivery.mp.microsoft.com", "download.microsoft.com",
        "definitionupdates.microsoft.com", "sls.microsoft.com",
        "activation.sls.microsoft.com", "validation.sls.microsoft.com", "licensing.mp.microsoft.com",
    ];

    public static HostsReport Read(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            // A hosts file is a few KB; one over 16 MB is a giant blocklist and is still read,
            // but capped so a hostile file cannot stall the health check.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            const int cap = 16 * 1024 * 1024;
            if (stream.Length <= cap) return Analyze(path, reader.ReadToEnd());
            char[] buffer = new char[cap];
            int read = reader.ReadBlock(buffer, 0, buffer.Length);
            return Analyze(path, new string(buffer, 0, read));
        }
        catch (FileNotFoundException)
        {
            return new HostsReport { Path = path, Readable = true };
        }
        catch (DirectoryNotFoundException)
        {
            return new HostsReport { Path = path, Readable = true };
        }
        catch (Exception ex)
        {
            return new HostsReport { Path = path, Readable = false, Error = ex.Message.Trim() };
        }
    }

    public static HostsReport Analyze(string path, string text)
    {
        var entries = Parse(text);
        return new HostsReport { Path = path, Readable = true, Entries = entries, Findings = Assess(entries) };
    }

    /// <summary>
    /// Parse hosts-file text: "address host [host ...]" per line, "#" starts a comment. Lines whose
    /// first word is not an IP address are ignored, as Windows ignores them.
    /// </summary>
    public static IReadOnlyList<HostsEntry> Parse(string text)
    {
        var list = new List<HostsEntry>();
        int n = 0;
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            n++;
            string line = raw;
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash];
            var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2 || !IPAddress.TryParse(words[0], out _)) continue;
            foreach (string host in words.Skip(1))
                list.Add(new HostsEntry(words[0], host.TrimEnd('.').ToLowerInvariant(), n));
        }
        return list;
    }

    public static IReadOnlyList<HostsFinding> Assess(IReadOnlyList<HostsEntry> entries)
    {
        var findings = new List<HostsFinding>();
        foreach (var e in entries)
        {
            if (e.Host is "localhost" or "localhost.localdomain") continue;
            if (e.IsBlock)
            {
                if (Matches(e.Host, SecurityVendors)) findings.Add(new(HostsFindingKind.SecurityBlocked, e));
                else if (Matches(e.Host, UpdateHosts)) findings.Add(new(HostsFindingKind.UpdatesBlocked, e));
            }
            else if (Matches(e.Host, WellKnown) || Matches(e.Host, SecurityVendors) || Matches(e.Host, UpdateHosts))
            {
                findings.Add(new(HostsFindingKind.Redirect, e));
            }
        }
        return findings;
    }

    /// <summary>0.0.0.0, any 127.x address, ::1 and :: send a name nowhere.</summary>
    public static bool IsBlockAddress(string address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return false;
        return IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any);
    }

    private static bool Matches(string host, string[] domains) =>
        domains.Any(d => host.Equals(d, StringComparison.OrdinalIgnoreCase)
                      || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    /// <summary>One sentence for a finding, for the health check and the CLI.</summary>
    public static string Describe(HostsFinding f) => f.Kind switch
    {
        HostsFindingKind.Redirect => $"{f.Entry.Host} is sent to {f.Entry.Address} instead of its real server (line {f.Entry.Line}).",
        HostsFindingKind.SecurityBlocked => $"{f.Entry.Host}, a security service, is blocked (line {f.Entry.Line}).",
        _ => $"{f.Entry.Host} is blocked, so Windows Update, Defender updates or activation can fail (line {f.Entry.Line}).",
    };
}
