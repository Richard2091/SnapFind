using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SnapFind.App.Views;

/// <summary>
/// Hosts a floating card and paints a soft, layered elevation shadow around it with gradient brushes
/// (analytic Gaussian falloff) instead of a <c>DropShadowEffect</c>.
/// <para>
/// The shadow is guaranteed to fade to fully transparent inside <see cref="Padding"/>: when a side has
/// less room than <see cref="BlurRadius"/>, the shadow shape is pulled inward on that side rather than
/// being cut off by the window edge (which is what produced the hard grey rectangle before).
/// </para>
/// Nothing is painted underneath the card, so translucent card backgrounds are not darkened.
/// </summary>
public sealed class SoftShadowDecorator : Decorator, IDisposable
{
    private WindowShadowLayer? _layer;

    /// <summary>顶层浮窗使用独立阴影层。普通弹出菜单仍使用内嵌阴影。</summary>
    public bool SeparateWindow { get; init; }

    public SoftShadowDecorator()
    {
        Loaded += (_, _) =>
        {
            if (SeparateWindow && _layer is null && Window.GetWindow(this) is { } window)
            {
                _layer = new WindowShadowLayer(window, this);
            }
        };
        Unloaded += (_, _) => Dispose();
    }

    public void Dispose()
    {
        _layer?.Dispose();
        _layer = null;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == PaddingProperty || e.Property == RenderTransformOriginProperty)
            _layer?.Update();
    }

    // Gaussian is evaluated out to 3σ, then the residual tail is subtracted so alpha reaches exactly 0.
    private const double SigmaSpan = 3.0;
    private const int StopCount = 28;

    private const double AmbientAlphaRatio = 0.5;
    private const double AmbientMinExtent = 3.0;
    private const double AmbientMaxExtent = 8.0;

    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(
        nameof(Padding), typeof(Thickness), typeof(SoftShadowDecorator),
        new FrameworkPropertyMetadata(new Thickness(24, 18, 24, 30),
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(double), typeof(SoftShadowDecorator),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShadowColorProperty = DependencyProperty.Register(
        nameof(ShadowColor), typeof(Color), typeof(SoftShadowDecorator),
        new FrameworkPropertyMetadata(Color.FromArgb(0x38, 0, 0, 0), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BlurRadiusProperty = DependencyProperty.Register(
        nameof(BlurRadius), typeof(double), typeof(SoftShadowDecorator),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OffsetYProperty = DependencyProperty.Register(
        nameof(OffsetY), typeof(double), typeof(SoftShadowDecorator),
        new FrameworkPropertyMetadata(1.5, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Transparent space reserved around the card for the shadow to fade out in.</summary>
    public Thickness Padding
    {
        get => (Thickness)GetValue(PaddingProperty);
        set => SetValue(PaddingProperty, value);
    }

    /// <summary>Corner radius of the hosted card (the shadow follows the same rounded outline).</summary>
    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>Shadow tint; its alpha is the peak intensity of the main (key) shadow.</summary>
    public Color ShadowColor
    {
        get => (Color)GetValue(ShadowColorProperty);
        set => SetValue(ShadowColorProperty, value);
    }

    /// <summary>Distance (DIP) beyond the shadow outline over which the key shadow fades to zero.</summary>
    public double BlurRadius
    {
        get => (double)GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
    }

    /// <summary>Vertical light offset (DIP); keeps the top edge light and the bottom edge heavier.</summary>
    public double OffsetY
    {
        get => (double)GetValue(OffsetYProperty);
        set => SetValue(OffsetYProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (SeparateWindow) return base.MeasureOverride(constraint);

        Thickness pad = Padding;
        double padW = pad.Left + pad.Right;
        double padH = pad.Top + pad.Bottom;

        if (Child is not { } child)
        {
            return new Size(padW, padH);
        }

        child.Measure(new Size(Math.Max(0, constraint.Width - padW), Math.Max(0, constraint.Height - padH)));
        return new Size(child.DesiredSize.Width + padW, child.DesiredSize.Height + padH);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (SeparateWindow) return base.ArrangeOverride(arrangeSize);

        Child?.Arrange(GetCardRect(arrangeSize));
        return arrangeSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (SeparateWindow) return;

        Rect bounds = new(RenderSize);
        Rect card = GetCardRect(RenderSize);
        if (card.Width <= 0 || card.Height <= 0)
        {
            return;
        }

        Color color = ShadowColor;
        double peak = color.ScA;
        if (peak <= 0)
        {
            return;
        }

        double radius = Math.Max(0, CornerRadius);
        double blur = Math.Max(0, BlurRadius);
        double offsetY = OffsetY;

        var group = new DrawingGroup();
        // Pieces tile edge-to-edge; aliased edges keep shared seams from showing as faint light lines.
        RenderOptions.SetEdgeMode(group, EdgeMode.Aliased);

        // Never paint under the card (minus a 1 DIP overlap beneath its border to avoid a halo).
        Rect hole = card;
        hole.Inflate(-1, -1);
        if (hole.Width > 0 && hole.Height > 0)
        {
            double holeRadius = Math.Max(0, radius - 1);
            group.ClipGeometry = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new RectangleGeometry(bounds),
                new RectangleGeometry(hole, holeRadius, holeRadius));
        }

        using (DrawingContext gc = group.Open())
        {
            double ambientExtent = Math.Clamp(blur * 0.25, AmbientMinExtent, AmbientMaxExtent);
            DrawLayer(gc, bounds, card, radius, ambientExtent, Math.Min(1.0, offsetY), color, peak * AmbientAlphaRatio);
            DrawLayer(gc, bounds, card, radius, blur, offsetY, color, peak);
        }

        group.Freeze();
        drawingContext.DrawDrawing(group);
    }

    private Rect GetCardRect(Size size)
    {
        Thickness pad = Padding;
        return new Rect(
            pad.Left,
            pad.Top,
            Math.Max(0, size.Width - pad.Left - pad.Right),
            Math.Max(0, size.Height - pad.Top - pad.Bottom));
    }

    /// <summary>
    /// Paints one Gaussian-blurred rounded-rectangle shadow as a 9-slice: radial gradients on the
    /// corners, linear gradients on the edges, solid in the middle. All pieces share one falloff profile.
    /// </summary>
    private static void DrawLayer(
        DrawingContext dc,
        Rect bounds,
        Rect card,
        double cornerRadius,
        double extent,
        double offsetY,
        Color color,
        double peakAlpha)
    {
        if (extent <= 0 || peakAlpha <= 0)
        {
            return;
        }

        // Shadow outline = card shifted by the light offset, pulled inward wherever the padding
        // cannot hold the full fade so the shadow always ends inside the window.
        double left = Math.Max(card.Left, bounds.Left + extent);
        double top = Math.Max(card.Top + offsetY, bounds.Top + extent);
        double right = Math.Min(card.Right, bounds.Right - extent);
        double bottom = Math.Min(card.Bottom + offsetY, bounds.Bottom - extent);

        double width = right - left;
        double height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        double r = Math.Min(cornerRadius, Math.Min(width, height) / 2.0);
        double outer = r + extent;

        GradientStopCollection stops = BuildFalloffStops(color, peakAlpha, r, extent);
        Color innerColor = stops[0].Color;

        // Corners: radial falloff around each arc centre, from the arc (distance r) out to r + extent.
        FillCorner(dc, stops, new Rect(left - extent, top - extent, outer, outer), new Point(left + r, top + r), outer);
        FillCorner(dc, stops, new Rect(right - r, top - extent, outer, outer), new Point(right - r, top + r), outer);
        FillCorner(dc, stops, new Rect(left - extent, bottom - r, outer, outer), new Point(left + r, bottom - r), outer);
        FillCorner(dc, stops, new Rect(right - r, bottom - r, outer, outer), new Point(right - r, bottom - r), outer);

        double innerW = width - (2 * r);
        double innerH = height - (2 * r);

        // Edges: linear falloff across the edge, from the arc-centre line (inner) to the fade end (outer).
        if (innerW > 0)
        {
            double x = left + r;
            FillEdge(dc, stops, new Rect(x, top - extent, innerW, outer), new Point(x, top + r), new Point(x, top - extent));
            FillEdge(dc, stops, new Rect(x, bottom - r, innerW, outer), new Point(x, bottom - r), new Point(x, bottom + extent));
        }

        if (innerH > 0)
        {
            double y = top + r;
            FillEdge(dc, stops, new Rect(left - extent, y, outer, innerH), new Point(left + r, y), new Point(left - extent, y));
            FillEdge(dc, stops, new Rect(right - r, y, outer, innerH), new Point(right - r, y), new Point(right + extent, y));
        }

        if (innerW > 0 && innerH > 0)
        {
            var center = new SolidColorBrush(innerColor);
            center.Freeze();
            dc.DrawRectangle(center, null, new Rect(left + r, top + r, innerW, innerH));
        }
    }

    private static void FillCorner(DrawingContext dc, GradientStopCollection stops, Rect area, Point center, double radius)
    {
        var brush = new RadialGradientBrush(stops)
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = center,
            GradientOrigin = center,
            RadiusX = radius,
            RadiusY = radius,
            SpreadMethod = GradientSpreadMethod.Pad
        };
        brush.Freeze();
        dc.DrawRectangle(brush, null, area);
    }

    private static void FillEdge(DrawingContext dc, GradientStopCollection stops, Rect area, Point inner, Point outer)
    {
        var brush = new LinearGradientBrush(stops, inner, outer)
        {
            MappingMode = BrushMappingMode.Absolute,
            SpreadMethod = GradientSpreadMethod.Pad
        };
        brush.Freeze();
        dc.DrawRectangle(brush, null, area);
    }

    /// <summary>
    /// Samples the blurred-edge profile from <c>d = -r</c> (inside the outline, at the arc centre)
    /// to <c>d = extent</c> (fully transparent). Offset 0 is the inner end, 1 the outer end.
    /// </summary>
    private static GradientStopCollection BuildFalloffStops(Color color, double peakAlpha, double r, double extent)
    {
        double sigma = extent / SigmaSpan;
        double span = r + extent;
        double tail = UpperTail(SigmaSpan);
        var stops = new GradientStopCollection(StopCount);

        for (int i = 0; i < StopCount; i++)
        {
            double t = i / (double)(StopCount - 1);
            double d = (t * span) - r; // signed distance from the shadow outline (positive = outside)
            double coverage = (UpperTail(d / sigma) - tail) / (1.0 - tail);
            coverage = Math.Clamp(coverage, 0.0, 1.0);

            Color c = color;
            c.ScA = (float)(peakAlpha * coverage);
            stops.Add(new GradientStop(c, t));
        }

        stops.Freeze();
        return stops;
    }

    /// <summary>Q(x) = P(Z &gt; x) for a standard normal: the coverage of a Gaussian-blurred edge.</summary>
    private static double UpperTail(double x) => 0.5 * Erfc(x / Math.Sqrt(2.0));

    /// <summary>Complementary error function (Numerical Recipes erfcc, |error| &lt; 1.2e-7).</summary>
    private static double Erfc(double x)
    {
        double z = Math.Abs(x);
        double t = 1.0 / (1.0 + (0.5 * z));

        // Horner evaluation of the Chebyshev-fitted polynomial in t.
        double poly = 0.17087277;
        poly = (poly * t) - 0.82215223;
        poly = (poly * t) + 1.48851587;
        poly = (poly * t) - 1.13520398;
        poly = (poly * t) + 0.27886807;
        poly = (poly * t) - 0.18628806;
        poly = (poly * t) + 0.09678418;
        poly = (poly * t) + 0.37409196;
        poly = (poly * t) + 1.00002368;
        poly = (poly * t) - 1.26551223;

        double ans = t * Math.Exp((-z * z) + poly);
        return x >= 0 ? ans : 2.0 - ans;
    }
}
