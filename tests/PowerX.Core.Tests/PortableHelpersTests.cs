using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Small pure helpers that had no direct coverage. None of these touch Windows APIs.</summary>
public class PortableHelpersTests
{
    // ---------------------------------------------------------------- battery health

    [Theory]
    [InlineData(60000, 60000, 0, "good")]
    [InlineData(60000, 51000, 15, "good")]
    [InlineData(60000, 50000, 17, "fair")]
    [InlineData(60000, 42000, 30, "fair")]
    [InlineData(60000, 30000, 50, "worn")]
    [InlineData(60000, 20000, 67, "poor")]
    [InlineData(60000, 70000, 0, "good")]      // a fresh pack can report above design: clamp at 0
    [InlineData(60000, 0, 0, "unknown")]
    public void Battery_wear_and_health_bands(long design, long full, int wear, string health)
    {
        var b = new BatteryInfo { DesignCapacityMwh = design, FullChargeCapacityMwh = full };
        b.WearPercent.Should().Be(wear);
        b.Health.Should().Be(health);
    }

    [Fact]
    public void Battery_health_is_unknown_when_the_design_capacity_is_unknown()
    {
        // Some firmware leaves DesignCapacity empty in the battery report (ParseReport reads 0).
        // Without it the wear cannot be computed, so the verdict must not be "good".
        var b = new BatteryInfo { DesignCapacityMwh = 0, FullChargeCapacityMwh = 45000 };
        b.WearPercent.Should().Be(0);
        b.Health.Should().Be("unknown");
    }

    [Fact]
    public void Battery_report_takes_the_most_recent_runtime_estimate_and_survives_garbage()
    {
        const string xml = """
            <?xml version="1.0"?>
            <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
              <Batteries><Battery><DesignCapacity>x</DesignCapacity><FullChargeCapacity>40000</FullChargeCapacity></Battery></Batteries>
              <RuntimeEstimates>
                <RuntimeEstimate ActiveRuntime="PT5H0M0S" />
                <RuntimeEstimate ActiveRuntime="4:30:00" />
                <RuntimeEstimate ActiveRuntime="" />
              </RuntimeEstimates>
            </BatteryReport>
            """;
        var info = BatteryHealth.ParseReport(xml);
        info.DesignCapacityMwh.Should().Be(0, "a non-numeric value reads as unknown");
        info.FullChargeCapacityMwh.Should().Be(40000);
        info.FullChargeRuntime.Should().Be(new TimeSpan(4, 30, 0));

        var broken = BatteryHealth.ParseReport("<not xml");
        broken.Error.Should().NotBeNullOrEmpty();
        broken.HasBattery.Should().BeTrue();
    }

    // ---------------------------------------------------------------- environment variable kind

    [Theory]
    [InlineData(null, @"C:\Tools", RegistryValueKind.String)]
    [InlineData(null, @"%USERPROFILE%\bin", RegistryValueKind.ExpandString)]
    [InlineData(RegistryValueKind.String, @"%SystemRoot%\x", RegistryValueKind.ExpandString)]
    [InlineData(RegistryValueKind.ExpandString, @"C:\plain", RegistryValueKind.ExpandString)]   // keep existing type
    [InlineData(null, "100%", RegistryValueKind.String)]
    [InlineData(null, "%%", RegistryValueKind.String)]
    public void KindFor_uses_expand_string_only_for_variable_references(RegistryValueKind? existing, string value, RegistryValueKind expected)
        => EnvironmentVariables.KindFor(existing, value).Should().Be(expected);

    // ---------------------------------------------------------------- delayed-startup task path

    [Theory]
    [InlineData("OneDrive", @"\PowerX\Delayed - OneDrive")]
    [InlineData("  Spotify  ", @"\PowerX\Delayed - Spotify")]
    [InlineData(@"evil\..\name", @"\PowerX\Delayed - evil_.._name")]
    [InlineData("a:b*c?d\"e<f>g|h/i", @"\PowerX\Delayed - a_b_c_d_e_f_g_h_i")]
    [InlineData("My_App-2.0", @"\PowerX\Delayed - My_App-2.0")]
    public void Delayed_task_path_cannot_escape_the_PowerX_task_folder(string name, string expected)
    {
        var e = new StartupEntry { Name = name, Command = "x.exe", Source = StartupSource.RunUser, Enabled = true };
        string path = StartupDelay.TaskPathFor(e);
        path.Should().StartWith(expected + " [").And.EndWith("]");
        (@"\PowerX\" + StartupDelay.LegacyTaskNameFor(e)).Should().Be(expected);
        path[@"\PowerX\".Length..].Should().NotContain(@"\").And.NotContain("/");
    }

    // ---------------------------------------------------------------- hashing

    [Fact]
    public async Task Sha256FileAsync_returns_lowercase_hex_of_the_file_content()
    {
        string path = Path.Combine(Path.GetTempPath(), $"px-hash-{Guid.NewGuid():N}.txt");
        await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes("abc"));
        try
        {
            (await HashLookup.Sha256FileAsync(path))
                .Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Hash_lookup_summary_reflects_trust_and_lists_at_most_four_sources()
    {
        static HashResult P(string json) => HashLookup.Parse(JsonDocument.Parse(json).RootElement);

        var good = P("""{"hashlookup:trust":90,"source":["a","b","c","d","e"]}""");
        good.Found.Should().BeTrue();
        good.Trust.Should().Be(90);
        good.Summary.Should().StartWith("Known good file").And.Contain("a, b, c, d").And.NotContain(", e");

        var low = P("""{"hashlookup:trust":10,"source":"NSRL"}""");
        low.Summary.Should().Contain("low trust (10/100)");

        var mfgOnly = P("""{"nsrl:MfgName":"Contoso"}""");
        mfgOnly.Sources.Should().Equal("Contoso");
        mfgOnly.Trust.Should().BeNull();

        var dupMfg = P("""{"source":["Contoso"],"nsrl:MfgName":"Contoso"}""");
        dupMfg.Sources.Should().Equal("Contoso");
    }
}
