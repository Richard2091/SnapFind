using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Dialogs;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Platform.Win32.Threading;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class Win32PlatformTests
{
    [Fact]
    public void TrayIconHost_SetIcon_AcceptsIcoFramesAndRejectsMalformedData()
    {
        using var tray = new SystemTrayIconHost();

        Assert.True(tray.SetIcon(BuildIco(16, 32)));
        Assert.False(tray.SetIcon([]));
        Assert.False(tray.SetIcon([0, 0, 1, 0, 1, 0])); // directory claims a frame it does not contain

        byte[] lyingOffset = BuildIco(16);
        BitConverter.GetBytes(uint.MaxValue).CopyTo(lyingOffset, 6 + 12);
        Assert.False(tray.SetIcon(lyingOffset));

        // The shipped brand icons (embedded in SnapFind.App for the theme-following tray) must load too.
        foreach (string name in new[] { "SnapFind.Tray.Dark.ico", "SnapFind.Tray.Light.ico" })
        {
            using Stream? stream = typeof(SnapFind.App.MainWindow).Assembly.GetManifestResourceStream(name);
            Assert.NotNull(stream);
            byte[] ico = new byte[stream.Length];
            stream.ReadExactly(ico);
            Assert.True(tray.SetIcon(ico), name);
        }
    }

    /// <summary>Minimal .ico with one opaque 32-bit DIB frame per size.</summary>
    private static byte[] BuildIco(params int[] sizes)
    {
        var frames = sizes.Select(s =>
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
            w.Write(new byte[24]);
            for (int i = 0; i < s * s; i++) w.Write(0xFF336699u);
            w.Write(new byte[((s + 31) / 32) * 4 * s]);
            return ms.ToArray();
        }).ToArray();

        using var ico = new MemoryStream();
        using var iw = new BinaryWriter(ico);
        iw.Write((short)0); iw.Write((short)1); iw.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            iw.Write((byte)sizes[i]); iw.Write((byte)sizes[i]); iw.Write((short)0);
            iw.Write((short)1); iw.Write((short)32); iw.Write(frames[i].Length); iw.Write(offset);
            offset += frames[i].Length;
        }

        foreach (byte[] frame in frames) iw.Write(frame);
        return ico.ToArray();
    }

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

    [Theory]
    [InlineData(FileDialogKind.OpenFile, false, true)]
    [InlineData(FileDialogKind.OpenFile, true, false)]
    [InlineData(FileDialogKind.PickFolder, true, true)]
    [InlineData(FileDialogKind.PickFolder, false, false)]
    [InlineData(FileDialogKind.SaveFile, true, false)]
    [InlineData(FileDialogKind.SaveFile, false, false)]
    public void DialogJumpService_OnlyConfirmsCompatibleTargets(FileDialogKind kind, bool isDir, bool expected)
    {
        Assert.Equal(expected, DialogJumpService.IsConfirmationTarget(isDir, kind));
    }

    [Theory]
    [InlineData(FileDialogKind.OpenFile, "上传附件", "打开(&O)", true)]
    [InlineData(FileDialogKind.OpenFile, "Select file", "&Upload", true)]
    [InlineData(FileDialogKind.PickFolder, "Browse", "Select &Folder", true)]
    [InlineData(FileDialogKind.PickFolder, "另存为", "保存(&S)", false)]
    [InlineData(FileDialogKind.OpenFile, "Save As", "&Open", false)]
    [InlineData(FileDialogKind.OpenFile, "打开", "保存(&S)", false)]
    [InlineData(FileDialogKind.OpenFile, "Open", "选择文件夹", false)]
    [InlineData(FileDialogKind.OpenFile, "Custom", "OK", false)]
    [InlineData(FileDialogKind.PickFolder, "选择文件夹", "", false)]
    [InlineData(FileDialogKind.SaveFile, "Save", "Save", false)]
    public void DialogJumpService_RequiresMatchingLiveConfirmation(
        FileDialogKind kind, string title, string okButton, bool expected)
    {
        Assert.Equal(expected, FileDialogTracker.CanConfirmSelection(kind, title, okButton));
    }

    [Fact]
    public async Task DialogJumpService_RejectsInvalidConfirmationTargets()
    {
        using var sta = new StaWorkerQueue();
        var service = new DialogJumpService(sta);

        DialogJumpResult missing = await service.ConfirmTargetAsync(0, @"C:\Work\file.txt", false, FileDialogKind.OpenFile);
        DialogJumpResult relative = await service.ConfirmTargetAsync(1, "relative.txt", false, FileDialogKind.OpenFile);
        Assert.Equal(DialogJumpStatus.TimeoutFallbackCopyPath, missing.Status);
        Assert.Equal(DialogJumpStatus.TimeoutFallbackCopyPath, relative.Status);
    }

    [Theory]
    [InlineData(0x0003u, 100, 200, false, false, true)]  // EVENT_SYSTEM_FOREGROUND
    [InlineData(0x0003u, 999, 200, true, false, false)]  // Foreground on SnapFind's own sidebar
    [InlineData(0x8001u, 100, 200, false, false, false)] // EVENT_OBJECT_DESTROY unrelated HWND
    [InlineData(0x8001u, 200, 200, false, false, true)]  // EVENT_OBJECT_DESTROY active dialog
    [InlineData(0x800Bu, 100, 200, false, false, false)] // EVENT_OBJECT_LOCATIONCHANGE unrelated HWND
    [InlineData(0x800Bu, 200, 200, false, false, true)]  // EVENT_OBJECT_LOCATIONCHANGE active dialog
    [InlineData(0x8002u, 100, 200, false, false, false)] // EVENT_OBJECT_SHOW non-#32770
    [InlineData(0x8002u, 100, 200, false, true, true)]   // EVENT_OBJECT_SHOW #32770
    [InlineData(0x8002u, 200, 200, false, false, true)]  // EVENT_OBJECT_SHOW active dialog
    [InlineData(0x8003u, 100, 200, false, false, false)] // EVENT_OBJECT_HIDE unrelated HWND
    [InlineData(0x8003u, 200, 200, false, false, true)]  // EVENT_OBJECT_HIDE active dialog
    [InlineData(0x8003u, 200, 0, false, false, false)]   // EVENT_OBJECT_HIDE with no active dialog
    public void FileDialogTracker_ShouldReactToWinEvent_FiltersNoiseAndTracksDialog(
        uint eventType,
        long eventHwnd,
        long currentDialogHwnd,
        bool isOwnedWindow,
        bool isEventClassDialog,
        bool expected)
    {
        Assert.Equal(
            expected,
            FileDialogTracker.ShouldReactToWinEvent(
                eventType,
                (nint)eventHwnd,
                (nint)currentDialogHwnd,
                isOwnedWindow,
                isEventClassDialog));
    }

    [Theory]
    [InlineData("另存为文件 ...", "保存(S)", FileDialogKind.SaveFile)]
    [InlineData("Save As", "&Save", FileDialogKind.SaveFile)]
    [InlineData("打开", "打开(O)", FileDialogKind.OpenFile)]
    [InlineData("Select file to upload", "&Open", FileDialogKind.OpenFile)]
    [InlineData("选择文件夹", "选择文件夹", FileDialogKind.PickFolder)]
    [InlineData("Browse For Folder", "Select Folder", FileDialogKind.PickFolder)]
    public void FileDialogTracker_ClassifyDialogKind_DetectsOpenSaveAndFolder(string title, string okButton, FileDialogKind expected)
    {
        Assert.Equal(expected, FileDialogTracker.ClassifyDialogKind(title, okButton));
    }

    [Theory]
    [InlineData(true, true, false, false, true)]    // Vista+ open / save / pick-folder (DUIViewWndClassName)
    [InlineData(true, false, false, false, true)]   // DUIViewWndClassName alone is conclusive (enumeration stops early)
    [InlineData(false, true, false, true, true)]    // Classic Explorer-style GetOpenFileName (SHELLDLL_DefView + cmb13)
    [InlineData(false, false, false, false, false)] // TaskDialog (#32770 → DirectUIHWND) and MessageBox
    [InlineData(false, true, true, false, false)]   // PrintDlgEx: tabbed, printer list is a SHELLDLL_DefView
    [InlineData(false, true, true, true, false)]    // Tabbed property sheet even with an edit at 1148
    [InlineData(false, false, true, false, false)]  // Plain property sheet
    [InlineData(false, true, false, false, false)]  // Shell view without a file-name box
    public void FileDialogTracker_MatchesFileDialogLayout_OnlyAcceptsRealFileDialogs(
        bool hasDuiView,
        bool hasShellView,
        bool hasTabControl,
        bool hasFileNameBox,
        bool expected)
    {
        Assert.Equal(
            expected,
            FileDialogTracker.MatchesFileDialogLayout(hasDuiView, hasShellView, hasTabControl, hasFileNameBox));
    }

    [Fact]
    public async Task FileDialogTracker_StopThenRestart_CompletesCleanlyWithinTimeout()
    {
        using var tracker = new FileDialogTracker();
        tracker.Start();
        await Task.Delay(30);

        Task cycle = Task.Run(() =>
        {
            tracker.Stop();
            tracker.Stop();
            tracker.Start();
            tracker.Stop();
            tracker.Start();
        });
        Task completed = await Task.WhenAny(cycle, Task.Delay(2000));
        Assert.Same(cycle, completed);
        await cycle;
    }

    [Fact]
    public async Task FileDialogTracker_StartAndDispose_CompletesCleanlyWithinTimeout()
    {
        var tracker = new FileDialogTracker();
        tracker.Start();
        await Task.Delay(30);

        Task disposeTask = Task.Run(tracker.Dispose);
        Task completed = await Task.WhenAny(disposeTask, Task.Delay(1000));
        Assert.Same(disposeTask, completed);
        await disposeTask;
    }
}
