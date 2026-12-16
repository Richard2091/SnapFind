using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFind.App.Views;
using SnapFind.Platform.Win32.Threading;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class ShadowLayoutTests
{
    [Theory]
    [InlineData(700, 106, 32, 24, 32, 40)]
    [InlineData(368, 220, 24, 18, 24, 30)]
    [InlineData(272, 180, 24, 18, 24, 30)]
    [InlineData(320, 420, 4, 18, 24, 30)]
    [InlineData(320, 420, 24, 18, 4, 30)]
    public async Task DetachedShadow_DoesNotChangeCardBoundsOrPaintBehindContent(
        int width, int height, int left, int top, int right, int bottom)
    {
        using var sta = new StaWorkerQueue();
        await sta.InvokeAsync(() =>
        {
            var pad = new Thickness(left, top, right, bottom);
            var extent = new Size(width, height);
            var card = new Border { Width = width, Height = height };
            using var host = new SoftShadowDecorator { SeparateWindow = true, Padding = pad, Child = card };
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(extent));

            Assert.Equal(extent, host.DesiredSize);
            Assert.Equal(extent, card.RenderSize);
            Assert.Equal(new Point(), card.TranslatePoint(new Point(), host));

            // 阴影层与仍使用内嵌阴影的弹出菜单共享同一个绘制器。
            using var shadow = new SoftShadowDecorator { Padding = pad };
            int w = width + left + right;
            int h = height + top + bottom;
            shadow.Measure(new Size(w, h));
            shadow.Arrange(new Rect(0, 0, w, h));
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(shadow);
            byte[] pixels = new byte[4 * w * h];
            bitmap.CopyPixels(pixels, 4 * w, 0);
            byte Alpha(int x, int y) => pixels[4 * (x + y * w) + 3];
            Assert.Equal(0, Alpha(0, 0));
            Assert.Equal(0, Alpha(w / 2, 0));
            Assert.Equal(0, Alpha(w / 2, h / 2));
            Assert.Equal(0, Alpha(w / 2, h - 1));
            Assert.InRange(Alpha(w / 2, top + height + 1), (byte)1, (byte)254);
        }, TimeSpan.FromSeconds(10));
    }
}
