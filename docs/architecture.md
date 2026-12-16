# SnapFind 整体架构与双进程通信规格书

> 本文保留初始架构目标和路线图。0.9.1 的实际安装包目标为 `win-x64`。系统服务、备用登录任务、独立索引进程及构建验证步骤见[本地发布与验证](release.md)。

> 目标框架：.NET 10 (x64 / ARM64) | UI：WPF + WPF-UI | 架构：双进程隔离（提权索引服务 + 普通权限 UI 进程）

## 1. Solution 工程目录与依赖边界

```text
SnapFind.sln
├── Directory.Build.props           # 统一 .NET 10、Nullable/ImplicitUsings、AOT/Trim 静态分析基线
├── src/
│   ├── SnapFind.Protocol/          # 纯净共享契约库（零 UI 依赖，AOT 兼容）：IPC 帧、消息 DTO、STJ 源生成上下文
│   ├── SnapFind.Engine/            # NTFS MFT/USN 索引引擎、FRN 内存树、快照序列化、拼音与模糊检索（无 UI 依赖，AOT 兼容）
│   ├── SnapFind.Service/           # 提权后台进程：宿主管理（Windows Service / --standalone）+ Named Pipe 服务端
│   ├── SnapFind.PluginSdk/         # 独立插件 SDK（公开接口、Result/Action 模型、上下文契约，版本稳定）
│   ├── SnapFind.Core/              # UI 侧业务核心：配置加载(JSONC)、Frecency 本地库(SQLite)、渐进式融合重排、插件宿主(ALC + 脚本)
│   ├── SnapFind.Platform.Win32/    # Win32/COM/UIA 封装：全局 Hook、IShellWindows、Quick Switch 贴靠、图标/元数据异步提取
│   ├── SnapFind.App/               # WPF 主进程：Launcher 浮窗、Quick Switch 贴靠条、设置页(WPF-UI)、主题引擎、托盘
│   └── Plugins/                    # 内置插件（均实现 SnapFind.PluginSdk）
│       ├── SnapFind.Plugin.Files/      # 桥接 Service 索引结果
│       ├── SnapFind.Plugin.Apps/       # 开始菜单 / UWP / PATH 应用检索
│       ├── SnapFind.Plugin.System/     # 关机/锁屏/控制面板及 >diag 自诊断命令
│       └── SnapFind.Plugin.Calc/       # 表达式计算器
└── tests/
    ├── SnapFind.Protocol.Tests/
    ├── SnapFind.Engine.Tests/
    └── SnapFind.Core.Tests/
```

**硬性依赖约束**：
- `SnapFind.Service` 只能引用 `SnapFind.Engine` 和 `SnapFind.Protocol`，**严禁引用 WPF、SQLite 或 `SnapFind.Core`**。
- `SnapFind.Service`、`SnapFind.Engine`、`SnapFind.Protocol` 必须满足 `PublishAot=true` 兼容（禁止运行时反射序列化，P/Invoke 统一使用 `[LibraryImport]`）。
- 所有对 `user32`/`shell32`/COM/UIA 的底层调用必须收敛在 `SnapFind.Platform.Win32` 内，通过接口注入 `SnapFind.App`。

## 2. 双进程生命周期与权限边界

| 维度 | `SnapFind.Service`（后端） | `SnapFind.App`（前端） |
| :--- | :--- | :--- |
| 运行权限 | `LocalSystem`（服务模式）或 管理员（`--standalone`） | 当前登录用户普通权限（Medium IL） |
| 核心职责 | 本地 NTFS 卷初扫、USN 实时增量、内存检索 Top-N | 界面渲染、全局快捷键、Quick Switch、Frecency、配置、插件、网络盘/Shell |
| 持久化路径 | 无用户态配置；仅在 `%ProgramData%\SnapFind\cache\` 存二进制索引快照 | 安装版：`%AppData%\SnapFind\`；便携版（检测同级 `portable.flag`）：`./data/` |
| 启动模式 | `--service`（Windows Service） / `--standalone --parent-pid <pid>` | 常规 GUI 进程（单实例 Mutex：`Local\SnapFind.App.SingleInstance`） |

### 2.1 宿主、安全边界与断线恢复规则
1. **Named Pipe 最小权限与安全隔离**：管道名固定为 `SnapFind.Ipc.v1`（`--standalone` 模式下可追加 PID 避免冲突）。
   - **`--standalone` 模式**：`PipeSecurity` **仅授予当前启动用户 SID 与 `LocalSystem`/`Administrators` 访问权限**，严禁对 `AuthenticatedUsers` 开放。
   - **Windows Service 模式**：授予 `AuthenticatedUsers` 基础连接后，服务端在握手前必须通过 `GetNamedPipeClientProcessId` 检查客户端进程 Token——**拒绝 Low IL（低完整性）与 AppContainer 沙箱进程**；限制最大并发连接数（如 4），对 `reindex` 实施冷却频控（至少间隔 5 秒防 DoS），并在多用户环境下默认过滤非当前会话用户的 `C:\Users\<OtherUser>` 私有路径。
2. **孤儿进程保护**：`--standalone` 模式下，Service 监听 `--parent-pid`，若 UI 进程异常退出，Service 在 3 秒内自动退出。
3. **便携版 UAC 拒绝降级**：`--standalone` 模式下若用户取消 UAC 提权弹窗，UI 进程仍以普通权限正常启动，自动降级为应用/计算器/系统命令/脚本启动器模式，并在文件区显示可点击重新提权的非阻塞提示条。
4. **UIPI 权限边界（管理员窗口隔离）**：受 Windows UIPI 保护，普通权限（Medium IL）的 `SnapFind.App` 无法向管理员权限（High IL）窗口发送控制消息或拦截其全局按键。Quick Switch 遇到管理员弹窗时优雅降级为复制路径与轻提示；高权限窗口完整控制（签名 + `uiAccess="true"` 清单）规划至 **v1.1+**。
5. **自动重连与降级**：UI 进程维护后台重连状态机（指数退避：200ms → 500ms → 1s → 上限 5s）。Service 离线或正在初扫时，**Launcher 仍必须正常呼出**，应用/计算器/系统命令/插件照常可用，仅文件结果区显示非阻塞状态条（如“正在重建索引 42%”或“文件索引服务未连接”）。

## 3. Named Pipe 通信协议（`SnapFind.Protocol`）

采用全双工异步流，支持单连接多路复用（类 WebSocket JSON 模式）。

### 3.1 帧结构
```text
+-------------------+-----------------------------------+
| Length (4 bytes)  | UTF-8 JSON Payload (Length bytes) |
| Int32 LittleEndian| Max frame size: 4 MB              |
+-------------------+-----------------------------------+
```
序列化统一使用 `System.Text.Json` Source Generator（`[JsonSerializable]`），禁止反射。

### 3.2 消息信封（Envelope）
```csharp
public enum MessageKind : byte { Request = 1, Response = 2, Cancel = 3, Event = 4 }

public sealed record IpcEnvelope(
    MessageKind Kind,
    long CorrelationId,          // 客户端递增 ID，用于匹配响应与取消
    string Method,               // 如 "search", "status", "reindex", "index.progress"
    JsonElement? Payload,
    IpcError? Error = null
);

public sealed record IpcError(string Code, string Message);
```

### 3.3 核心契约（P0）
- **`search` (Request → Response)**
  - 请求：`{ "query": "zs doc", "scopePath": "D:\\Work", "maxResults": 150, "filter": "All|File|Folder" }`
  - 响应：`{ "items": [ { "name": "...", "parentPath": "...", "isDir": false, "baseScore": 850, "matchRanges": [[0,2]] } ], "totalMatched": 320, "elapsedMs": 1.4 }`
  - **元数据懒加载说明**：底层 `FSCTL_ENUM_USN_DATA` 不包含文件大小与修改时间，故阶段一 `search` 响应**不返回** `size` 与 `modifiedUtcTicks`；UI 侧仅对最终展示的 Top 50 结果，与图标提取共用有限并发队列按需异步补全文件大小与修改时间。
  - 取消语义：用户输入变更时，UI 立即发送 `Kind=Cancel`（携带上一条 `CorrelationId`）并取消本地 `CancellationToken`，Service 侧立刻中止旧检索线程。
- **`status` (Request → Response)**：返回各盘符索引状态（`Idle` / `Scanning` / `Watching` / `Error`）、总条目数、服务内存占用、快照命中状态与最近异常摘要（供 `>diag` 诊断面板使用）。
- **`reindex` (Request → Response)**：触发指定卷或全部 NTFS 卷重建索引（带频控冷却）。
- **`index.progress` / `index.ready` (Event)**：服务端单向推送扫描进度（节流至每 250ms 最多 1 条）及就绪事件。

## 4. 渐进式并行召回、融合排序与防卡死隔离

### 4.1 渐进式分批上屏（解决 Top-150 截断与慢插件木桶效应）
用户输入时，UI 进程同时并发触发多路召回，**不等待慢数据源拖垮首屏**：
1. **Batch 1（0–5 ms 首屏即出）**：本地 Frecency 热表（内存常驻 <5,000 条，耗时 <0.05 ms，异步落盘 SQLite）+ 内存内置插件（应用/计算器/系统命令）立即去重合并渲染，确保高频常用文件（如上万个同名 `README.md` 中的常开项）**100% 不被后端 Top-150 截断**。
2. **Batch 2（5–15 ms 增量刷新）**：`SnapFind.Service` 返回纯内存 Top-150 文件/目录，UI 侧按唯一路径与热表去重合并，统一按 `FinalScore = BaseScore + FrecencyBoost + ExactBonus` 重排输出 Top 50 至 WPF 虚拟化列表。
3. **Batch 3（异步追加）**：第三方 C# 插件与前缀触发的脚本插件结果在各自超时内返回后按分值插排补入，绝不阻塞前两批打字响应。
4. **热表幽灵项校验**：对于热表召回中未被 Service 命中的极少数本地路径（<10 条），异步执行轻量 `Path.Exists` 校验（**严格跳过 `\\server\` UNC 网络路径**防止卡死），已删除文件自动从热表懒淘汰。

### 4.2 四重防假死硬隔离（杜绝拖死 UI 与 `explorer.exe`）

| 高危环节 | 隔离线程/模型 | 硬超时阈值 | 超时/异常降级策略 |
| :--- | :--- | :--- | :--- |
| 全局键鼠 Hook | 独立原生消息循环线程 | **< 1 ms** | 回调内只允许 `Channel<InputEvent>.Writer.TryWrite`，严禁同步调用任何业务/COM/IPC |
| IPC 文件检索 | 异步 `Task` + `CancellationToken` | **300 ms** | 取消当前等待，界面保留本地插件与热表结果，不阻塞输入法与按键 |
| UIA / `IShellWindows` | 专用单线程 STA Worker | **400 ms** | 放弃本次对话框贴靠或路径抓取，记录降级日志，绝不阻塞目标应用 |
| Shell 图标与元数据 | 有界并发队列（Concurrency=2）+ LRU 缓存 | **200 ms** | 先渲染扩展名默认图标占位，仅对可见 Top-50 异步回填真实图标及文件大小/修改时间；网络盘/坏快捷方式超时即熔断 |

### 4.3 全局异常兜底与插件熔断
- 订阅 `AppDomain.UnhandledException`、`DispatcherUnhandledException`、`TaskScheduler.UnobservedTaskException`。
- 插件抛出的异常必须在 `PluginHost` 层捕获隔离（单个插件连续崩溃 3 次自动临时熔断并提示用户，不影响主程序）。
- 日志写入本地滚动文件（`logs/app-.log`、`logs/service-.log`，保留最近 7 天）。

### 4.4 可观测性与内置自诊断（`>diag`）
内置 `>diag` 系统命令，呼出即可一键查看或复制结构化诊断报告（脱敏路径/匿名统计）：
- 各 NTFS 卷索引状态、条目数、快照加载/追平耗时、Service 内存占用；
- Named Pipe 连通状态与最近 IPC 往返延迟（RTT）；
- 最近 20 条 400ms / 200ms 超时降级与 UIPI 拦截原因；
- 当前/上一前景窗口类名、DPI 缩放与 Quick Switch 命中判定结果。

## 5. 里程碑拆分（交付给 Antigravity 按序执行）

- **M0（骨架与通信闭环）**：配置 `Directory.Build.props`（.NET 10 + AOT 分析基线）、搭建 Solution 结构、实现 `SnapFind.Protocol` 帧读写与 `--standalone` 最小权限 Named Pipe 连通，跑通 `status` 与 Mock `search` 端到端集成测试。
- **M1（索引引擎、快照与渐进 Launcher）**：接入 `SnapFind.Engine`（零引用 `FileNode` + `Utf8NameArena` + 二进制快照 USN 追平 + 拼音检索），WPF 极简 Launcher 呼出与毫秒级搜文件，打通渐进式分批上屏与 Frecency 排序。
- **M2（Quick Switch 与 Explorer 增强）**：实现 `SnapFind.Platform.Win32` 多屏 DPI 侧边栏贴靠、Win11 多标签 `Ctrl+G` 路径同步、UIPI 降级提示、Explorer 默认英文直输+内置拼音秒出与 UIA 空白处双击菜单。
- **M3（四套主题与配置系统）**：落地四套内置主题（Win10 / Win11 / Win 毛玻璃 / 液态玻璃）及 Win10 拖动防掉帧优化、`theme.json` 崩溃隔离热加载、保留注释的 `settings.jsonc` 修补写入与 WPF-UI 设置页。
- **M4（插件生态、自诊断与打包发布）**：完善 `SnapFind.PluginSdk`（`IAsyncDisposable` + ALC 隔离加载）、前缀触发 `oneshot` 脚本插件协议、`>diag` 自诊断命令、Windows Service 安装器与便携版打包。
- **M5（官网与文档站上线）**：按 [`docs/website.md`](website.md) 构建 VitePress 官网与中文在线文档站并配置 GitHub Pages 自动部署。
- **v1.1 扩展路线**：`override.xaml` 深度模板覆盖、常驻 `persistent` NDJSON 脚本模式、ALC 运行时动态热卸载、可选代码签名 `uiAccess` 管理员弹窗兼容。
