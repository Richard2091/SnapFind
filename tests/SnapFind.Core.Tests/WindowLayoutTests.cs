using SnapFind.Core.Settings;
using SnapFind.Platform.Win32.Dialogs;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class WindowLayoutTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"SnapFind_Layout_{Guid.NewGuid():N}");

    public WindowLayoutTests()
    {
        Directory.CreateDirectory(_dir);
    }

    private string LayoutPath => Path.Combine(_dir, "window-layout.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Store_MissingFile_LoadsDefaults()
    {
        var store = new WindowLayoutStore(LayoutPath);

        WindowLayout layout = store.Load();

        Assert.Equal(new WindowLayout(), layout);
        Assert.Null(layout.Launcher.Width);
        Assert.Null(layout.QuickSwitch.Width);
        Assert.False(layout.Settings.Maximized);
    }

    [Fact]
    public void Store_Update_RoundTripsThroughFile()
    {
        var store = new WindowLayoutStore(LayoutPath);
        store.Load();

        store.Update(l => l with
        {
            Launcher = new LauncherLayout { Left = -1520.26, Top = 180, Width = 820, ResultsHeight = 452.04 },
            Settings = new SettingsWindowLayout { Left = 40, Top = 60, Width = 1000, Height = 700, Maximized = true },
            QuickSwitch = new QuickSwitchLayout { Width = 312 }
        });

        Assert.True(File.Exists(LayoutPath));
        Assert.False(File.Exists(LayoutPath + ".tmp"));

        WindowLayout reloaded = new WindowLayoutStore(LayoutPath).Load();
        Assert.Equal(store.Current, reloaded);
        Assert.Equal(-1520.3, reloaded.Launcher.Left); // rounded to 0.1 DIP, negative coordinates kept (left monitor)
        Assert.Equal(452.0, reloaded.Launcher.ResultsHeight);
        Assert.True(reloaded.Settings.Maximized);
        Assert.Equal(312, reloaded.QuickSwitch.Width);
    }

    [Fact]
    public void Store_Update_DropsInvalidSizesAndCoordinates()
    {
        var store = new WindowLayoutStore(LayoutPath);

        store.Update(l => l with
        {
            Launcher = new LauncherLayout { Left = double.NaN, Top = double.PositiveInfinity, Width = -20, ResultsHeight = 0 },
            QuickSwitch = new QuickSwitchLayout { Width = double.NaN }
        });

        Assert.Equal(new WindowLayout(), store.Current);
    }

    [Fact]
    public void Store_Update_SkipsWriteWhenNothingChanged()
    {
        var store = new WindowLayoutStore(LayoutPath);
        store.Update(l => l with { QuickSwitch = new QuickSwitchLayout { Width = 300 } });
        File.Delete(LayoutPath);

        store.Update(l => l with { QuickSwitch = l.QuickSwitch with { Width = 300 } });

        Assert.False(File.Exists(LayoutPath));
    }

    [Fact]
    public void Store_CorruptFile_FallsBackToDefaults()
    {
        File.WriteAllText(LayoutPath, "{ \"launcher\": { \"width\": ");

        WindowLayout layout = new WindowLayoutStore(LayoutPath).Load();

        Assert.Equal(new WindowLayout(), layout);
    }

    [Fact]
    public void Store_Load_ToleratesCommentsAndDropsNegativeSizes()
    {
        File.WriteAllText(LayoutPath, """
            {
              // hand-edited
              "launcher": { "left": 10, "width": -5, },
              "quickSwitch": { "width": 280 },
            }
            """);

        WindowLayout layout = new WindowLayoutStore(LayoutPath).Load();

        Assert.Equal(10, layout.Launcher.Left);
        Assert.Null(layout.Launcher.Width);
        Assert.Equal(280, layout.QuickSwitch.Width);
    }

    [Theory]
    [InlineData(100, DockLayoutCalculator.MinSidebarWidth)]
    [InlineData(9999, DockLayoutCalculator.MaxSidebarWidth)]
    [InlineData(double.NaN, DockLayoutCalculator.DefaultSidebarWidth)]
    [InlineData(333, 333)]
    public void DockLayoutCalculator_ClampSidebarWidth(double input, double expected)
    {
        Assert.Equal(expected, DockLayoutCalculator.ClampSidebarWidth(input));
    }

    [Fact]
    public void DockLayoutCalculator_UsesCustomWidthForDockAndFlip()
    {
        // 1920x1080 work area at 144 DPI (150% scale -> 1280x720 DIPs)
        var work = new RectInt(0, 0, 1920, 1080);

        DockLayoutResult rightDock = DockLayoutCalculator.ComputeSidebarRect(new RectInt(300, 150, 1050, 750), work, dpi: 144, sidebarDipWidth: 320);
        Assert.False(rightDock.DockedOnLeft);
        Assert.Equal(320, rightDock.WidthDip);
        Assert.Equal(705.0, rightDock.LeftDip); // 1050 / 1.5 + 5

        // A wider sidebar keeps its right edge facing the dialog when it flips to the left.
        DockLayoutResult leftDock = DockLayoutCalculator.ComputeSidebarRect(new RectInt(900, 150, 1800, 750), work, dpi: 144, sidebarDipWidth: 320);
        Assert.True(leftDock.DockedOnLeft);
        Assert.Equal(320, leftDock.WidthDip);
        Assert.Equal(275.0, leftDock.LeftDip); // 900 / 1.5 - 5 - 320

        DockLayoutResult clamped = DockLayoutCalculator.ComputeSidebarRect(new RectInt(300, 150, 1050, 750), work, dpi: 144, sidebarDipWidth: 50);
        Assert.Equal(DockLayoutCalculator.MinSidebarWidth, clamped.WidthDip);
    }
}
