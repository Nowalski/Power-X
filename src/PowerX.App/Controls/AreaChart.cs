using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PowerX.App.Services;
using PowerX.Core.Telemetry;
using Windows.Foundation;
using Windows.UI;
using WShapes = Microsoft.UI.Xaml.Shapes;

namespace PowerX.App.Controls;

/// <summary>
/// History chart: a smooth (Catmull-Rom) line over a gradient area fill, faint gridlines, a thin
/// frame and an optional axis-max label. <see cref="Backdrop"/> drops the frame and grid and fades
/// the chart in from the left, for a tile with its figure on top. Shapes live in an inner
/// <see cref="Canvas"/> so their bounds never feed layout. Caller owns the sample cadence.
/// </summary>
public sealed class AreaChart : Grid
{
    private readonly Canvas _canvas = new();
    private readonly WShapes.Path _grid = new() { StrokeThickness = 1 };
    private readonly WShapes.Path _fill = new() { IsHitTestVisible = false };
    private readonly WShapes.Path _line = new() { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
    private readonly Border _frame = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
    // Only for a history of one sample, which has no line to draw yet.
    private readonly Ellipse _dot = new() { Width = 7, Height = 7, IsHitTestVisible = false };
    // The axis label is a child of the Grid (not the Canvas), so it is placed with Margin/alignment.
    private readonly TextBlock _maxLabel = new()
    {
        FontSize = 10,
        IsHitTestVisible = false,
        HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Left,
        VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Top,
        Margin = new Thickness(6, 1, 0, 0),
    };

    // Plot inset from the top and bottom edges. With an axis label the top inset becomes a gutter
    // the label sits in, so a line at the axis maximum runs just under the label, never through it.
    private const double PlotPad = 3;
    private const double LabelGutter = 16;

    private Color _accent = Colors.SteelBlue;
    private double[] _data = [];
    private double _max = 100;

    // Geometry is built once and then mutated in place each frame — the sample count is stable
    // (300) once history is seeded, so a redraw allocates nothing and just moves points.
    private readonly PathGeometry _lineGeo = new();
    private readonly PathGeometry _fillGeo = new();
    private readonly PathGeometry _gridGeo = new();
    private readonly PathFigure _lineFig = new() { IsClosed = false };
    private readonly PathFigure _fillFig = new() { IsClosed = true, IsFilled = true };
    private readonly LineSegment _fillLead = new();   // (0,h) → p[0]
    private readonly LineSegment _fillTail = new();   // p[^1] → (w,h)
    private readonly List<BezierSegment> _lineBez = [];
    private readonly List<BezierSegment> _fillBez = [];

    public AreaChart()
    {
        MinHeight = 28;
        Background = new SolidColorBrush(Colors.Transparent);   // not null: the pointer reads it
        CornerRadius = new CornerRadius(4);
        // The axis label is text, so it uses the design system's text.secondary per theme rather
        // than a translucent grey that fell well under 4.5:1 on the light card background.
        ApplyTheme();
        // -= first: Loaded can be raised twice without an Unloaded between.
        Loaded += (_, _) => { AppResources.Changed -= ApplyTheme; AppResources.Changed += ApplyTheme; ApplyTheme(); };
        Unloaded += (_, _) => AppResources.Changed -= ApplyTheme;

        _lineGeo.Figures.Add(_lineFig);
        _fillGeo.Figures.Add(_fillFig);
        for (int i = 0; i < GridRows + GridColumns; i++)
            _gridGeo.Figures.Add(new PathFigure { Segments = { new LineSegment() } });
        _line.Data = _lineGeo;
        _fill.Data = _fillGeo;
        _grid.Data = _gridGeo;

        _canvas.Children.Add(_grid);
        _canvas.Children.Add(_fill);
        _canvas.Children.Add(_line);
        _canvas.Children.Add(_dot);
        _canvas.Children.Add(_markLine);
        _canvas.Children.Add(_markDot);
        _hoverLine.Visibility = _hoverDot.Visibility = _hoverBox.Visibility = Visibility.Collapsed;
        _hoverBox.Child = _hoverText;
        _canvas.Children.Add(_hoverLine);
        _canvas.Children.Add(_hoverDot);
        _canvas.Children.Add(_hoverBox);
        Children.Add(_canvas);
        Children.Add(_maxLabel);
        Children.Add(_frame);
        PointerMoved += (_, e) => { _hoverX = e.GetCurrentPoint(this).Position.X; ShowHover(); };
        PointerPressed += (_, e) => { _hoverX = e.GetCurrentPoint(this).Position.X; ShowHover(); };
        PointerExited += (_, _) => HideHover();
        Tapped += (_, e) => OnTapped(e.GetPosition(this).X);
        PointerCanceled += (_, _) => HideHover();
        PointerCaptureLost += (_, _) => HideHover();
        Unloaded += (_, _) => HideHover();
        SizeChanged += (_, _) => ScheduleRedraw();
    }

    // Coalesce the (relatively expensive) bezier rebuild during a window resize.
    private DispatcherQueueTimer? _resizeTimer;

    private void ScheduleRedraw()
    {
        // Redraw immediately so the clip and geometry track the new size with no lag (this is
        // what caused content to look "cut off" at some sizes), then coalesce a second pass to
        // catch the end of a drag-resize.
        Redraw();
        _resizeTimer ??= DispatcherQueue?.CreateTimer();
        if (_resizeTimer is null) return;
        _resizeTimer.Interval = TimeSpan.FromMilliseconds(60);
        _resizeTimer.IsRepeating = false;
        _resizeTimer.Tick -= OnResizeTick;
        _resizeTimer.Tick += OnResizeTick;
        _resizeTimer.Start();
    }

    private void OnResizeTick(DispatcherQueueTimer s, object e) => Redraw();

    public string? MaxLabel { get; set; }

    /// <summary>How many samples a full chart holds. 0 stretches whatever is given across the width.</summary>
    public int Slots { get; set; }

    public Color Accent
    {
        get => _accent;
        set { _resource = null; _accent = value; ApplyAccent(); }
    }

    private ResourceKind? _resource;

    /// <summary>Draw in this resource's colour, and follow it when the theme changes.</summary>
    public ResourceKind Resource
    {
        set { _resource = value; _accent = Design.ResourceColor(value); ApplyAccent(); }
    }

    private bool _backdrop;

    /// <summary>No frame and no grid, fading in from the left: a chart behind a tile's figure.</summary>
    public bool Backdrop
    {
        get => _backdrop;
        set
        {
            _backdrop = value;
            _frame.Visibility = _grid.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ApplyAccent();
        }
    }

    /// <summary>A dashed line, to tell two charts in one colour apart (download and upload).</summary>
    public bool Dashed
    {
        set => _line.StrokeDashArray = value ? new DoubleCollection { 3, 2 } : null;
    }

    /// <summary>Set to let the pointer read a sample off the chart: formats its value.</summary>
    public Func<double, string>? HoverValue { get; set; }

    /// <summary>Seconds between the newest sample and the one so many places before it, for "how
    /// long ago" under the pointer.</summary>
    public Func<int, double>? HoverAge { get; set; }

    /// <summary>A sample was clicked: how many seconds before the newest one it was taken. Needs
    /// <see cref="HoverAge"/>.</summary>
    public event Action<double>? SampleInvoked;

    private void OnTapped(double x)
    {
        int n = _data.Length;
        int i = ChartMath.SampleAt(x, ActualWidth, n, Slots);
        if (i >= 0 && HoverAge is { } ago) SampleInvoked?.Invoke(ago(n - 1 - i));
    }

    private Func<double>? _markedAge;
    private readonly Rectangle _markLine = new() { Width = 1.5, Opacity = 0.7, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Ellipse _markDot = new() { Width = 9, Height = 9, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    /// <summary>Marks one moment on the chart: gives how many seconds before the newest sample it
    /// was, asked at each redraw, so the mark moves left with the data. Null for no mark.</summary>
    public Func<double>? MarkedAge
    {
        set { _markedAge = value; ShowMark(); }
    }

    private void ShowMark()
    {
        double w = ActualWidth, h = ActualHeight;
        int n = _data.Length;
        int back = _markedAge is { } marked && HoverAge is { } age && w > 0 && h > 0 ? ChartMath.PlacesBack(marked(), n, age) : -1;
        _markLine.Visibility = _markDot.Visibility = back < 0 ? Visibility.Collapsed : Visibility.Visible;
        if (back < 0) return;
        int i = n - 1 - back, slots = Math.Max(n, Slots);
        var at = new Point(slots > 1 ? (slots - n + i) * (w / (slots - 1)) : w, PlotY(_data[i], h));
        _markLine.Height = h;
        Canvas.SetLeft(_markLine, Math.Clamp(at.X - _markLine.Width / 2, 0, Math.Max(0, w - _markLine.Width)));
        Place(_markDot, w, h, at);
    }

    private readonly Rectangle _hoverLine = new() { Width = 1, IsHitTestVisible = false };
    private readonly Ellipse _hoverDot = new() { Width = 7, Height = 7, IsHitTestVisible = false };
    private readonly TextBlock _hoverText = new() { FontSize = 11 };
    private readonly Border _hoverBox = new()
    {
        IsHitTestVisible = false,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 2),
    };
    private double _hoverX = double.NaN;

    private void HideHover()
    {
        _hoverX = double.NaN;
        _hoverLine.Visibility = _hoverDot.Visibility = _hoverBox.Visibility = Visibility.Collapsed;
    }

    // Called on pointer moves and after each redraw, so the readout follows the data under a
    // resting pointer.
    private void ShowHover()
    {
        if (HoverValue is null || double.IsNaN(_hoverX)) return;
        double w = ActualWidth, h = ActualHeight;
        int n = _data.Length;
        int i = ChartMath.SampleAt(_hoverX, w, n, Slots);
        if (i < 0 || h <= 0)
        {
            _hoverLine.Visibility = _hoverDot.Visibility = _hoverBox.Visibility = Visibility.Collapsed;
            return;
        }

        int slots = Math.Max(n, Slots);
        double x = slots > 1 ? (slots - n + i) * (w / (slots - 1)) : w;
        double y = PlotY(_data[i], h);
        _hoverLine.Height = h;
        Canvas.SetLeft(_hoverLine, Math.Clamp(x - 0.5, 0, Math.Max(0, w - 1)));
        Canvas.SetLeft(_hoverDot, x - _hoverDot.Width / 2);
        Canvas.SetTop(_hoverDot, y - _hoverDot.Height / 2);

        string age = HoverAge is { } ago ? "  ·  " + ChartMath.AgeText(ago(n - 1 - i)) : "";
        _hoverText.Text = HoverValue(_data[i]) + age;
        _hoverLine.Visibility = _hoverDot.Visibility = _hoverBox.Visibility = Visibility.Visible;
        _hoverBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double bw = _hoverBox.DesiredSize.Width;
        // Beside the line, on whichever side has room.
        double left = x + 8 + bw <= w ? x + 8 : x - 8 - bw;
        Canvas.SetLeft(_hoverBox, Math.Max(0, left));
        Canvas.SetTop(_hoverBox, 2);
    }

    public void SetData(double[] data, double max)
    {
        _data = data;
        _max = max <= 0 ? 1 : max;
        Redraw();
    }

    private void ApplyTheme()
    {
        bool light = AppResources.IsLight;
        _frame.BorderBrush = new SolidColorBrush(light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        _grid.Stroke = new SolidColorBrush(light ? Color.FromArgb(0x12, 0, 0, 0) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        if (_resource is { } kind) _accent = Design.ResourceColor(kind);
        ApplyAccent();
        var muted = light ? Color.FromArgb(0xFF, 0x5C, 0x5C, 0x5C) : Color.FromArgb(0xFF, 0xA0, 0xA0, 0xA0);
        _maxLabel.Foreground = new SolidColorBrush(muted);
        _hoverLine.Fill = new SolidColorBrush(Color.FromArgb(0x99, muted.R, muted.G, muted.B));
        _hoverText.Foreground = new SolidColorBrush(light
            ? Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A) : Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3));
        _hoverBox.Background = new SolidColorBrush(light
            ? Color.FromArgb(0xF5, 0xFB, 0xFB, 0xFB) : Color.FromArgb(0xF5, 0x2C, 0x2C, 0x2C));
        _hoverBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x88, 0x88, 0x88));
    }

    private void ApplyAccent()
    {
        byte top = AppResources.IsLight ? (byte)0x2E : (byte)0x38;
        _dot.Fill = new SolidColorBrush(_accent);
        _hoverDot.Fill = new SolidColorBrush(_accent);
        _markLine.Fill = new SolidColorBrush(_accent);
        _markDot.Fill = new SolidColorBrush(_accent);
        if (_backdrop)
        {
            _fadeLine = Fade(0xFF, new Point(0, 0), new Point(FadeWidth, 0));
            _fadeFill = Fade(top, new Point(0, 0), new Point(FadeWidth, 0));
            _line.Stroke = _fadeLine;
            _fill.Fill = _fadeFill;
            return;
        }
        _fadeLine = _fadeFill = null;
        _line.Stroke = new SolidColorBrush(_accent);
        _fill.Fill = Fade(top, new Point(0, 1), new Point(0, 0), BrushMappingMode.RelativeToBoundingBox);
    }

    private LinearGradientBrush? _fadeLine, _fadeFill;

    private double FadeWidth => Math.Max(1, ActualWidth * 0.4);

    /// <summary>The accent from clear at <paramref name="from"/> to <paramref name="alpha"/> at <paramref name="to"/>.</summary>
    private LinearGradientBrush Fade(byte alpha, Point from, Point to, BrushMappingMode mode = BrushMappingMode.Absolute) => new()
    {
        MappingMode = mode,
        StartPoint = from,
        EndPoint = to,
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(0, _accent.R, _accent.G, _accent.B), Offset = 0 },
            new GradientStop { Color = Color.FromArgb(alpha, _accent.R, _accent.G, _accent.B), Offset = 1 },
        },
    };

    private const int GridRows = 3, GridColumns = 4;

    private Point[] _pts = [];
    private readonly RectangleGeometry _clip = new();

    // What each pooled bezier segment was last given (index-aligned with _lineBez/_fillBez, which
    // always hold the same values). Every property write is a WinRT call, and a 300-sample chart
    // has ~1,800 of them per frame, so a segment whose points did not move is not written again —
    // flat stretches (idle network, an idle GPU) then cost nothing. Rendering is unchanged.
    private Point[] _segC1 = [], _segC2 = [], _segP3 = [];

    // Inputs of the last full redraw: an identical call (same samples, scale, size, label) is a no-op.
    private double[] _drawnData = [];
    private double _drawnMax = double.NaN, _drawnW = double.NaN, _drawnH = double.NaN;
    private int _drawnSlots = -1;
    private string? _drawnLabel;

    private bool SameAsLastDraw(double w, double h)
    {
        if (w != _drawnW || h != _drawnH || _max != _drawnMax || Slots != _drawnSlots
            || !string.Equals(MaxLabel, _drawnLabel, StringComparison.Ordinal)
            || _data.Length != _drawnData.Length)
            return false;
        for (int i = 0; i < _data.Length; i++)
            if (!_data[i].Equals(_drawnData[i])) return false;
        return true;
    }

    private void RememberDraw(double w, double h)
    {
        _drawnW = w; _drawnH = h; _drawnMax = _max; _drawnSlots = Slots; _drawnLabel = MaxLabel;
        if (_drawnData.Length != _data.Length) _drawnData = new double[_data.Length];
        Array.Copy(_data, _drawnData, _data.Length);
    }

    private static bool SamePoint(Point a, Point b) => a.X == b.X && a.Y == b.Y;

    private void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        if (SameAsLastDraw(w, h)) return;
        RememberDraw(w, h);

        // Keep the clip exactly on the current bounds every frame — never stale.
        _clip.Rect = new Rect(0, 0, w, h);
        if (!ReferenceEquals(Clip, _clip)) Clip = _clip;

        _maxLabel.Text = MaxLabel ?? "";
        double top = string.IsNullOrEmpty(MaxLabel) ? PlotPad : LabelGutter;
        // Never let the gutter eat a short chart: keep at least half the height for the plot.
        top = Math.Min(top, Math.Max(PlotPad, h / 2));
        double plotH = Math.Max(1, h - top - PlotPad);

        // gridlines at 25/50/75% of the plotted range
        for (int k = 0; k < GridRows; k++)
        {
            double y = h - PlotPad - 0.25 * (k + 1) * plotH;
            SetGridLine(k, new Point(0, y), new Point(w, y));
        }
        // and at every fifth of the time shown
        for (int k = 0; k < GridColumns; k++)
        {
            double x = w * (k + 1) / (GridColumns + 1);
            SetGridLine(GridRows + k, new Point(x, 0), new Point(x, h));
        }
        if (_fadeLine is not null && _fadeFill is not null)
            _fadeLine.EndPoint = _fadeFill.EndPoint = new Point(FadeWidth, 0);

        _plotH = plotH;
        if (_data.Length < 2)
        {
            _lineFig.Segments.Clear();
            _fillFig.Segments.Clear();
            // A single sample (the hour view in its first ten seconds) is shown as its dot.
            _dot.Visibility = _data.Length == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_data.Length == 1) Place(_dot, w, h, new Point(w, PlotY(_data[0], h)));
            ShowMark();
            ShowHover();
            return;
        }

        // With Slots set, a history that has not filled up yet is drawn against the right edge at
        // its final spacing, so the time axis means the same thing from the first minute on.
        int slots = Math.Max(_data.Length, Slots);
        double stepX = w / (slots - 1);
        double x0 = (slots - _data.Length) * stepX;
        // A narrow chart holds several samples per pixel; draw no more points than it can show.
        var drawn = ChartMath.Decimate(_data, slots, w);
        int n = drawn.Length;
        if (_pts.Length != n) _pts = new Point[n];
        for (int i = 0; i < n; i++)
            _pts[i] = new Point(x0 + drawn[i].Slot * stepX, PlotY(drawn[i].Value, h));

        int curves = n - 1;
        SyncBezier(_lineBez, curves);
        SyncBezier(_fillBez, curves);
        GrowSegmentCache(_lineBez.Count);

        // line figure: [bez × curves]
        if (_lineFig.Segments.Count != curves)
        {
            _lineFig.Segments.Clear();
            for (int i = 0; i < curves; i++) _lineFig.Segments.Add(_lineBez[i]);
        }
        _lineFig.StartPoint = _pts[0];

        // fill figure: [lead line, bez × curves, tail line]
        if (_fillFig.Segments.Count != curves + 2)
        {
            _fillFig.Segments.Clear();
            _fillFig.Segments.Add(_fillLead);
            for (int i = 0; i < curves; i++) _fillFig.Segments.Add(_fillBez[i]);
            _fillFig.Segments.Add(_fillTail);
        }
        _fillFig.StartPoint = new Point(x0, h);
        _fillLead.Point = _pts[0];
        _fillTail.Point = new Point(w, h);

        const double t = 1.0 / 6.0;
        for (int i = 0; i < curves; i++)
        {
            Point p0 = _pts[Math.Max(0, i - 1)], p1 = _pts[i], p2 = _pts[i + 1], p3 = _pts[Math.Min(n - 1, i + 2)];
            var c1 = new Point(p1.X + (p2.X - p0.X) * t, p1.Y + (p2.Y - p0.Y) * t);
            var c2 = new Point(p2.X - (p3.X - p1.X) * t, p2.Y - (p3.Y - p1.Y) * t);
            c1.Y = ChartMath.ClampControl(c1.Y, p1.Y, p2.Y);
            c2.Y = ChartMath.ClampControl(c2.Y, p1.Y, p2.Y);
            if (!SamePoint(c1, _segC1[i])) { _lineBez[i].Point1 = c1; _fillBez[i].Point1 = c1; _segC1[i] = c1; }
            if (!SamePoint(c2, _segC2[i])) { _lineBez[i].Point2 = c2; _fillBez[i].Point2 = c2; _segC2[i] = c2; }
            if (!SamePoint(p2, _segP3[i])) { _lineBez[i].Point3 = p2; _fillBez[i].Point3 = p2; _segP3[i] = p2; }
        }

        _dot.Visibility = Visibility.Collapsed;
        ShowMark();
        ShowHover();
    }

    private void SetGridLine(int index, Point from, Point to)
    {
        var fig = _gridGeo.Figures[index];
        fig.StartPoint = from;
        ((LineSegment)fig.Segments[0]).Point = to;
    }

    private double _plotH = 1;

    private double PlotY(double value, double h) => h - PlotPad - Math.Clamp(value / _max, 0, 1) * _plotH;

    private static void Place(Ellipse dot, double w, double h, Point at)
    {
        Canvas.SetLeft(dot, Math.Clamp(at.X - dot.Width / 2, 0, Math.Max(0, w - dot.Width)));
        Canvas.SetTop(dot, Math.Clamp(at.Y - dot.Height / 2, 0, Math.Max(0, h - dot.Height)));
    }

    private void GrowSegmentCache(int count)
    {
        int old = _segC1.Length;
        if (old >= count) return;
        Array.Resize(ref _segC1, count);
        Array.Resize(ref _segC2, count);
        Array.Resize(ref _segP3, count);
        // A fresh segment has not been written yet: NaN never compares equal, so it is.
        var unset = new Point(double.NaN, double.NaN);
        for (int i = old; i < count; i++) { _segC1[i] = unset; _segC2[i] = unset; _segP3[i] = unset; }
    }

    private static void SyncBezier(List<BezierSegment> pool, int need)
    {
        while (pool.Count < need) pool.Add(new BezierSegment());
        // pool only grows; extra segments simply aren't referenced by a figure
    }
}
