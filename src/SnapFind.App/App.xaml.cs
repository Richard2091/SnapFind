using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.App.Views;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Search;
using SnapFind.Core.Service;
using SnapFind.Core.Storage;
using SnapFind.Platform.Win32.Dialogs;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Platform.Win32.Hooks;
using SnapFind.Platform.Win32.Threading;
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
    private ThemeManager? _themeManager;
    private LauncherViewModel? _viewModel;
    private MainWindow? _mainWindow;

    // M2 Win32 / Quick Switch / Explorer enhancement services & windows
    private StaWorkerQueue? _staWorker;
    private FileDialogTracker? _dialogTracker;
    private LowLevelInputHookHost? _inputHooks;
    private QuickSwitchViewModel? _qsViewModel;
    private QuickSwitchSidebarWindow? _qsSidebar;
    private ExplorerMiniSearchViewModel? _miniViewModel;
    private ExplorerMiniSearchWindow? _miniWindow;
    private ExplorerQuickMenuWindow? _quickMenu;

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

        _themeManager = new ThemeManager(Dispatcher);
        _themeManager.Initialize();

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

        _staWorker = new StaWorkerQueue();
        var explorerService = new ExplorerWindowService(_staWorker);
        var jumpService = new DialogJumpService(_staWorker);
        var blankHitTester = new ExplorerBlankHitTester(_staWorker);

        _viewModel = new LauncherViewModel(
            Dispatcher,
            orchestrator,
            _frecency,
            _metadataEnricher,
            _iconCache,
            _ipcClient,
            pipeName,
            _staWorker.GetRecentDegradationLogs);

        _viewModel.RequestShutdown += () => _ = ShutdownGracefullyAsync();

        _mainWindow = new MainWindow(_viewModel, _themeManager);
        MainWindow = _mainWindow;

        // M2 Surfaces
        _qsViewModel = new QuickSwitchViewModel(
            Dispatcher,
            explorerService,
            jumpService,
            _frecency,
            _ipcClient,
            orchestrator,
            _iconCache);
        _qsSidebar = new QuickSwitchSidebarWindow(_qsViewModel, _themeManager);

        _miniViewModel = new ExplorerMiniSearchViewModel(Dispatcher, explorerService, _ipcClient, _frecency);
        _inputHooks = new LowLevelInputHookHost(blankHitTester);
        _miniWindow = new ExplorerMiniSearchWindow(_miniViewModel, _inputHooks.KeyBuffer, _themeManager);
        _quickMenu = new ExplorerQuickMenuWindow(explorerService, _frecency, _themeManager);

        _miniViewModel.RequestExpandToMainLauncher += query =>
        {
            _ = Dispatcher.InvokeAsync(() => _mainWindow.ShowLauncher(query));
        };
        _miniWindow.VisibilityStateChanged += (hwnd, isVisible) =>
        {
            _inputHooks.SetMiniSearchState(hwnd, isVisible);
        };

        _dialogTracker = new FileDialogTracker(_staWorker);
        _dialogTracker.ActiveDialogChanged += OnActiveDialogChanged;
        _dialogTracker.DialogBoundsChanged += OnDialogBoundsChanged;

        _inputHooks.DirectTypeTriggered += explorerHwnd =>
        {
            _ = Dispatcher.InvokeAsync(() => _ = _miniWindow.ShowForExplorerAsync(explorerHwnd));
        };
        _inputHooks.MiniPopupKeyForwarded += key =>
        {
            _ = Dispatcher.InvokeAsync(() => _miniWindow.HandleForwardedKey(key));
        };
        _inputHooks.MiniPopupCharForwarded += ch =>
        {
            _ = Dispatcher.InvokeAsync(() => _miniWindow.HandleForwardedChar(ch));
        };
        _inputHooks.BlankSpaceDoubleClicked += evt =>
        {
            _ = Dispatcher.InvokeAsync(() => _ = _quickMenu.ShowAtAsync(evt));
        };
        _inputHooks.QuickSwitchCtrlGPressed += dialogHwnd =>
        {
            _ = Dispatcher.InvokeAsync(() => _ = _qsViewModel.JumpToMostRecentExplorerAsync(dialogHwnd));
        };

        _dialogTracker.Start();
        _inputHooks.Start();
        _mainWindow.ShowLauncher();

        // Launch --standalone backend service & start background auto-reconnect.
        ServiceLaunchResult launchResult = StandaloneServiceLauncher.LaunchStandalone(pipeName, requestElevation: true);
        _viewModel.NotifyServiceLaunchResult(launchResult);
        _ipcClient.StartAutoReconnect();
    }

    private void OnActiveDialogChanged(FileDialogInfo? info)
    {
        _inputHooks?.SetActiveFileDialogHwnd(info?.Hwnd ?? 0);

        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_qsSidebar is null) return;

            if (info is null)
            {
                if (_qsSidebar.IsVisible)
                {
                    _qsSidebar.Hide();
                }

                return;
            }

            _qsSidebar.ShowForDialog(info);
            _dialogTracker?.RegisterOwnedWindow(_qsSidebar.WindowHwnd);
        });
    }

    private void OnDialogBoundsChanged(FileDialogInfo info)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_qsSidebar is { IsVisible: true })
            {
                _qsSidebar.UpdateBounds(info);
            }
        });
    }

    private async Task ShutdownGracefullyAsync()
    {
        _qsSidebar?.ForceCloseForExit();
        _miniWindow?.ForceCloseForExit();
        _quickMenu?.ForceCloseForExit();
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
        _themeManager?.Dispose();
        _themeManager = null;

        _inputHooks?.Dispose();
        _inputHooks = null;

        _dialogTracker?.Dispose();
        _dialogTracker = null;

        _staWorker?.Dispose();
        _staWorker = null;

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
