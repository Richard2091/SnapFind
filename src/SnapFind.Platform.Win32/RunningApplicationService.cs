using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using SnapFind.Platform.Win32.Threading;

namespace SnapFind.Platform.Win32;

/// <summary>Tracks visible desktop applications by full image path and creation time.</summary>
public sealed partial class RunningApplicationService(StaWorkerQueue sta) : IRunningApplicationService
{
    private const uint ProcessTerminate = 1;
    private const uint Synchronize = 0x100000;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public Task<IReadOnlyDictionary<string, IReadOnlyList<RunningApplicationInstance>>> FindAsync(
        IReadOnlyCollection<string> appPaths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(appPaths);
        return Task.Run(async () =>
        {
            var targets = new Dictionary<string, string>(Paths);
            var links = new List<string>();
            foreach (string path in appPaths)
            {
                if (Normalize(path, ".exe") is { } exe) targets[path] = exe;
                else if (Normalize(path, ".lnk") is not null) links.Add(path);
            }

            if (links.Count != 0)
            {
                try
                {
                    var resolved = await sta.InvokeAsync(() => ResolveLinks(links, ct),
                        operationName: "读取应用快捷方式", cancellationToken: ct).ConfigureAwait(false);
                    foreach (var pair in resolved) targets[pair.Key] = pair.Value;
                }
                catch (TimeoutException) { /* Keep direct executable matches. */ }
            }
            ct.ThrowIfCancellationRequested();
            var wanted = targets.Values.ToHashSet(Paths);
            var found = new List<RunningApplicationInstance>();
            if (wanted.Count > 0)
            {
                using WindowsIdentity user = WindowsIdentity.GetCurrent();
                using Process current = Process.GetCurrentProcess();
                foreach (var (pid, windows) in VisibleWindows(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    using var handle = Open(pid, Win32Native.ProcessQueryLimitedInformation);
                    if (handle.IsInvalid || ImagePath(handle) is not { } path || !wanted.Contains(path) ||
                        !IsAccessible(handle, pid, current.SessionId, user.User) || CreationTicks(handle) is not { } ticks)
                        continue;
                    var hung = windows.FirstOrDefault(IsHungAppWindow);
                    found.Add(new(pid, ticks, path, WindowTitle(hung == 0 ? windows[0] : hung), hung != 0));
                }
            }
            return Match(targets, found);
        }, ct);
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<RunningApplicationInstance>> Match(
        IReadOnlyDictionary<string, string> targets, IEnumerable<RunningApplicationInstance> instances)
    {
        var byPath = instances.DistinctBy(instance => instance.ProcessId)
            .ToLookup(instance => instance.ExecutablePath, Paths);
        var result = new Dictionary<string, IReadOnlyList<RunningApplicationInstance>>(Paths);
        foreach (var (key, target) in targets)
        {
            if (byPath.Contains(target)) result[key] = byPath[target].ToArray();
        }
        return result;
    }

    internal static string? Normalize(string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static Dictionary<string, string> ResolveLinks(List<string> links, CancellationToken ct)
    {
        var resolved = new Dictionary<string, string>(Paths);
        object? shell = null;
        try
        {
            Type? type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null || (shell = Activator.CreateInstance(type)) is null) return resolved;
            foreach (string link in links)
            {
                ct.ThrowIfCancellationRequested();
                object? shortcut = null;
                try
                {
                    // CreateShortcut reads existing links. Never call Save or execute their arguments.
                    if (!File.Exists(link)) continue;
                    shortcut = ((dynamic)shell).CreateShortcut(link);
                    string path = ((dynamic)shortcut).TargetPath;
                    if (Normalize(path, ".exe") is { } target) resolved[link] = target;
                }
                catch (COMException) { }
                finally { if (shortcut is not null) Marshal.ReleaseComObject(shortcut); }
            }
        }
        catch (COMException) { }
        finally { if (shell is not null) Marshal.ReleaseComObject(shell); }
        return resolved;
    }

    private static Dictionary<int, List<nint>> VisibleWindows(CancellationToken ct)
    {
        var windows = new Dictionary<int, List<nint>>();
        int shellPid = ShellProcessId();
        int completed = EnumWindows((hwnd, _) =>
        {
            if (ct.IsCancellationRequested) return false;
            const uint Owner = 4;
            const int ToolWindow = 0x80;
            if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.GetWindow(hwnd, Owner) != 0 ||
                (Win32Native.GetWindowLongPtrW(hwnd, Win32Native.GwlExStyle) & ToolWindow) != 0) return true;
            Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (IsProtectedProcess((int)pid, shellPid)) return true;
            if (!windows.TryGetValue((int)pid, out var list)) windows[(int)pid] = list = [];
            list.Add(hwnd);
            return true;
        }, 0);
        if (completed == 0) ct.ThrowIfCancellationRequested();
        return windows;
    }

    private static int ShellProcessId()
    {
        nint shell = GetShellWindow();
        if (shell == 0) return 0;
        Win32Native.GetWindowThreadProcessId(shell, out uint pid);
        return (int)pid;
    }

    internal static bool IsProtectedProcess(int pid, int shellPid) =>
        pid <= 0 || pid == Environment.ProcessId || pid == shellPid;

    private static SafeProcessHandle Open(int pid, uint access) =>
        new(Win32Native.OpenProcess(access, false, (uint)pid), ownsHandle: true);

    private static unsafe string WindowTitle(nint window)
    {
        char* text = stackalloc char[512];
        // For foreign windows this uses the caption cached by Windows, never a blocking WM_GETTEXT.
        int count = GetWindowTextW(window, text, 512);
        return count > 0 ? new string(text, 0, count) : string.Empty;
    }

    private static unsafe string? ImagePath(SafeProcessHandle handle)
    {
        int length = 32768;
        char* text = stackalloc char[length];
        return QueryFullProcessImageNameW(handle, 0, text, ref length) != 0
            ? Normalize(new string(text, 0, length), ".exe") : null;
    }

    private static long? CreationTicks(SafeProcessHandle handle) =>
        GetProcessTimes(handle, out long created, out _, out _, out _) != 0 ? DateTime.FromFileTimeUtc(created).Ticks : null;

    private static bool IsAccessible(SafeProcessHandle handle, int pid, int session, SecurityIdentifier? owner)
    {
        if (pid == Environment.ProcessId || owner is null || ProcessIdToSessionId(pid, out int targetSession) == 0 ||
            session != targetSession || IsProcessCritical(handle, out int critical) == 0 || critical != 0 ||
            !Win32Native.OpenProcessToken(handle.DangerousGetHandle(), Win32Native.TokenQuery, out nint token)) return false;
        try
        {
            using var identity = new WindowsIdentity(token);
            return identity.User is { } user && owner.Equals(user);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        { return false; }
        finally { Win32Native.CloseHandle(token); }
    }

    internal static bool SameInstance(RunningApplicationInstance expected, int pid, long? ticks, string? path) =>
        expected.ProcessId == pid && expected.StartTimeUtcTicks == ticks && Paths.Equals(expected.ExecutablePath, path);

    public Task<EndApplicationResult> EndAsync(RunningApplicationInstance instance, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Task.Run(() =>
        {
            int pid = instance.ProcessId;
            if (IsProtectedProcess(pid, ShellProcessId()) || Normalize(instance.ExecutablePath, ".exe") is null)
                return EndApplicationResult.Protected;
            // Use the very same handle for verification and termination, even if Windows recycles the PID.
            using var handle = Open(pid, Win32Native.ProcessQueryLimitedInformation | ProcessTerminate | Synchronize);
            if (handle.IsInvalid) return Marshal.GetLastPInvokeError() == 87
                ? EndApplicationResult.AlreadyExited : EndApplicationResult.AccessDenied;
            if (WaitForSingleObject(handle, 0) == 0) return EndApplicationResult.AlreadyExited;
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            using Process current = Process.GetCurrentProcess();
            if (!IsAccessible(handle, pid, current.SessionId, user.User) ||
                !SameInstance(instance, pid, CreationTicks(handle), ImagePath(handle)) ||
                !VisibleWindows(ct).ContainsKey(pid) || IsProtectedProcess(pid, ShellProcessId())) return EndApplicationResult.Protected;
            ct.ThrowIfCancellationRequested();
            if (TerminateProcess(handle, 1) == 0)
                return WaitForSingleObject(handle, 0) == 0 ? EndApplicationResult.AlreadyExited : EndApplicationResult.AccessDenied;
            return WaitForSingleObject(handle, 2000) == 0 ? EndApplicationResult.Ended : EndApplicationResult.Failed;
        }, ct);
    }

    [DllImport("user32.dll")]
    private static extern int EnumWindows(Win32Native.EnumWindowsProc callback, nint state);
    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsHungAppWindow(nint window);
    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint window, char* text, int maxCount);
    [LibraryImport("kernel32.dll")]
    private static unsafe partial int QueryFullProcessImageNameW(SafeProcessHandle process, int flags, char* text, ref int count);
    [LibraryImport("kernel32.dll")]
    private static partial int GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [LibraryImport("kernel32.dll")]
    private static partial int ProcessIdToSessionId(int pid, out int session);
    [LibraryImport("kernel32.dll")]
    private static partial int IsProcessCritical(SafeProcessHandle process, out int critical);
    [LibraryImport("kernel32.dll")]
    private static partial int TerminateProcess(SafeProcessHandle process, uint code);
    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
}
