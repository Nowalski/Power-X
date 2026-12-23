using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PowerX.App;

/// <summary>What a <see cref="Design.Chip"/> says about the thing it labels.</summary>
internal enum ChipTone { Neutral, Good, Caution, Bad, Info }

/// <summary>A resource with a colour of its own (see <see cref="Design.ResourceColor"/>).</summary>
public enum ResourceKind { Cpu, Memory, Disk, Gpu, Network }

/// <summary>Shared visual helpers. Heat washes work on both light and dark (translucent over the row).</summary>
internal static class Design
{
    // One hue per resource, and an alpha that rises with the load: see docs/DESIGN_SYSTEM.md, heat
    // map. CPU is doubled because a single process at half the machine is already a lot.
    public static Brush CpuHeat(double pct) => Wash(ResourceKind.Cpu, pct * 2);
    public static Brush MemHeat(double pct) => Wash(ResourceKind.Memory, pct);
    public static Brush DiskHeat(double pct) => Wash(ResourceKind.Disk, pct);
    public static Brush GpuHeat(double pct) => Wash(ResourceKind.Gpu, pct * 2);

    /// <summary>
    /// The colour a resource has everywhere: its chart, its gauge, its column and its tile. Light
    /// has its own set, because a line that reads well on a dark card was only 2.3 to 2.6:1 on a
    /// light one. These are at least 4.3:1 on the card in both themes.
    /// </summary>
    public static Color ResourceColor(ResourceKind kind) => kind switch
    {
        ResourceKind.Cpu => Pick(0x36C9E0, 0x0E7C91),
        ResourceKind.Memory => Pick(0xB07CF5, 0x8A45D6),
        ResourceKind.Disk => Pick(0xE8A33D, 0xA86400),
        ResourceKind.Gpu => Pick(0x4CC463, 0x1F8A3B),
        _ => Pick(0xF07CA8, 0xC23A72),
    };

    /// <summary><see cref="ResourceColor"/> as a shared brush that follows the theme. Do not modify it.</summary>
    public static SolidColorBrush ResourceBrush(ResourceKind kind) => ResourceBrushes[(int)kind];

    private static readonly SolidColorBrush[] ResourceBrushes =
        [.. Enum.GetValues<ResourceKind>().Select(k => new SolidColorBrush(ResourceColor(k)))];

    /// <summary>
    /// The status colours of the dark theme, where Windows' own are a pure yellow on a brown so close
    /// to the card's grey that a label read as stray coloured text. The light theme's are fine and
    /// stay. Null for every other key.
    /// </summary>
    public static Color? DarkStatusColor(string key) => key switch
    {
        "SystemFillColorCautionBrush" => Argb(0xFFF2B661),
        "SystemFillColorCautionBackgroundBrush" => Argb(0x30E8A33D),
        "SystemFillColorSuccessBrush" => Argb(0xFF7FD68D),
        "SystemFillColorSuccessBackgroundBrush" => Argb(0x2C4CC463),
        "SystemFillColorCriticalBrush" => Argb(0xFFFF9C99),
        "SystemFillColorCriticalBackgroundBrush" => Argb(0x38E04F4F),
        "SystemFillColorAttentionBackgroundBrush" => Argb(0x2C60CDFF),
        _ => null,
    };

    private static Color Argb(uint c) => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    private static Color WarnColor => Pick(0xE8A33D, 0xB87400);
    private static Color HotColor => Pick(0xE04F4F, 0xC42B1C);
    private static readonly SolidColorBrush Warn = new(WarnColor);
    private static readonly SolidColorBrush Hot = new(HotColor);

    private static Color Pick(uint dark, uint light)
    {
        uint c = Services.AppResources.IsLight ? light : dark;
        return Color.FromArgb(0xFF, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    // The cached brushes are recoloured where they are, so rows and gauges drawn before a theme
    // switch repaint without the pages having to rebuild them.
    static Design() => Services.AppResources.Changed += () =>
    {
        foreach (var kind in Enum.GetValues<ResourceKind>())
        {
            var c = ResourceColor(kind);
            ResourceBrushes[(int)kind].Color = c;
            var washes = Washes[(int)kind];
            for (int a = 0; a < washes.Length; a++)
                if (washes[a] is { } w) w.Color = Color.FromArgb((byte)a, c.R, c.G, c.B);
        }
        Warn.Color = WarnColor;
        Hot.Color = HotColor;
    };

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

    /// <summary>
    /// A gauge or bar's colour: the resource's own until it is nearly full, then amber from 75 and
    /// red from 90. It used to turn yellow at 40, so a processor doing ordinary work looked like a
    /// warning.
    /// </summary>
    public static SolidColorBrush LoadBrush(ResourceKind kind, double pct) => pct switch
    {
        >= 90 => Hot,
        >= 75 => Warn,
        _ => ResourceBrush(kind),
    };

    // The brushes are cached and shared, never made per call. The process list asks for several
    // brushes per process on every refresh; a new brush each time is a new object for x:Bind to
    // push into the row (the old value never compares equal) and garbage for the collector, while
    // the colour itself only has a few hundred possible values. Callers must not modify them.
    private static readonly SolidColorBrush?[][] Washes =
        [.. Enum.GetValues<ResourceKind>().Select(_ => new SolidColorBrush?[256])];

    /// <summary>
    /// The wash behind a number, deepening with use; pct is 0..100. Nothing below 5, and never so
    /// strong that the number on it drops under 4.5:1.
    /// </summary>
    private static SolidColorBrush Wash(ResourceKind kind, double pct)
    {
        if (!(pct >= 5)) return Transparent;   // also catches NaN
        double t = Math.Clamp((pct - 5) / 95.0, 0, 1);
        byte a = (byte)(14 + 126 * Math.Pow(t, 0.7));
        if (Washes[(int)kind][a] is { } cached) return cached;
        var c = ResourceColor(kind);
        return Washes[(int)kind][a] = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
    }

    /// <summary>
    /// The bar at the left edge of a process row: off below 10, amber to 40, then red, so the heavy
    /// ones stand out while scrolling. It used to blend from blue to amber, which passes through
    /// grey, so the heaviest programs had the dullest bar. <paramref name="weight"/> is roughly a
    /// percentage (the larger of CPU% and a scaled memory share).
    /// </summary>
    public static Brush CpuBar(double weight) => weight switch
    {
        >= 40 => Hot,
        >= 10 => Warn,
        _ => Transparent,
    };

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
