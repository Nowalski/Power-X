using FluentAssertions;
using PowerX.Cli;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The CLI's argument parser (src/PowerX.Cli/CliArgs.cs, compiled into this assembly). Each
/// case here used to be silently ignored or silently defaulted by the commands.
/// </summary>
public sealed class CliArgsTests
{
    private static CliArgs P(string line, string[]? flags = null, string[]? options = null, int max = 0) =>
        CliArgs.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries), flags, options, max);

    [Fact]
    public void Exit_codes_are_distinct_and_success_is_zero()
    {
        int[] codes = [ExitCodes.Ok, ExitCodes.Failed, ExitCodes.Usage, ExitCodes.Cancelled];
        codes.Should().OnlyHaveUniqueItems();
        ExitCodes.Ok.Should().Be(0);
        ExitCodes.Usage.Should().Be(2);
        ExitCodes.Cancelled.Should().Be(130);
    }

    [Fact]
    public void Empty_arguments_parse_cleanly()
    {
        var a = CliArgs.Parse([]);
        a.Ok.Should().BeTrue();
        a.Positionals.Should().BeEmpty();
    }

    [Fact]
    public void An_unknown_option_is_an_error_not_ignored()
    {
        var a = P("--tree --bogus", flags: ["--tree"]);
        a.Ok.Should().BeFalse();
        a.Error.Should().Contain("--bogus");
    }

    [Fact]
    public void A_single_dash_option_is_checked_too()
    {
        P("-x", flags: ["--tree"]).Error.Should().Contain("-x");
    }

    [Theory]
    [InlineData("--top")]              // at the end
    [InlineData("--top --tree")]       // followed by another option
    [InlineData("--top=")]             // empty inline value
    public void An_option_without_its_value_is_an_error(string line)
    {
        var a = P(line, flags: ["--tree"], options: ["--top"]);
        a.Ok.Should().BeFalse();
        a.Error.Should().Be("--top needs a value");
    }

    [Fact]
    public void Option_names_are_case_insensitive()
    {
        var a = P("--SORT mem --Tree", flags: ["--tree"], options: ["--sort"]);
        a.Ok.Should().BeTrue();
        a.Has("--tree").Should().BeTrue();
        a.Value("--sort").Should().Be("mem");
    }

    [Fact]
    public void Name_equals_value_works()
    {
        var a = P("--top=5", options: ["--top"]);
        a.Int("--top", 20, 1, 100).Should().Be(5);
        a.Ok.Should().BeTrue();
    }

    [Fact]
    public void A_switch_given_a_value_is_an_error()
    {
        P("--files=1", flags: ["--files"]).Error.Should().Be("--files does not take a value");
    }

    [Fact]
    public void Extra_positionals_are_rejected()
    {
        P("show a b", max: 2).Error.Should().Contain("'b'");
        P("stray").Error.Should().Contain("'stray'");
        P("one", max: 1).Ok.Should().BeTrue();
    }

    [Fact]
    public void Double_dash_ends_options_so_a_path_can_start_with_a_dash()
    {
        var a = P("--files -- -weird", flags: ["--files"], max: 1);
        a.Ok.Should().BeTrue();
        a.Positionals.Should().Equal("-weird");
    }

    [Fact]
    public void A_negative_number_is_a_value_and_range_checked()
    {
        var a = P("--top -5", options: ["--top"]);
        a.Ok.Should().BeTrue("a negative number is a value, not an option");
        a.Int("--top", 20, 1, 100).Should().Be(20);
        a.Error.Should().Contain("between 1 and 100");
    }

    [Theory]
    [InlineData("--top abc", "whole number")]
    [InlineData("--top 8GB", "whole number")]
    [InlineData("--top 0", "between 1 and 100")]
    [InlineData("--top 101", "between 1 and 100")]
    public void Bad_numbers_are_errors_not_silent_defaults(string line, string expected)
    {
        var a = P(line, options: ["--top"]);
        a.Int("--top", 20, 1, 100);
        a.Error.Should().Contain(expected);
    }

    [Fact]
    public void A_missing_number_gives_the_default()
    {
        var a = P("", options: ["--top"]);
        a.Int("--top", 20, 1, 100).Should().Be(20);
        a.Ok.Should().BeTrue();
    }

    [Fact]
    public void Choice_is_case_insensitive_and_rejects_unknown_words()
    {
        P("--sort MEM", options: ["--sort"]).Choice("--sort", "cpu", "cpu", "mem").Should().Be("mem");

        var bad = P("--sort ram", options: ["--sort"]);
        bad.Choice("--sort", "cpu", "cpu", "mem").Should().Be("cpu");
        bad.Error.Should().Contain("cpu, mem");
    }

    [Fact]
    public void Conflicting_switches_are_an_error()
    {
        var a = P("--24h --30d", flags: ["--24h", "--30d"]);
        a.OneOf("--24h", "--30d");
        a.Error.Should().Contain("cannot be used together");

        var ok = P("--24h", flags: ["--24h", "--30d"]);
        ok.OneOf("--24h", "--30d");
        ok.Ok.Should().BeTrue();
    }

    [Theory]
    [InlineData("7", 7)]
    [InlineData("7d", 7)]
    [InlineData("2w", 14)]
    [InlineData("2W", 14)]
    [InlineData("48h", 2)]
    [InlineData("12h", 1)]    // part of a day rounds up to one day, as before
    [InlineData("25h", 2)]
    public void Days_reads_days_weeks_and_hours(string raw, int expected)
    {
        var a = P("--since " + raw, options: ["--since"]);
        a.Days("--since", 30, 3650).Should().Be(expected);
        a.Ok.Should().BeTrue();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("7x")]
    [InlineData("d")]
    [InlineData("0")]
    [InlineData("0h")]
    [InlineData("9999999w")]   // too long to be a number we accept, never an overflow
    [InlineData("600w")]       // beyond the cap
    public void Days_rejects_what_it_cannot_read(string raw)
    {
        var a = P("--since " + raw, options: ["--since"]);
        a.Days("--since", 30, 3650).Should().Be(30);
        a.Ok.Should().BeFalse();
    }

    [Fact]
    public void The_first_error_wins()
    {
        var a = P("--bogus --other", flags: []);
        a.Error.Should().Contain("--bogus");
    }
}
