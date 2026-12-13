using System.Windows.Automation;
using SnapFind.Platform.Win32.Hooks;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class HookAndExplorerTests
{
    [Theory]
    [InlineData("CabinetWClass", "DirectUIHWND", true)]
    [InlineData("CabinetWClass", "SysListView32", true)]
    [InlineData("Progman", "SysListView32", true)]
    [InlineData("WorkerW", "SysListView32", true)]
    [InlineData("CabinetWClass", "Edit", false)]
    [InlineData("CabinetWClass", "SearchEditBoxWrapperClass", false)]
    [InlineData("CabinetWClass", "SysTreeView32", false)]
    [InlineData("Notepad", "Edit", false)]
    public void ExplorerFocusGuard_IsEligibleFocus_EnforcesStrictWhitelist(string fgClass, string focusClass, bool expected)
    {
        Assert.Equal(expected, ExplorerFocusGuard.IsEligibleFocus(fgClass, focusClass));
    }

    [Fact]
    public void DirectTypeKeyBuffer_PreservesFifoOrderDuringTransition()
    {
        var buffer = new DirectTypeKeyBuffer();
        Assert.False(buffer.TryEnqueueDuringTransition('x'));

        buffer.StartTransition('d');
        Assert.True(buffer.IsTransitioning);
        Assert.True(buffer.TryEnqueueDuringTransition('y'));
        Assert.True(buffer.TryEnqueueDuringTransition('2'));

        string drained = buffer.CompleteTransitionAndDrain();
        Assert.Equal("dy2", drained);
        Assert.False(buffer.IsTransitioning);
    }

    [Fact]
    public void DirectTypeKeyBuffer_TryBackspaceDuringTransition_PopsLifoAndRemainsArmed()
    {
        var buffer = new DirectTypeKeyBuffer();
        Assert.False(buffer.TryBackspaceDuringTransition());

        buffer.StartTransition('y');
        Assert.True(buffer.TryEnqueueDuringTransition('a'));
        Assert.True(buffer.TryBackspaceDuringTransition());
        Assert.True(buffer.TryBackspaceDuringTransition());
        // Even once buffer becomes empty during transition, backspace stays swallowed while transitioning
        Assert.True(buffer.TryBackspaceDuringTransition());
        Assert.True(buffer.TryEnqueueDuringTransition('k'));

        Assert.Equal("k", buffer.CompleteTransitionAndDrain());
        Assert.False(buffer.TryBackspaceDuringTransition());
    }

    [Fact]
    public void DoubleClickTracker_ValidatesIntervalAndJitterBounds()
    {
        var tracker = new DoubleClickTracker();

        // First click arms tracker
        Assert.False(tracker.RegisterClick(500, 400, 1000, 500, 2, 2));
        // Second click within time & pixel radius -> double click!
        Assert.True(tracker.RegisterClick(501, 402, 1250, 500, 2, 2));

        // Too far in pixels -> resets instead of firing
        Assert.False(tracker.RegisterClick(500, 400, 2000, 500, 2, 2));
        Assert.False(tracker.RegisterClick(510, 400, 2100, 500, 2, 2));

        // Too late in time -> resets instead of firing
        Assert.False(tracker.RegisterClick(100, 100, 3000, 500, 2, 2));
        Assert.False(tracker.RegisterClick(100, 100, 3600, 500, 2, 2));
    }

    [Fact]
    public void ExplorerBlankHitTester_AcceptsBlankContainersAndRejectsItemsAndChrome()
    {
        Assert.True(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.List, "UIItemsView"));
        Assert.True(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.List, "SysListView32"));
        Assert.True(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.Pane, "DirectUIHWND"));

        Assert.False(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.ListItem, "UIItem"));
        Assert.False(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.TreeItem, "SysTreeView32"));
        Assert.False(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.Header, "SysHeader32"));
        Assert.False(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.ScrollBar, "ScrollBar"));
        Assert.False(ExplorerBlankHitTester.IsBlankSpaceElement(ControlType.Edit, "Edit"));
    }
}
