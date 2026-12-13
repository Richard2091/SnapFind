using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Search;
using SnapFind.Core.Service;
using SnapFind.Core.Storage;
using SnapFind.Plugins.Apps;
using SnapFind.Plugins.Calc;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;

namespace SnapFind.App;

public partial class App : Application, IDisposable
{
    private const string SingleInstanceMutexName = @"Local\SnapFind.App.SingleInstance";

    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private FrecencyStore? _frecency;
    private LazyMetadataEnricher? _metadataEnricher;
    private WpfIconCache? _iconCache;
    private SnapFindIpcClient? _ipcClient;
    private LauncherViewModel? _viewModel;
    private MainWindow? _mainWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);

        var paths = new AppPaths();
        paths.EnsureDirectories();

        _frecency = new FrecencyStore(paths.FrecencyDbPath);
        await _frecency.InitializeAsync().ConfigureAwait(true);

        _metadataEnricher = new LazyMetadataEnricher();
        _iconCache = new WpfIconCache();

        string pipeName = $"SnapFind.Ipc.v1.{Environment.ProcessId}";
        _ipcClient = new SnapFindIpcClient(pipeName);

        var pluginContext = new AppPluginContext(paths.DataDirectory);
        var appsPlugin = new AppsPlugin();
        var calcPlugin = new CalcPlugin();
        var sysPlugin = new SystemCommandsPlugin();

        _ = Task.WhenAll(
            appsPlugin.InitializeAsync(pluginContext),
            calcPlugin.InitializeAsync(pluginContext),
            sysPlugin.InitializeAsync(pluginContext));

        var orchestrator = new SearchOrchestrator(
            _frecency,
            _ipcClient,
            [appsPlugin, calcPlugin, sysPlugin]);

        _viewModel = new LauncherViewModel(
            Dispatcher,
            orchestrator,
            _frecency,
            _metadataEnricher,
            _iconCache,
            _ipcClient,
            pipeName);

        _viewModel.RequestShutdown += () => _ = ShutdownGracefullyAsync();

        _mainWindow = new MainWindow(_viewModel);
        MainWindow = _mainWindow;
        _mainWindow.ShowLauncher();

        // Launch --standalone backend service & start background auto-reconnect.
        ServiceLaunchResult launchResult = StandaloneServiceLauncher.LaunchStandalone(pipeName, requestElevation: true);
        _viewModel.NotifyServiceLaunchResult(launchResult);
        _ipcClient.StartAutoReconnect();
    }

    private async Task ShutdownGracefullyAsync()
    {
        _mainWindow?.ForceCloseForExit();

        if (_viewModel is not null) await _viewModel.DisposeAsync().ConfigureAwait(true);
        if (_ipcClient is not null) await _ipcClient.DisposeAsync().ConfigureAwait(true);
        if (_frecency is not null) await _frecency.DisposeAsync().ConfigureAwait(true);

        Dispose();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        _metadataEnricher?.Dispose();
        _metadataEnricher = null;

        _iconCache?.Dispose();
        _iconCache = null;

        if (_instanceMutex is not null)
        {
            if (_ownsMutex)
            {
                _instanceMutex.ReleaseMutex();
                _ownsMutex = false;
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        GC.SuppressFinalize(this);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        => Debug.WriteLine($"[SnapFind.App] DomainUnhandledException: {e.ExceptionObject}");

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Debug.WriteLine($"[SnapFind.App] DispatcherUnhandledException: {e.Exception}");
        e.Handled = true;
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Debug.WriteLine($"[SnapFind.App] UnobservedTaskException: {e.Exception}");
        e.SetObserved();
    }

    private sealed class AppPluginContext(string appDataDirectory) : IPluginContext
    {
        public string AppDataDirectory { get; } = appDataDirectory;
        public void LogInfo(string message) => Debug.WriteLine($"[Plugin] {message}");
        public void LogError(string message, Exception? exception = null) => Debug.WriteLine($"[Plugin:Error] {message} {exception}");
    }
}
