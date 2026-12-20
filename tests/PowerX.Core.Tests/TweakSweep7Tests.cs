using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class RegistryValueEqualsTests
{
    [Fact]
    public void A_string_zero_is_not_the_dword_zero()
    {
        RegistryTweakOperation.ValueEquals("0", RegistryValueKind.String, 0, RegistryValueKind.DWord).Should().BeFalse();
        RegistryTweakOperation.ValueEquals(0, RegistryValueKind.DWord, "0", RegistryValueKind.String).Should().BeFalse();
    }

    [Fact]
    public void Matching_dwords_and_strings_are_equal()
    {
        RegistryTweakOperation.ValueEquals(1, RegistryValueKind.DWord, 1, RegistryValueKind.DWord).Should().BeTrue();
        RegistryTweakOperation.ValueEquals(-1, RegistryValueKind.DWord, 0xFFFFFFFFu, RegistryValueKind.DWord).Should().BeTrue();
        RegistryTweakOperation.ValueEquals("Deny", RegistryValueKind.String, "deny", RegistryValueKind.String).Should().BeTrue();
        RegistryTweakOperation.ValueEquals("%X%", RegistryValueKind.ExpandString, "%X%", RegistryValueKind.String).Should().BeTrue();
    }

    [Fact]
    public void A_qword_is_not_a_dword()
    {
        RegistryTweakOperation.ValueEquals(1L, RegistryValueKind.QWord, 1, RegistryValueKind.DWord).Should().BeFalse();
    }

    [Fact]
    public void Binary_and_multi_string_compare_by_content()
    {
        RegistryTweakOperation.ValueEquals(new byte[] { 1, 2 }, RegistryValueKind.Binary, new byte[] { 1, 2 }, RegistryValueKind.Binary).Should().BeTrue();
        RegistryTweakOperation.ValueEquals(new byte[] { 1, 2 }, RegistryValueKind.Binary, new byte[] { 1, 3 }, RegistryValueKind.Binary).Should().BeFalse();
        RegistryTweakOperation.ValueEquals(new[] { "a", "b" }, RegistryValueKind.MultiString, new[] { "a", "b" }, RegistryValueKind.MultiString).Should().BeTrue();
        RegistryTweakOperation.ValueEquals(new[] { "a", "b" }, RegistryValueKind.MultiString, new[] { "a", "c" }, RegistryValueKind.MultiString).Should().BeFalse();
    }
}

public class TelemetryDefaultTests
{
    private static RegistryValueSpec MaxTelemetrySpec()
    {
        var def = TweakCatalog.Default.Single(t => t.Id == "privacy.reduce-telemetry");
        var specs = (RegistryValueSpec[])typeof(RegistryTweakOperation)
            .GetField("_values", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(def.Operation)!;
        return specs.Single(s => s.Name == "MaxTelemetryAllowed");
    }

    [Fact]
    public void Stock_max_telemetry_3_reads_as_default_not_custom()
    {
        var spec = MaxTelemetrySpec();
        RegistryTweakOperation.DefaultChoice(3, RegistryValueKind.DWord, exists: true, spec).Should().Be(1);
        RegistryTweakOperation.DefaultChoice(null, RegistryValueKind.Unknown, exists: false, spec)
            .Should().Be(RegistryTweakOperation.AbsentChoice);
        RegistryTweakOperation.DefaultChoice(1, RegistryValueKind.DWord, exists: true, spec).Should().BeNull("1 is the applied value");
        RegistryTweakOperation.DefaultChoice(2, RegistryValueKind.DWord, exists: true, spec).Should().BeNull("2 is a custom cap");
    }

    [Fact]
    public void Revert_puts_back_the_default_that_was_there()
    {
        var spec = MaxTelemetrySpec();
        RegistryTweakOperation.RevertValue(spec, 1).Should().Be(3);
        RegistryTweakOperation.RevertValue(spec, RegistryTweakOperation.AbsentChoice).Should().BeNull();
        // Nothing remembered (applied by an older build) or a tampered note: the spec's DefaultValue.
        RegistryTweakOperation.RevertValue(spec, null).Should().BeNull();
        RegistryTweakOperation.RevertValue(spec, 7).Should().BeNull();
    }

    [Fact]
    public void A_spec_without_other_defaults_reverts_to_its_default_value()
    {
        var spec = new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\X", "V", RegistryValueKind.DWord, 1, 0);
        RegistryTweakOperation.RevertValue(spec, null).Should().Be(0);
        RegistryTweakOperation.RevertValue(spec, 1).Should().Be(0);
    }
}
