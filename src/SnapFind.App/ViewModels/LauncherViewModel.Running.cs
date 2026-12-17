using SnapFind.Core.Search;
using SnapFind.Platform.Win32;

namespace SnapFind.App.ViewModels;

public sealed partial class LauncherViewModel
{
    private readonly IRunningApplicationService? _runningApplications;
    private CancellationTokenSource? _monitor;
    private RunningApplicationInstance[]? _choices;
    private RunningApplicationInstance? _confirmation;
    private bool _launcherVisible;
    private bool _ending;

    public string ActionMenuTitle { get; private set; } = string.Empty;
    public string? ActionMenuDescription { get; private set; }
    public bool IsProcessActionPending => _choices is not null;

    public void SetLauncherVisible(bool visible)
    {
        if (_launcherVisible == visible) return;
        _launcherVisible = visible;
        if (!visible)
        {
            if (_advancedMode)
            {
                _searchCts?.Cancel();
                _refreshExtensionsOnShow = true;
            }
            CloseActionMenu();
            foreach (var row in Results) row.SetInstances([]);
        }
        else if (_refreshExtensionsOnShow)
        {
            TriggerSearch(QueryText);
            return;
        }
        RestartRunningMonitor();
    }

    private void StopRunningMonitor()
    {
        _monitor?.Cancel();
        _monitor?.Dispose();
        _monitor = null;
    }

    private void RestartRunningMonitor()
    {
        StopRunningMonitor();
        if (!_launcherVisible || _runningApplications is null) return;
        var rows = Results.Where(row => !row.Source.DelegatesExecution &&
            LauncherActionModel.CanTrackRunningState(row.ItemKey, row.IsDir, row.SourceKind)).ToArray();
        if (rows.Length == 0) return;
        _monitor = new CancellationTokenSource();
        _ = MonitorRunningAsync(rows, _monitor.Token);
    }

    private async Task MonitorRunningAsync(LauncherResultItemVm[] rows, CancellationToken ct)
    {
        string[] paths = rows.Select(row => row.ItemKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            // Coalesce progressive search batches. Never enumerate processes for every character typed.
            await Task.Delay(120, ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                var snapshot = await _runningApplications!.FindAsync(paths, ct).ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    foreach (var row in rows)
                    {
                        bool wasRunning = row.IsRunning;
                        row.SetInstances(snapshot.TryGetValue(row.ItemKey, out var instances) ? instances : []);
                        if (IsActionMenuOpen && !IsProcessActionPending && ReferenceEquals(row, SelectedItem)
                            && wasRunning != row.IsRunning)
                        {
                            // Do not rebuild the other actions: preserve selection, scroll and pointer identity.
                            if (row.IsRunning)
                            {
                                ActiveActions.Add(LauncherActionModel.CreateEndProcessAction());
                            }
                            else
                            {
                                if (SelectedAction?.ActionId == "end_process") SelectedAction = ActiveActions[0];
                                ActiveActions.Remove(LauncherActionModel.CreateEndProcessAction());
                            }
                        }
                    }
                }, System.Windows.Threading.DispatcherPriority.Background, ct);
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
    }

    private void ResetProcessAction()
    {
        _choices = null;
        _confirmation = null;
        ActionMenuDescription = null;
        ActionMenuTitle = string.Empty;
        OnPropertyChanged(nameof(IsProcessActionPending));
        OnPropertyChanged(nameof(ActionMenuTitle));
        OnPropertyChanged(nameof(ActionMenuDescription));
    }

    private static string InstanceLabel(LauncherResultItemVm item, RunningApplicationInstance instance)
    {
        string name = string.IsNullOrWhiteSpace(instance.WindowTitle) ? item.Title : instance.WindowTitle;
        return instance.IsUnresponsive ? $"无响应 · {name}" : name;
    }

    private void ShowEndConfirmation(LauncherResultItemVm item, RunningApplicationInstance target)
    {
        _confirmation = target;
        SetActionMenu($"结束“{item.Title}”的进程？",
            $"未保存的内容可能丢失。\n进程号 {target.ProcessId} · {InstanceLabel(item, target)}",
            [
                new("cancel_end_process", "取消", string.Empty, IsDefault: true),
                new("confirm_end_process", "确认结束进程", string.Empty, IsDangerous: true)
            ]);
    }

    private async Task ExecuteProcessActionAsync(LauncherResultItemVm item, string actionId)
    {
        if (_ending || !_launcherVisible || !IsActionMenuOpen || _runningApplications is null ||
            !ReferenceEquals(item, SelectedItem) || !ActiveActions.Any(action => action.ActionId == actionId)) return;
        if (actionId == "cancel_end_process")
        {
            CloseActionMenu();
            return;
        }
        if (actionId == "end_process" && item.IsRunning)
        {
            // Pin the identities shown to the user. A later refresh cannot retarget the confirmation.
            _choices = item.Instances.ToArray();
            if (_choices.Length == 1)
            {
                ShowEndConfirmation(item, _choices[0]);
                return;
            }
            var actions = _choices.Select(instance => new LauncherActionItem($"process:{instance.ProcessId}",
                InstanceLabel(item, instance), $"进程号 {instance.ProcessId}"));
            SetActionMenu("选择要结束的进程", item.Title,
                actions.Prepend(new("cancel_end_process", "取消", string.Empty, IsDefault: true)));
            return;
        }
        if (_choices is null) return;
        if (_confirmation is null)
        {
            var choice = _choices.FirstOrDefault(instance => $"process:{instance.ProcessId}" == actionId);
            if (choice is not null) ShowEndConfirmation(item, choice);
            return;
        }
        if (actionId != "confirm_end_process" || SelectedAction?.ActionId != actionId) return;
        var target = _confirmation;
        _ending = true;
        CloseActionMenu();
        try
        {
            EndApplicationResult result = await _runningApplications.EndAsync(target).ConfigureAwait(true);
            if (!_launcherVisible || !ReferenceEquals(item, SelectedItem)) return;
            ShowTransientStatus(result switch
            {
                EndApplicationResult.Ended => $"已结束进程 {target.ProcessId}",
                EndApplicationResult.AlreadyExited => "所选进程已退出。",
                EndApplicationResult.AccessDenied => "权限不足，无法结束该进程。",
                EndApplicationResult.Protected => "该进程受保护或身份已变化，操作已取消。",
                _ => "未能结束所选进程，请稍后重试。"
            });
            if (result is EndApplicationResult.Ended or EndApplicationResult.AlreadyExited)
                item.SetInstances(item.Instances.Where(instance => instance.ProcessId != target.ProcessId ||
                    instance.StartTimeUtcTicks != target.StartTimeUtcTicks).ToArray());
            RestartRunningMonitor();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            if (_launcherVisible && ReferenceEquals(item, SelectedItem))
                ShowTransientStatus("无法确认进程状态，请稍后重试。");
        }
        finally { _ending = false; }
    }
}
