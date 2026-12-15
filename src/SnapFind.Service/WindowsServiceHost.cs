using System.ComponentModel;
using System.Runtime.InteropServices;
using SnapFind.Service.Interop;

namespace SnapFind.Service;

public enum ServiceRunState : uint
{
    Stopped = ServiceNative.ServiceStopped,
    StartPending = ServiceNative.ServiceStartPending,
    StopPending = ServiceNative.ServiceStopPending,
    Running = ServiceNative.ServiceRunning
}

/// <summary>One SERVICE_STATUS update as handed to <c>SetServiceStatus</c>.</summary>
public readonly record struct ServiceStatusReport(
    ServiceRunState State,
    bool AcceptsStop,
    uint Win32ExitCode,
    uint ServiceSpecificExitCode,
    uint CheckPoint,
    uint WaitHintMs);

/// <summary>
/// SCM status state machine, independent of the native dispatcher so it can be unit-tested:
/// START_PENDING → RUNNING (once the pipe is listening) → STOP_PENDING (on STOP/SHUTDOWN) → STOPPED (with exit code).
/// </summary>
public sealed class ServiceLifecycle : IDisposable
{
    public static readonly TimeSpan StartWaitHint = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan StopWaitHint = TimeSpan.FromSeconds(30);

    private readonly Func<Action, CancellationToken, int> _run;
    private readonly Action<ServiceStatusReport> _report;
    private readonly CancellationTokenSource _stopCts = new();
    private readonly Lock _gate = new();
    private ServiceStatusReport _current;
    private uint _checkPoint;

    /// <param name="run">Server body: call the supplied callback once listening; return when the token is cancelled.</param>
    /// <param name="report">Receives every status transition (wired to <c>SetServiceStatus</c> in production).</param>
    public ServiceLifecycle(Func<Action, CancellationToken, int> run, Action<ServiceStatusReport> report)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(report);

        _run = run;
        _report = report;
    }

    public ServiceStatusReport Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public CancellationToken StopToken => _stopCts.Token;

    /// <summary>Runs the service body on the calling (ServiceMain) thread and always ends with STOPPED.</summary>
    public int Run()
    {
        lock (_gate)
        {
            ReportLocked(ServiceRunState.StartPending, StartWaitHint);
        }

        int exitCode;
        try
        {
            exitCode = _run(MarkRunning, _stopCts.Token);
        }
        catch (OperationCanceledException) when (_stopCts.IsCancellationRequested)
        {
            exitCode = 0;
        }
        catch (Exception)
        {
            exitCode = 1;
        }

        lock (_gate)
        {
            _checkPoint = 0;
            _current = new ServiceStatusReport(
                ServiceRunState.Stopped,
                AcceptsStop: false,
                Win32ExitCode: exitCode == 0 ? ServiceNative.NoError : ServiceNative.ErrorServiceSpecificError,
                ServiceSpecificExitCode: exitCode == 0 ? 0u : unchecked((uint)exitCode),
                CheckPoint: 0,
                WaitHintMs: 0);
            _report(_current);
        }

        return exitCode;
    }

    /// <summary>HandlerEx body. Returns a Win32 error code as the SCM expects.</summary>
    public uint HandleControl(uint control)
    {
        switch (control)
        {
            case ServiceNative.ServiceControlStop:
            case ServiceNative.ServiceControlShutdown:
                lock (_gate)
                {
                    if (_current.State is ServiceRunState.Running or ServiceRunState.StartPending)
                    {
                        ReportLocked(ServiceRunState.StopPending, StopWaitHint);
                    }
                }

                // Cancel outside the lock: token callbacks run synchronously.
                _stopCts.Cancel();
                return ServiceNative.NoError;

            case ServiceNative.ServiceControlInterrogate:
                lock (_gate)
                {
                    _report(_current);
                }

                return ServiceNative.NoError;

            default:
                return ServiceNative.ErrorCallNotImplemented;
        }
    }

    public void Dispose() => _stopCts.Dispose();

    private void MarkRunning()
    {
        lock (_gate)
        {
            if (_current.State == ServiceRunState.StartPending)
            {
                ReportLocked(ServiceRunState.Running, TimeSpan.Zero);
            }
        }
    }

    private void ReportLocked(ServiceRunState state, TimeSpan waitHint)
    {
        bool pending = state is ServiceRunState.StartPending or ServiceRunState.StopPending;
        _checkPoint = pending ? _checkPoint + 1 : 0;
        _current = new ServiceStatusReport(
            state,
            AcceptsStop: state == ServiceRunState.Running,
            Win32ExitCode: ServiceNative.NoError,
            ServiceSpecificExitCode: 0,
            CheckPoint: _checkPoint,
            WaitHintMs: (uint)waitHint.TotalMilliseconds);
        _report(_current);
    }
}

/// <summary>
/// Native SCM entry (<c>StartServiceCtrlDispatcherW</c> / <c>RegisterServiceCtrlHandlerExW</c> / <c>SetServiceStatus</c>)
/// for a SERVICE_WIN32_OWN_PROCESS service. AOT-safe: no delegates, only <c>[UnmanagedCallersOnly]</c> function pointers.
/// </summary>
public static unsafe class WindowsServiceHost
{
    private static string s_serviceName = ServiceOptions.WindowsServiceName;
    private static Func<Action, CancellationToken, int>? s_run;
    private static ServiceLifecycle? s_lifecycle;
    private static nint s_statusHandle;
    private static int s_exitCode;

    /// <summary>
    /// Blocks until the service stops. Returns <see langword="false"/> (without running anything) when the process
    /// was not started by the SCM, so the caller can fall back to a foreground run.
    /// </summary>
    public static bool TryRunAsService(string serviceName, Func<Action, CancellationToken, int> run, out int exitCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentNullException.ThrowIfNull(run);

        s_serviceName = serviceName;
        s_run = run;
        exitCode = 0;

        fixed (char* name = serviceName)
        {
            ServiceNative.ServiceTableEntry* table = stackalloc ServiceNative.ServiceTableEntry[2];
            table[0] = new ServiceNative.ServiceTableEntry { ServiceName = name, ServiceProc = &ServiceMain };
            table[1] = default;

            if (!ServiceNative.StartServiceCtrlDispatcher(table))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == (int)ServiceNative.ErrorFailedServiceControllerConnect)
                {
                    return false;
                }

                throw new Win32Exception(error);
            }
        }

        exitCode = Volatile.Read(ref s_exitCode);
        return true;
    }

    [UnmanagedCallersOnly]
    private static void ServiceMain(uint argc, char** argv)
    {
        try
        {
            nint handle = ServiceNative.RegisterServiceCtrlHandlerEx(s_serviceName, &HandleControl, null);
            if (handle == 0)
            {
                Volatile.Write(ref s_exitCode, Marshal.GetLastPInvokeError());
                return;
            }

            s_statusHandle = handle;
            Func<Action, CancellationToken, int> run = s_run ?? throw new InvalidOperationException("Service body not set.");

            var lifecycle = new ServiceLifecycle(run, ReportToScm);
            Volatile.Write(ref s_lifecycle, lifecycle);
            lifecycle.Run();

            // STOPPED has been reported; the SCM sends no further controls.
            Volatile.Write(ref s_lifecycle, null);
            lifecycle.Dispose();
        }
        catch (Exception)
        {
            // Must never unwind into native code. Best effort: tell the SCM we are gone.
            if (s_statusHandle != 0)
            {
                Volatile.Write(ref s_exitCode, 1);
                ReportToScm(new ServiceStatusReport(
                    ServiceRunState.Stopped,
                    AcceptsStop: false,
                    ServiceNative.ErrorServiceSpecificError,
                    ServiceSpecificExitCode: 1,
                    CheckPoint: 0,
                    WaitHintMs: 0));
            }
        }
    }

    [UnmanagedCallersOnly]
    private static uint HandleControl(uint control, uint eventType, void* eventData, void* context)
    {
        try
        {
            ServiceLifecycle? lifecycle = Volatile.Read(ref s_lifecycle);
            if (lifecycle is not null)
            {
                return lifecycle.HandleControl(control);
            }

            return control == ServiceNative.ServiceControlInterrogate
                ? ServiceNative.NoError
                : ServiceNative.ErrorCallNotImplemented;
        }
        catch (Exception)
        {
            return ServiceNative.NoError;
        }
    }

    private static void ReportToScm(ServiceStatusReport report)
    {
        if (report.State == ServiceRunState.Stopped)
        {
            // Publish before SetServiceStatus: reporting STOPPED releases StartServiceCtrlDispatcher on the main thread.
            int code = report.Win32ExitCode == ServiceNative.NoError ? 0 : unchecked((int)report.ServiceSpecificExitCode);
            Volatile.Write(ref s_exitCode, code);
        }

        ServiceNative.ServiceStatus status = new()
        {
            ServiceType = ServiceNative.ServiceWin32OwnProcess,
            CurrentState = (uint)report.State,
            ControlsAccepted = report.AcceptsStop
                ? ServiceNative.ServiceAcceptStop | ServiceNative.ServiceAcceptShutdown
                : 0,
            Win32ExitCode = report.Win32ExitCode,
            ServiceSpecificExitCode = report.ServiceSpecificExitCode,
            CheckPoint = report.CheckPoint,
            WaitHint = report.WaitHintMs
        };

        ServiceNative.SetServiceStatus(s_statusHandle, &status);
    }
}
