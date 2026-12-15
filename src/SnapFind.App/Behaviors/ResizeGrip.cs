using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapFind.App.Behaviors;

[Flags]
public enum ResizeEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8
}

/// <summary>
/// A window that interprets drags on its <see cref="ResizeGrip"/> strips. The host decides what a drag means
/// (the launcher's bottom edge sets the results height, Quick Switch only exposes its outer edge, …).
/// </summary>
public interface IResizeGripHost
{
    void BeginGripResize(ResizeEdges edges);

    /// <summary>Total cursor travel since the drag started, in device-independent pixels.</summary>
    void UpdateGripResize(ResizeEdges edges, Vector totalDelta);

    void EndGripResize(ResizeEdges edges);
}

/// <summary>
/// Turns any element into a resize handle for a chromeless window (<c>WindowStyle="None"</c> +
/// <c>AllowsTransparency</c>, where the OS draws no sizing border):
/// <c>&lt;Border behaviors:ResizeGrip.Edges="Right" Background="#01000000" /&gt;</c>.
/// </summary>
/// <remarks>
/// The handle needs a non-zero alpha fill: fully transparent pixels of a layered window are click-through.
/// Deltas are measured in screen space, so a handle that moves with the window (left/top edges) stays stable.
/// </remarks>
public static class ResizeGrip
{
    public static readonly DependencyProperty EdgesProperty = DependencyProperty.RegisterAttached(
        "Edges",
        typeof(ResizeEdges),
        typeof(ResizeGrip),
        new PropertyMetadata(ResizeEdges.None, OnEdgesChanged));

    private static readonly DependencyProperty DragOriginProperty = DependencyProperty.RegisterAttached(
        "DragOrigin",
        typeof(Point?),
        typeof(ResizeGrip),
        new PropertyMetadata(null));

    public static ResizeEdges GetEdges(DependencyObject element) => (ResizeEdges)element.GetValue(EdgesProperty);

    public static void SetEdges(DependencyObject element, ResizeEdges value) => element.SetValue(EdgesProperty, value);

    private static void OnEdgesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.MouseLeftButtonDown -= OnMouseLeftButtonDown;
        element.MouseMove -= OnMouseMove;
        element.MouseLeftButtonUp -= OnMouseLeftButtonUp;
        element.LostMouseCapture -= OnLostMouseCapture;

        var edges = (ResizeEdges)e.NewValue;
        if (edges == ResizeEdges.None)
        {
            element.ClearValue(FrameworkElement.CursorProperty);
            return;
        }

        element.Cursor = CursorFor(edges);
        element.MouseLeftButtonDown += OnMouseLeftButtonDown;
        element.MouseMove += OnMouseMove;
        element.MouseLeftButtonUp += OnMouseLeftButtonUp;
        element.LostMouseCapture += OnLostMouseCapture;
    }

    private static Cursor CursorFor(ResizeEdges edges)
    {
        bool horizontal = (edges & (ResizeEdges.Left | ResizeEdges.Right)) != 0;
        bool vertical = (edges & (ResizeEdges.Top | ResizeEdges.Bottom)) != 0;
        if (horizontal && vertical)
        {
            bool mainDiagonal = edges.HasFlag(ResizeEdges.Left) == edges.HasFlag(ResizeEdges.Top);
            return mainDiagonal ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }

        return horizontal ? Cursors.SizeWE : Cursors.SizeNS;
    }

    private static IResizeGripHost? HostOf(FrameworkElement element) => Window.GetWindow(element) as IResizeGripHost;

    private static Point ScreenDip(FrameworkElement element, MouseEventArgs e)
    {
        Point screenPx = element.PointToScreen(e.GetPosition(element));
        DpiScale dpi = VisualTreeHelper.GetDpi(element);
        return new Point(screenPx.X / dpi.DpiScaleX, screenPx.Y / dpi.DpiScaleY);
    }

    private static void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (HostOf(element) is not { } host || !element.CaptureMouse())
        {
            return;
        }

        element.SetValue(DragOriginProperty, ScreenDip(element, e));
        host.BeginGripResize(GetEdges(element));
        e.Handled = true;
    }

    private static void OnMouseMove(object sender, MouseEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.GetValue(DragOriginProperty) is not Point origin || !element.IsMouseCaptured || HostOf(element) is not { } host)
        {
            return;
        }

        host.UpdateGripResize(GetEdges(element), ScreenDip(element, e) - origin);
    }

    private static void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture(); // ends the drag via LostMouseCapture
            e.Handled = true;
        }
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.GetValue(DragOriginProperty) is not Point)
        {
            return;
        }

        element.ClearValue(DragOriginProperty);
        HostOf(element)?.EndGripResize(GetEdges(element));
    }
}
