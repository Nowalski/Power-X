using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Behaviour of the allocation-saving shortcuts on the sampling hot paths.</summary>
public class PerfHotPathTests
{
    [Fact]
    public void ReuseName_returns_the_previous_string_when_the_characters_match()
    {
        string previous = new("chrome.exe".ToCharArray());
        string result = ProcessProvider.ReuseName(previous, "chrome.exe".AsSpan());
        result.Should().BeSameAs(previous);
    }

    [Fact]
    public void ReuseName_makes_a_new_string_when_the_name_changed_or_there_was_none()
    {
        ProcessProvider.ReuseName("chrome.exe", "msedge.exe".AsSpan()).Should().Be("msedge.exe");
        ProcessProvider.ReuseName("chrome.exe", "Chrome.exe".AsSpan()).Should().Be("Chrome.exe");
        ProcessProvider.ReuseName(null, "svchost.exe".AsSpan()).Should().Be("svchost.exe");
        ProcessProvider.ReuseName("a", ReadOnlySpan<char>.Empty).Should().Be("");
    }
}

public class GpuEngineTypeParsingTests
{
    [Theory]
    [InlineData("pid_1234_luid_0x00000000_0x0001E92C_phys_0_eng_0_engtype_3D", "3D")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_1_engtype_VideoDecode", "Video Decode")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_2_engtype_VideoEncode", "Video Encode")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_3_engtype_VideoProcessing", "Video Processing")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_4_engtype_Copy", "Copy")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_5_engtype_Compute", "Compute")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_6_engtype_Security", "Security")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_7_ENGTYPE_3D ", "3D")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_8_engtype_LegacyOverlay", "LegacyOverlay")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_9_engtype_copy", "copy")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_9_engtype_", "")]
    [InlineData("luid_0x0_0x1_phys_0", "Other")]
    public void Maps_engine_types_as_before(string instance, string expected) =>
        PowerX.Core.Telemetry.GpuMetricsProvider.ParseEngineType(instance).Should().Be(expected);

    [Fact]
    public void Known_types_do_not_allocate_a_new_string()
    {
        string a = PowerX.Core.Telemetry.GpuMetricsProvider.ParseEngineType("pid_1_engtype_3D");
        string b = PowerX.Core.Telemetry.GpuMetricsProvider.ParseEngineType("pid_2_engtype_3D");
        a.Should().BeSameAs(b);
    }
}
