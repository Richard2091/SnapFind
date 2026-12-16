using System.Runtime.InteropServices;
using SnapFind.Platform.Win32.Hooks;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed partial class LauncherFocusGuardTests : IDisposable
{
    private const uint Child = 0x40000000;
    private const uint Popup = 0x80000000;
    private readonly LauncherFocusGuard _focus = new();
    private readonly nint _launcher = CreateWindow();
    private readonly nint _original = CreateWindow();

    [Fact]
    public void ActivationDenied_KeepsLauncherUsableUntilAnotherClickOrSwitch()
    {
        _focus.Start(_launcher, _original);

        Assert.False(_focus.ShouldHideForForeground(_original));
        Assert.False(_focus.ShouldHideForForeground(0));
        Assert.False(_focus.ShouldHideForForeground(_original));
        Assert.False(_focus.ShouldHideForPointerTarget(_launcher));
        Assert.True(_focus.ShouldHideForPointerTarget(_original));

        nint other = CreateWindow();
        try
        {
            Assert.True(_focus.ShouldHideForForeground(other));
        }
        finally
        {
            DestroyWindow(other);
        }
    }

    [Fact]
    public void AcquiredForeground_SwitchingBackToOriginalHidesEvenWithoutMouseInput()
    {
        _focus.Start(_launcher, _original);
        Assert.False(_focus.ShouldHideForForeground(_original));
        Assert.False(_focus.ShouldHideForForeground(_launcher));
        Assert.False(_focus.ShouldHideForForeground(0));
        Assert.True(_focus.ShouldHideForForeground(_original));
    }

    [Fact]
    public void OwnedWindowsAndChildControls_StayOpenWhileIndependentWindowsDismiss()
    {
        nint dialog = CreateWindow(Popup, _launcher);
        nint menu = CreateWindow(Popup, dialog);
        nint control = CreateWindow(Child, menu);
        nint otherControl = CreateWindow(Child, _original);
        _focus.Start(_launcher, _original);

        foreach (nint window in new[] { _launcher, dialog, menu, control })
        {
            Assert.False(_focus.ShouldHideForPointerTarget(window));
            Assert.False(_focus.ShouldHideForForeground(window));
        }

        // 即使点击的窗口不会激活，按下动作本身也足以隐藏搜索框。
        Assert.True(_focus.ShouldHideForPointerTarget(otherControl));
        Assert.True(_focus.ShouldHideForForeground(_original));
    }

    [Fact]
    public void StopAndReshow_DiscardThePreviousActivationState()
    {
        _focus.Start(_launcher, _original);
        Assert.False(_focus.ShouldHideForForeground(_launcher));
        _focus.Stop();
        Assert.False(_focus.IsWatching);
        Assert.False(_focus.ShouldHideForForeground(_original));
        Assert.False(_focus.ShouldHideForPointerTarget(_original));

        _focus.Start(_launcher, _original);
        Assert.True(_focus.IsWatching);
        Assert.False(_focus.ShouldHideForForeground(_original));
        Assert.True(_focus.ShouldHideForPointerTarget(_original));
    }

    // 使用不可见的系统静态控件，验证真实的父子和所有者关系，不激活窗口或移动鼠标。
    private static nint CreateWindow(uint style = 0, nint parent = 0)
    {
        nint handle = CreateWindowExW(0, "STATIC", null, style, 0, 0, 1, 1, parent, 0, 0, 0);
        Assert.NotEqual(0, handle);
        return handle;
    }

    public void Dispose()
    {
        DestroyWindow(_launcher);
        DestroyWindow(_original);
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint exStyle, string className, string? name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);
}
