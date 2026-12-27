using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.Management.Deployment;

namespace PowerX.Core.Debloat;

/// <summary>Removal for existing accounts can succeed even when Windows keeps the app
/// for future accounts. In that case Removed is true and Message explains the remaining work.</summary>
public sealed record AppRemovalResult(bool Removed, string? Message = null);

public sealed record InstalledApp
{
    public required string DisplayName { get; init; }
    public required string PackageFamilyName { get; init; }
    public required string PackageFullName { get; init; }
    public required string Publisher { get; init; }
    public required string Version { get; init; }
    public required bool IsFramework { get; init; }
    public required bool NonRemovable { get; init; }
    public bool ProtectionUnknown { get; init; }
    public DateTimeOffset? InstalledDate { get; init; }

    /// <summary>The catalog's take on this package, if we have curated it.</summary>
    public DebloatEntry? Catalog { get; init; }

    public bool CanRemove => !ProtectionUnknown && !NonRemovable && !IsFramework && Class != RemovalClass.KeepSystem;
    public string Category => Catalog?.Category ?? "Other installed";
    public RemovalClass Class => Catalog?.Class ?? RemovalClass.Advanced;
}

/// <summary>
/// Enumerates installed MSIX/Appx packages for the current user and maps them onto
/// <see cref="DebloatCatalog"/>. Removal is a structured, per-package operation with an
/// explicit confirmation upstream — never a bulk "remove all".
/// </summary>
public sealed class AppInventory
{
    private readonly ILogger _log;
    private readonly PackageManager _pm = new();

    public AppInventory(ILogger<AppInventory>? log = null) => _log = log ?? NullLogger<AppInventory>.Instance;

    public IReadOnlyList<InstalledApp> Enumerate(bool includeFrameworks = false)
    {
        var result = new List<InstalledApp>();
        foreach (var pkg in _pm.FindPackagesForUser(string.Empty))
        {
            bool? isFramework = SafeBool(() => pkg.IsFramework);
            if (isFramework == true && !includeFrameworks) continue;
            bool? isSystem = SafeBool(() => pkg.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System);

            string family = pkg.Id.FamilyName ?? "";
            var entry = DebloatCatalog.Match(family);

            result.Add(new InstalledApp
            {
                DisplayName = FriendlyName(pkg, entry, family),
                PackageFamilyName = family,
                PackageFullName = pkg.Id.FullName ?? "",
                Publisher = pkg.Id.Publisher ?? "",
                Version = FormatVersion(pkg),
                IsFramework = isFramework == true,
                NonRemovable = isSystem == true || entry?.Class == RemovalClass.KeepSystem,
                ProtectionUnknown = isFramework is null || isSystem is null,
                InstalledDate = SafeDate(() => pkg.InstalledDate),
                Catalog = entry,
            });
        }
        return result
            .GroupBy(a => a.PackageFamilyName)
            .Select(g => g.First())
            .OrderBy(a => a.Category)
            .ThenBy(a => a.DisplayName)
            .ToList();
    }

    /// <summary>Remove for existing accounts, then prevent installation for new accounts.</summary>
    public Task<AppRemovalResult> RemoveAsync(InstalledApp app)
    {
        if (!app.CanRemove || string.IsNullOrWhiteSpace(app.PackageFullName) || string.IsNullOrWhiteSpace(app.PackageFamilyName))
            return Task.FromResult(new AppRemovalResult(false, "This package cannot be removed."));

        return RemoveAsync(
            async () => Error(await _pm.RemovePackageAsync(app.PackageFullName, RemovalOptions.RemoveForAllUsers).AsTask()),
            async () => Error(await _pm.DeprovisionPackageForAllUsersAsync(app.PackageFamilyName).AsTask()), _log,
            () => _pm.FindProvisionedPackages().Any(p =>
                string.Equals(p.Id.FamilyName, app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)));

        static string? Error(DeploymentResult result) => result.ExtendedErrorCode is { } error
            ? FriendlyError(error.HResult, result.ErrorText) : null;
    }

    internal static async Task<AppRemovalResult> RemoveAsync(Func<Task<string?>> remove, Func<Task<string?>> deprovision, ILogger? log = null,
        Func<bool>? provisioned = null)
    {
        try
        {
            if (await remove() is { } error) return new(false, error);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Package removal failed");
            return new(false, FriendlyError(ex.HResult, ex.Message));
        }

        string? problem;
        try { problem = await deprovision(); }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Package deprovisioning failed");
            problem = ex.Message;
        }
        // Most apps from the Store were never set up for new accounts, and Windows can answer the
        // request to stop that with an error. There is nothing left to do for those.
        if (problem is not null && provisioned is not null)
        {
            try { if (!provisioned()) problem = null; }
            catch (Exception ex) { log?.LogWarning(ex, "Provisioned packages could not be read"); }
        }
        return new(true, problem is null ? null
            : $"Removed for existing accounts. Windows may still install this app for new accounts. {problem}");
    }

    private static string FriendlyError(int hresult, string fallback) => (uint)hresult == 0x80073CFA
        ? "Windows blocked removal. This package is marked as required by the operating system."
        : string.IsNullOrWhiteSpace(fallback) ? $"0x{hresult:X8}" : fallback;

    private static string FriendlyName(Windows.ApplicationModel.Package pkg, DebloatEntry? entry, string family)
    {
        if (entry is not null) return entry.DisplayName;
        string? dn = SafeStr(() => pkg.DisplayName);
        if (!string.IsNullOrWhiteSpace(dn) && dn != family) return dn!;
        string name = pkg.Id.Name ?? family;
        int dot = name.IndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..] : name;
    }

    private static string FormatVersion(Windows.ApplicationModel.Package pkg)
    {
        try { var v = pkg.Id.Version; return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}"; }
        catch { return ""; }
    }

    private static bool? SafeBool(Func<bool> f) { try { return f(); } catch { return null; } }
    private static string? SafeStr(Func<string> f) { try { return f(); } catch { return null; } }
    private static DateTimeOffset? SafeDate(Func<DateTimeOffset> f) { try { return f(); } catch { return null; } }
}
