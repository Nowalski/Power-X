namespace PowerX.Core.Tweaks;

/// <summary>How hard a tweak is to reason about. Drives colour, confirmation and preselection.</summary>
public enum TweakRisk
{
    /// <summary>Cosmetic / trivially reversible.</summary>
    Low,
    /// <summary>Changes Windows behaviour; low breakage risk.</summary>
    Moderate,
    /// <summary>May affect software compatibility or system behaviour.</summary>
    Advanced,
    /// <summary>Reduces a Windows security protection. Never "Recommended".</summary>
    SecurityTradeoff,
    /// <summary>Removal or action that may be difficult to reverse.</summary>
    Destructive,
}

[Flags]
public enum RestartScope
{
    None = 0,
    Application = 1,
    Explorer = 2,
    SignOut = 4,
    Reboot = 8,
}

public static class RestartScopeText
{
    /// <summary>A short label for a chip or a table cell, e.g. "sign-out". Empty for None.</summary>
    public static string Label(this RestartScope scope)
    {
        var parts = new List<string>(4);
        if (scope.HasFlag(RestartScope.Application)) parts.Add("app restart");
        if (scope.HasFlag(RestartScope.Explorer)) parts.Add("Explorer restart");
        if (scope.HasFlag(RestartScope.SignOut)) parts.Add("sign-out");
        if (scope.HasFlag(RestartScope.Reboot)) parts.Add("reboot");
        return string.Join(", ", parts);
    }

    /// <summary>A sentence saying when a change takes effect.</summary>
    public static string Sentence(this RestartScope scope) =>
        scope.HasFlag(RestartScope.Reboot) ? "This change takes effect after you restart the PC."
        : scope.HasFlag(RestartScope.SignOut) ? "This change takes effect after you sign out and back in."
        : scope.HasFlag(RestartScope.Explorer) ? "This change takes effect after Windows Explorer restarts. You can do that from Home > Quick actions."
        : scope.HasFlag(RestartScope.Application) ? "This change takes effect the next time you open the app it affects. Close and reopen it if it is running."
        : "";
}

/// <summary>Current state of a tweak on this machine.</summary>
public enum TweakState
{
    /// <summary>Matches the Windows default.</summary>
    Default,
    /// <summary>Matches this tweak's desired (applied) value.</summary>
    Applied,
    /// <summary>Present but set to a value neither default nor our desired one.</summary>
    Custom,
    /// <summary>Not applicable to this Windows build / edition / hardware.</summary>
    NotApplicable,
    Unknown,
}

public enum PrivilegeLevel
{
    User,
    Administrator,
}

/// <summary>A citation backing a tweak — required for every performance/behaviour tweak.</summary>
public sealed record Evidence(string Summary, string? Url = null);
