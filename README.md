# SnapFind

开源级 Windows 秒级全盘检索与效率启动工具（基于 .NET 9 + WPF），旨在彻底替代 Listary（解决收费、V6 假死卡顿、V7 变重及兼容性问题）。

## 核心特性（P0 MVP）

- **双进程防卡死架构**：极简提权后台索引服务（`SnapFind.Service`，支持 Windows Service 与 `--standalone` 便携模式）+ 普通权限 UI 主进程（`SnapFind.App`），通过全双工 Named Pipe JSON 协议通信，四重硬超时熔断杜绝拖死界面与 `explorer.exe`。
- **自研 NTFS 毫秒级引擎**：基于 `FSCTL_ENUM_USN_DATA` 初扫 + `FSCTL_READ_USN_JOURNAL` 实时增量监听，低内存 FRN 父子树结构（200 万文件 < 250 MB），原生支持中文全拼、拼音首字母、路径片段模糊匹配与并行 Frecency 融合排序。
- **无 DLL 注入 Quick Switch**：右侧贴靠侧边栏、三级降级目录跳转（保留原文件名、不污染剪贴板）、`Ctrl+G` 同步资源管理器路径。
- **资源管理器增强**：独立浮窗接管中文输入法（彻底根治 IME 抢焦点/飞框/误退格）、精准空白处双击快捷菜单。
- **四套内置主题与双轨定制**：内置 `Win10` / `Win11` / `Win 毛玻璃` / `液态玻璃 (Liquid Glass)`，自动适配系统版本与深浅色；支持 `theme.json` 热重载 + `override.xaml` 深度模板覆盖，带原子校验防崩溃回退。
- **双模式插件与 JSONC 配置**：C# DLL（`AssemblyLoadContext` 隔离）+ 零编译极客脚本（Python/PowerShell/Node，支持一次性与常驻 NDJSON 模式）；单一真相源 `settings.jsonc` + 自动生成 JSON Schema。

## 设计规格文档（`docs/`）

以下文档可直接交给本地 AI 编程助手（如 Antigravity）按里程碑逐步落地实现：

1. [`docs/architecture.md`](docs/architecture.md) — Solution 工程拆分、双进程生命周期、Named Pipe JSON 协议、并行热表召回与四重防卡死隔离、M0–M4 里程碑。
2. [`docs/engine.md`](docs/engine.md) — 低内存 FRN 父子树、NTFS 初扫与 USN 增量恢复、按需轻量中文拼音索引、并发最小堆检索打分算法。
3. [`docs/quick-switch.md`](docs/quick-switch.md) — 事件驱动对话框检测、右侧边栏贴靠与防遮挡、三级降级目录跳转、Explorer 直接打字 IME 状态机与空白处双击菜单。
4. [`docs/ui-and-extensibility.md`](docs/ui-and-extensibility.md) — 四套内置主题渲染与降级、双轨主题防崩溃热重载、`SnapFind.PluginSdk` 与脚本插件协议、`settings.jsonc` 配置体系。
5. [`docs/website.md`](docs/website.md) — VitePress 官网与在线文档站架构、信息布局、视觉要求及 GitHub Pages 自动部署规格。

## 开发里程碑

- **M0**：Solution 骨架与 `--standalone` Named Pipe 通信闭环
- **M1**：NTFS USN 索引引擎、中文拼音检索与基础 Launcher
- **M2**：Quick Switch 右侧边栏与资源管理器直接打字/双击菜单
- **M3**：四套内置主题、双轨热重载与 WPF-UI 设置页
- **M4**：C# / 脚本双模式插件生态、Windows Service 安装器与便携版打包
- **M5**：基于 VitePress 的官网与在线文档站上线
