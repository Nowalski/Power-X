using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Appearance;
using Windows.UI.ViewManagement;
using Color = Windows.UI.Color;

namespace PowerX.App.Services;

/// <summary>
/// Applies the accent colour setting, at launch and live.
/// <para>
/// Why this is more than replacing the SystemAccentColor* resources: WinUI's accent brushes
/// (AccentFillColorDefaultBrush and friends, in XamlControlsResources' theme dictionaries) are
/// created once, reading those colours at that moment, and every control style reaches them
/// through aliases (ToggleSwitchFillOn, AccentButtonBackground,
/// NavigationViewSelectionIndicatorForeground... are StaticResource aliases of the same brush
/// objects). Replacing the colour resources later, or flipping the theme, never recreates those
/// brushes, so a new accent only showed after a restart. Instead this sets the colour of each
/// accent brush object in place, in the dark and light theme dictionaries: every control, alias
/// and brush fetched in code that holds one of them repaints at once.
/// </para>
/// "System" uses Windows' accent and its shades, and follows it while PowerX runs.
/// </summary>
internal static class AccentTheme
{
    private enum Shade { Base, Light1, Light2, Light3, Dark1, Dark2, Dark3 }

    // Theme brushes in XamlControlsResources (generic.xaml) whose colour is a SystemAccentColor*
    // shade, with the shade each theme uses. Taken from Windows App SDK 1.8's generic.xaml.
    private static readonly (string Key, Shade Dark, Shade Light)[] SolidBrushes =
    [
        ("AccentFillColorDefaultBrush", Shade.Light2, Shade.Dark1),
        ("AccentFillColorSecondaryBrush", Shade.Light2, Shade.Dark1),
        ("AccentFillColorTertiaryBrush", Shade.Light2, Shade.Dark1),
        ("AccentFillColorSelectedTextBackgroundBrush", Shade.Base, Shade.Base),
        ("AccentTextFillColorPrimaryBrush", Shade.Light3, Shade.Dark2),
        ("AccentTextFillColorSecondaryBrush", Shade.Light3, Shade.Dark3),
        ("AccentTextFillColorTertiaryBrush", Shade.Light2, Shade.Dark1),
        ("AccentAAFillColorDefaultBrush", Shade.Light2, Shade.Dark1),
        ("AccentAAFillColorSecondaryBrush", Shade.Light3, Shade.Dark2),
        ("AccentAAFillColorTertiaryBrush", Shade.Light1, Shade.Base),
        ("SystemFillColorAttentionBrush", Shade.Light2, Shade.Base),
        ("SystemControlBackgroundAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlDisabledAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlRevealFocusVisualBrush", Shade.Base, Shade.Base),
        ("SystemControlForegroundAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltListAccentHighBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltListAccentLowBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltListAccentMediumBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentHighBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentLowBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentMediumBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentVeryHighBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentMediumLowBrush", Shade.Base, Shade.Base),
        ("SystemControlHyperlinkTextBrush", Shade.Base, Shade.Base),
        ("ContentDialogBorderThemeBrush", Shade.Base, Shade.Base),
        ("SystemControlBackgroundAccentRevealBorderBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAccentRevealBorderBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAccentRevealBackgroundBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAccent3RevealBackgroundBrush", Shade.Dark3, Shade.Light3),
        ("SystemControlHighlightAccent3RevealAccent2BackgroundBrush", Shade.Dark3, Shade.Light3),
        ("SystemControlHighlightAccent2RevealBackgroundBrush", Shade.Dark2, Shade.Light2),
    ];

    // PowerX's own (App.xaml): the outline of a switched-on toggle. Only to be set in PowerX's
    // dictionary: in WinUI's the same keys are aliases of brushes that many controls share, one of
    // them the transparent brush behind sliders, scroll bars and app bar buttons.
    private static readonly string[] ToggleOutlines =
    [
        "ToggleButtonBorderBrushChecked",
        "ToggleButtonBorderBrushCheckedPointerOver",
        "ToggleButtonBorderBrushCheckedPressed",
    ];

    private static readonly (string Key, Shade Dark, Shade Light)[] AcrylicBrushes =
    [
        ("SystemControlAccentAcrylicWindowAccentMediumHighBrush", Shade.Base, Shade.Base),
        ("SystemControlAccentAcrylicElementAccentMediumHighBrush", Shade.Base, Shade.Base),
        ("SystemControlAccentDark1AcrylicWindowAccentDark1Brush", Shade.Dark1, Shade.Dark1),
        ("SystemControlAccentDark1AcrylicElementAccentDark1Brush", Shade.Dark1, Shade.Dark1),
        ("SystemControlAccentDark2AcrylicWindowAccentDark2MediumHighBrush", Shade.Dark2, Shade.Dark2),
        ("SystemControlAccentDark2AcrylicElementAccentDark2MediumHighBrush", Shade.Dark2, Shade.Dark2),
        ("AccentAcrylicBackgroundFillColorDefaultBrush", Shade.Dark1, Shade.Light3),
        ("AccentAcrylicInAppFillColorDefaultBrush", Shade.Dark1, Shade.Light3),
        ("AccentAcrylicBackgroundFillColorBaseBrush", Shade.Dark2, Shade.Light3),
        ("AccentAcrylicInAppFillColorBaseBrush", Shade.Dark2, Shade.Light3),
    ];

    // The focused text box's bottom line: its first gradient stop is the accent.
    private static readonly (string Key, Shade Dark, Shade Light) FocusedTextBoxBorder =
        ("TextControlElevationBorderFocusedBrush", Shade.Light2, Shade.Dark1);

    private static readonly string[] ColorKeys =
    [
        "SystemAccentColor",
        "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
        "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
    ];

    private static UISettings? _ui;
    private static DispatcherQueue? _dispatcher;

    /// <summary>Apply the saved accent. Call on the UI thread: at launch before any window, and after the setting changes.</summary>
    public static void Apply()
    {
        try
        {
            EnsureWatchingWindows();
            var shades = Current();
            var colors = new[]
            {
                ToColor(shades.Accent),
                ToColor(shades.Light1), ToColor(shades.Light2), ToColor(shades.Light3),
                ToColor(shades.Dark1), ToColor(shades.Dark2), ToColor(shades.Dark3),
            };

            // The colour resources themselves, for anything that resolves them from now on
            // (templates applied later, {ThemeResource SystemAccentColor} in this app's XAML).
            var res = Application.Current.Resources;
            for (int i = 0; i < ColorKeys.Length; i++) res[ColorKeys[i]] = colors[i];

            // The brushes WinUI already built from them, in place.
            foreach (var (theme, dict) in AppResources.ThemeDictionaries())
            {
                bool light = theme == "Light";
                foreach (var (key, dark, lightShade) in SolidBrushes)
                    if (Lookup(dict, key) is SolidColorBrush b) b.Color = colors[(int)(light ? lightShade : dark)];
                if (!dict.ContainsKey("AccentFillColorDefaultBrush"))   // not WinUI's dictionary
                {
                    foreach (var key in ToggleOutlines)
                        if (Lookup(dict, key) is SolidColorBrush b) b.Color = colors[(int)(light ? Shade.Dark1 : Shade.Light2)];
                }
                foreach (var (key, dark, lightShade) in AcrylicBrushes)
                    if (Lookup(dict, key) is AcrylicBrush a)
                    {
                        var c = colors[(int)(light ? lightShade : dark)];
                        a.TintColor = c;
                        a.FallbackColor = c;
                    }
                if (Lookup(dict, FocusedTextBoxBorder.Key) is LinearGradientBrush g && g.GradientStops.Count > 0)
                    g.GradientStops[0].Color = colors[(int)(light ? FocusedTextBoxBorder.Light : FocusedTextBoxBorder.Dark)];
            }

            // Brushes handed out to code copy these colours; give them the new ones.
            AppResources.Refresh();
        }
        catch (Exception ex) { App.Log("AccentTheme", ex); }
    }

    /// <summary>The accent and shades in effect: the saved custom colour, else Windows' own.</summary>
    private static AccentShades Current()
    {
        if (AccentPalette.TryParseHex(AppSettings.Current.Accent, out var custom))
            return AccentPalette.Derive(custom);
        var ui = _ui ??= new UISettings();
        return new AccentShades(
            FromColor(ui.GetColorValue(UIColorType.Accent)),
            FromColor(ui.GetColorValue(UIColorType.AccentLight1)),
            FromColor(ui.GetColorValue(UIColorType.AccentLight2)),
            FromColor(ui.GetColorValue(UIColorType.AccentLight3)),
            FromColor(ui.GetColorValue(UIColorType.AccentDark1)),
            FromColor(ui.GetColorValue(UIColorType.AccentDark2)),
            FromColor(ui.GetColorValue(UIColorType.AccentDark3)));
    }

    private static void EnsureWatchingWindows()
    {
        if (_dispatcher is not null) return;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _ui ??= new UISettings();
        // Raised on a background thread, also for changes that are not the accent; re-applying
        // when the accent did not change is cheap and harmless. A custom accent ignores Windows'
        // own, but the change may be high contrast switching on or off, which the brushes handed
        // out to code have to follow either way (Apply refreshes them too).
        _ui.ColorValuesChanged += (_, _) => _dispatcher?.TryEnqueue(() =>
        {
            if (!AccentPalette.TryParseHex(AppSettings.Current.Accent, out _)) Apply();
            else AppResources.Refresh();
        });
    }

    private static object? Lookup(ResourceDictionary d, string key) =>
        d.TryGetValue(key, out var v) ? v : null;

    private static Color ToColor(Rgb c) => Color.FromArgb(255, c.R, c.G, c.B);
    private static Rgb FromColor(Color c) => new(c.R, c.G, c.B);
}
