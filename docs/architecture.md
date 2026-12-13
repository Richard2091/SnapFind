# SnapFind 整体架构与双进程通信规格书

> 目标框架：.NET 9 (x64 / ARM64) | UI：WPF + WPF-UI | 架构：双进程隔离（提权索引服务 + 普通权限 UI 进程）

## 1. Solution 工程目录与依赖边界

```text
SnapFind.sln
├── src/
│   ├── SnapFind.Protocol/          # 纯净共享契约库（零 UI 依赖，AOT 兼容）：IPC 帧、消息 DTO、STJ 源生成上下文
│   ├── SnapFind.Engine/            # NTFS MFT/USN 索引引擎、FRN 内存树、拼音与模糊检索（无 UI 依赖，AOT 兼容）
│   ├── SnapFind.Service/           # 提权后台进程：宿主管理（Windows Service / --standalone）+ Named Pipe 服务端
│   ├── SnapFind.PluginSdk/         # 独立插件 SDK（公开接口、Result/Action 模型、上下文契约，版本稳定）
│   ├── SnapFind.Core/              # UI 侧业务核心：配置加载(JSONC)、Frecency 本地库(SQLite)、两阶段融合重排、插件宿主(ALC + 脚本)
│   ├── SnapFind.Platform.Win32/    # Win32/COM/UIA 封装：全局 Hook、IShellWindows、Quick Switch 贴靠、图标异步提取
│   ├── SnapFind.App/               # WPF 主进程：Launcher 浮窗、Quick Switch 贴靠条、设置页(WPF-UI)、主题引擎、托盘
│   └── Plugins/                    # 内置插件（均实现 SnapFind.PluginSdk）
│       ├── SnapFind.Plugin.Files/      # 桥接 Service 索引结果
│       ├── SnapFind.Plugin.Apps/       # 开始菜单 / UWP / PATH 应用检索
│       ├── SnapFind.Plugin.System/     # 关机/锁屏/控制面板等系统命令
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
| 持久化路径 | 无用户态配置；仅在 `%ProgramData%\SnapFind\cache\` 存可选索引快照 | 安装版：`%AppData%\SnapFind\`；便携版（检测同级 `portable.flag`）：`./data/` |
| 启动模式 | `--service`（Windows Service） / `--standalone --parent-pid <pid>` | 常规 GUI 进程（单实例 Mutex：`Local\SnapFind.App.SingleInstance`） |

### 2.1 宿主与断线恢复规则
1. **Named Pipe 名称与权限**：管道名固定为 `SnapFind.Ipc.v1`（`--standalone` 模式下可追加 PID 避免冲突）。服务端创建管道时必须显式配置 `PipeSecurity`：授予 `LocalSystem` / `Administrators` 完全控制，授予 `AuthenticatedUsers` 读写权限（防止 `SYSTEM` 服务拒绝普通用户进程连接）。
2. **孤儿进程保护**：`--standalone` 模式下，Service 监听 `--parent-pid`，若 UI 进程异常退出，Service 在 3 秒内自动退出。
3. **自动重连与降级**：UI 进程维护后台重连状态机（指数退避：200ms → 500ms → 1s → 上限 5s）。Service 离线或正在初扫时，**Launcher 仍必须正常呼出**，应用/计算器/系统命令/插件照常可用，仅文件结果区显示非阻塞状态条（如“正在重建索引 42%”或“文件索引服务未连接”）。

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
  - 响应：`{ "items": [ { "name": "...", "parentPath": "...", "isDir": false, "size": 1024, "modifiedUtcTicks": 0, "baseScore": 850, "matchRanges": [[0,2]] } ], "totalMatched": 320, "elapsedMs": 1.4 }`
  - 取消语义：用户输入变更时，UI 立即发送 `Kind=Cancel`（携带上一条 `CorrelationId`）并取消本地 `CancellationToken`，Service 侧立刻中止旧检索线程。
- **`status` (Request → Response)**：返回各盘符索引状态（`Idle` / `Scanning` / `Watching` / `Error`）、总条目数、服务内存占用。
- **`reindex` (Request → Response)**：触发指定卷或全部 NTFS 卷重建索引。
- **`index.progress` / `index.ready` (Event)**：服务端单向推送扫描进度（节流至每 250ms 最多 1 条）及就绪事件。

## 4. 并行召回、两阶段融合排序与防卡死隔离

### 4.1 并行召回 + 前端统一精排（解决 Top-150 截断盲区）
1. **多路并行召回**：用户输入时，UI 进程同时并发触发：
   - **后端文件引擎**：`SnapFind.Service` 纯内存初筛返回 Top 150 文件/目录；
   - **本地 Frecency 热表直查**：UI 进程直接扫描内存中的个人高频/最近记录（通常 <5,000 条，耗时 <0.05ms，底层异步落盘 SQLite），确保即便全盘有上万个同名文件（如 `README.md`），用户常开的那个也**100% 不会被后端 Top 150 截断**；
   - **其他插件**：应用、系统命令、计算器、第三方插件。
2. **前端统一去重与精排**：UI 侧按唯一标识（文件路径或插件 ItemKey）去重合并，统一按 `FinalScore = BaseScore + FrecencyBoost + ExactBonus` 排序，输出 Top 50 给 WPF 虚拟化列表。

### 4.2 四重防假死硬隔离（杜绝拖死 UI 与 `explorer.exe`）

| 高危环节 | 隔离线程/模型 | 硬超时阈值 | 超时/异常降级策略 |
| :--- | :--- | :--- | :--- |
| 全局键鼠 Hook | 独立原生消息循环线程 | **< 1 ms** | 回调内只允许 `Channel<InputEvent>.Writer.TryWrite`，严禁同步调用任何业务/COM/IPC |
| IPC 文件检索 | 异步 `Task` + `CancellationToken` | **300 ms** | 取消当前等待，界面保留本地插件与热表结果，不阻塞输入法与按键 |
| UIA / `IShellWindows` | 专用单线程 STA Worker | **400 ms** | 放弃本次对话框贴靠或路径抓取，记录降级日志，绝不阻塞目标应用 |
| Shell 图标提取 | 有界并发队列（Concurrency=2）+ LRU 缓存 | **200 ms** | 先渲染扩展名默认图标占位，异步回填真实图标；网络盘/坏快捷方式超时即熔断 |

### 4.3 全局异常兜底
- 订阅 `AppDomain.UnhandledException`、`DispatcherUnhandledException`、`TaskScheduler.UnobservedTaskException`。
- 插件抛出的异常必须在 `PluginHost` 层捕获隔离（单个插件连续崩溃 3 次自动临时熔断并提示用户，不影响主程序）。
- 日志写入本地滚动文件（`logs/app-.log`、`logs/service-.log`，保留最近 7 天）。

## 5. 里程碑拆分（交付给 Antigravity 按序执行）

- **M0（骨架与通信闭环）**：搭建 Solution 结构、实现 `SnapFind.Protocol` 帧读写与 `--standalone` 模式 Named Pipe 连通，跑通 `status` 与 Mock `search` 端到端集成测试。
- **M1（索引引擎与基础 Launcher）**：接入 `SnapFind.Engine`（NTFS USN 初扫 + 增量 + 拼音检索），WPF 极简 Launcher 呼出与毫秒级搜文件，打通并行热表召回与 Frecency 排序。
- **M2（Quick Switch 与 Explorer 增强）**：实现 `SnapFind.Platform.Win32` 对话框贴靠、`Ctrl+G` 路径同步、Explorer 直接打字搜索与空白处双击菜单。
- **M3（三套主题与设置页）**：落地 Win10 / Win11 / 液态玻璃主题、JSON Token + XAML 双轨热加载、JSONC 配置系统与 WPF-UI 设置页。
- **M4（插件生态与打包发布）**：完善 `SnapFind.PluginSdk`（ALC 隔离加载）与轻脚本插件协议，补齐 Windows Service 安装器与便携版打包。
