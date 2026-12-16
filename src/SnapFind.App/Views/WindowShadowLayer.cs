using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using SnapFind.Platform.Win32;

namespace SnapFind.App.Views;

/// <summary>仅绘制阴影的透明工具窗。与内容窗分开，系统获取到的内容边界不含阴影。</summary>
internal sealed class WindowShadowLayer : IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsDisabled = 0x08000000;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExTransparent = 0x20;
    private const int WsExTopmost = 0x08;
    private readonly Window _window;
    private readonly SoftShadowDecorator _card;
    private readonly nint _ownerHandle;
    private readonly SoftShadowDecorator _shadow = new() { IsHitTestVisible = false };
    private HwndSource? _source;
    private bool _shown;

    public WindowShadowLayer(Window window, SoftShadowDecorator card)
    {
        _window = window;
        _card = card;
        _ownerHandle = new WindowInteropHelper(window).Handle;
        Bind(SoftShadowDecorator.ShadowColorProperty);
        Bind(SoftShadowDecorator.BlurRadiusProperty);
        Bind(SoftShadowDecorator.CornerRadiusProperty);
        Bind(SoftShadowDecorator.OffsetYProperty);
        Bind(UIElement.OpacityProperty);
        Bind(UIElement.RenderTransformProperty);
        _window.LocationChanged += Update;
        _window.SizeChanged += Update;
        _window.StateChanged += Update;
        _window.Activated += Update;
        _window.DpiChanged += Update;
        _window.IsVisibleChanged += VisibilityChanged;
        _window.Closed += Closed;
        Update();
    }

    private void Bind(DependencyProperty property)
        => _shadow.SetBinding(property, new Binding(property.Name) { Source = _card, Mode = BindingMode.OneWay });

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Update();

    internal void Update(object? sender = null, EventArgs? e = null)
    {
        if (!_window.IsVisible || _window.WindowState == WindowState.Minimized)
        {
            if (_shown && _source is not null) DwmBackdropHelper.HideShadow(_source.Handle);
            _shown = false;
            return;
        }

        if (!DwmBackdropHelper.TryGetWindowPixels(_ownerHandle, out int left, out int top, out int width, out int height))
            return;

        DpiScale dpi = VisualTreeHelper.GetDpi(_card);
        Thickness pad = _card.Padding;
        int x = (int)Math.Round(pad.Left * dpi.DpiScaleX);
        int y = (int)Math.Round(pad.Top * dpi.DpiScaleY);
        int w = width + x + (int)Math.Round(pad.Right * dpi.DpiScaleX);
        int h = height + y + (int)Math.Round(pad.Bottom * dpi.DpiScaleY);
        if (_source is null)
        {
            // 不设置所有者，否则系统会强制将阴影置于主体上方。使用真实屏幕像素定位。
            var options = new HwndSourceParameters(string.Empty, w, h)
            {
                WindowStyle = WsPopup | WsDisabled,
                ExtendedWindowStyle = WsExToolWindow | WsExNoActivate | WsExTransparent | WsExTopmost,
                PositionX = left - x,
                PositionY = top - y,
                UsesPerPixelOpacity = true
            };
            _source = new HwndSource(options) { SizeToContent = SizeToContent.Manual };
            _source.CompositionTarget.BackgroundColor = Colors.Transparent;
            _source.RootVisual = _shadow;
        }

        _shadow.Padding = pad;
        Point origin = _card.RenderTransformOrigin;
        _shadow.RenderTransformOrigin = new Point((x + width * origin.X) / w, (y + height * origin.Y) / h);
        _shown = DwmBackdropHelper.PositionShadow(_source.Handle, _ownerHandle, left - x, top - y, w, h);
        if (!_shown) DwmBackdropHelper.HideShadow(_source.Handle);
    }

    private void Closed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        _window.LocationChanged -= Update;
        _window.SizeChanged -= Update;
        _window.StateChanged -= Update;
        _window.Activated -= Update;
        _window.DpiChanged -= Update;
        _window.IsVisibleChanged -= VisibilityChanged;
        _window.Closed -= Closed;
        BindingOperations.ClearAllBindings(_shadow);
        _source?.Dispose();
        _source = null;
        _shadow.Dispose();
    }
}
