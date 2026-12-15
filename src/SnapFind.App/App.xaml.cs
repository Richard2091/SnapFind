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
using SnapFind.Core.Settings;
using SnapFind.Core.Storage;
using SnapFind.Platform.Win32;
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
    private const string WakeEventName = @"Local\SnapFind.App.WakeEvent";

    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _wakeCts;
    private FrecencyStore? _frecency;
    private LazyMetadataEnricher? _metadataEnricher;
    private FileTimestampCache? _timestampCache;
    private WpfIconCache? _iconCache;
    private SnapFindIpcClient? _ipcClient;
    private AppSettingsStore? _settingsStore;
    private AppSettings _currentSettings = new();
    private ThemeManager? _themeManager;
    private LauncherViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private SettingsViewModel? _settingsViewModel;
    private SettingsWindow? _settingsWindow;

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
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                wake.Set();
            }
            catch
            {
                // Primary instance may still be initializing.
            }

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

        _settingsStore = new AppSettingsStore(paths.SettingsFilePath);
        _currentSettings = _settingsStore.Load();

        _themeManager = new ThemeManager(Dispatcher);
        _themeManager.Initialize();
        _themeManager.SetTheme(_currentSettings.ThemeId, _currentSettings.ColorMode);

        _frecency = new FrecencyStore(paths.FrecencyDbPath);
        await _frecency.InitializeAsync().ConfigureAwait(true);

        _metadataEnricher = new LazyMetadataEnricher();
        _iconCache = new WpfIconCache();

        bool useSharedPipe = await ElevatedTaskManager.IsSharedPipeReachableAsync().ConfigureAwait(true);
        if (!useSharedPipe && ElevatedTaskManager.IsTaskInstalled())
        {
            ElevatedTaskManager.TryStartScheduledTask();
            for (int attempt = 0; attempt < 4 && !useSharedPipe; attempt++)
            {
                await Task.Delay(150).ConfigureAwait(true);
                useSharedPipe = await ElevatedTaskManager.IsSharedPipeReachableAsync().ConfigureAwait(true);
            }
        }

        string pipeName = useSharedPipe
            ? ElevatedTaskManager.SharedPipeName
            : $"SnapFind.Ipc.v1.{Environment.ProcessId}";
        _ipcClient = new SnapFindIpcClient(pipeName);

        var pluginContext = new AppPluginContext(paths.DataDirectory);
        var appsPlugin = new AppsPlugin();
        var calcPlugin = new CalcPlugin();
        var sysPlugin = new SystemCommandsPlugin();

        _ = Task.WhenAll(
            appsPlugin.InitializeAsync(pluginContext),
            calcPlugin.InitializeAsync(pluginContext),
            sysPlugin.InitializeAsync(pluginContext));

        _timestampCache = new FileTimestampCache();
        var orchestrator = new SearchOrchestrator(
            _frecency,
            _ipcClient,
            [appsPlugin, calcPlugin, sysPlugin],
            extensionPlugins: null,
            sortingProvider: () => _currentSettings.Sorting,
            timestamps: _timestampCache);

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
            _staWorker.GetRecentDegradationLogs,
            () => _currentSettings.FavoriteFolders);

        _viewModel.RequestShutdown += () => _ = ShutdownGracefullyAsync();
        _viewModel.RequestOpenSettings += OpenSettingsWindow;
        _viewModel.RequestToggleFavoriteFolder += ToggleFavoriteFolder;

        _mainWindow = new MainWindow(_viewModel, _themeManager, _currentSettings.HotKeyPreset);
        _mainWindow.RequestOpenSettings += OpenSettingsWindow;
        _mainWindow.RequestChangeColorMode += mode => UpdateSettings(_currentSettings with { ColorMode = mode });
        _mainWindow.RequestReindexFromTray += () => TriggerReindex();
        _mainWindow.RequestExitFromTray += () => _ = ShutdownGracefullyAsync();
        MainWindow = _mainWindow;

        // M2 Surfaces
        _qsViewModel = new QuickSwitchViewModel(
            Dispatcher,
            explorerService,
            jumpService,
            _frecency,
            _ipcClient,
            orchestrator,
            _iconCache,
            () => _currentSettings.FavoriteFolders);
        _qsSidebar = new QuickSwitchSidebarWindow(_qsViewModel, _themeManager);

        _miniViewModel = new ExplorerMiniSearchViewModel(Dispatcher, explorerService, _ipcClient, _frecency);
        _inputHooks = new LowLevelInputHookHost(blankHitTester)
        {
            EnableDoubleCtrlHotKey = _currentSettings.EnableDoubleCtrlHotKey,
            EnableExplorerDirectTyping = _currentSettings.EnableExplorerDirectTyping,
            EnableBlankSpaceDoubleClick = _currentSettings.EnableBlankSpaceDoubleClick
        };
        _miniWindow = new ExplorerMiniSearchWindow(_miniViewModel, _inputHooks.KeyBuffer, _themeManager);
        _quickMenu = new ExplorerQuickMenuWindow(explorerService, _frecency, _themeManager, () => _currentSettings.FavoriteFolders);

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
        _inputHooks.DoubleCtrlPressed += () =>
        {
            _ = Dispatcher.InvokeAsync(() => _mainWindow.ToggleLauncher());
        };

        if (_currentSettings.EnableQuickSwitch)
        {
            _dialogTracker.Start();
        }

        _inputHooks.Start();

        _wakeCts = new CancellationTokenSource();
        _wakeEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, WakeEventName);
        StartWakeListener(_wakeEvent, _wakeCts.Token);

        bool startMinimized = e.Args.Any(a =>
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--background", StringComparison.OrdinalIgnoreCase));

        if (startMinimized)
        {
            _mainWindow.InitializeHiddenForTray();
        }
        else
        {
            _mainWindow.ShowLauncher();
        }

        // Launch --standalone backend service (unless shared elevated task pipe is active) & auto-reconnect.
        if (useSharedPipe)
        {
            _viewModel.NotifyServiceLaunchResult(new ServiceLaunchResult(ServiceLaunchStatus.Launched));
        }
        else
        {
            ServiceLaunchResult launchResult = StandaloneServiceLauncher.LaunchStandalone(pipeName, requestElevation: true);
            _viewModel.NotifyServiceLaunchResult(launchResult);
        }

        _ipcClient.StartAutoReconnect();
    }

    private void OnActiveDialogChanged(FileDialogInfo? info)
    {
        if (info is not null && !_currentSettings.EnableQuickSwitch) return;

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
        _settingsWindow?.ForceCloseForExit();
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

    private void OpenSettingsWindow()
    {
        if (_themeManager is null || _ipcClient is null) return;

        if (_settingsWindow is null)
        {
            _settingsViewModel = new SettingsViewModel(
                () => _currentSettings,
                UpdateSettings,
                _themeManager,
                _ipcClient,
                TriggerReindex,
                ElevatedTaskManager.IsTaskInstalled,
                report =>
                {
                    (_, string message) = ElevatedTaskManager.InstallAndStartElevatedTask();
                    report(message);
                },
                report =>
                {
                    (_, string message) = ElevatedTaskManager.UninstallElevatedTask();
                    report(message);
                },
                () => _viewModel is not null ? _viewModel.BuildDiagnosticReportAsync() : Task.FromResult(string.Empty));
            _settingsWindow = new SettingsWindow(_settingsViewModel, _themeManager);
        }

        _settingsWindow.ShowAndActivate();
    }

    private void ToggleFavoriteFolder(string path)
    {
        string normalized = path.Trim().TrimEnd('\\');
        if (string.IsNullOrEmpty(normalized)) return;

        var list = _currentSettings.FavoriteFolders.ToList();
        int existingIndex = list.FindIndex(f => string.Equals(f.TrimEnd('\\'), normalized, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            list.RemoveAt(existingIndex);
        }
        else
        {
            list.Add(path.Trim());
        }

        UpdateSettings(_currentSettings with { FavoriteFolders = list });
        _settingsViewModel?.RefreshAll();
    }

    private void UpdateSettings(AppSettings updated)
    {
        AppSettings previous = _currentSettings;
        _currentSettings = updated;
        _settingsStore?.Save(updated);

        _themeManager?.SetTheme(updated.ThemeId, updated.ColorMode);

        if (!string.Equals(previous.HotKeyPreset, updated.HotKeyPreset, StringComparison.OrdinalIgnoreCase))
        {
            _mainWindow?.ApplyHotKeyPreset(updated.HotKeyPreset);
        }

        if (_inputHooks is not null)
        {
            _inputHooks.EnableDoubleCtrlHotKey = updated.EnableDoubleCtrlHotKey;
            _inputHooks.EnableExplorerDirectTyping = updated.EnableExplorerDirectTyping;
            _inputHooks.EnableBlankSpaceDoubleClick = updated.EnableBlankSpaceDoubleClick;
        }

        if (previous.EnableQuickSwitch != updated.EnableQuickSwitch)
        {
            if (updated.EnableQuickSwitch)
            {
                _dialogTracker?.Start();
            }
            else if (_qsSidebar is { IsVisible: true })
            {
                _qsSidebar.Hide();
            }
        }

        if (previous.LaunchAtStartup != updated.LaunchAtStartup)
        {
            StartupRegistrationHelper.SetEnabled(updated.LaunchAtStartup);
        }
    }

    private void TriggerReindex()
    {
        if (_ipcClient is { ConnectionState: IpcConnectionState.Connected })
        {
            _ = _ipcClient.ReindexAsync();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        _wakeCts?.Cancel();
        _wakeEvent?.Dispose();
        _wakeEvent = null;
        _wakeCts?.Dispose();
        _wakeCts = null;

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

        _timestampCache?.Dispose();
        _timestampCache = null;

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

    private void StartWakeListener(EventWaitHandle wakeEvent, CancellationToken ct)
    {
        _ = Task.Run(() =>
        {
            try
            {
                WaitHandle[] handles = [wakeEvent, ct.WaitHandle];
                while (!ct.IsCancellationRequested)
                {
                    int signaled = WaitHandle.WaitAny(handles);
                    if (signaled != 0 || ct.IsCancellationRequested) break;
                    _ = Dispatcher.InvokeAsync(() => _mainWindow?.ShowLauncher());
                }
            }
            catch (ObjectDisposedException)
            {
                // Shutdown disposed wait handles cleanly.
            }
        }, CancellationToken.None);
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
