using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.App.Views;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Core.Service;
using SnapFind.Core.Settings;
using SnapFind.Core.Storage;
using SnapFind.Core.Themes;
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
    private WindowLayoutStore? _windowLayout;
    private AppSettings _currentSettings = new();
    private SearchOrchestrator? _orchestrator;
    private ExtensionPluginSet? _extensionPlugins;
    private ThemeManager? _themeManager;
    private UserThemeCatalog? _themeCatalog;
    private readonly List<string> _pendingStatus = [];
    private LauncherViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private AdvancedSearchWindow? _advancedSearch;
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
        if (e.Args is [MachineExclusionEditor.Switch, var payload])
        {
            Shutdown(MachineExclusionEditor.Apply(payload));
            return;
        }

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

        _windowLayout = new WindowLayoutStore(paths.WindowLayoutFilePath);
        _windowLayout.Load();

        _settingsStore = new AppSettingsStore(paths.SettingsFilePath, paths.LegacySettingsFilePath);
        // 安装器和系统设置均可独立更改登录启动项。读取失败时保留配置。
        _currentSettings = _settingsStore.Load(StartupRegistrationHelper.TryGetEnabled(out bool registered) ? registered : null);

        MotionTokens.SetUserPreference(_currentSettings.EnableAnimations);

        if (_settingsStore.LastLoadError is { } loadError)
        {
            _pendingStatus.Add($"settings.jsonc 解析失败，本次使用默认配置：{loadError}");
        }

        // User themes (themes/<id>/theme.json): validated in isolation; a broken file never blanks the UI.
        UserThemeCatalog.WriteScaffold(paths.ThemesDirectory);
        _themeCatalog = new UserThemeCatalog(paths.ThemesDirectory);
        foreach (ThemeLoadIssue issue in _themeCatalog.Load())
        {
            _pendingStatus.Add($"theme.json 校验失败 · {issue.Format()}");
        }

        _themeManager = new ThemeManager(Dispatcher);
        _themeManager.ThemeApplyFailed += ReportStatus;
        _themeManager.Initialize();
        _ = _themeManager.SetUserThemes(_themeCatalog.Themes);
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
        // When we fell back to a per-process pipe (shared task pipe not up yet at logon, or the probe timed out),
        // keep trying the shared pipe too, so a late-starting elevated task service is still picked up.
        _ipcClient = useSharedPipe
            ? new SnapFindIpcClient(pipeName)
            : new SnapFindIpcClient(pipeName, [ElevatedTaskManager.SharedPipeName]);

        var pluginContext = new AppPluginContext(paths.DataDirectory);
        var appsPlugin = new AppsPlugin { IsCommandQuery = q => SearchOrchestrator.IsCommandQuery(q, _currentSettings) };
        var calcPlugin = new CalcPlugin();
        var sysPlugin = new SystemCommandsPlugin(registry: () => _extensionPlugins?.CommonTools, settingsProvider: () => _currentSettings);

        Task builtInsReady = Task.WhenAll(
            appsPlugin.InitializeAsync(pluginContext),
            calcPlugin.InitializeAsync(pluginContext),
            sysPlugin.InitializeAsync(pluginContext));

        ISnapFindPlugin[] builtInPlugins = [appsPlugin, calcPlugin, sysPlugin];
        _timestampCache = new FileTimestampCache();
        var orchestrator = new SearchOrchestrator(
            _frecency,
            _ipcClient,
            builtInPlugins,
            settingsProvider: () => _currentSettings,
            timestamps: _timestampCache)
        {
            EmptyQueryRecentLimit = _currentSettings.LauncherRecentCount,
            LauncherResultLimit = _currentSettings.LauncherResultLimit
        };
        _orchestrator = orchestrator;
        orchestrator.PluginCircuitOpened += (id, message) =>
            _ = Dispatcher.InvokeAsync(() => _viewModel?.ShowTransientStatus($"插件 {id} 连续出错，已临时停用 30 秒：{message}"));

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
            () => _currentSettings.FavoriteFolders,
            BuildPluginDiagnostics,
            explorerService,
            new RunningApplicationService(_staWorker))
        {
            ShowResultType = _currentSettings.ShowResultType
        };

        _viewModel.RequestShutdown += () => _ = ShutdownGracefullyAsync();
        _viewModel.RequestOpenSettings += OpenSettingsWindow;
        _viewModel.RequestToggleFavoriteFolder += ToggleFavoriteFolder;
        _ = builtInsReady.ContinueWith(_ => Dispatcher.InvokeAsync(() =>
        {
            if (!string.IsNullOrWhiteSpace(_viewModel.QueryText)) _viewModel.RefreshInitialHotItems();
        }), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

        _settingsStore.ExternallyChanged += reloaded =>
            _ = Dispatcher.InvokeAsync(() => ApplySettings(reloaded, persist: false));
        _settingsStore.ExternalChangeFailed += error =>
            _ = Dispatcher.InvokeAsync(() => _viewModel?.ShowTransientStatus($"settings.jsonc 解析失败，已保留当前配置：{error}"));
        _settingsStore.StartWatching();

        _themeCatalog.ThemesChanged += themes =>
            _ = Dispatcher.InvokeAsync(() => OnUserThemesChanged(themes));
        _themeCatalog.ThemeLoadFailed += issue =>
            _ = Dispatcher.InvokeAsync(() => ReportStatus($"theme.json 校验失败，已保留当前主题 · {issue.Format()}"));
        _themeCatalog.StartWatching();

        if (_pendingStatus.Count > 0)
        {
            _viewModel.ShowTransientStatus(string.Join("；", _pendingStatus));
            _pendingStatus.Clear();
        }

        var pluginServices = new DefaultPluginHostServices(text => Dispatcher.Invoke(() => Clipboard.SetText(text)));
        _ = LoadExtensionPluginsAsync(
            paths.PluginsDirectory,
            pluginContext,
            pluginServices,
            builtInPlugins.Select(p => p.Metadata.Id).ToArray());

        _mainWindow = new MainWindow(_viewModel, _themeManager, _currentSettings.HotKeyPreset, _windowLayout);
        _mainWindow.RequestOpenSettings += OpenSettingsWindow;
        _mainWindow.RequestAdvancedSearch += query =>
        {
            if (_advancedSearch is null)
            {
                var model = new LauncherViewModel(Dispatcher, orchestrator, _frecency, _metadataEnricher,
                    _iconCache, _ipcClient, pipeName);
                _advancedSearch = new AdvancedSearchWindow(model, _themeManager);
                _advancedSearch.Closed += (_, _) => _advancedSearch = null;
            }
            _advancedSearch.ShowSearch(query);
        };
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
            () => _currentSettings.FavoriteFolders)
        {
            ShowResultType = _currentSettings.ShowQuickSwitchType
        };
        _qsSidebar = new QuickSwitchSidebarWindow(_qsViewModel, _themeManager);

        _miniViewModel = new ExplorerMiniSearchViewModel(Dispatcher, explorerService, _ipcClient, _frecency);
        _inputHooks = new LowLevelInputHookHost(blankHitTester)
        {
            LauncherFocus = _mainWindow.LauncherFocus,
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

        _dialogTracker = new FileDialogTracker(_staWorker)
        {
            SidebarWidthDip = _windowLayout.Current.QuickSwitch.Width ?? DockLayoutCalculator.DefaultSidebarWidth
        };
        _qsSidebar.SidebarWidthChanged += width =>
        {
            // The tracker docks with the remembered width, so a dialog that moves or reopens keeps it.
            _dialogTracker.SidebarWidthDip = width;
            _windowLayout.Update(l => l with { QuickSwitch = l.QuickSwitch with { Width = _dialogTracker.SidebarWidthDip } });
        };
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
        _advancedSearch?.Close();
        _settingsWindow?.ForceCloseForExit();
        _qsSidebar?.ForceCloseForExit();
        _miniWindow?.ForceCloseForExit();
        _quickMenu?.ForceCloseForExit();
        _mainWindow?.ForceCloseForExit();

        if (_viewModel is not null) await _viewModel.DisposeAsync().ConfigureAwait(true);
        if (_extensionPlugins is not null) await _extensionPlugins.DisposeAsync().ConfigureAwait(true);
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
                () => _viewModel is not null ? _viewModel.BuildDiagnosticReportAsync() : Task.FromResult(string.Empty),
                _themeCatalog?.ThemesDirectory,
                () => _extensionPlugins?.CommonTools.Tools ?? CommonToolRegistry.BuiltIns);
            _settingsWindow = new SettingsWindow(_settingsViewModel, _themeManager, _windowLayout);
            _settingsWindow.LauncherRecorder.RecordingChanged += recording =>
            {
                if (_inputHooks is not null) _inputHooks.RecordingHotKey = recording;
                if (_mainWindow is not null)
                    _mainWindow.PreviewRegisteredHotKey = recording ? _settingsWindow.LauncherRecorder.PreviewCombination : null;
            };
        }

        _settingsWindow.ShowAndActivate();
    }

    /// <summary>Shows a non-blocking status banner (and Settings Center feedback); queued until the launcher exists.</summary>
    private void ReportStatus(string message)
    {
        if (_viewModel is null)
        {
            _pendingStatus.Add(message);
            return;
        }

        _viewModel.ShowTransientStatus(message);
        _settingsViewModel?.ShowFeedback(message);
    }

    private void OnUserThemesChanged(IReadOnlyList<ThemeDefinition> themes)
    {
        if (_themeManager is null) return;

        bool reapplied = _themeManager.SetUserThemes(themes);
        _settingsViewModel?.RefreshAll();

        if (reapplied && _themeManager.ActiveTheme is { IsUserDefined: true } active)
        {
            ReportStatus($"已热重载主题“{active.DisplayName}”");
        }
        else
        {
            ReportStatus($"自定义主题列表已更新（共 {_themeManager.UserThemes.Count} 个）");
        }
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

    private async Task LoadExtensionPluginsAsync(
        string pluginsDirectory,
        IPluginContext context,
        IPluginHostServices services,
        IReadOnlyCollection<string> reservedIds)
    {
        try
        {
            ExtensionPluginLoader.WriteReadmeIfMissing(pluginsDirectory);
            AppSettings settings = _currentSettings;
            ExtensionPluginSet set = await Task.Run(() => ExtensionPluginLoader.LoadAsync(
                    pluginsDirectory,
                    context,
                    services,
                    settings.DisabledPlugins,
                    settings.PluginTriggerOverrides,
                    reservedIds))
                .ConfigureAwait(true);

            _extensionPlugins = set;
            _orchestrator?.SetExtensionPlugins(set.Plugins);
            _settingsViewModel?.RefreshAll();
            if (set.ResultTypes.Count > 0 || set.Plugins.Count > 0)
            {
                _viewModel?.NotifyExtensionsLoaded(set.ResultTypes);
            }

            int failed = set.Reports.Count(r => r.State == PluginLoadState.Failed);
            if (failed > 0)
            {
                _viewModel?.ShowTransientStatus($"{failed} 个插件加载失败，输入 >diag 查看详情");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SnapFind.App] Extension plugin loading failed: {ex}");
        }
    }

    private List<string> BuildPluginDiagnostics()
    {
        var lines = new List<string>
        {
            $"Settings: {_settingsStore?.FilePath}{(_settingsStore?.LastLoadError is { } err ? $" (load error: {err})" : string.Empty)}",
            $"Themes: {_themeCatalog?.ThemesDirectory} · active={_themeManager?.CurrentThemeId} requested={_themeManager?.RequestedThemeId} · user=[{string.Join(", ", _themeManager?.UserThemes.Select(t => t.Id) ?? [])}]"
        };

        if (_extensionPlugins is null)
        {
            lines.Add("Extension plugins: loading…");
        }
        else
        {
            lines.AddRange(_extensionPlugins.FormatDiagnostics());
        }

        if (_orchestrator is not null)
        {
            lines.AddRange(_orchestrator.GetPluginFaultSummaries().Select(s => "Fault " + s));
        }

        return lines;
    }

    private void UpdateSettings(AppSettings updated) => ApplySettings(updated, persist: true);

    /// <summary>
    /// Applies settings to every live surface. <paramref name="persist"/> is false for hot reloads of an
    /// externally edited settings.jsonc (the file already holds the new values).
    /// </summary>
    private void ApplySettings(AppSettings updated, bool persist)
    {
        AppSettings previous = _currentSettings;
        bool hotKeyChanged = previous.HotKeyPreset != updated.HotKeyPreset;
        string? hotKeyError = null;
        if (hotKeyChanged && _mainWindow is not null)
        {
            try
            {
                if (!GlobalHotKeyHost.TryParseHotKeyPreset(updated.HotKeyPreset, out _, out _, out string label))
                    hotKeyError = "此组合不可用，已保留原快捷键";
                else
                {
                    updated = updated with { HotKeyPreset = label };
                    if (!_mainWindow.TryApplyHotKey(label, persist ? () => _settingsStore!.Save(updated) : null))
                        hotKeyError = "快捷键已被占用或系统不允许注册，已保留原快捷键";
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                hotKeyError = "无法保存设置，已保留原快捷键";
            }

            if (hotKeyError is not null)
            {
                ReportStatus(hotKeyError);
                if (persist) return;
                updated = updated with { HotKeyPreset = previous.HotKeyPreset };
            }
        }

        _currentSettings = updated;
        if (persist && (!hotKeyChanged || _mainWindow is null))
        {
            try
            {
                _settingsStore?.Save(updated);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                _viewModel?.ShowTransientStatus($"无法写入 settings.jsonc：{ex.Message}");
            }
        }

        MotionTokens.SetUserPreference(updated.EnableAnimations);
        if (_viewModel is not null) _viewModel.ShowResultType = updated.ShowResultType;
        if (_qsViewModel is not null) _qsViewModel.ShowResultType = updated.ShowQuickSwitchType;

        _themeManager?.SetTheme(updated.ThemeId, updated.ColorMode);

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
            else
            {
                // Remove the WinEvent hooks entirely and release the Ctrl+G target, not just the sidebar.
                _dialogTracker?.Stop();
                _inputHooks?.SetActiveFileDialogHwnd(0);
                if (_qsSidebar is { IsVisible: true })
                {
                    _qsSidebar.Hide();
                }
            }
        }

        if (previous.LaunchAtStartup != updated.LaunchAtStartup)
        {
            StartupRegistrationHelper.SetEnabled(updated.LaunchAtStartup);
        }

        if ((previous.LauncherRecentCount != updated.LauncherRecentCount ||
             previous.LauncherResultLimit != updated.LauncherResultLimit ||
             previous.EnableFolderFilter != updated.EnableFolderFilter ||
             previous.EnableFileFilter != updated.EnableFileFilter ||
             previous.EnableCalculator != updated.EnableCalculator ||
             previous.EnableCommands != updated.EnableCommands ||
             previous.EnableCommonTools != updated.EnableCommonTools ||
             previous.Sorting != updated.Sorting ||
             !previous.DisabledCommonTools.SequenceEqual(updated.DisabledCommonTools, StringComparer.OrdinalIgnoreCase)) && _orchestrator is not null)
        {
            _orchestrator.EmptyQueryRecentLimit = updated.LauncherRecentCount;
            _viewModel?.UpdateResultLimit(updated.LauncherResultLimit);
        }

        bool pluginSettingsChanged =
            !previous.DisabledPlugins.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(updated.DisabledPlugins.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase) ||
            previous.PluginTriggerOverrides.Count != updated.PluginTriggerOverrides.Count ||
            previous.PluginTriggerOverrides.Any(kv => !updated.PluginTriggerOverrides.TryGetValue(kv.Key, out string? v) || !string.Equals(v, kv.Value, StringComparison.OrdinalIgnoreCase));

        if (!persist)
        {
            _settingsViewModel?.RefreshAll();
            if (hotKeyError is not null) return;
            _viewModel?.ShowTransientStatus(pluginSettingsChanged
                ? "已应用 settings.jsonc 的修改；插件启用/触发词变更将在重启 SnapFind 后生效"
                : "已应用 settings.jsonc 的外部修改");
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

        _themeCatalog?.Dispose();
        _themeCatalog = null;

        _themeManager?.Dispose();
        _themeManager = null;

        _settingsStore?.Dispose();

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
