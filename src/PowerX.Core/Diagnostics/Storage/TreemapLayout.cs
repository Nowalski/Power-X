namespace PowerX.Core.Diagnostics.Storage;

public readonly record struct TreemapRect(double X, double Y, double Width, double Height)
{
    public double Area => Width * Height;
}

/// <summary>
/// Squarified treemap layout (Bruls, Huizing and van Wijk, 2000): rectangles whose areas are
/// proportional to the values and whose shapes stay as close to squares as the values allow, so
/// the big ones read at a glance. Pure arithmetic; the Storage explorer draws the result.
/// </summary>
public static class TreemapLayout
{
    /// <summary>
    /// Lay out <paramref name="values"/> (largest first; zero or negative ones get an empty
    /// rectangle) inside the given bounds. Returns one rectangle per value, in the same order.
    /// </summary>
    public static TreemapRect[] Squarify(IReadOnlyList<double> values, double x, double y, double width, double height)
    {
        int n = values.Count;
        var result = new TreemapRect[n];
        double total = 0;
        foreach (double v in values) if (v > 0 && double.IsFinite(v)) total += v;
        if (n == 0 || total <= 0 || width <= 0 || height <= 0) return result;

        double scale = width * height / total;
        var areas = new double[n];
        for (int k = 0; k < n; k++) areas[k] = values[k] > 0 && double.IsFinite(values[k]) ? values[k] * scale : 0;

        int i = 0;
        while (i < n && areas[i] > 0 && width > 0 && height > 0)
        {
            double side = Math.Min(width, height);
            int j = i;
            double rowSum = 0, worst = double.PositiveInfinity;
            while (j < n && areas[j] > 0)
            {
                double sum = rowSum + areas[j];
                double w = Worst(areas[i], areas[j], sum, side);   // largest is the first, smallest the newest
                if (j > i && w > worst) break;
                worst = w;
                rowSum = sum;
                j++;
            }

            if (width >= height)
            {
                // A column on the left.
                double colW = rowSum / height, cy = y;
                for (int k = i; k < j; k++)
                {
                    double h = areas[k] / colW;
                    result[k] = new TreemapRect(x, cy, colW, h);
                    cy += h;
                }
                x += colW;
                width -= colW;
            }
            else
            {
                // A row along the top.
                double rowH = rowSum / width, cx = x;
                for (int k = i; k < j; k++)
                {
                    double w = areas[k] / rowH;
                    result[k] = new TreemapRect(cx, y, w, rowH);
                    cx += w;
                }
                y += rowH;
                height -= rowH;
            }
            i = j;
        }
        return result;
    }

    /// <summary>The worst aspect ratio in a row of the given sum laid along a side.</summary>
    private static double Worst(double max, double min, double sum, double side)
    {
        double s2 = sum * sum, w2 = side * side;
        return Math.Max(w2 * max / s2, s2 / (w2 * min));
    }
}
