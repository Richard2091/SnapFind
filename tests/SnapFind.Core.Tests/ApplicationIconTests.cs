using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using SnapFind.App.Services;
using SnapFind.Platform.Win32.Threading;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class ApplicationIconTests
{
    [Fact]
    public async Task ApplicationShortcut_PreservesCustomIconAndDoesNotShareFileCache()
    {
        string dir = Directory.CreateTempSubdirectory("SnapFind-Icons-").FullName;
        try
        {
            string icon = Path.Combine(dir, "自定义.ico");
            string link = Path.Combine(dir, "示例.lnk");
            WriteTestIcon(icon);
            using var sta = new StaWorkerQueue();
            await sta.InvokeAsync(() =>
            {
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                object shortcut = ((dynamic)shell).CreateShortcut(link);
                try
                {
                    ((dynamic)shortcut).TargetPath = Environment.ProcessPath;
                    ((dynamic)shortcut).IconLocation = icon + ",0";
                    ((dynamic)shortcut).Save();
                }
                finally
                {
                    Marshal.ReleaseComObject(shortcut);
                    Marshal.ReleaseComObject(shell);
                }
            }, TimeSpan.FromSeconds(5));

            using var cache = new WpfIconCache();
            var file = await ReadAsync(cache, link, false);
            var app = await ReadAsync(cache, link, true);
            Assert.Same(app, await cache.GetIconAsync(link, false, true));
            Assert.Same(file, await cache.GetIconAsync(link, false));
            Assert.NotSame(file, app);
            Assert.True(app.IsFrozen);
            Assert.True(app.PixelWidth >= 26);
            // 纯色自定义图标的左下角也必须保持原色，不能混入快捷方式覆盖层。
            // 系统列表会按显示器缩放重采样，颜色分量允许少量舍入误差。
            Assert.All(Pixels(app).Chunk(4), pixel =>
            {
                Assert.InRange(Math.Abs(pixel[0] - 0xB3), 0, 5);
                Assert.InRange(Math.Abs(pixel[1] - 0x5A), 0, 5);
                Assert.InRange(Math.Abs(pixel[2] - 0xE1), 0, 5);
                Assert.InRange(Math.Abs(pixel[3] - 0xFF), 0, 5);
            });
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void WriteTestIcon(string path)
    {
        using var writer = new BinaryWriter(File.Create(path));
        const int size = 32;
        writer.Write((short)0);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write((byte)size);
        writer.Write((byte)size);
        writer.Write((short)0);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(40 + size * size * 4 + size * 4);
        writer.Write(22);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(new byte[24]);
        for (int pixel = 0; pixel < size * size; pixel++) writer.Write(0xFFE15AB3u);
        writer.Write(new byte[size * 4]);
    }

    private static async Task<BitmapSource> ReadAsync(WpfIconCache cache, string path, bool application)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (await cache.GetIconAsync(path, false, application) is BitmapSource source) return source;
        }
        throw new InvalidOperationException("未取得图标");
    }

    private static byte[] Pixels(BitmapSource image)
    {
        int stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
        byte[] bytes = new byte[stride * image.PixelHeight];
        image.CopyPixels(bytes, stride, 0);
        return bytes;
    }
}
