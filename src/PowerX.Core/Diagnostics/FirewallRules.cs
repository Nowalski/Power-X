using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PowerX.Core.Telemetry;

namespace PowerX.Core.Diagnostics;

public enum FwDirection { In, Out }
public enum FwAction { Block, Allow }

public sealed record FirewallProfileState(bool DomainOn, bool PrivateOn, bool PublicOn)
{
    /// <summary>False when the firewall could not be asked. The three values are then placeholders,
    /// not a reading.</summary>
    public bool Known { get; init; } = true;

    public bool AllOn => DomainOn && PrivateOn && PublicOn;
    public bool AnyOff => !DomainOn || !PrivateOn || !PublicOn;
}

public sealed record FirewallRule
{
    public required string Name { get; init; }
    public string Program { get; init; } = "";
    public string Service { get; init; } = "";
    public required FwDirection Direction { get; init; }
    public required FwAction Action { get; init; }
    public required bool Enabled { get; init; }
    public string LocalPorts { get; init; } = "";
    public string RemotePorts { get; init; } = "";
    public string Protocol { get; init; } = "";
    public bool Domain { get; init; }
    public bool Private { get; init; }
    public bool Public { get; init; }
    public string Grouping { get; init; } = "";

    /// <summary>App-scoped rules carry an owner SID or an app-container package id. They are created
    /// by an app for one user's sandbox and are normal — not an admin-configured open port.</summary>
    public bool IsAppScoped =>
        !string.IsNullOrEmpty(Owner)
        || AppContainer
        || Name.StartsWith("@{", StringComparison.Ordinal)
        || Grouping.Contains("ms-resource:", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the rule names <paramref name="port"/>, alone, in a list or in a
    /// range: the port on this PC for an inbound rule, on the other side for an outbound one.
    /// A rule for "any" port does not count, or every search would list hundreds.</summary>
    public bool NamesPort(int port)
    {
        string ports = Direction == FwDirection.In ? LocalPorts : RemotePorts;
        foreach (var part in ports.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var range = part.Split('-', 2);
            if (!int.TryParse(range[0], out int from)) continue;   // "RPC", "Teredo"
            int to = range.Length == 2 && int.TryParse(range[1], out var t) ? t : from;
            if (port >= from && port <= to) return true;
        }
        return false;
    }

    public bool AppContainer { get; init; }
    public string Owner { get; init; } = "";

    /// <summary>An enabled inbound Allow rule that is reachable from an untrusted network, opens a
    /// port for any program, and was not created by an app for its own sandbox — i.e. a hole
    /// somebody deliberately punched. Worth confirming it is still needed.</summary>
    public bool WorthReviewing =>
        Enabled && Direction == FwDirection.In && Action == FwAction.Allow && Public
        && string.IsNullOrWhiteSpace(Program) && string.IsNullOrWhiteSpace(Service)
        && !IsAppScoped;
}

/// <summary>
/// Read-only view of the Windows Defender Firewall: whether it is on per profile, and the
/// inbound/outbound rules, with a flag on broad inbound-allow rules. PowerX does not add, change
/// or delete rules — this is a window onto what is already configured.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FirewallRules
{
    public static FirewallProfileState ProfileState()
    {
        dynamic? policy = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null) return new FirewallProfileState(true, true, true) { Known = false };
            policy = Activator.CreateInstance(type);
            return new FirewallProfileState(
                (bool)policy!.FirewallEnabled[1],   // NET_FW_PROFILE2_DOMAIN
                (bool)policy.FirewallEnabled[2],    // NET_FW_PROFILE2_PRIVATE
                (bool)policy.FirewallEnabled[4]);   // NET_FW_PROFILE2_PUBLIC
        }
        catch (Exception)
        {
            return new FirewallProfileState(true, true, true) { Known = false };
        }
        finally { Release(policy); }
    }

    public static IReadOnlyList<FirewallRule> Rules() => ReadRules().Value ?? [];

    /// <summary>The rules, or "unavailable" when the firewall could not be asked, so a failed
    /// read is not shown as a PC without rules. <c>Approximate</c> when some could not be read.</summary>
    public static ProviderResult<IReadOnlyList<FirewallRule>> ReadRules()
    {
        var result = new List<FirewallRule>();
        int unread = 0;
        string? failure = null;
        dynamic? policy = null;
        dynamic? rules = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null)
                return ProviderResult<IReadOnlyList<FirewallRule>>.NotAvailable("The Windows Firewall service is not available.");
            policy = Activator.CreateInstance(type);
            rules = policy!.Rules;

            foreach (dynamic r in rules)
            {
                try
                {
                    int profiles = SafeInt(() => r.Profiles);
                    result.Add(new FirewallRule
                    {
                        Name = SafeStr(() => r.Name),
                        Program = SafeStr(() => r.ApplicationName),
                        Service = SafeStr(() => r.serviceName),
                        AppContainer = !string.IsNullOrEmpty(SafeStr(() => r.LocalAppPackageId)),
                        Owner = SafeStr(() => r.LocalUserOwner),
                        Direction = SafeInt(() => r.Direction) == 2 ? FwDirection.Out : FwDirection.In,
                        Action = SafeInt(() => r.Action) == 1 ? FwAction.Allow : FwAction.Block,
                        Enabled = SafeBool(() => r.Enabled),
                        LocalPorts = SafeStr(() => r.LocalPorts),
                        RemotePorts = SafeStr(() => r.RemotePorts),
                        Protocol = ProtocolName(SafeInt(() => r.Protocol)),
                        Domain = (profiles & 1) != 0 || profiles == int.MaxValue,
                        Private = (profiles & 2) != 0 || profiles == int.MaxValue,
                        Public = (profiles & 4) != 0 || profiles == int.MaxValue,
                        Grouping = SafeStr(() => r.Grouping),
                    });
                }
                catch (Exception) { unread++; }
                finally { Release(r); }
            }
        }
        catch (Exception ex) { failure = ex.Message; }
        finally { Release(rules); Release(policy); }

        IReadOnlyList<FirewallRule> sorted = result
            .OrderByDescending(r => r.WorthReviewing)
            .ThenBy(r => r.Direction)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Reading(sorted, unread, failure);
    }

    internal static ProviderResult<IReadOnlyList<FirewallRule>> Reading(
        IReadOnlyList<FirewallRule> rules, int unread, string? failure)
    {
        if (failure is not null && rules.Count == 0)
            return ProviderResult<IReadOnlyList<FirewallRule>>.NotAvailable(failure);
        if (failure is not null || unread > 0)
            return ProviderResult<IReadOnlyList<FirewallRule>>.Approximate(rules, "Some rules could not be read.");
        return ProviderResult<IReadOnlyList<FirewallRule>>.Ok(rules);
    }

    private static string ProtocolName(int p) => p switch
    {
        6 => "TCP", 17 => "UDP", 1 => "ICMPv4", 58 => "ICMPv6", 256 => "any", _ => p > 0 ? p.ToString() : "any",
    };

    private static string SafeStr(Func<object?> f) { try { return f()?.ToString() ?? ""; } catch { return ""; } }
    private static int SafeInt(Func<object?> f) { try { return Convert.ToInt32(f()); } catch { return 0; } }
    private static bool SafeBool(Func<object?> f) { try { return f() is bool b && b; } catch { return false; } }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
        {
            try { Marshal.FinalReleaseComObject(com); } catch (Exception) { }
        }
    }
}
