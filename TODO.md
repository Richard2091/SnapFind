# 待办事项

## 文件对话框目录切换

- [ ] **偶发漏检文件对话框**（旧代码同样存在，不是这次范围收紧引入的）
  - 现象：`FileDialogTracker` 在第一个文件对话框关闭后，偶尔对后续所有对话框都不再响应，sidebar 不出现。用测试 harness 依次弹出打开/保存/文件夹/旧式对话框，约 3–4 次运行中出现 1 次；同进程里另一个独立的 WinEvent 钩子仍能收到事件。一加调试日志就无法复现，疑似与时序有关。
  - 已排除：KB 2682659（本机 0/30 复现）。
  - 怀疑方向：
    - `Win32Native.GetWindowTextTimeout` 用的 `SendMessageTimeout` 只带 `SMTO_ABORTIFHUNG`，没有 `SMTO_BLOCK`，WinEvent 回调可能在 `InspectDialogBounds` 中重入。
    - 对正在被结束的进程的窗口调用时被阻塞。
  - 可尝试：
    - 加上 `SMTO_BLOCK`。
    - 加重入保护。
    - 把评估移出回调（已有 `WmReevaluate` 线程消息）。
    - 抓卡住线程的原生调用栈（procdump / dotnet-dump）。
  - 当前进展：`119c079` 已收紧文件对话框识别范围，偶发漏检仍待定位。重复排查分支已清理。
