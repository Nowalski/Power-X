using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace PowerX.App.Controls;

/// <summary>
/// The WrapPanel WinUI 3 doesn't ship. Lays children left-to-right, wrapping to a new row when
/// the current one is full. Optional <see cref="ItemWidth"/> / <see cref="ItemHeight"/> force a
/// uniform cell size (so cards in a grid line up); otherwise each child takes its desired size.
/// </summary>
public sealed partial class WrapPanel : Panel
{
    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(nameof(HorizontalSpacing), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(0.0, OnLayoutChanged));

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(nameof(VerticalSpacing), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(0.0, OnLayoutChanged));

    public static readonly DependencyProperty ItemWidthProperty =
        DependencyProperty.Register(nameof(ItemWidth), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(double.NaN, OnLayoutChanged));

    public static readonly DependencyProperty ItemHeightProperty =
        DependencyProperty.Register(nameof(ItemHeight), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(double.NaN, OnLayoutChanged));

    /// <summary>
    /// Fills the row instead of using a fixed cell width: as many columns as fit at this minimum
    /// width, each widened to share the row equally, and every cell as tall as the tallest child
    /// at that width (unless <see cref="ItemHeight"/> is set). Takes precedence over
    /// <see cref="ItemWidth"/>.
    /// </summary>
    public static readonly DependencyProperty MinItemWidthProperty =
        DependencyProperty.Register(nameof(MinItemWidth), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(double.NaN, OnLayoutChanged));

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WrapPanel)d).InvalidateMeasure();

    /// <summary>The cell height MinItemWidth mode measured, reused by the arrange pass.</summary>
    private double _gridCellHeight;

    /// <summary>Column count and cell width for MinItemWidth mode at a given row width.</summary>
    private (int Columns, double Width) GridCells(double width)
    {
        double min = Math.Max(1, MinItemWidth), s = HorizontalSpacing;
        int count = Math.Max(1, Children.Count);
        if (double.IsInfinity(width) || double.IsNaN(width)) return (count, min);
        int cols = (int)Math.Floor((width + s) / (min + s));
        cols = Math.Clamp(cols, 1, count);
        return (cols, Math.Max(0, (width - (cols - 1) * s) / cols));
    }

    private Size MeasureGrid(Size availableSize)
    {
        var (cols, w) = GridCells(availableSize.Width);
        bool hasFixedH = !double.IsNaN(ItemHeight);
        double h = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(w, hasFixedH ? ItemHeight : double.PositiveInfinity));
            h = Math.Max(h, hasFixedH ? ItemHeight : child.DesiredSize.Height);
        }
        _gridCellHeight = h;
        int rows = (Children.Count + cols - 1) / cols;
        double totalW = Children.Count == 0 ? 0 : cols * w + (cols - 1) * HorizontalSpacing;
        double totalH = rows == 0 ? 0 : rows * h + (rows - 1) * VerticalSpacing;
        return new Size(totalW, totalH);
    }

    private Size ArrangeGrid(Size finalSize)
    {
        var (cols, w) = GridCells(finalSize.Width);
        double h = _gridCellHeight;
        int i = 0;
        foreach (var child in Children)
        {
            int row = i / cols, col = i % cols;
            child.Arrange(new Rect(col * (w + HorizontalSpacing), row * (h + VerticalSpacing), w, h));
            i++;
        }
        int rows = (Children.Count + cols - 1) / cols;
        return new Size(finalSize.Width, Math.Max(finalSize.Height, rows == 0 ? 0 : rows * h + (rows - 1) * VerticalSpacing));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsNaN(MinItemWidth)) return MeasureGrid(availableSize);
        double fixedW = ItemWidth, fixedH = ItemHeight;
        bool hasFixedW = !double.IsNaN(fixedW), hasFixedH = !double.IsNaN(fixedH);

        double lineWidth = 0, lineHeight = 0, totalWidth = 0, totalHeight = 0;
        var childConstraint = new Size(
            hasFixedW ? fixedW : availableSize.Width,
            hasFixedH ? fixedH : availableSize.Height);

        foreach (var child in Children)
        {
            child.Measure(childConstraint);
            double w = hasFixedW ? fixedW : child.DesiredSize.Width;
            double h = hasFixedH ? fixedH : child.DesiredSize.Height;

            if (lineWidth > 0 && lineWidth + HorizontalSpacing + w > availableSize.Width + 0.5)
            {
                totalWidth = Math.Max(totalWidth, lineWidth);
                totalHeight += (totalHeight > 0 ? VerticalSpacing : 0) + lineHeight;
                lineWidth = w;
                lineHeight = h;
            }
            else
            {
                lineWidth += (lineWidth > 0 ? HorizontalSpacing : 0) + w;
                lineHeight = Math.Max(lineHeight, h);
            }
        }

        totalWidth = Math.Max(totalWidth, lineWidth);
        totalHeight += (totalHeight > 0 ? VerticalSpacing : 0) + lineHeight;
        return new Size(totalWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!double.IsNaN(MinItemWidth)) return ArrangeGrid(finalSize);
        double fixedW = ItemWidth, fixedH = ItemHeight;
        bool hasFixedW = !double.IsNaN(fixedW), hasFixedH = !double.IsNaN(fixedH);

        // Each child gets the full height of its line, so its own VerticalAlignment decides where
        // it sits. Arranging every child at its own height pinned a small chip to the top of a
        // line next to taller text, a pixel or two above the text's centre.
        var lineHeights = new List<double>();
        double x = 0, lineHeight = 0;
        foreach (var child in Children)
        {
            double w = hasFixedW ? fixedW : child.DesiredSize.Width;
            double h = hasFixedH ? fixedH : child.DesiredSize.Height;
            if (x > 0 && x + w > finalSize.Width + 0.5)
            {
                lineHeights.Add(lineHeight);
                x = 0;
                lineHeight = 0;
            }
            x += w + HorizontalSpacing;
            lineHeight = Math.Max(lineHeight, h);
        }
        lineHeights.Add(lineHeight);

        int line = 0;
        double y = 0;
        x = 0;
        foreach (var child in Children)
        {
            double w = hasFixedW ? fixedW : child.DesiredSize.Width;

            if (x > 0 && x + w > finalSize.Width + 0.5)
            {
                x = 0;
                y += lineHeights[line] + VerticalSpacing;
                line++;
            }

            child.Arrange(new Rect(x, y, w, lineHeights[line]));
            x += w + HorizontalSpacing;
        }

        return new Size(finalSize.Width, Math.Max(finalSize.Height, y + lineHeights[line]));
    }
}
