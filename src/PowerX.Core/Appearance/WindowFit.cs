namespace PowerX.Core.Appearance;

/// <summary>Where a remembered window opens on the display it was on.</summary>
public static class WindowFit
{
    /// <summary>
    /// The saved bounds, made no larger than the display's work area. A window that had to shrink
    /// starts at the edge it no longer fits beyond, and one whose right end is on no display (the
    /// resolution went down) moves left: its title bar was in view, but the close button was not.
    /// All values in physical pixels.
    /// </summary>
    /// <param name="rightEndVisible">Whether some display shows the right end of the title bar.</param>
    public static (int X, int Y, int Width, int Height) Place(
        int x, int y, int width, int height, int workX, int workY, int workWidth, int workHeight, bool rightEndVisible)
    {
        int w = Math.Min(width, workWidth), h = Math.Min(height, workHeight);
        if (w < width) x = workX;
        else if (!rightEndVisible) x = Math.Max(workX, Math.Min(x, workX + workWidth - w));
        if (h < height) y = workY;
        return (x, y, w, h);
    }
}
