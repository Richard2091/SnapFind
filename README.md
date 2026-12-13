# SnapFind

开源级 Windows 秒级全盘检索与效率启动工具（基于 .NET 10 + WPF），旨在彻底替代 Listary（解决收费、V6 假死卡顿、V7 变重及兼容性问题）。

## 核心特性（P0 MVP）

- **双进程防卡死架构**：极简提权后台索引服务（`SnapFind.Service`，支持 Windows Service 与 `--standalone` 便携模式）+ 普通权限 UI 主进程（`SnapFind.App`），全双工 Named Pipe 最小权限 ACL（`--standalone` 仅授权当前用户 SID，Service 校验客户端 Token 并拦截 Low IL / AppContainer 与 `reindex` 频控），渐进式分批上屏、四重硬超时熔断与内置 `>diag` 自诊断。
- **自研 NTFS 毫秒级引擎**：基于 `FSCTL_ENUM_USN_DATA` 初扫 + `FSCTL_READ_USN_JOURNAL` 实时增量监听，纯值类型 `FileNode` + 扁平 UTF-8 字节池（`Utf8NameArena`，200 万文件约 160–180 MB < 200 MB、零 Gen2 GC 扫描），二进制快照 + USN 增量追平（冷启 < 200 ms），Top-50 懒加载大小/修改时间，原生支持中文全拼、拼音首字母与并行 Frecency 融合排序。
- **无 DLL 注入 Quick Switch**：右侧贴靠侧边栏（`PerMonitorV2` DPI + `DWMWA_EXTENDED_FRAME_BOUNDS` 精准贴边）、Win11 多标签精准活动 Tab 识别（`ShellTabWindowClass`）、三级降级目录跳转（保留原文件名、不污染剪贴板）、`Ctrl+G` 同步资源管理器路径，管理员弹窗受 UIPI 保护时自动降级复制路径。
- **资源管理器增强**：独立浮窗默认英文直输 + 内置拼音秒出（彻底根治首键吞噬 IME 竞态与候选框飞走，支持手动切中文并响应 `PreviewTextInputUpdate`），基于 UIA `ElementFromPoint` 的精准空白处双击快捷菜单。
- **四套内置主题与 JSON 定制**：内置 `Win10` / `Win11` / `Win 毛玻璃` / `液态玻璃 (Liquid Glass)`，采用原生 DWM 硬件毛玻璃底座与系统圆角（含 Win10 拖动防掉帧降级），自动适配系统版本与深浅色；支持 `theme.json` 崩溃隔离热重载（`override.xaml` 深度模板覆盖规划至 **v1.1**）。
- **双模式插件与 JSONC 配置**：C# DLL（`AssemblyLoadContext` + `IAsyncDisposable`）+ 前缀触发极客脚本（P0 支持 `oneshot` 模式，强制 `trigger`、UTF-8 编码与异步排空 `stderr`；常驻 `persistent` NDJSON 与热卸载规划至 **v1.1**）；保留注释的 `settings.jsonc` + 自动生成 JSON Schema。

## 设计规格文档（`docs/`）

以下文档可直接交给本地 AI 编程助手（如 Antigravity）按里程碑逐步落地实现：

1. [`docs/architecture.md`](docs/architecture.md) — Solution 工程拆分、`Directory.Build.props` 基线、双进程与安全边界、Named Pipe 协议、渐进式召回与 `>diag` 自诊断、M0–M5 与 v1.1 路线图。
2. [`docs/engine.md`](docs/engine.md) — 零引用 `FileNode` + `Utf8NameArena`、NTFS 初扫（根目录注入/排除继承/幂等重放）、二进制快照 + USN 追平、按需轻量拼音索引、并发最小堆检索与 `scopePath` 剪枝。
3. [`docs/quick-switch.md`](docs/quick-switch.md) — UIPI 边界、多屏 `PerMonitorV2` DPI 贴靠、Win11 多标签活动 Tab 抓取、三级降级目录跳转、默认英文直输+内置拼音状态机与 UIA 空白处双击菜单。
4. [`docs/ui-and-extensibility.md`](docs/ui-and-extensibility.md) — 四套内置主题 DWM 合成与 Win10 拖动优化、`theme.json` 崩溃隔离热重载（v1.1 含 `override.xaml`）、C#/脚本插件协议、保留注释的 `settings.jsonc`。
5. [`docs/website.md`](docs/website.md) — VitePress 官网与在线文档站架构、信息布局、视觉要求及 GitHub Pages 自动部署规格。

## 开发里程碑

- **M0**：`Directory.Build.props` AOT 基线、Solution 骨架与 `--standalone` Named Pipe 通信闭环
- **M1**：NTFS USN 索引引擎、二进制快照追平、中文拼音检索与渐进式基础 Launcher
- **M2**：Quick Switch 右侧边栏（Win11 多标签/多屏 DPI）与资源管理器直接打字/双击菜单
- **M3**：四套内置主题、`theme.json` 热重载、保留注释 `settings.jsonc` 与 WPF-UI 设置页
- **M4**：C# / 前缀 `oneshot` 脚本插件生态、`>diag` 自诊断、Windows Service 安装器与便携版打包
- **M5**：基于 VitePress 的官网与在线文档站上线
- **v1.1 扩展**：`override.xaml` 深度模板覆盖、常驻 `persistent` NDJSON 脚本、ALC 动态热卸载、签名 `uiAccess` 管理员弹窗兼容
