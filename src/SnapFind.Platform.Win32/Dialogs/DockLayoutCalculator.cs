namespace SnapFind.Platform.Win32.Dialogs;

public readonly record struct RectInt(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
}

public readonly record struct DockLayoutResult(
    double LeftDip,
    double TopDip,
    double WidthDip,
    double HeightDip,
    bool DockedOnLeft);

/// <summary>
/// Pure DPI-aware sidebar placement math: aligns flush against DWM extended frame bounds and flips left if clipped.
/// </summary>
public static class DockLayoutCalculator
{
    public const double DefaultSidebarWidth = 320.0;
    public const double MinSidebarWidth = 240.0;
    public const double MaxSidebarWidth = 560.0;

    public static double ClampSidebarWidth(double widthDip)
        => double.IsFinite(widthDip) ? Math.Clamp(widthDip, MinSidebarWidth, MaxSidebarWidth) : DefaultSidebarWidth;

    public static DockLayoutResult ComputeSidebarRect(
        RectInt dialogBoundsPx,
        RectInt monitorWorkPx,
        int dpi,
        double sidebarDipWidth = DefaultSidebarWidth,
        double gapDip = 5.0)
    {
        sidebarDipWidth = ClampSidebarWidth(sidebarDipWidth);
        double scale = Math.Max(96, dpi) / 96.0;

        double dlgLeft = dialogBoundsPx.Left / scale;
        double dlgTop = dialogBoundsPx.Top / scale;
        double dlgRight = dialogBoundsPx.Right / scale;
        double dlgHeight = dialogBoundsPx.Height / scale;

        double workLeft = monitorWorkPx.Left / scale;
        double workTop = monitorWorkPx.Top / scale;
        double workRight = monitorWorkPx.Right / scale;
        double workBottom = monitorWorkPx.Bottom / scale;

        double rightSpace = workRight - dlgRight;
        double leftSpace = dlgLeft - workLeft;
        bool dockLeft = rightSpace < (sidebarDipWidth + gapDip + 6.0) && leftSpace >= (sidebarDipWidth + gapDip + 6.0);

        double leftDip = dockLeft
            ? dlgLeft - gapDip - sidebarDipWidth
            : dlgRight + gapDip;

        // Clamp within horizontal work area if dialog nearly fills screen.
        if (leftDip + sidebarDipWidth > workRight - 4.0)
        {
            leftDip = Math.Max(workLeft + 4.0, workRight - sidebarDipWidth - 4.0);
        }

        if (leftDip < workLeft + 4.0)
        {
            leftDip = workLeft + 4.0;
        }

        double maxHeight = Math.Max(220.0, workBottom - workTop - 16.0);
        double heightDip = Math.Clamp(dlgHeight, 260.0, maxHeight);
        double topDip = Math.Clamp(dlgTop, workTop + 4.0, Math.Max(workTop + 4.0, workBottom - heightDip - 4.0));

        return new DockLayoutResult(
            Math.Round(leftDip, 1),
            Math.Round(topDip, 1),
            sidebarDipWidth,
            Math.Round(heightDip, 1),
            dockLeft);
    }
}
