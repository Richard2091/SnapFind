using System.Runtime.InteropServices;

namespace SnapFind.Platform.Win32.Explorer;

[ComImport]
[Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")]
internal class ShellWindowsClass
{
}

[ComImport]
[Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
internal interface IShellWindows
{
    int Count { get; }

    [return: MarshalAs(UnmanagedType.IDispatch)]
    object? Item([In] object index);
}

[ComImport]
[Guid("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
internal interface IWebBrowser2
{
    void GoBack();
    void GoForward();
    void GoHome();
    void GoSearch();
    void Navigate([In] string URL, [In] ref object Flags, [In] ref object TargetFrameName, [In] ref object PostData, [In] ref object Headers);
    void Refresh();
    void Refresh2([In] ref object Level);
    void Stop();
    object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    object Parent { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    object Container { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    object Document { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    bool TopLevelContainer { get; }
    string Type { get; }
    int Left { get; set; }
    int Top { get; set; }
    int Width { get; set; }
    int Height { get; set; }
    string LocationName { get; }
    string LocationURL { get; }
    bool Busy { get; }
    void Quit();
    void ClientToWindow(ref int pcx, ref int pcy);
    void PutProperty([In] string Property, [In] object vtValue);
    object GetProperty([In] string Property);
    string Name { get; }
    long HWND { get; }
    string FullName { get; }
    string Path { get; }
    bool Visible { get; set; }
    bool StatusBar { get; set; }
    string StatusText { get; set; }
    int ToolBar { get; set; }
    bool MenuBar { get; set; }
    bool FullScreen { get; set; }
    void Navigate2([In] ref object URL, [In] ref object Flags, [In] ref object TargetFrameName, [In] ref object PostData, [In] ref object Headers);
}

[ComImport]
[Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IComServiceProvider
{
    [PreserveSig]
    int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppvObject);
}

[ComImport]
[Guid("000214E2-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
{
    [PreserveSig]
    int GetWindow(out nint phwnd);
}
