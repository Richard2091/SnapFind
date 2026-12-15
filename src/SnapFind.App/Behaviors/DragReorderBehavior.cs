using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapFind.App.Behaviors;

public sealed class ItemMovedEventArgs : RoutedEventArgs
{
    public ItemMovedEventArgs(RoutedEvent routedEvent, object source, int oldIndex, int newIndex)
        : base(routedEvent, source)
    {
        OldIndex = oldIndex;
        NewIndex = newIndex;
    }

    public int OldIndex { get; }
    public int NewIndex { get; }

    protected override void InvokeEventHandler(Delegate genericHandler, object genericTarget)
    {
        if (genericHandler is EventHandler<ItemMovedEventArgs> handler)
        {
            handler(genericTarget, this);
            return;
        }

        base.InvokeEventHandler(genericHandler, genericTarget);
    }
}

/// <summary>
/// Attached drag-to-reorder for a vertical <see cref="ItemsControl"/>. Shows an accent insertion line while dragging,
/// auto-scrolls the enclosing <see cref="ScrollViewer"/>, and raises <see cref="ItemMovedEvent"/> on drop so the
/// owner (view model) applies and persists the move. Drags never cross between two different lists.
/// </summary>
public static class DragReorder
{
    private const string PayloadFormat = "SnapFind.DragReorder.Payload";
    private const double AutoScrollMargin = 28;
    private const double AutoScrollStep = 14;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(DragReorder),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly RoutedEvent ItemMovedEvent = EventManager.RegisterRoutedEvent(
        "ItemMoved",
        RoutingStrategy.Bubble,
        typeof(EventHandler<ItemMovedEventArgs>),
        typeof(DragReorder));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State",
        typeof(DragState),
        typeof(DragReorder));

    public static bool GetIsEnabled(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsEnabledProperty);
    }

    public static void SetIsEnabled(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsEnabledProperty, value);
    }

    public static void AddItemMovedHandler(DependencyObject element, EventHandler<ItemMovedEventArgs> handler)
        => (element as UIElement)?.AddHandler(ItemMovedEvent, handler);

    public static void RemoveItemMovedHandler(DependencyObject element, EventHandler<ItemMovedEventArgs> handler)
        => (element as UIElement)?.RemoveHandler(ItemMovedEvent, handler);

    private sealed class DragState
    {
        public Point StartPoint;
        public int SourceIndex = -1;
        public FrameworkElement? SourceContainer;
        public InsertionAdorner? Adorner;
        public bool IsDragging;
    }

    private sealed record DragPayload(ItemsControl Owner, int SourceIndex);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ItemsControl list) return;

        list.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
        list.PreviewMouseMove -= OnPreviewMouseMove;
        list.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
        list.DragOver -= OnDragOver;
        list.DragLeave -= OnDragLeave;
        list.Drop -= OnDrop;

        if (e.NewValue is true)
        {
            list.AllowDrop = true;
            list.SetValue(StateProperty, new DragState());
            list.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
            list.PreviewMouseMove += OnPreviewMouseMove;
            list.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
            list.DragOver += OnDragOver;
            list.DragLeave += OnDragLeave;
            list.Drop += OnDrop;
        }
        else
        {
            list.ClearValue(StateProperty);
        }
    }

    private static DragState? GetState(ItemsControl list) => list.GetValue(StateProperty) as DragState;

    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ItemsControl list || GetState(list) is not { } state) return;

        state.SourceIndex = -1;
        state.SourceContainer = null;

        DependencyObject? origin = AsVisual(e.OriginalSource as DependencyObject);
        if (origin is null || IsInteractive(origin, list)) return;

        if (list.ContainerFromElement(origin) is FrameworkElement container)
        {
            state.SourceIndex = list.ItemContainerGenerator.IndexFromContainer(container);
            state.SourceContainer = container;
            state.StartPoint = e.GetPosition(list);
        }
    }

    private static void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ItemsControl list && GetState(list) is { } state)
        {
            state.SourceIndex = -1;
            state.SourceContainer = null;
        }
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ItemsControl list || GetState(list) is not { } state) return;
        if (e.LeftButton != MouseButtonState.Pressed || state.SourceIndex < 0 || state.IsDragging || state.SourceContainer is null) return;

        Vector delta = e.GetPosition(list) - state.StartPoint;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        FrameworkElement container = state.SourceContainer;
        state.IsDragging = true;
        container.Opacity = 0.45;
        try
        {
            var data = new DataObject(PayloadFormat, new DragPayload(list, state.SourceIndex));
            DragDrop.DoDragDrop(list, data, DragDropEffects.Move);
        }
        finally
        {
            container.Opacity = 1;
            RemoveAdorner(list, state);
            state.IsDragging = false;
            state.SourceIndex = -1;
            state.SourceContainer = null;
        }
    }

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        if (sender is not ItemsControl list || GetState(list) is not { } state) return;
        e.Handled = true;

        if (!TryGetPayload(e, list, out _))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        ComputeInsertionIndex(list, e.GetPosition(list), out double lineY);
        ShowAdorner(list, state, lineY);
        AutoScroll(list, e);
        e.Effects = DragDropEffects.Move;
    }

    private static void OnDragLeave(object sender, DragEventArgs e)
    {
        if (sender is not ItemsControl list || GetState(list) is not { } state) return;

        // DragLeave also bubbles up when the cursor moves between child elements; only clear when truly outside.
        Point p = e.GetPosition(list);
        if (p.X < 0 || p.Y < 0 || p.X > list.ActualWidth || p.Y > list.ActualHeight)
        {
            RemoveAdorner(list, state);
        }
    }

    private static void OnDrop(object sender, DragEventArgs e)
    {
        if (sender is not ItemsControl list || GetState(list) is not { } state) return;
        e.Handled = true;
        RemoveAdorner(list, state);

        if (!TryGetPayload(e, list, out DragPayload? payload)) return;

        int insertion = ComputeInsertionIndex(list, e.GetPosition(list), out _);
        int newIndex = insertion > payload.SourceIndex ? insertion - 1 : insertion;
        if (newIndex == payload.SourceIndex) return;

        int oldIndex = payload.SourceIndex;
        // Defer until DoDragDrop has unwound so the owner can safely rebuild the bound collection.
        _ = list.Dispatcher.InvokeAsync(() => list.RaiseEvent(new ItemMovedEventArgs(ItemMovedEvent, list, oldIndex, newIndex)));
    }

    private static bool TryGetPayload(DragEventArgs e, ItemsControl list, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DragPayload? payload)
    {
        payload = e.Data.GetDataPresent(PayloadFormat) ? e.Data.GetData(PayloadFormat) as DragPayload : null;
        if (payload is null || !ReferenceEquals(payload.Owner, list))
        {
            payload = null;
            return false;
        }

        return true;
    }

    /// <summary>Index the dragged item would be inserted before (Items.Count = append), plus the Y for the indicator.</summary>
    private static int ComputeInsertionIndex(ItemsControl list, Point position, out double lineY)
    {
        lineY = 0;
        Rect? last = null;
        int count = list.Items.Count;
        for (int i = 0; i < count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container || !container.IsVisible)
            {
                continue;
            }

            Rect bounds = container.TransformToAncestor(list).TransformBounds(new Rect(container.RenderSize));
            if (position.Y < bounds.Top + (bounds.Height / 2))
            {
                lineY = i == 0 ? bounds.Top + 1 : bounds.Top - 3;
                return i;
            }

            last = bounds;
        }

        lineY = last is { } r ? r.Bottom - 3 : 0;
        return count;
    }

    private static void ShowAdorner(ItemsControl list, DragState state, double lineY)
    {
        if (state.Adorner is null)
        {
            AdornerLayer? layer = AdornerLayer.GetAdornerLayer(list);
            if (layer is null) return;

            state.Adorner = new InsertionAdorner(list);
            layer.Add(state.Adorner);
        }

        state.Adorner.Update(lineY);
    }

    private static void RemoveAdorner(ItemsControl list, DragState state)
    {
        if (state.Adorner is null) return;
        AdornerLayer.GetAdornerLayer(list)?.Remove(state.Adorner);
        state.Adorner = null;
    }

    private static void AutoScroll(ItemsControl list, DragEventArgs e)
    {
        ScrollViewer? viewer = FindAncestor<ScrollViewer>(list);
        if (viewer is null) return;

        double y = e.GetPosition(viewer).Y;
        if (y < AutoScrollMargin)
        {
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset - AutoScrollStep);
        }
        else if (y > viewer.ActualHeight - AutoScrollMargin)
        {
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + AutoScrollStep);
        }
    }

    private static bool IsInteractive(DependencyObject origin, ItemsControl stop)
    {
        for (DependencyObject? d = origin; d is not null && !ReferenceEquals(d, stop); d = GetParent(d))
        {
            if (d is ButtonBase or TextBoxBase or Selector) return true;
        }

        return false;
    }

    private static DependencyObject? AsVisual(DependencyObject? d)
    {
        while (d is not null and not Visual)
        {
            d = LogicalTreeHelper.GetParent(d);
        }

        return d;
    }

    private static DependencyObject? GetParent(DependencyObject d)
        => d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private static T? FindAncestor<T>(DependencyObject start)
        where T : DependencyObject
    {
        for (DependencyObject? d = GetParent(start); d is not null; d = GetParent(d))
        {
            if (d is T match) return match;
        }

        return null;
    }

    private sealed class InsertionAdorner : Adorner
    {
        private double _lineY;

        public InsertionAdorner(UIElement adornedElement)
            : base(adornedElement)
        {
            IsHitTestVisible = false;
        }

        public void Update(double lineY)
        {
            if (Math.Abs(_lineY - lineY) < 0.5 && _lineY != 0) return;
            _lineY = lineY;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            Brush brush = (AdornedElement as FrameworkElement)?.TryFindResource("SfAccentBrush") as Brush ?? Brushes.DodgerBlue;
            var pen = new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double width = AdornedElement.RenderSize.Width;

            drawingContext.DrawEllipse(null, pen, new Point(6, _lineY), 3, 3);
            drawingContext.DrawLine(pen, new Point(9, _lineY), new Point(Math.Max(10, width - 6), _lineY));
        }
    }
}
