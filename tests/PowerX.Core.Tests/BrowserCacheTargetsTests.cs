using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The browser-cache cleanup paths (Chromium profiles, Opera, Firefox): only cache
/// folders, never a profile folder itself. Pure path building; nothing is read or deleted.</summary>
public sealed class BrowserCacheTargetsTests
{
    private static string P(params string[] parts) => Path.Combine(parts);

    [Fact]
    public void Chromium_lists_default_and_numbered_profiles_only()
    {
        var paths = CleanupScanner.ChromiumCachePaths("UD", ["Profile 10", "System Profile", "Guest Profile", "Profile 2", "Crashpad", "Default", "Profile x", "Profile "]);
        paths.Should().Equal(
            P("UD", "Default", "Cache"), P("UD", "Default", "Code Cache"),
            P("UD", "Profile 2", "Cache"), P("UD", "Profile 2", "Code Cache"),
            P("UD", "Profile 10", "Cache"), P("UD", "Profile 10", "Code Cache"));
    }

    [Fact]
    public void Chromium_with_no_profiles_still_has_the_default_paths() =>
        CleanupScanner.ChromiumCachePaths("UD", []).Should().Equal(P("UD", "Default", "Cache"), P("UD", "Default", "Code Cache"));

    [Fact]
    public void Every_browser_path_ends_in_a_cache_folder()
    {
        var all = CleanupScanner.ChromiumCachePaths("UD", ["Profile 1"])
            .Concat(CleanupScanner.OperaCachePaths("Opera Stable"))
            .Concat(CleanupScanner.FirefoxCachePaths("Profiles", ["a1.default-release", "b2.dev"]));
        all.Should().OnlyContain(p => Path.GetFileName(p) == "Cache" || Path.GetFileName(p) == "Code Cache"
            || Path.GetFileName(p) == "cache2" || Path.GetFileName(p) == "startupCache");
    }

    [Fact]
    public void Firefox_lists_cache2_and_startup_cache_per_profile_and_ignores_odd_names()
    {
        CleanupScanner.FirefoxCachePaths("Profiles", ["z.default", "a.default-release", "..", ".", ""]).Should().Equal(
            P("Profiles", "a.default-release", "cache2"), P("Profiles", "a.default-release", "startupCache"),
            P("Profiles", "z.default", "cache2"), P("Profiles", "z.default", "startupCache"));
        CleanupScanner.FirefoxCachePaths("Profiles", []).Should().BeEmpty();
    }

    [Theory]
    [InlineData("firefox-cache")]
    [InlineData("brave-cache")]
    [InlineData("vivaldi-cache")]
    [InlineData("opera-cache")]
    [InlineData("opera-gx-cache")]
    public void New_browser_targets_are_grouped_with_the_browsers(string id)
    {
        CleanupInsights.GroupOf(id).Should().Be(CleanupGroup.Browsers);
        CleanupInsights.SafetyOf(id).Should().Be(CleanupSafety.Rebuilds);
    }
}
