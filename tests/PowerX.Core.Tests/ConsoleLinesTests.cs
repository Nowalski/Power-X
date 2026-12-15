using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

public class ConsoleLinesTests
{
    [Theory]
    [InlineData("[===                        5.0%                           ]", 5.0)]
    [InlineData("[==========================100.0%==========================]", 100.0)]
    [InlineData("[=============             25,5%                          ]", 25.5)]   // German decimal comma
    [InlineData("Verification 45% complete.", 45)]
    [InlineData("Überprüfung 45 % abgeschlossen.", 45)]
    [InlineData("Progress: 3584 of 3584 done; Stage: 100%; Total:  41%; ETA:   0:00:07 ..", 41)]
    public void Reads_the_percentage_each_tool_prints(string line, double expected)
    {
        ConsoleLines.TryParseProgress(line, out var p).Should().BeTrue();
        p.Should().BeApproximately(expected, 0.001);
        ConsoleLines.IsProgressLine(line).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Beginning verification phase of system scan.")]
    [InlineData("The component store cleanup is recommended: 12% of the store is reclaimable, see Actual Size above")]
    [InlineData("Windows Resource Protection did not find any integrity violations.")]
    [InlineData("Disk usage: 87% (C:)")]
    public void Ignores_lines_that_are_not_progress(string? line)
    {
        ConsoleLines.TryParseProgress(line, out var p).Should().BeFalse();
        p.Should().Be(0);
    }

    [Fact]
    public void Clamps_to_100()
    {
        ConsoleLines.TryParseProgress("Verification 140% complete.", out var p).Should().BeTrue();
        p.Should().Be(100);
    }

    [Theory]
    [InlineData("══ Flush DNS cache ══", ConsoleLineKind.Header)]
    [InlineData("> ipconfig.exe /renew", ConsoleLineKind.Command)]
    [InlineData("✔ completed", ConsoleLineKind.Success)]
    [InlineData("✔ completed with warnings, see above", ConsoleLineKind.Warning)]
    [InlineData("✔ completed. Restart Windows to finish.", ConsoleLineKind.Warning)]
    [InlineData("✖ failed (exit code 740)", ConsoleLineKind.Error)]
    [InlineData("■ stopped", ConsoleLineKind.Muted)]
    [InlineData("cancelled", ConsoleLineKind.Muted)]
    [InlineData("Error: 740", ConsoleLineKind.Error)]
    [InlineData("Elevated permissions are required to run DISM.", ConsoleLineKind.Normal)]
    [InlineData("Could not stop wuauserv: Access is denied.", ConsoleLineKind.Error)]
    [InlineData("Windows Resource Protection found corrupt files and successfully repaired them.", ConsoleLineKind.Warning)]
    [InlineData("Windows Resource Protection did not find any integrity violations.", ConsoleLineKind.Success)]
    [InlineData("No component store corruption detected.", ConsoleLineKind.Success)]
    [InlineData("Successfully flushed the DNS Resolver Cache.", ConsoleLineKind.Normal)]
    [InlineData("[===                        5.0%                           ]", ConsoleLineKind.Muted)]
    public void Classifies_lines(string line, ConsoleLineKind kind) =>
        ConsoleLines.Classify(line).Should().Be(kind);

    /// <summary>driverquery lists services named "... Error Reporting"; a driver's name is not an error.</summary>
    [Fact]
    public void A_name_containing_error_is_not_an_error() =>
        ConsoleLines.Classify("WerKernel    Windows Error Reporting   Kernel        1/1/2024").Should().Be(ConsoleLineKind.Normal);

    [Fact]
    public void Every_repair_job_says_how_long_it_takes()
    {
        foreach (var job in CommandRunner.Jobs)
            job.Estimate.Should().NotBeNullOrWhiteSpace("'{0}' shows no duration on its row", job.Title);
    }
}
