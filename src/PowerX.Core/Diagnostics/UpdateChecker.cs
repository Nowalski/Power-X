using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace PowerX.Core.Diagnostics;

public sealed record ReleaseManifest
{
    [JsonPropertyName("version")] public string Version { get; init; } = "";
    [JsonPropertyName("published")] public string Published { get; init; } = "";
    [JsonPropertyName("notes")] public string Notes { get; init; } = "";
    [JsonPropertyName("url")] public string Url { get; init; } = "";
    [JsonPropertyName("minimumWindowsBuild")] public int MinimumWindowsBuild { get; init; }

    // Optional: an MSI on the project's own GitHub Releases. Absent until there is one. The MSI
    // is not Authenticode-signed. What vouches for it is this manifest: version.json on the
    // repo's main branch, fetched over HTTPS from raw.githubusercontent.com, pins the file's
    // SHA-256 and size, and the installer is refused unless both match. Anyone who can push to
    // main (or compromise the GitHub account) can therefore ship an update; nothing else can.
    [JsonPropertyName("installerUrl")] public string InstallerUrl { get; init; } = "";
    [JsonPropertyName("installerSha256")] public string InstallerSha256 { get; init; } = "";
    [JsonPropertyName("installerBytes")] public long InstallerBytes { get; init; }
}

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    Version? Current,
    Version? Latest,
    string? Notes,
    string? DownloadUrl,
    string? Error,
    string? InstallerUrl = null,
    string? InstallerSha256 = null,
    long InstallerBytes = 0)
{
    public static UpdateCheckResult Failed(string message) => new(false, null, null, null, null, message);

    /// <summary>A hash-pinned MSI on github.com/Nowalski/Power-X/releases is available for this update.
    /// The SHA-256 is what actually protects the download; the URL checks keep the manifest honest
    /// about where it points.</summary>
    public bool HasVerifiedInstaller =>
        !string.IsNullOrWhiteSpace(InstallerUrl) &&
        InstallerSha256 is { Length: 64 } &&
        InstallerBytes > 0 &&
        IsHex(InstallerSha256) &&
        // Only this project's own release assets, not any file anywhere on github.com.
        UpdateChecker.IsProjectGitHubUrl(InstallerUrl, ReleaseDownloadPath, out var u) &&
        u.AbsolutePath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);

    /// <summary>Path prefix of the project's GitHub release assets.</summary>
    public const string ReleaseDownloadPath = "/Nowalski/Power-X/releases/download/";

    private static bool IsHex(string s)
    {
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }
}

/// <summary>
/// Checks a small <c>version.json</c> published in the public repo and compares it to the
/// running build. Only surfaces the result — the decision to download or install is the user's.
/// One network request, only when asked.
/// </summary>
public static class UpdateChecker
{
    public const string ManifestUrl = "https://raw.githubusercontent.com/Nowalski/Power-X/main/version.json";

    /// <summary>The project's releases page: where "open" goes when the manifest's link is not trusted.</summary>
    public const string ReleasesUrl = "https://github.com/Nowalski/Power-X/releases";

    /// <summary>Path prefix of every page that belongs to the project on github.com.</summary>
    public const string ProjectPath = "/Nowalski/Power-X/";

    /// <summary>
    /// True when <paramref name="url"/> is https://github.com on the default port, with no user
    /// info, and a path under <paramref name="pathPrefix"/>. The manifest is fetched over HTTPS,
    /// but whatever it names is opened or downloaded by an elevated program, so its links are
    /// held to the project's own pages rather than trusted as given.
    /// </summary>
    public static bool IsProjectGitHubUrl(string? url, string pathPrefix, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var u) ||
            u.Scheme != Uri.UriSchemeHttps ||
            !u.IsDefaultPort ||
            !string.IsNullOrEmpty(u.UserInfo) ||
            !u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            // AbsolutePath has "." and ".." segments already resolved, so they cannot climb out.
            !(u.AbsolutePath + "/").StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        uri = u;
        return true;
    }

    /// <summary>The manifest's release page when it is one of the project's own pages on
    /// github.com, otherwise the fixed releases page.</summary>
    public static string SafeReleasePage(string? url) =>
        IsProjectGitHubUrl(url, ProjectPath, out var u) ? u.AbsoluteUri : ReleasesUrl;

    public static async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PowerX-UpdateCheck");

            var manifest = await http.GetFromJsonAsync<ReleaseManifest>(ManifestUrl, ct);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version))
                return UpdateCheckResult.Failed("The version manifest could not be read.");

            if (!Version.TryParse(manifest.Version, out var latest))
                return UpdateCheckResult.Failed($"Unrecognised version '{manifest.Version}'.");

            // Both sides on three components: a manifest "0.1.27.0" (or "0.2") must compare equal to
            // (or above) the running 0.1.27 by major.minor.patch alone, not by a stray revision.
            bool newer = Normalise(latest) > Normalise(currentVersion);
            return Build(manifest, currentVersion, latest, newer, Environment.OSVersion.Version.Build);
        }
        catch (OperationCanceledException)
        {
            return UpdateCheckResult.Failed("The update check timed out.");
        }
        catch (HttpRequestException ex)
        {
            return UpdateCheckResult.Failed($"Could not reach the update server: {ex.Message}");
        }
        catch (Exception ex)
        {
            return UpdateCheckResult.Failed(ex.Message);
        }
    }

    // AssemblyVersion is x.y.z.0 — compare on the first three components.
    private static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>
    /// Turn a parsed manifest into a result. If the release needs a newer Windows build than this
    /// PC has, the user is still told an update exists, but the installer fields are dropped (so
    /// <see cref="UpdateCheckResult.HasVerifiedInstaller"/> is false) and the reason is spelled out:
    /// an MSI that will not run on this OS should never be offered as a one-click install.
    /// </summary>
    internal static UpdateCheckResult Build(ReleaseManifest manifest, Version current, Version latest, bool newer, int thisBuild)
    {
        bool osTooOld = manifest.MinimumWindowsBuild > 0 && thisBuild < manifest.MinimumWindowsBuild;

        string? notes = string.IsNullOrWhiteSpace(manifest.Notes) ? null : manifest.Notes;
        if (osTooOld)
            notes = $"This release needs Windows build {manifest.MinimumWindowsBuild} or newer (this PC is on {thisBuild}). "
                  + "Update Windows first, then install it from the releases page."
                  + (notes is null ? "" : "\n\n" + notes);

        return new UpdateCheckResult(
            newer, current, latest,
            notes,
            string.IsNullOrWhiteSpace(manifest.Url) ? null : manifest.Url,
            null,
            InstallerUrl: osTooOld || string.IsNullOrWhiteSpace(manifest.InstallerUrl) ? null : manifest.InstallerUrl,
            InstallerSha256: osTooOld || string.IsNullOrWhiteSpace(manifest.InstallerSha256) ? null : manifest.InstallerSha256.Trim().ToLowerInvariant(),
            InstallerBytes: osTooOld ? 0 : manifest.InstallerBytes);
    }
}
