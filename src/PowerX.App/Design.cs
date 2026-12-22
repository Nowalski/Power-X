using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PowerX.App;

/// <summary>What a <see cref="Design.Chip"/> says about the thing it labels.</summary>
internal enum ChipTone { Neutral, Good, Caution, Bad, Info }

/// <summary>Shared visual helpers. Heat washes work on both light and dark (translucent over the row).</summary>
internal static class Design
{
    // hue per resource, alpha scales with intensity — see docs/DESIGN_SYSTEM.md §heat maps
    public static Brush CpuHeat(double pct) => Wash(CpuWashes, 0x4C, 0x8B, 0xF5, pct);   // cool blue
    public static Brush MemHeat(double pct) => Wash(MemWashes, 0xB0, 0x6A, 0xF0, pct);   // violet
    public static Brush DiskHeat(double pct) => Wash(DiskWashes, 0xE0, 0x9B, 0x3A, pct);  // amber
    public static Brush NetHeat(double pct) => Wash(NetWashes, 0x33, 0xB0, 0xA6, pct);   // teal

    private static readonly SolidColorBrush Transparent = new(Colors.Transparent);

    private static readonly Windows.UI.ViewManagement.UISettings UiSettings = new();

    /// <summary>
    /// Open or close an InfoBar that sits in a spaced StackPanel. A closed InfoBar is still a
    /// visible zero-height child, so the panel puts its spacing on both sides of it and the page
    /// shows a double gap where the bar would be. Collapsing it as well removes the gap; closing
    /// with its own X does the same through <see cref="CollapseOnClose"/>.
    /// </summary>
    public static void Show(Microsoft.UI.Xaml.Controls.InfoBar bar, bool open)
    {
        bar.IsOpen = open;
        bar.Visibility = open ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    }

    public static void CollapseOnClose(Microsoft.UI.Xaml.Controls.InfoBar bar) =>
        bar.Closed += (s, _) => s.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>
    /// The small label beside a name (a state, a kind, a count), the same on every page. The fill is
    /// the theme's own status background: the layer fill the pages used before is nearly the card's
    /// colour in the light theme, so labels there read as stray text with odd gaps around it.
    /// </summary>
    public static Microsoft.UI.Xaml.Controls.Border Chip(string text, ChipTone tone = ChipTone.Neutral)
    {
        var (background, foreground) = tone switch
        {
            ChipTone.Good => ("SystemFillColorSuccessBackgroundBrush", "SystemFillColorSuccessBrush"),
            ChipTone.Caution => ("SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush"),
            ChipTone.Bad => ("SystemFillColorCriticalBackgroundBrush", "SystemFillColorCriticalBrush"),
            ChipTone.Info => ("SystemFillColorAttentionBackgroundBrush", "SystemFillColorAttentionBrush"),
            _ => ("SystemFillColorNeutralBackgroundBrush", "TextFillColorSecondaryBrush"),
        };
        // The neutral fill is within a few percent of a light card's colour, so that tone gets a
        // hairline too (and as much less padding, so every chip has the same size).
        bool neutral = tone == ChipTone.Neutral;
        return new Microsoft.UI.Xaml.Controls.Border
        {
            Background = Services.AppResources.Brush(background),
            BorderBrush = neutral ? Services.AppResources.Brush("ControlStrokeColorDefaultBrush") : null,
            BorderThickness = new Microsoft.UI.Xaml.Thickness(neutral ? 1 : 0),
            CornerRadius = new Microsoft.UI.Xaml.CornerRadius(4),
            Padding = neutral ? new Microsoft.UI.Xaml.Thickness(6, 0, 6, 1) : new Microsoft.UI.Xaml.Thickness(7, 1, 7, 2),
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
            Child = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = text, FontSize = 11, Foreground = Services.AppResources.Brush(foreground),
            },
        };
    }

    /// <summary>Windows' Settings > Accessibility > Visual effects > Animation effects.</summary>
    public static bool AnimationsEnabled
    {
        get
        {
            try { return UiSettings.AnimationsEnabled; }
            catch (Exception) { return true; }
        }
    }

    // Load-level colours (blue, amber at 40, orange at 70, red at 90) shared by the gauges and
    // bars, so a value change swaps a reference instead of allocating a brush.
    private static readonly SolidColorBrush[] LoadBrushes =
    [
        new(Color.FromArgb(0xFF, 0x4C, 0x8B, 0xF5)),
        new(Color.FromArgb(0xFF, 0xD9, 0xC0, 0x40)),
        new(Color.FromArgb(0xFF, 0xE0, 0x8A, 0x3A)),
        new(Color.FromArgb(0xFF, 0xE0, 0x4F, 0x4F)),
    ];

    public static SolidColorBrush LoadBrush(double pct) => LoadBrushes[pct switch
    {
        >= 90 => 3,
        >= 70 => 2,
        >= 40 => 1,
        _ => 0,
    }];

    // The brushes are cached and shared, never made per call. The process list asks for three
    // brushes per process on every refresh; a new brush each time is a new object for x:Bind to
    // push into the row (the old value never compares equal) and garbage for the collector, while
    // the colour itself only has a few hundred possible values. Callers must not modify them.
    private static readonly SolidColorBrush?[] CpuWashes = new SolidColorBrush?[256];
    private static readonly SolidColorBrush?[] MemWashes = new SolidColorBrush?[256];
    private static readonly SolidColorBrush?[] DiskWashes = new SolidColorBrush?[256];
    private static readonly SolidColorBrush?[] NetWashes = new SolidColorBrush?[256];
    private static readonly Brush?[] Bars = new Brush?[BarSteps + 1];
    private const int BarSteps = 56;

    /// <summary>Cell wash behind a number — a visible pill that deepens with usage. pct is 0..100.</summary>
    private static SolidColorBrush Wash(SolidColorBrush?[] cache, byte r, byte g, byte b, double pct)
    {
        if (!(pct >= 3)) return Transparent;   // also catches NaN
        double t = Math.Clamp(pct / 100.0, 0, 1);
        byte a = (byte)(0x22 + Math.Pow(t, 0.5) * 0xBE);   // ~34 at 3%, ~210 at 100%
        return cache[a] ??= new SolidColorBrush(Color.FromArgb(a, r, g, b));
    }

    /// <summary>
    /// Left accent bar for a process row — off below ~4%, then blue → amber → red as the process's
    /// resource weight climbs, so the hogs are obvious while scrolling. <paramref name="weight"/> is
    /// roughly a percentage (max of CPU% and a scaled memory share).
    /// </summary>
    public static Brush CpuBar(double weight)
    {
        if (!(weight >= 4)) return Transparent;
        // One step per percent between 4 and 60: finer than the eye can tell apart on a 3 px bar,
        // and it keeps the number of distinct brushes small enough to cache.
        int step = (int)Math.Round(Math.Clamp((weight - 4) / 56.0, 0, 1) * BarSteps);
        if (Bars[step] is { } cached) return cached;
        double t = (double)step / BarSteps;   // 4 → 0, 60 → 1
        Color c = t < 0.5
            ? Lerp(Rgb(0x4C, 0x8B, 0xF5), Rgb(0xE0, 0x9B, 0x3A), t * 2)
            : Lerp(Rgb(0xE0, 0x9B, 0x3A), Rgb(0xE0, 0x4F, 0x4F), (t - 0.5) * 2);
        return Bars[step] = new SolidColorBrush(c);
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(0xFF, r, g, b);

    private static Color Lerp(Color a, Color b, double t) => Color.FromArgb(0xFF,
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));

    /// <summary>
    /// A tweak's risk colour, from the theme's status colours. The fixed green, amber and orange
    /// used before had 2.6 to 3.3:1 against a light card, too little for 11 px text. Moderate and
    /// Advanced share the caution colour: the label beside it says which.
    /// </summary>
    public static Brush RiskBrush(PowerX.Core.Tweaks.TweakRisk risk) => Services.AppResources.Brush(risk switch
    {
        PowerX.Core.Tweaks.TweakRisk.Low => "SystemFillColorSuccessBrush",
        PowerX.Core.Tweaks.TweakRisk.Moderate or PowerX.Core.Tweaks.TweakRisk.Advanced => "SystemFillColorCautionBrush",
        _ => "SystemFillColorCriticalBrush",
    });
}
