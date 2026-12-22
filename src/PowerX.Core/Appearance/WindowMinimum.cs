namespace PowerX.Core.Appearance;

/// <summary>The smallest size a window may be resized to, in physical pixels.</summary>
public static class WindowMinimum
{
    /// <summary>
    /// The wanted minimum (effective pixels) at the display's scale, but never more than the
    /// display's work area: 600 effective pixels are 900 at 150%, on a 768 pixel high laptop
    /// screen, and the window's bottom edge could not be brought above the taskbar.
    /// </summary>
    public static (int Width, int Height) Physical(int widthEpx, int heightEpx, double scale, int workWidth, int workHeight)
    {
        if (!(scale > 0) || !double.IsFinite(scale)) scale = 1;
        int w = (int)Math.Round(widthEpx * scale), h = (int)Math.Round(heightEpx * scale);
        return (workWidth > 0 ? Math.Min(w, workWidth) : w, workHeight > 0 ? Math.Min(h, workHeight) : h);
    }
}
