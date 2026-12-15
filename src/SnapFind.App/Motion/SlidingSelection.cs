using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SnapFind.App.Motion;

/// <summary>
/// A single selection highlight that glides between rows instead of each row toggling its own
/// background. The ListBox template must provide <c>PART_HighlightHost</c> (a Canvas behind the
/// ScrollViewer) containing <c>PART_SelectionHighlight</c>. Updates are coalesced at
/// <see cref="DispatcherPriority.Loaded"/> so rapid Results.Clear()+Add() cycles never flicker.
/// </summary>
public static class SlidingSelection
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SlidingSelection),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("SlidingSelectionState", typeof(State), typeof(SlidingSelection), new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox listBox || !(bool)e.NewValue) return;

        var state = new State();
        listBox.SetValue(StateProperty, state);

        listBox.SelectionChanged += (_, _) => Schedule(listBox, state);
        listBox.SizeChanged += (_, _) => Schedule(listBox, state);
        listBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Schedule(listBox, state)));
        listBox.IsVisibleChanged += (_, args) =>
        {
            if (!(bool)args.NewValue)
            {
                HideImmediately(state);
            }
            else
            {
                Schedule(listBox, state);
            }
        };
        listBox.Loaded += (_, _) => Schedule(listBox, state);
    }

    private static void Schedule(ListBox listBox, State state)
    {
        if (state.Pending) return;

        state.Pending = true;
        listBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            state.Pending = false;
            Update(listBox, state);
        });
    }

    private static void Update(ListBox listBox, State state)
    {
        if (!EnsureParts(listBox, state)) return;

        Canvas host = state.Host!;
        FrameworkElement highlight = state.Highlight!;
        TranslateTransform translate = state.Translate!;

        object? item = listBox.SelectedItem;
        var container = item is null ? null : listBox.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement;

        if (container is null || !container.IsVisible || container.ActualHeight <= 0 || !listBox.IsVisible)
        {
            FadeOut(state);
            return;
        }

        Rect bounds;
        try
        {
            bounds = container.TransformToVisual(host).TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        highlight.Width = bounds.Width;
        highlight.Height = bounds.Height;
        Animator.Settle(translate, TranslateTransform.XProperty, bounds.X);

        bool itemChanged = !ReferenceEquals(item, state.LastItem);
        state.LastItem = item;

        if (!state.Visible)
        {
            state.Visible = true;
            Animator.Settle(translate, TranslateTransform.YProperty, bounds.Y);
            if (MotionTokens.IsEnabled)
            {
                Animator.Animate(highlight, UIElement.OpacityProperty, null, 1, MotionTokens.Fast, MotionTokens.DecelerateMid);
            }
            else
            {
                Animator.Settle(highlight, UIElement.OpacityProperty, 1);
            }

            return;
        }

        Animator.Settle(highlight, UIElement.OpacityProperty, 1);

        if (itemChanged && MotionTokens.IsEnabled && Math.Abs(translate.Y - bounds.Y) > 0.5)
        {
            Animator.Animate(translate, TranslateTransform.YProperty, null, bounds.Y, MotionTokens.Normal, MotionTokens.DecelerateMax);
        }
        else if (!itemChanged && translate.HasAnimatedProperties)
        {
            // Layout moved underneath a running glide (e.g. ScrollIntoView): retarget it.
            Animator.Animate(translate, TranslateTransform.YProperty, null, bounds.Y, MotionTokens.Fast, MotionTokens.DecelerateMax);
        }
        else
        {
            Animator.Settle(translate, TranslateTransform.YProperty, bounds.Y);
        }
    }

    private static bool EnsureParts(ListBox listBox, State state)
    {
        if (state.Highlight is not null && state.Host is not null) return true;

        listBox.ApplyTemplate();
        if (listBox.Template?.FindName("PART_HighlightHost", listBox) is not Canvas host ||
            listBox.Template.FindName("PART_SelectionHighlight", listBox) is not FrameworkElement highlight)
        {
            return false;
        }

        var translate = new TranslateTransform();
        highlight.RenderTransform = translate;
        highlight.Opacity = 0;

        state.Host = host;
        state.Highlight = highlight;
        state.Translate = translate;
        return true;
    }

    private static void FadeOut(State state)
    {
        if (!state.Visible || state.Highlight is null) return;

        state.Visible = false;
        state.LastItem = null;
        if (MotionTokens.IsEnabled)
        {
            Animator.Animate(state.Highlight, UIElement.OpacityProperty, null, 0, MotionTokens.Faster, MotionTokens.AccelerateMin);
        }
        else
        {
            Animator.Settle(state.Highlight, UIElement.OpacityProperty, 0);
        }
    }

    private static void HideImmediately(State state)
    {
        state.Visible = false;
        state.LastItem = null;
        if (state.Highlight is not null)
        {
            Animator.Settle(state.Highlight, UIElement.OpacityProperty, 0);
        }
    }

    private sealed class State
    {
        public bool Pending;
        public bool Visible;
        public object? LastItem;
        public Canvas? Host;
        public FrameworkElement? Highlight;
        public TranslateTransform? Translate;
    }
}
