using System.Windows.Threading;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Threading;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class RunningApplicationMenuTests
{
    private const string App = @"C:\示例\测试.exe";
    private static readonly RunningApplicationInstance First = new(100, 10, App, "文档甲");
    private static readonly RunningApplicationInstance Second = new(200, 20, App, "文档乙", true);

    [Fact]
    public void AppElevation_ImmediatelyFollowsNormalLaunch_WithoutChangingFileActions()
    {
        foreach (bool running in new[] { false, true })
        {
            var app = LauncherActionModel.BuildActionsForItem(App, false, "app", isRunning: running);
            Assert.Equal("启动应用", app[0].Title);
            Assert.True(app[0].IsDefault);
            Assert.Equal("以管理员身份运行", app[1].Title);
            Assert.Equal("Ctrl+Shift+Enter", app[1].ShortcutHint);
            Assert.False(app[1].IsDefault);
            Assert.Equal(["open", "run_as_admin", "reveal", "copy_path", "open_terminal", "properties"],
                app.Take(6).Select(a => a.ActionId));
            var file = LauncherActionModel.BuildActionsForItem(App, false, "file", isRunning: running);
            Assert.Equal(["open", "reveal", "copy_path", "open_terminal", "run_as_admin", "properties"],
                file.Take(6).Select(a => a.ActionId));
        }
    }

    [Fact]
    public void ExactPathsAndInstanceIdentity_RejectSameNameAndRecycledProcessIds()
    {
        Assert.Equal(App, RunningApplicationService.Normalize(@"C:\示例\临时\..\测试.exe", ".exe"));
        Assert.Null(RunningApplicationService.Normalize(@"测试.exe", ".exe"));
        Assert.Null(RunningApplicationService.Normalize(@"\\主机\共享\测试.exe", ".exe"));
        Assert.Null(RunningApplicationService.Normalize(@"C:\示例\测试.exe.txt", ".exe"));
        var matches = RunningApplicationService.Match(
            new Dictionary<string, string> { [App] = App, ["快捷方式"] = App, ["同名"] = @"D:\测试.exe" },
            [First, First with { WindowTitle = "同一个进程的其他窗口" }, Second]);
        Assert.Equal([First, Second], matches[App]);
        Assert.Equal(matches[App], matches["快捷方式"]);
        Assert.False(matches.ContainsKey("同名"));
        Assert.True(RunningApplicationService.SameInstance(First, 100, 10, App));
        Assert.False(RunningApplicationService.SameInstance(First, 100, 11, App));
        Assert.False(RunningApplicationService.SameInstance(First, 100, 10, @"D:\测试.exe"));
        Assert.False(RunningApplicationService.SameInstance(First, 101, 10, App));
        Assert.False(RunningApplicationService.SameInstance(First, 100, null, App));
    }

    [Fact]
    public void ShellProtection_UsesTheShellPidNotTheImageName()
    {
        const int shell = 1_000_000_007;
        Assert.True(RunningApplicationService.IsProtectedProcess(shell, shell));
        Assert.True(RunningApplicationService.IsProtectedProcess(Environment.ProcessId, shell));
        Assert.False(RunningApplicationService.IsProtectedProcess(shell + 1, shell));
        Assert.True(RunningApplicationService.IsProtectedProcess(shell + 1, shell + 1));
    }

    [Fact]
    public async Task OwnProcessAndUnknownTargets_AreRejectedBeforeOpeningAHandle()
    {
        using var sta = new StaWorkerQueue();
        var service = new RunningApplicationService(sta);
        Assert.Equal(EndApplicationResult.Protected, await service.EndAsync(First with { ProcessId = Environment.ProcessId }));
        Assert.Equal(EndApplicationResult.Protected, await service.EndAsync(First with { ProcessId = 0 }));
        Assert.Empty(await service.FindAsync([]));
        Assert.Empty(await service.FindAsync([@"C:\不存在\文档.txt"]));
    }

    [Theory]
    [InlineData("app", @"C:\工具.lnk", true)]
    [InlineData("file", @"C:\工具.EXE", true)]
    [InlineData("folder", @"C:\工具.exe", false)]
    [InlineData("file", @"C:\工具.txt", false)]
    [InlineData("system", "sys:tool:cmd", false)]
    [InlineData("plugin", @"C:\工具.exe", false)]
    public void OnlyRunningAppsOfferTermination(string kind, string key, bool expected)
    {
        var actions = LauncherActionModel.BuildActionsForItem(key, false, kind, isRunning: true);
        Assert.Equal(expected, actions.Any(a => a is { ActionId: "end_process", IsDangerous: true }));
        Assert.DoesNotContain(LauncherActionModel.BuildActionsForItem(key, false, kind), a => a.IsDangerous);
    }

    [Fact]
    public Task SingleInstance_DefaultCancelAndChangingSelectionNeverEndAProcess() =>
        WithLauncherAsync([First], async (vm, fake) =>
        {
            Assert.Equal("运行中", vm.SelectedItem!.RunningLabel);
            vm.OpenActionMenu();
            await vm.ExecuteActionAsync("end_process");
            Assert.Equal("取消", vm.SelectedAction!.Title);
            Assert.Contains("100", vm.ActionMenuDescription, StringComparison.Ordinal);
            Assert.Contains("未保存", vm.ActionMenuDescription, StringComparison.Ordinal);
            await vm.ExecuteActionAsync("confirm_end_process");
            Assert.Empty(fake.Ended);
            await vm.ExecuteSelectedActionAsync();
            Assert.False(vm.IsActionMenuOpen);
            vm.OpenActionMenu();
            await vm.ExecuteActionAsync("end_process");
            vm.MoveActionSelection(1);
            vm.MoveSelection(1);
            Assert.False(vm.IsProcessActionPending);
            await vm.ExecuteActionAsync("confirm_end_process");
            Assert.Empty(fake.Ended);
            vm.MoveSelection(-1);
            vm.OpenActionMenu();
            await vm.ExecuteActionAsync("end_process");
            vm.SetLauncherVisible(false);
            Assert.False(vm.IsProcessActionPending);
            Assert.False(vm.SelectedItem!.IsRunning);
            Assert.True(fake.MonitorToken.IsCancellationRequested);
        });

    [Fact]
    public Task ResultLimit_RapidChangesCancelOldBatchesAndKeepAValidSelection() =>
        WithLauncherAsync([First], async (vm, _) =>
        {
            vm.QueryText = ">";
            for (int i = 0; i < 100 && vm.Results.Count != 14; i++) await Task.Delay(20);
            Assert.Equal(14, vm.Results.Count);
            vm.SelectedItem = vm.Results[13];
            vm.OpenActionMenu();
            vm.UpdateResultLimit(1);
            Assert.Same(Assert.Single(vm.Results), vm.SelectedItem);
            Assert.False(vm.IsActionMenuOpen);
            vm.UpdateResultLimit(10);
            vm.UpdateResultLimit(2);
            vm.QueryText = "psh";
            for (int i = 0; i < 100 && vm.SelectedItem?.ItemKey != "sys:tool:psh"; i++) await Task.Delay(20);
            Assert.Equal("sys:tool:psh", vm.SelectedItem!.ItemKey);
            Assert.Equal(["sys:tool:psh", "sys:tool:psha"], vm.Results.Select(row => row.ItemKey));
            vm.QueryText = ">";
            for (int i = 0; i < 100 && vm.Results.Count != 2; i++) await Task.Delay(20);
            Assert.Equal(2, vm.Results.Count);
            Assert.Contains(vm.SelectedItem, vm.Results);
        });

    [Fact]
    public Task FilePreview_OpensOnlyWithTheMenu_AndClearsOnSelectionHideAndDismiss() =>
        WithLauncherAsync([First], async (vm, _) =>
        {
            var folder = Directory.CreateTempSubdirectory("SnapFind_LocalPreview_");
            try
            {
                string path = Path.Combine(folder.FullName, "原文.txt");
                await File.WriteAllTextAsync(path, "这是一段本地文本");
                var file = new LauncherResultItemVm(new(path, "原文.txt", "", false, 1, "file", []));
                vm.Results.Add(file);
                vm.SelectedItem = file;
                Assert.Null(vm.ActionPreview);
                vm.OpenActionMenu();
                vm.CloseActionMenu();
                await Task.Delay(50);
                Assert.Null(vm.ActionPreview);
                vm.OpenActionMenu();
                for (int i = 0; i < 100 && vm.ActionPreview is null; i++) await Task.Delay(20);
                Assert.Equal("这是一段本地文本", vm.ActionPreview?.Text);
                vm.SelectedItem = vm.Results[0];
                Assert.Null(vm.ActionPreview);
                vm.SelectedItem = file;
                vm.OpenActionMenu();
                vm.SetLauncherVisible(false);
                await Task.Delay(50);
                Assert.Null(vm.ActionPreview);
            }
            finally { folder.Delete(recursive: true); }
        });

    [Fact]
    public Task MultiInstance_ConfirmationTargetsOnlyTheSelectedIdentityOnce() =>
        WithLauncherAsync([First, Second], async (vm, fake) =>
        {
            var row = vm.SelectedItem!;
            Assert.True(row.HasUnresponsiveInstance);
            Assert.Equal("运行中，共 2 个实例，其中 1 个无响应", row.RunningLabel);
            vm.OpenActionMenu();
            await vm.ExecuteActionAsync("end_process");
            Assert.Equal(3, vm.ActiveActions.Count);
            Assert.Contains(vm.ActiveActions, a => a.Title.Contains("无响应", StringComparison.Ordinal)
                && a.Title.Contains("文档乙", StringComparison.Ordinal) && a.ShortcutHint.Contains("200", StringComparison.Ordinal));
            await vm.ExecuteActionAsync("process:9999");
            Assert.Empty(fake.Ended);
            vm.MoveActionSelection(2);
            await vm.ExecuteSelectedActionAsync();
            Assert.Equal("取消", vm.SelectedAction!.Title);
            Assert.Contains("200", vm.ActionMenuDescription, StringComparison.Ordinal);
            vm.MoveActionSelection(1);
            Assert.True(vm.SelectedAction!.IsDangerous);
            await vm.ExecuteSelectedActionAsync();
            await vm.ExecuteActionAsync("confirm_end_process");
            Assert.Equal(Second, Assert.Single(fake.Ended));
            Assert.False(row.HasUnresponsiveInstance);
            Assert.Equal("运行中", row.RunningLabel);
        });

    [Theory]
    [InlineData(EndApplicationResult.AlreadyExited, "已退出", false)]
    [InlineData(EndApplicationResult.Protected, "受保护", true)]
    [InlineData(EndApplicationResult.AccessDenied, "权限不足", true)]
    [InlineData(EndApplicationResult.Failed, "未能结束", true)]
    public Task ReportsResultAndPreservesStateOnFailure(EndApplicationResult result, string message, bool running) =>
        WithLauncherAsync([Second], async (vm, fake) =>
        {
            fake.Outcome = result;
            vm.OpenActionMenu();
            await vm.ExecuteActionAsync("end_process");
            vm.MoveActionSelection(1);
            await vm.ExecuteSelectedActionAsync();
            Assert.Contains(message, vm.StatusBannerText, StringComparison.Ordinal);
            Assert.Equal(running, vm.SelectedItem!.IsRunning);
        });

    private sealed class ProbePlugin(string id, Func<Task<IReadOnlyList<SearchResultItem>>> results) : ISnapFindPlugin, IPluginQueryTimeoutPolicy
    {
        public PluginMetadata Metadata { get; } = new(id, "测试插件", new Version(1, 0), []);
        public TimeSpan QueryTimeout => TimeSpan.FromSeconds(4);
        public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
            => results();
        public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ContextAction>>([]);
        public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("查询不应执行工具");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int i = 0; i < 150 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateRegistration_RefreshesAnEmptyQueryResultOnceVisible(bool hidden)
    {
        CommonToolRegistry? registry = null;
        await using var system = new SystemCommandsPlugin(registry: () => registry);
        await using var owner = new ProbePlugin("demo", () => Task.FromResult<IReadOnlyList<SearchResultItem>>([]));
        await WithLauncherAsync([First], async (vm, _) =>
        {
            vm.QueryText = "newid";
            await WaitForAsync(() => vm.Results.Count == 0);
            if (hidden) vm.SetLauncherVisible(false);
            registry = new CommonToolRegistry();
            var manifest = PluginManifest.Parse("""
                {"id":"demo","type":"dll","tools":[{"id":"lower","name":"复制唯一标识","aliases":["newid"]}]}
                """, Path.GetTempPath());
            Assert.Null(registry.Register(manifest, owner));
            vm.NotifyExtensionsLoaded(new ResultTypeRegistry());
            if (hidden)
            {
                await Task.Delay(80);
                Assert.Empty(vm.Results);
                vm.SetLauncherVisible(true);
            }
            await WaitForAsync(() => vm.Results.Count == 1);
            Assert.Equal("sys:tool:plugin:demo:lower", vm.SelectedItem!.ItemKey);
        }, system);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LatePluginBatch_PreservesOnlyUnchangedPreviewOrConfirmation(bool application, bool changed)
    {
        var folder = Directory.CreateTempSubdirectory("SnapFind_LateBatch_");
        try
        {
            string path = application ? App : Path.Combine(folder.FullName, "示例.txt");
            if (!application) await File.WriteAllTextAsync(path, "预览内容");
            var gate = new TaskCompletionSource<IReadOnlyList<SearchResultItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var early = new ProbePlugin("early", () =>
                Task.FromResult<IReadOnlyList<SearchResultItem>>([new(path, "示例", "", 1, application ? "app" : "file")]));
            await using var late = new ProbePlugin("late", () => gate.Task);
            await WithLauncherAsync([First], async (vm, fake) =>
            {
                vm.QueryText = "示例";
                await WaitForAsync(() => vm.Results.Count == 1 && (!application || vm.SelectedItem!.IsRunning));
                var row = vm.SelectedItem;
                vm.OpenActionMenu();
                if (application) await vm.ExecuteActionAsync("end_process");
                else await WaitForAsync(() => vm.ActionPreview is not null);
                var preview = vm.ActionPreview;
                var action = vm.SelectedAction;
                string firstLatency = vm.LatencyText;
                await Task.Delay(30);
                gate.SetResult(changed ? [new(path, "不同目标", "", 900, "script")] : []);
                await WaitForAsync(() => firstLatency != vm.LatencyText);
                Assert.Equal(!changed, vm.IsActionMenuOpen);
                Assert.Equal(application && !changed, vm.IsProcessActionPending);
                if (!changed)
                {
                    Assert.Same(row, vm.SelectedItem);
                    Assert.Same(action, vm.SelectedAction);
                    Assert.Same(preview, vm.ActionPreview);
                }
                else
                {
                    Assert.NotSame(row, vm.SelectedItem);
                    Assert.Null(vm.ActionPreview);
                    await vm.ExecuteActionAsync("confirm_end_process");
                }
                Assert.Empty(fake.Ended);
            }, early, late);
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class FakeApplications(RunningApplicationInstance[] instances) : IRunningApplicationService
    {
        public CancellationToken MonitorToken { get; private set; }
        public List<RunningApplicationInstance> Ended { get; } = [];
        public EndApplicationResult Outcome { get; set; } = EndApplicationResult.Ended;

        public Task<IReadOnlyDictionary<string, IReadOnlyList<RunningApplicationInstance>>> FindAsync(
            IReadOnlyCollection<string> appPaths, CancellationToken ct = default)
        {
            MonitorToken = ct;
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<RunningApplicationInstance>>>(
                new Dictionary<string, IReadOnlyList<RunningApplicationInstance>> { [App] = instances });
        }

        public Task<EndApplicationResult> EndAsync(RunningApplicationInstance instance, CancellationToken ct = default)
        {
            Ended.Add(instance);
            return Task.FromResult(Outcome);
        }
    }

    private static async Task WithLauncherAsync(RunningApplicationInstance[] instances, Func<LauncherViewModel, FakeApplications, Task> verify,
        ISnapFindPlugin? builtIn = null, ISnapFindPlugin? extension = null)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var fake = new FakeApplications(instances);
                    await using var store = new FrecencyStore(":memory:");
                    using var icons = new WpfIconCache();
                    using var metadata = new LazyMetadataEnricher();
                    await using var ipc = new SnapFindIpcClient("SnapFind.Menu.Tests." + Guid.NewGuid());
                    var search = new SearchOrchestrator(store, null, [builtIn ?? new SystemCommandsPlugin()], extension is null ? [] : [extension]);
                    await using var vm = new LauncherViewModel(dispatcher, search,
                        store, metadata, icons, ipc, "测试", runningApplications: fake);
                    vm.Results.Add(new LauncherResultItemVm(new(App, "测试应用", "", false, 1, "app", [])));
                    vm.Results.Add(new LauncherResultItemVm(new("sys:settings", "设置", "", false, 1, "system", [])));
                    vm.SelectedItem = vm.Results[0];
                    vm.SetLauncherVisible(true);
                    for (int i = 0; i < 100 && !vm.SelectedItem.IsRunning; i++) await Task.Delay(20);
                    Assert.True(vm.SelectedItem.IsRunning);
                    await verify(vm, fake);
                    done.TrySetResult();
                }
                catch (Exception ex) { done.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(8));
    }
}
