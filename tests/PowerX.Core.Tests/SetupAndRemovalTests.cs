using FluentAssertions;
using PowerX.Core.Debloat;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class SetupAndRemovalTests
{
    [Fact]
    public void Import_reads_requested_tweaks_once_and_leaves_unreadable_settings_alone()
    {
        var tweak = TweakCatalog.Default.First(t => t.Risk == TweakRisk.Low);
        var reads = new List<string>();
        var plan = ConfigBundleService.Plan(new ConfigBundle
        {
            Schema = ConfigBundle.CurrentSchema, AppliedTweaks = [tweak.Id, tweak.Id],
        }, [], id =>
        {
            reads.Add(id);
            return new TweakStatus(tweak, TweakState.Unknown, "Access denied");
        });

        reads.Should().Equal(tweak.Id);
        plan.AnyAction.Should().BeFalse();
        plan.Warnings.Should().ContainSingle().Which.Should().Contain(tweak.Name).And.Contain("skipped");
    }

    [Fact]
    public void Import_lists_each_matching_family_once_and_excludes_protected_packages()
    {
        var plan = ConfigBundleService.Plan(new ConfigBundle
        {
            Schema = ConfigBundle.CurrentSchema,
            RemovedApps = ["Microsoft.BingNews", "microsoft.bingnews", "Microsoft.BingWeather"],
        }, [
            new("News", "Microsoft.BingNews_a"),
            new("News again", "MICROSOFT.BINGNEWS_A"),
            new("Other edition", "Microsoft.BingNews_b"),
            new("Protected edition", "Microsoft.BingNews_c", NonRemovable: true),
        ]);

        plan.AppsToRemove.Select(a => a.Id).Should().Equal("Microsoft.BingNews_a", "Microsoft.BingNews_b");
        plan.AppsNotPresent.Should().ContainSingle().Which.Id.Should().Be("Microsoft.BingWeather");
        plan.Warnings.Should().ContainSingle().Which.Should().Contain("Protected edition");
    }

    [Fact]
    public void A_catalog_entry_does_not_override_system_protection()
    {
        var app = new InstalledApp
        {
            DisplayName = "News", PackageFamilyName = "Microsoft.BingNews_a", PackageFullName = "test",
            Publisher = "example", Version = "1", NonRemovable = true, IsFramework = false,
            Catalog = DebloatCatalog.Match("Microsoft.BingNews_a"),
        };
        app.CanRemove.Should().BeFalse();
        (app with { NonRemovable = false }).CanRemove.Should().BeTrue();
        (app with { NonRemovable = false, IsFramework = true }).CanRemove.Should().BeFalse();
        (app with { NonRemovable = false, ProtectionUnknown = true }).CanRemove.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deprovision_failure_does_not_hide_a_successful_removal(bool throws)
    {
        var result = await AppInventory.RemoveAsync(() => Task.FromResult<string?>(null),
            () => throws ? throw new UnauthorizedAccessException("denied") : Task.FromResult<string?>("denied"));
        result.Removed.Should().BeTrue();
        result.Message.Should().Contain("new accounts").And.Contain("denied");
    }

    [Fact]
    public async Task Failed_removal_leaves_new_accounts_alone()
    {
        bool attempted = false;
        var result = await AppInventory.RemoveAsync(() => Task.FromResult<string?>("blocked"),
            () => { attempted = true; return Task.FromResult<string?>(null); });
        result.Removed.Should().BeFalse();
        result.Message.Should().Be("blocked");
        attempted.Should().BeFalse();
    }
}
