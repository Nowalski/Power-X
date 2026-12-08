using System.Globalization;
using FluentAssertions;
using PowerX.Cli;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The CLI's table formatters (src/PowerX.Cli/Format.cs, compiled into this assembly). The CLI
/// runs with InvariantGlobalization, so these run under the invariant culture too.
/// </summary>
public sealed class CliFormatTests : IDisposable
{
    private readonly CultureInfo _saved = CultureInfo.CurrentCulture;

    public CliFormatTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    public void Dispose() => CultureInfo.CurrentCulture = _saved;

    [Theory]
    [InlineData(0UL, "0 B")]
    [InlineData(1UL, "1 B")]
    [InlineData(1023UL, "1023 B")]
    [InlineData(1024UL, "1 KB")]
    [InlineData(1536UL, "1.5 KB")]
    [InlineData(1048576UL, "1 MB")]
    [InlineData(5UL * 1024 * 1024 * 1024, "5 GB")]
    [InlineData(1099511627776UL, "1 TB")]
    [InlineData(1125899906842624UL, "1024 TB")]   // no unit past TB: stays in TB
    public void Bytes_picks_the_largest_unit_below_1024(ulong bytes, string expected)
        => Format.Bytes(bytes).Should().Be(expected);

    [Fact]
    public void Bytes_rounds_to_one_decimal()
        => Format.Bytes(1024UL + 1000).Should().Be("2 KB");   // 1.977 KB -> "2"

    [Theory]
    [InlineData(-5.0, "0 B")]
    [InlineData(0.4, "0 B")]
    [InlineData(2048.0, "2 KB")]
    public void Bytes_of_a_double_clamps_negatives_to_zero(double bytes, string expected)
        => Format.Bytes(bytes).Should().Be(expected);

    [Theory]
    [InlineData(0.0, "-")]
    [InlineData(0.99, "-")]
    [InlineData(1.0, "1 B/s")]
    [InlineData(1536.0, "1.5 KB/s")]
    public void Rate_shows_a_dash_for_idle(double bytesPerSec, string expected)
        => Format.Rate(bytesPerSec).Should().Be(expected);

    [Theory]
    [InlineData(0.0, "  0.0%")]
    [InlineData(5.25, "  5.3%")]
    [InlineData(100.0, "100.0%")]
    public void Percent_is_right_aligned_with_one_decimal(double p, string expected)
        => Format.Percent(p).Should().Be(expected);

    [Theory]
    [InlineData(0.0, "grey")]
    [InlineData(19.9, "grey")]
    [InlineData(20.0, "yellow")]
    [InlineData(50.0, "orange1")]
    [InlineData(80.0, "red")]
    [InlineData(100.0, "red")]
    public void Heat_always_prints_the_value_next_to_the_colour(double p, string colour)
        => Format.Heat(p).Should().Be($"[{colour}]{Format.Percent(p)}[/]");

    [Theory]
    [InlineData(0, 0, 0, 0, "0m 0s")]
    [InlineData(0, 0, 0, 59, "0m 59s")]
    [InlineData(0, 0, 1, 5, "1m 5s")]
    [InlineData(0, 1, 30, 0, "1h 30m")]
    [InlineData(0, 23, 59, 59, "23h 59m")]
    [InlineData(1, 2, 0, 0, "1d 2h")]
    [InlineData(40, 0, 0, 0, "40d 0h")]
    public void Duration_shows_the_two_largest_units(int d, int h, int m, int s, string expected)
        => Format.Duration(new TimeSpan(d, h, m, s)).Should().Be(expected);
}
