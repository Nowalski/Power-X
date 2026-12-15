using System.Globalization;

namespace PowerX.Core.Appearance;

/// <summary>An opaque sRGB colour.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>
/// An accent colour and the six shades Windows derives from it (SystemAccentColorLight1..3 and
/// Dark1..3). WinUI's accent brushes are built from these: in dark theme the fills use Light2 and
/// accent text Light3, in light theme the fills use Dark1 and accent text Dark2.
/// </summary>
public readonly record struct AccentShades(Rgb Accent, Rgb Light1, Rgb Light2, Rgb Light3, Rgb Dark1, Rgb Dark2, Rgb Dark3);

/// <summary>Pure colour math for a custom accent. No Windows or WinUI types, so it is testable.</summary>
public static class AccentPalette
{
    // How far each shade moves the HSL lightness: lighter shades cover that fraction of the way to
    // white, darker shades take that fraction off. Fitted to the shades Windows itself publishes
    // for its default blue (#0078D4 -> #0091F8 #4CC2FF #99EBFF / #005FB8 #003E92 #001A68), which
    // keep full saturation and step lightness by exactly these amounts. Windows also turns the hue
    // a few degrees per shade for blue; that is not reproduced, since which way it turns for other
    // hues is not published and a wrong guess would muddy them. Mixing with white or black (the
    // previous approach) desaturated the light shades to pastel.
    private static readonly double[] LightSteps = [0.12, 0.40, 0.66];
    private static readonly double[] DarkSteps = [0.14, 0.31, 0.51];

    /// <summary>Parse "RRGGBB" or "#RRGGBB". Anything else (including "System") is false.</summary>
    public static bool TryParseHex(string? hex, out Rgb color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v))
            return false;
        color = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>The six Windows-style shades of <paramref name="accent"/>.</summary>
    public static AccentShades Derive(Rgb accent)
    {
        var (h, s, l) = ToHsl(accent);
        Rgb Light(int i) => FromHsl(h, s, l + (1 - l) * LightSteps[i]);
        Rgb Dark(int i) => FromHsl(h, s, l * (1 - DarkSteps[i]));
        return new AccentShades(accent, Light(0), Light(1), Light(2), Dark(0), Dark(1), Dark(2));
    }

    internal static (double H, double S, double L) ToHsl(Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d == 0) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0)
                 : max == g ? (b - r) / d + 2
                 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    internal static Rgb FromHsl(double h, double s, double l)
    {
        l = Math.Clamp(l, 0, 1);
        if (s == 0)
        {
            var v = ToByte(l);
            return new Rgb(v, v, v);
        }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        double hk = h / 360;
        return new Rgb(ToByte(Hue(p, q, hk + 1.0 / 3)), ToByte(Hue(p, q, hk)), ToByte(Hue(p, q, hk - 1.0 / 3)));

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
    }

    private static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
}
