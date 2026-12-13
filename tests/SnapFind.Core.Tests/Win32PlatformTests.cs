using SnapFind.Platform.Win32.Dialogs;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Platform.Win32.Threading;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class Win32PlatformTests
{
    [Fact]
    public async Task StaWorkerQueue_RunsOnStaThread_AndEnforcesTimeoutWithDegradationLog()
    {
        using var sta = new StaWorkerQueue();

        ApartmentState apt = await sta.InvokeAsync(() => Thread.CurrentThread.GetApartmentState());
        Assert.Equal(ApartmentState.STA, apt);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await sta.InvokeAsync(
                () =>
                {
                    Thread.Sleep(250);
                    return 1;
                },
                TimeSpan.FromMilliseconds(50),
                "SlowComTest"));

        IReadOnlyList<string> logs = sta.GetRecentDegradationLogs();
        Assert.Contains(logs, l => l.Contains("STA_TIMEOUT", StringComparison.Ordinal) && l.Contains("SlowComTest", StringComparison.Ordinal));
    }

    [Fact]
    public void DockLayoutCalculator_Handles150DpiAndAutoFlipsLeftNearScreenEdge()
    {
        // 1920x1080 work area at 144 DPI (150% scale -> 1280x720 DIPs)
        var work = new RectInt(0, 0, 1920, 1080);

        // Dialog in middle -> docks cleanly on right edge
        var midDialog = new RectInt(300, 150, 1050, 750);
        DockLayoutResult rightDock = DockLayoutCalculator.ComputeSidebarRect(midDialog, work, dpi: 144, sidebarDipWidth: 264, gapDip: 5);
        Assert.False(rightDock.DockedOnLeft);
        Assert.Equal(705.0, rightDock.LeftDip); // 1050 / 1.5 + 5 = 705

        // Dialog near right edge -> insufficient right space -> auto flips to left!
        var edgeDialog = new RectInt(900, 150, 1800, 750);
        DockLayoutResult leftDock = DockLayoutCalculator.ComputeSidebarRect(edgeDialog, work, dpi: 144, sidebarDipWidth: 264, gapDip: 5);
        Assert.True(leftDock.DockedOnLeft);
        Assert.Equal(331.0, leftDock.LeftDip); // 900 / 1.5 - 5 - 264 = 331
    }

    [Theory]
    [InlineData("file:///D:/Work/%E7%94%B5%E5%BD%B1", true, @"D:\Work\电影")]
    [InlineData("file:///C:/", true, @"C:\")]
    [InlineData("https://example.com", false, "")]
    [InlineData("", false, "")]
    public void ExplorerWindowService_TryParseFileLocationUrl_DecodesUtf8LocalPaths(string url, bool expectedOk, string expectedPath)
    {
        bool ok = ExplorerWindowService.TryParseFileLocationUrl(url, out string path);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedPath, path);
    }

    [Theory]
    [InlineData("Orchid 交付稿.txt", true)]
    [InlineData("report.pdf", true)]
    [InlineData("", false)]
    [InlineData(@"C:\Work\file.txt", false)]
    [InlineData("docs/readme.md", false)]
    public void DialogJumpService_ShouldPreserveFilename_RejectsPathsAndEmpty(string input, bool expected)
    {
        Assert.Equal(expected, DialogJumpService.ShouldPreserveFilename(input));
    }

    [Theory]
    [InlineData("41477", true)]
    [InlineData("1001", false)]
    [InlineData("1148", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void DialogJumpService_IsAddressBarAutomationId_OnlyAllows41477(string? automationId, bool expected)
    {
        Assert.Equal(expected, DialogJumpService.IsAddressBarAutomationId(automationId));
    }
}
