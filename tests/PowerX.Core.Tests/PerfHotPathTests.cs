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

public class NetworkInterfaceInfoCacheTests
{
    [Fact]
    public void Consecutive_samples_report_the_same_interface_details()
    {
        var provider = new PowerX.Core.Telemetry.NetworkMetricsProvider();
        var first = provider.Sample();
        var second = provider.Sample();
        if (first.Value is not { } a || second.Value is not { } b) return; // no network stack here
        var byName = a.Interfaces.ToDictionary(i => i.Name);
        foreach (var nic in b.Interfaces)
        {
            if (!byName.TryGetValue(nic.Name, out var before)) continue;
            nic.Description.Should().Be(before.Description);
            nic.Type.Should().Be(before.Type);
            nic.MacAddress.Should().Be(before.MacAddress);
            nic.IpAddresses.Should().Equal(before.IpAddresses);
            nic.Gateways.Should().Equal(before.Gateways);
            nic.DnsServers.Should().Equal(before.DnsServers);
        }
    }
}

public class MetricRingTailTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(9)]
    public void ToArray_with_a_count_equals_the_tail_of_the_full_array(int added)
    {
        var ring = new PowerX.Core.Telemetry.MetricRing(5);
        for (int i = 1; i <= added; i++) ring.Add(i);
        var all = ring.ToArray();
        foreach (int take in new[] { 0, 1, 2, 5, 60 })
        {
            var expected = all.Length <= take ? all : all[^take..];
            ring.ToArray(take).Should().Equal(expected);
        }
        ring.ToArray(-1).Should().BeEmpty();
    }
}
