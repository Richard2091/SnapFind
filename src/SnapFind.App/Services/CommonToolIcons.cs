using System.Windows;
using System.Windows.Media;
using SnapFind.Core.Plugins;

namespace SnapFind.App.Services;

/// <summary>Small vector tiles, shared by the launcher and preference list at any DPI.</summary>
public static class CommonToolIcons
{
    private static readonly Dictionary<string, DrawingImage> Icons =
        CommonToolRegistry.BuiltIns.ToDictionary(tool => tool.Id, tool => Draw(tool.Id), StringComparer.Ordinal);
    private static readonly DrawingImage Extension = Draw("plugin");

    public static ImageSource Get(string id) => Icons.GetValueOrDefault(id, Extension);

    public static ImageSource? ForResult(string key) => key switch
    {
        "sys:settings" => Get("opt"),
        _ when key.StartsWith("sys:tool:", StringComparison.Ordinal) => Get(key["sys:tool:".Length..]),
        _ => null
    };

    private static DrawingImage Draw(string id)
    {
        (int color, string lines) = id switch
        {
            "cmd" or "cmda" => (0x30394E, "M5,8 L9,12 5,16 M11,16 H16"),
            "psh" or "psha" => (0x2067C7, "M8,6 L13,11 6,16 M12,16 H17"),
            "hosts" => (0x067E83, "M5,6 H19 V10 H5 Z M8,8 H9 M12,10 V14 M5,16 H19 M6,14 V18 M18,14 V18 M12,14 V18"),
            "taskmgr" => (0x0979B3, "M5,6 V18 H19 M5,14 L9,10 12,13 16,6 19,9"),
            "notepad" => (0x1781AD, "M6,6 H18 V19 H6 Z M9,4 V7 M15,4 V7 M9,10 H15 M9,13 H15 M9,16 H12"),
            "calc" => (0x4756A1, "M6,5 H18 V9 H6 Z M6,13 H7 M11,13 H12 M17,13 V18 M6,18 H7 M11,18 H12"),
            "opt" => (0x566582, "M5,8 H8 M12,8 H19 M5,16 H12 M16,16 H19 M8,8 A2,2 0 1 0 12,8 A2,2 0 1 0 8,8 M12,16 A2,2 0 1 0 16,16 A2,2 0 1 0 12,16"),
            "uninstall" => (0x9350A4, "M5,8 L12,4 19,8 12,12 Z M5,8 V16 L12,20 V12 M19,8 V12 M15,17 H20"),
            "connections" => (0x157763, "M4,5 H12 V11 H4 Z M8,11 V15 H12 M13,13 H20 V18 H13 Z M16,18 V20 M14,20 H18"),
            _ => (0x596780, "M5,5 H10 V10 H5 Z M14,5 H19 V10 H14 Z M5,14 H10 V19 H5 Z M14,16.5 H19 M16.5,14 V19")
        };
        var tile = new DrawingGroup();
        using (DrawingContext dc = tile.Open())
        {
            var background = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            dc.DrawRoundedRectangle(background, null, new Rect(1, 1, 22, 22), 5, 5);
            var stroke = new Pen(Brushes.White, 1.65)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(null, stroke, Geometry.Parse(lines));
            if (id is "cmda" or "psha")
            {
                dc.DrawGeometry(Brushes.Gold, new Pen(Brushes.White, 0.9),
                    Geometry.Parse("M18.5,12 L23.5,14 V17 Q23.5,21 18.5,23.5 Q13.5,21 13.5,17 V14 Z"));
                dc.DrawGeometry(Brushes.RoyalBlue, null,
                    Geometry.Parse("M18.5,12.6 L23,14.4 V17.3 H18.5 V23 Q14,20.6 14,17.3 H18.5 Z"));
            }
        }

        var image = new DrawingImage(tile);
        image.Freeze();
        return image;
    }
}
