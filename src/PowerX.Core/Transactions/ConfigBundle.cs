using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerX.Core.Debloat;
using PowerX.Core.Tweaks;

namespace PowerX.Core.Transactions;

/// <summary>A portable, reviewable description of a PowerX setup: which tweaks are applied and
/// which curated apps were removed. No machine or user detail; safe to share.</summary>
public sealed record ConfigBundle
{
    public const string CurrentSchema = "powerx.config/1";
    public string Schema { get; init; } = "";
    public DateTimeOffset Exported { get; init; } = DateTimeOffset.Now;
    public string PowerXVersion { get; init; } = "";
    public string WindowsBuild { get; init; } = "";

    /// <summary>IDs of tweaks that were in the Applied state on the source machine.</summary>
    public List<string> AppliedTweaks { get; init; } = [];

    /// <summary>PackageFamilyName fragments of curated apps that were removed on the source machine.</summary>
    public List<string> RemovedApps { get; init; } = [];
}

public sealed record BundlePlanItem(string Id, string Label, string Detail, bool Actionable);

/// <summary>What importing a bundle would do on THIS machine, shown before anything is applied.</summary>
/// <remarks>
/// <see cref="TweaksToApply"/> holds only the ordinary tweaks. Tweaks that lower a Windows
/// security protection or are hard to undo (disable UAC, Defender, the firewall, SmartScreen...)
/// are listed separately in <see cref="RiskyTweaks"/> and are applied only when the caller opts
/// in explicitly: a setup file can come from anyone, and one click on "Apply" must not be enough
/// to switch those off.
/// </remarks>
public sealed record BundlePlan(
    IReadOnlyList<BundlePlanItem> TweaksToApply,
    IReadOnlyList<BundlePlanItem> TweaksAlreadyApplied,
    IReadOnlyList<BundlePlanItem> AppsToRemove,
    IReadOnlyList<BundlePlanItem> AppsNotPresent,
    IReadOnlyList<string> Warnings)
{
    /// <summary>SecurityTradeoff and Destructive tweaks the bundle would apply, kept out of
    /// <see cref="TweaksToApply"/> until the user opts in.</summary>
    public IReadOnlyList<BundlePlanItem> RiskyTweaks { get; init; } = [];

    public bool AnyAction => TweaksToApply.Count > 0 || RiskyTweaks.Count > 0 || AppsToRemove.Count > 0;
}

[SupportedOSPlatform("windows")]
public static class ConfigBundleService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ---------------------------------------------------------------- export

    public static ConfigBundle Export()
    {
        var engine = new TweakEngine(TweakCatalog.Default);
        var applied = engine.GetAllStatus()
            .Where(s => s.State == TweakState.Applied)
            .Select(s => s.Definition.Id)
            .OrderBy(x => x)
            .ToList();

        string build = "";
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            build = k?.GetValue("CurrentBuildNumber")?.ToString() ?? "";
        }
        catch { }

        return new ConfigBundle
        {
            Schema = ConfigBundle.CurrentSchema,
            PowerXVersion = typeof(ConfigBundleService).Assembly.GetName().Version?.ToString(3) ?? "",
            WindowsBuild = build,
            AppliedTweaks = applied,
        };
    }

    public static void ExportWithRemovedApps(ConfigBundle bundle, IEnumerable<string> removedFamilyFragments)
        => bundle.RemovedApps.AddRange(removedFamilyFragments.Distinct());

    public static string ToJson(ConfigBundle bundle) => JsonSerializer.Serialize(bundle, Json);

    public static ConfigBundle? FromJson(string json)
    {
        try
        {
            var b = JsonSerializer.Deserialize<ConfigBundle>(json, Json);
            if (b?.Schema?.StartsWith("powerx.config/", StringComparison.Ordinal) != true) return null;
            // A setup file can come from anyone. "AppliedTweaks": null or a null entry in a list
            // deserialises as such and made Plan throw (a null dictionary key) instead of
            // skipping it, so keep only real, non-empty IDs, each once (a repeated one was planned,
            // applied and recorded in the history twice).
            return b with
            {
                AppliedTweaks = Clean(b.AppliedTweaks),
                RemovedApps = Clean(b.RemovedApps),
                PowerXVersion = b.PowerXVersion ?? "",
                WindowsBuild = b.WindowsBuild ?? "",
            };
        }
        catch (Exception) { return null; }

        static List<string> Clean(List<string>? ids) =>
            ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList() ?? [];
    }

    /// <summary>A reason the bundle comes from a newer PowerX than this one, or null.</summary>
    internal static string? NewerThanThisBuild(ConfigBundle bundle, Version? current = null)
    {
        current ??= typeof(ConfigBundleService).Assembly.GetName().Version;
        if (!string.Equals(bundle.Schema, ConfigBundle.CurrentSchema, StringComparison.Ordinal))
            return $"This setup file uses format \"{bundle.Schema}\", newer than this PowerX understands ({ConfigBundle.CurrentSchema}).";
        if (current is not null && Version.TryParse(bundle.PowerXVersion, out var from) &&
            new Version(from.Major, from.Minor, Math.Max(0, from.Build)) > new Version(current.Major, current.Minor, Math.Max(0, current.Build)))
            return $"This setup file was written by PowerX {bundle.PowerXVersion}, newer than this one ({current.ToString(3)}).";
        return null;
    }

    // ---------------------------------------------------------------- plan

    /// <summary>Work out what applying <paramref name="bundle"/> would change on this machine.</summary>
    public static BundlePlan Plan(ConfigBundle bundle, IReadOnlyList<InstalledAppLite> installedApps)
    {
        var engine = new TweakEngine(TweakCatalog.Default);
        // Only probe settings requested by the file. An apps-only plan needs no Windows context.
        TweakContext? context = null;
        return Plan(bundle, installedApps, id => engine.Find(id) is null
            ? null : engine.GetStatus(id, context ??= TweakContext.Detect()));
    }

    internal static BundlePlan Plan(ConfigBundle bundle, IReadOnlyList<InstalledAppLite> installedApps,
        Func<string, TweakStatus?> detect)
    {
        var toApply = new List<BundlePlanItem>();
        var risky = new List<BundlePlanItem>();
        var already = new List<BundlePlanItem>();
        var warnings = new List<string>();

        // A file from a newer PowerX still opens, but anything this build does not understand is
        // dropped by the JSON reader. Say so, so the plan never looks more complete than it is.
        if (NewerThanThisBuild(bundle) is { } why)
            warnings.Add(why + " Anything this version does not understand was left out of the plan.");

        foreach (var id in bundle.AppliedTweaks.Distinct(StringComparer.Ordinal))
        {
            if (detect(id) is not { } s)
            {
                warnings.Add($"Tweak \"{id}\" is not in this build of PowerX and was skipped.");
                continue;
            }
            var item = new BundlePlanItem(id, s.Definition.Name, s.Definition.WhatItDoes, true);
            if (s.State == TweakState.Applied) already.Add(item with { Actionable = false });
            else if (s.State == TweakState.Unknown)
                warnings.Add($"PowerX could not read the current setting for \"{s.Definition.Name}\" and skipped it.");
            else if (s.State == TweakState.NotApplicable)
                warnings.Add($"\"{s.Definition.Name}\" does not apply to this Windows build and was skipped.");
            else if (NeedsOptIn(s.Definition.Risk))
            {
                // A setup file can come from anyone. Tweaks that weaken a protection or are hard
                // to undo go in their own list, applied only on an explicit opt-in, and the
                // warning spells out what each one costs.
                risky.Add(item);
                warnings.Add(s.Definition.Risk is TweakRisk.SecurityTradeoff
                    ? $"\"{s.Definition.Name}\" lowers a Windows security protection. {s.Definition.Downside}"
                    : $"\"{s.Definition.Name}\" is hard to undo. {s.Definition.Downside}");
            }
            else toApply.Add(item);
        }

        // Only removable curated debloat entries are honoured: an empty or arbitrary fragment would
        // otherwise match (and offer to remove) whatever installed package happens to contain it,
        // and a KeepSystem entry is never something PowerX suggests removing.
        var curated = new HashSet<string>(
            DebloatCatalog.Entries.Where(e => e.Class != RemovalClass.KeepSystem).Select(e => e.FamilyNameContains),
            StringComparer.OrdinalIgnoreCase);
        var toRemove = new List<BundlePlanItem>();
        var notPresent = new List<BundlePlanItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var frag in bundle.RemovedApps.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(frag)) continue;
            if (!curated.Contains(frag))
            {
                warnings.Add($"App \"{frag}\" is not a removable entry in PowerX's debloat list and was skipped.");
                continue;
            }
            bool present = false;
            foreach (var app in installedApps)
            {
                if (!app.PackageFamilyName.Contains(frag, StringComparison.OrdinalIgnoreCase)) continue;
                present = true;
                if (!seen.Add(app.PackageFamilyName)) continue;
                if (app.NonRemovable || DebloatCatalog.Match(app.PackageFamilyName)?.Class == RemovalClass.KeepSystem)
                {
                    warnings.Add($"PowerX cannot remove {app.DisplayName} and skipped it.");
                    continue;
                }
                toRemove.Add(new BundlePlanItem(app.PackageFamilyName, app.DisplayName,
                    "Review on the Debloat page. Importing a setup does not remove apps.", true));
            }
            if (!present)
                notPresent.Add(new BundlePlanItem(frag, frag, "Not installed on this PC.", false));
        }

        return new BundlePlan(toApply, already, toRemove, notPresent, warnings) { RiskyTweaks = risky };
    }

    /// <summary>Risk levels an imported setup may not apply without a separate, explicit yes.</summary>
    internal static bool NeedsOptIn(TweakRisk risk) => risk is TweakRisk.SecurityTradeoff or TweakRisk.Destructive;

    /// <summary>The tweak IDs an import applies: the ordinary ones, plus the risky ones only when
    /// <paramref name="includeRiskyTweaks"/> is set.</summary>
    internal static IReadOnlyList<string> IdsToApply(BundlePlan plan, bool includeRiskyTweaks) =>
        (includeRiskyTweaks ? plan.TweaksToApply.Concat(plan.RiskyTweaks) : plan.TweaksToApply)
            .Select(t => t.Id).ToList();

    /// <summary>Apply the tweak half of a plan. App removal is done by the caller through the
    /// existing debloat flow so its own confirmation and undo apply. <see cref="BundlePlan.RiskyTweaks"/>
    /// are left alone unless <paramref name="includeRiskyTweaks"/> is true, which callers set only
    /// after the user has seen those tweaks by name and agreed to them separately.</summary>
    public static TransactionResult ApplyTweaks(BundlePlan plan, bool includeRiskyTweaks = false)
    {
        var engine = new TweakEngine(TweakCatalog.Default);
        return engine.ApplyMany(IdsToApply(plan, includeRiskyTweaks), ChangeAction.Apply);
    }
}

/// <summary>Minimal installed-app shape the planner needs, so Core's Transactions layer does not
/// take a dependency on the Appx runtime.</summary>
public sealed record InstalledAppLite(string DisplayName, string PackageFamilyName, bool NonRemovable = false);
