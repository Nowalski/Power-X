using FluentAssertions;
using PowerX.Core.Appearance;
using Xunit;

namespace PowerX.Core.Tests;

public class AccentPaletteTests
{
    [Theory]
    [InlineData("6A4CF5", 0x6A, 0x4C, 0xF5)]
    [InlineData("#2563eb", 0x25, 0x63, 0xEB)]
    [InlineData("  0D9488 ", 0x0D, 0x94, 0x88)]
    public void Parses_six_digit_hex(string hex, int r, int g, int b)
    {
        AccentPalette.TryParseHex(hex, out var c).Should().BeTrue();
        c.Should().Be(new Rgb((byte)r, (byte)g, (byte)b));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("System")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("GGGGGG")]
    [InlineData("#FFF")]
    public void Rejects_anything_that_is_not_a_colour(string? hex) =>
        AccentPalette.TryParseHex(hex, out _).Should().BeFalse();

    [Fact]
    public void Shades_of_the_Windows_default_blue_have_the_lightness_Windows_gives_them()
    {
        var s = AccentPalette.Derive(new Rgb(0x00, 0x78, 0xD4));
        // Windows' own SystemAccentColor* for #0078D4. Windows also turns the hue a little (towards
        // cyan for the light shades, towards indigo for the dark ones); the derivation keeps the
        // hue, so compare lightness, which is what makes text and fills readable.
        Lightness(s.Light1, 0x00, 0x91, 0xF8);
        Lightness(s.Light2, 0x4C, 0xC2, 0xFF);
        Lightness(s.Light3, 0x99, 0xEB, 0xFF);
        Lightness(s.Dark1, 0x00, 0x5F, 0xB8);
        Lightness(s.Dark2, 0x00, 0x3E, 0x92);
        Lightness(s.Dark3, 0x00, 0x1A, 0x68);
        s.Accent.Should().Be(new Rgb(0x00, 0x78, 0xD4));
        foreach (var x in new[] { s.Light1, s.Light2, s.Light3, s.Dark1, s.Dark2, s.Dark3 })
            AccentPalette.ToHsl(x).H.Should().BeApproximately(AccentPalette.ToHsl(s.Accent).H, 1.5);
    }

    [Theory]
    [InlineData("6A4CF5")]
    [InlineData("D97706")]
    [InlineData("475569")]
    [InlineData("16A34A")]
    [InlineData("000000")]
    [InlineData("FFFFFF")]
    public void Shades_get_steadily_lighter_and_darker(string hex)
    {
        AccentPalette.TryParseHex(hex, out var c).Should().BeTrue();
        var s = AccentPalette.Derive(c);
        double L(Rgb x) => AccentPalette.ToHsl(x).L;
        L(s.Light3).Should().BeGreaterThanOrEqualTo(L(s.Light2));
        L(s.Light2).Should().BeGreaterThanOrEqualTo(L(s.Light1));
        L(s.Light1).Should().BeGreaterThanOrEqualTo(L(s.Accent) - 0.003);
        L(s.Accent).Should().BeGreaterThanOrEqualTo(L(s.Dark1) - 0.003);
        L(s.Dark1).Should().BeGreaterThanOrEqualTo(L(s.Dark2));
        L(s.Dark2).Should().BeGreaterThanOrEqualTo(L(s.Dark3));
    }

    [Fact]
    public void Grey_stays_grey()
    {
        var s = AccentPalette.Derive(new Rgb(0x80, 0x80, 0x80));
        foreach (var x in new[] { s.Light1, s.Light2, s.Light3, s.Dark1, s.Dark2, s.Dark3 })
        {
            x.R.Should().Be(x.G);
            x.G.Should().Be(x.B);
        }
    }

    [Theory]
    [InlineData(0x6A, 0x4C, 0xF5)]
    [InlineData(0xE1, 0x1D, 0x48)]
    [InlineData(0x0D, 0x94, 0x88)]
    [InlineData(0x12, 0x34, 0x56)]
    public void Hsl_round_trips(int r, int g, int b)
    {
        var c = new Rgb((byte)r, (byte)g, (byte)b);
        var (h, s, l) = AccentPalette.ToHsl(c);
        AccentPalette.FromHsl(h, s, l).Should().Be(c);
    }

    private static void Lightness(Rgb actual, int r, int g, int b) =>
        AccentPalette.ToHsl(actual).L.Should().BeApproximately(
            AccentPalette.ToHsl(new Rgb((byte)r, (byte)g, (byte)b)).L, 0.01, $"lightness of {actual}");
}
