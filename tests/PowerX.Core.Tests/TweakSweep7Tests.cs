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
