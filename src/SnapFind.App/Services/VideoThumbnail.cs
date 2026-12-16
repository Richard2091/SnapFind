using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SnapFind.App.ViewModels;

namespace SnapFind.App.Services;

internal static class VideoThumbnail
{
    private const uint ThumbnailOnly = 0x08;

    public static ActionPreviewContent? Read(string path, int edge)
    {
        Guid iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, 0, ref iid, out var factory) < 0) return null;
        nint handle = 0;
        try
        {
            // Request a still image, never a generic fallback icon or a player.
            if (factory.GetImage(new Size(edge, edge), ThumbnailOnly, out handle) < 0 || handle == 0) return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return new("视频预览", image);
        }
        finally
        {
            if (handle != 0) _ = DeleteObject(handle);
            Marshal.ReleaseComObject(factory);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Size(int Width, int Height);

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(Size size, uint flags, out nint bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")]
    private static extern int DeleteObject(nint handle);
}
