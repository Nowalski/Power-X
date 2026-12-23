using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace PowerX.App.Services;

/// <summary>
/// Resource lookups from code, resolved for the theme PowerX is actually showing.
/// <para>
/// <c>Application.Current.Resources[key]</c> answers for the application's theme, which is
/// Windows' theme: Settings ▸ Theme only sets the window root's RequestedTheme. With Windows in
/// dark mode and PowerX set to Light, a row built in code got the dark theme's
/// TextFillColorSecondaryBrush (near white) on a light card. And pages are cached, so rows built
/// before a theme switch kept the old theme's brushes either way.
/// </para>
/// <para>
/// So a theme-dependent solid brush is handed out as a brush this class owns, one per key, whose
/// colour it sets from the window's actual theme and sets again whenever that theme (or the
/// accent) changes: everything that took one repaints, with no page having to rebuild.
/// Everything else (styles, values, brushes that are the same in every theme) comes from the
/// application's resources as before.
/// </para>
/// </summary>
internal static class AppResources
{
    private static FrameworkElement? _root;
    private static readonly Dictionary<string, SolidColorBrush> Live = new(StringComparer.Ordinal);
    private static List<(string Theme, ResourceDictionary Dict)>? _themeDicts;
    private static AccessibilitySettings? _a11y;

    /// <summary>The window's root element, whose ActualTheme is the theme PowerX shows.</summary>
    public static void Attach(FrameworkElement root)
    {
        _root = root;
        root.ActualThemeChanged += (_, _) => Refresh();
    }

    /// <summary>The resource <paramref name="key"/> for the theme PowerX is showing.</summary>
    public static object Get(string key)
    {
        if (Source(key) is { } source)
        {
            if (!Live.TryGetValue(key, out var live))
                Live[key] = live = new SolidColorBrush();
            Copy(key, source, live);
            return live;
        }
        return Application.Current.Resources[key];
    }

    public static Brush Brush(string key) => (Brush)Get(key);

    /// <summary>Whether PowerX is showing its light theme.</summary>
    public static bool IsLight => ShownTheme() == ElementTheme.Light;

    /// <summary>Raised after <see cref="Refresh"/>: the theme, the accent or high contrast changed.</summary>
    public static event Action? Changed;

    /// <summary>Whether a Windows contrast theme is on.</summary>
    public static bool HighContrast
    {
        get
        {
            try { return (_a11y ??= new AccessibilitySettings()).HighContrast; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Recolour every brush handed out, after the theme, the accent or high contrast changed.</summary>
    public static void Refresh()
    {
        foreach (var (key, live) in Live)
            if (Source(key) is { } source) Copy(key, source, live);
        Changed?.Invoke();
    }

    /// <summary>
    /// The brush a live one copies. In high contrast that is the application's own lookup, which
    /// answers with the contrast theme's colour, so brushes handed out before it was switched on
    /// follow it (and follow back when it is switched off).
    /// </summary>
    private static SolidColorBrush? Source(string key)
    {
        if (!HighContrast) return ThemeValue(key) as SolidColorBrush;
        return ThemeDictionaries().Any(t => t.Dict.ContainsKey(key)) ? Application.Current.Resources[key] as SolidColorBrush : null;
    }

    private static void Copy(string key, SolidColorBrush from, SolidColorBrush to)
    {
        // WinUI's light dictionary hands back the dark theme's brush object for some keys
        // (SystemFillColorCautionBrush and SystemFillColorCriticalBrush came back #FCE100 and
        // #FF99A4 under Light, while the light SystemFillColorCaution colour is #9D5D00), so
        // where the theme has the colour token the brush is named after (XxxBrush -> Xxx), that
        // colour wins. Accent brushes have no such token and keep the brush's own colour, which
        // AccentTheme keeps current.
        var color = !HighContrast && !IsLight && Design.DarkStatusColor(key) is { } status ? status
                    : key.EndsWith("Brush", StringComparison.Ordinal)
                    && ThemeValue(key[..^5]) is Windows.UI.Color token ? token : from.Color;
        if (to.Color != color) to.Color = color;
        if (to.Opacity != from.Opacity) to.Opacity = from.Opacity;
    }

    /// <summary>
    /// The value <paramref name="key"/> has in the light or dark theme dictionary for the theme
    /// shown; null for keys that are not theme resources, and in high contrast (whose colours
    /// Windows supplies through the application's own lookup).
    /// </summary>
    private static object? ThemeValue(string key)
    {
        try
        {
            if (HighContrast) return null;
            bool light = ShownTheme() == ElementTheme.Light;
            foreach (var (theme, dict) in ThemeDictionaries())
            {
                bool match = light ? theme == "Light" : theme is "Dark" or "Default";
                if (match && dict.TryGetValue(key, out var v) && v is not null) return v;
            }
        }
        catch (Exception ex) { App.Log("AppResources", ex); }
        return null;
    }

    private static ElementTheme ShownTheme()
    {
        if (_root is { ActualTheme: ElementTheme.Light or ElementTheme.Dark } r) return r.ActualTheme;
        return AppSettings.Current.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark,
        };
    }

    /// <summary>
    /// Every dark ("Default"/"Dark") and "Light" theme dictionary reachable from the app's
    /// resources, XamlControlsResources' included, the app's own first. High contrast is left out.
    /// </summary>
    internal static List<(string Theme, ResourceDictionary Dict)> ThemeDictionaries() =>
        _themeDicts ??= Walk(Application.Current.Resources);

    private static List<(string Theme, ResourceDictionary Dict)> Walk(ResourceDictionary root)
    {
        var result = new List<(string, ResourceDictionary)>();
        var seen = new HashSet<ResourceDictionary>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<ResourceDictionary>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            if (!seen.Add(d)) continue;
            foreach (var (key, value) in d.ThemeDictionaries)
            {
                if (value is not ResourceDictionary td) continue;
                if (key is "Default" or "Dark" or "Light") result.Add(((string)key, td));
                foreach (var m in td.MergedDictionaries) queue.Enqueue(m);
            }
            foreach (var m in d.MergedDictionaries) queue.Enqueue(m);
        }
        return result;
    }
}
