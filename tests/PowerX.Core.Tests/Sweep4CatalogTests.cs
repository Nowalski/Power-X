using FluentAssertions;
using PowerX.Core.Debloat;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep4CatalogTests
{
    [Theory]
    [InlineData("MicrosoftCorporationII.MicrosoftFamily_8wekyb3d8bbwe", "Family")]
    [InlineData("Facebook.InstagramBeta_8xx8rvfyw5nnt", "Instagram")]
    [InlineData("MSTeams_8wekyb3d8bbwe", "Microsoft Teams (new)")]
    [InlineData("Microsoft.BingTranslator_8wekyb3d8bbwe", "Translator (Bing)")]
    [InlineData("AD2F1837.myHP_v10z8vjag6ke6", "myHP")]
    public void Real_package_family_names_match_their_entry(string family, string expected)
    {
        var entry = DebloatCatalog.Match(family);
        entry.Should().NotBeNull();
        entry!.DisplayName.Should().Be(expected);
    }

    [Fact]
    public void Pc_maker_apps_are_never_recommended_for_removal_when_they_carry_device_controls()
    {
        foreach (var key in new[] { "E046963F.LenovoCompanion", "AD2F1837.OMENCommandCenter", "9426MICRO-STARINTERNATION.MSICenter" })
            DebloatCatalog.Entries.Single(e => e.FamilyNameContains == key).Class.Should().Be(RemovalClass.Advanced);
    }

    [Theory]
    [InlineData(RestartScope.None, "")]
    [InlineData(RestartScope.SignOut, "sign-out")]
    [InlineData(RestartScope.Explorer, "Explorer restart")]
    [InlineData(RestartScope.Application | RestartScope.Reboot, "app restart, reboot")]
    public void Restart_scopes_read_as_words_not_enum_names(RestartScope scope, string label)
        => scope.Label().Should().Be(label);

    [Fact]
    public void Every_restart_scope_has_a_sentence()
    {
        foreach (var s in new[] { RestartScope.Application, RestartScope.Explorer, RestartScope.SignOut, RestartScope.Reboot })
            s.Sentence().Should().NotBeNullOrWhiteSpace().And.NotContain(s.ToString() + ".");
    }

    [Fact]
    public void Machine_wide_tweaks_say_they_need_administrator()
    {
        foreach (var t in TweakCatalog.Default)
        {
            var specs = t.Operation is RegistryTweakOperation ? GetSpecs(t) : [];
            if (specs.Any(s => s.Hive == RegistryHive2.LocalMachine))
                t.Privilege.Should().Be(PrivilegeLevel.Administrator, t.Id);
        }
    }

    [Fact]
    public void New_ai_and_edge_tweaks_are_opt_in()
    {
        TweakCatalog.Default.Where(t => t.Id.StartsWith("ai.") || t.Id.StartsWith("edge."))
            .Should().HaveCountGreaterThanOrEqualTo(6)
            .And.OnlyContain(t => !t.Recommended && t.Risk == TweakRisk.Low);
    }

    private static IReadOnlyList<RegistryValueSpec> GetSpecs(TweakDefinition t) =>
        (RegistryValueSpec[])typeof(RegistryTweakOperation)
            .GetField("_values", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(t.Operation)!;
}
