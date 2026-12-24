# SnapFind

[项目官网](https://richard2091.github.io/SnapFind/) · [快速开始](https://richard2091.github.io/SnapFind/guide/getting-started) · [构建与打包](#构建与打包) · [许可说明](LICENSING.md)

SnapFind 是面向 Windows 10、Windows 11 的文件搜索与应用启动器。当前源码版本为 **0.9.3**，安装包目标为 **64 位 Windows（x64）**。版本号由 [Directory.Build.props](Directory.Build.props) 统一管理。

## 开始使用

从[版本发布页](https://github.com/Richard2091/SnapFind/releases/latest)下载安装包，也可按[构建与打包](#构建与打包)在本地生成安装包。

运行 `SnapFind-Setup-0.9.3-x64.exe`，按中文向导选择安装位置和选项。登录后在托盘启动主程序与开机运行文件索引服务可以分别设置。更新安装会关闭正在运行的主程序并暂停索引。具体步骤见[快速开始](website/guide/getting-started.md)。

按 `Alt+空格` 或连按两次 `Ctrl` 唤醒搜索框。输入名称片段、拼音或首字母，按回车打开选中项。点击齿轮或输入 `>settings` 打开偏好设置。

- **快捷搜索**支持按名称中段或不连续的字符顺序查找文件、文件夹和应用，包括已安装的商店应用。可分别开关只搜文件夹、只搜文件、计算、执行命令和常用工具。结果默认最多显示 50 条，空查询默认不列出最近记录。
- **结果排序**默认先列应用程序，再列文件夹。可用文件夹路径或名称正则调整组内优先级。修改「不索引」需管理员授权，会影响本机所有用户。
- **快捷动作**可通过右键或 `Tab` 打开。支持部分本地图片、文本、代码和视频静态预览。应用名后的小点表示运行状态，选择结束进程时会先确认具体实例。
- **常用工具**有独立图标和开关，支持名称或别名模糊查找。输入 `ps` 或 `pw` 都能找到 PowerShell。插件也可以[登记自己的工具](samples/plugins/guid/plugin.json)。
- **快速切换**在文件对话框旁显示侧栏。双击或按回车可确认文件或文件夹，另存为时只切换目录。侧栏和快捷搜索可分别开关类型标签。资源管理器中可直接打字搜索，双击空白处打开快捷菜单。
- **个性化**支持录制呼出快捷键，内置曜石蓝、柔和云母、经典磨砂和液态玻璃四套主题。可编辑带注释的 `settings.jsonc`，并通过主题文件和插件扩展功能。

[搜索语法](website/guide/search-syntax.md) · [快速切换](website/guide/quick-switch.md) · [配置文件](website/guide/config.md) · [主题](website/guide/themes.md) · [插件开发](website/guide/plugins.md)

## 文件索引

主程序 `SnapFind.App.exe` 以普通用户权限运行。后台 `SnapFind.Service.exe` 默认索引本地固定磁盘。NTFS 使用主文件表和变更日志，exFAT、FAT32 使用目录扫描和文件监听。固定磁盘加载缓存后会在后台核对变化。移动硬盘和 U 盘需在「索引与服务」手动开启，采用目录扫描，不保存索引快照。两者通过命名管道通信。

安装向导可注册系统服务 `SnapFindService`。没有共享索引可连接时，主程序会尝试已注册的备用计划任务，仍无法连接时请求管理员授权启动独立索引进程。取消授权仍可使用应用搜索、计算器及内置命令。输入 `>diag` 可复制诊断报告。

## 构建与打包

在 64 位 Windows 上安装 .NET 10 SDK。以下命令从仓库根目录运行，构建与测试文件保存在独立目录中。

```powershell
dotnet build SnapFind.sln -c Release --artifacts-path .\artifacts\dev
dotnet test SnapFind.sln -c Release --artifacts-path .\artifacts\dev --no-build -m:1 -- xUnit.ParallelizeTestCollections=false
```

生成安装包还需要 PowerShell 7.2 或更高版本，以及支持动态深浅色向导的 Inno Setup 6。本地预演使用 6.7.3。打包脚本会重新构建、逐项目测试并发布，允许直接执行。

```powershell
pwsh -NoProfile -File .\scripts\build-installer.ps1
```

成功后可在 `artifacts\installer\` 找到安装包及同名的 `.exe.json` 校验清单。主程序和索引进程合并在 `artifacts\publish\win-x64\`，服务单独发布在 `artifacts\publish\service-win-x64\`。脚本仅生成本地产物。打包、来源核验及便携模式说明见[本地发布与验证](docs/release.md)。

## 许可与署名

主程序、内置插件和项目原创示例代码采用 [MPL-2.0](LICENSE)。插件开发工具包 `SnapFind.PluginSdk` 单独采用 [MIT](src/SnapFind.PluginSdk/LICENSE)。本说明、设计文档、使用指南和更新日志中的原创文字采用 [CC BY 4.0](docs/LICENSE)。

各项许可的适用范围见[许可说明](LICENSING.md)。项目名称与图标受[品牌使用规则](TRADEMARK.md)单独保护。第三方材料和来源待核实的拼音表另见[第三方声明](THIRD-PARTY-NOTICES.md)。

## 设计规格与历史规划

以下文档保留原始设计目标和里程碑。当前交付范围以版本配置、发布脚本和[快速开始](website/guide/getting-started.md)为准。

1. [`docs/architecture.md`](docs/architecture.md) — Solution 工程拆分、`Directory.Build.props` 基线、双进程与安全边界、Named Pipe 协议、渐进式召回与 `>diag` 自诊断、M0–M5 与 v1.1 路线图。
2. [`docs/engine.md`](docs/engine.md) — 零引用 `FileNode` + `Utf8NameArena`、NTFS 初扫（根目录注入/排除继承/幂等重放）、二进制快照 + USN 追平、按需轻量拼音索引、并发最小堆检索与 `scopePath` 剪枝。
3. [`docs/quick-switch.md`](docs/quick-switch.md) — UIPI 边界、多屏 `PerMonitorV2` DPI 贴靠、Win11 多标签活动 Tab 抓取、三级降级目录跳转、默认英文直输+内置拼音状态机与 UIA 空白处双击菜单。
4. [`docs/ui-and-extensibility.md`](docs/ui-and-extensibility.md) — 四套内置主题 DWM 合成与 Win10 拖动优化、`theme.json` 崩溃隔离热重载（v1.1 含 `override.xaml`）、C#/脚本插件协议、保留注释的 `settings.jsonc`。
5. [`docs/website.md`](docs/website.md) — VitePress 官网与在线文档站架构、信息布局、视觉要求及 GitHub Pages 自动部署规格。

### 原始开发里程碑

- **M0**：`Directory.Build.props` AOT 基线、Solution 骨架与 `--standalone` Named Pipe 通信闭环
- **M1**：NTFS USN 索引引擎、二进制快照追平、中文拼音检索与渐进式基础 Launcher
- **M2**：Quick Switch 右侧边栏（Win11 多标签/多屏 DPI）与资源管理器直接打字/双击菜单
- **M3**：四套内置主题、`theme.json` 热重载、保留注释 `settings.jsonc` 与 WPF-UI 设置页
- **M4**：C# / 前缀 `oneshot` 脚本插件生态、`>diag` 自诊断、Windows Service 安装器与便携版打包
- **M5**：基于 VitePress 的官网与在线文档站上线
- **v1.1 扩展**：`override.xaml` 深度模板覆盖、常驻 `persistent` NDJSON 脚本、ALC 动态热卸载、签名 `uiAccess` 管理员弹窗兼容

## 官网与文档站（`website/`）

官网首页与中文在线文档基于 [VitePress](https://vitepress.dev/) 构建，规格见 [`docs/website.md`](docs/website.md)。需要 Node.js 18 及以上（CI 使用 Node 22）。

```powershell
cd website
npm ci                  # 首次安装依赖（按 package-lock.json 锁定版本）
npm run docs:dev        # 本地开发预览，热更新：http://localhost:5173/snapfind/
npm run docs:build      # 生产构建，输出到 website/.vitepress/dist（死链会导致构建失败）
npm run docs:preview    # 本地预览生产构建结果
```

- **目录**：首页组件位于 `website/.vitepress/theme/components/`；文档页面位于 `website/guide/`；更新日志为 `website/changelog.md`；站点配置（导航、侧边栏、本地中文搜索）为 `website/.vitepress/config.mts`。
- **自动部署**：推送到 `main` 且改动涉及 `website/**` 时，[`.github/workflows/deploy-docs.yml`](.github/workflows/deploy-docs.yml) 会自动构建并发布到 GitHub Pages；也可在 Actions 页手动触发。首次使用时，在仓库设置的页面发布选项里将来源设为仓库工作流。
- **站点路径**随仓库名自动生成并保留大小写。本站发布到 [https://richard2091.github.io/SnapFind/](https://richard2091.github.io/SnapFind/)。本地未配置仓库时默认使用 `/snapfind/`。若使用自定义域名，请把 `base` 改为 `'/'` 并新增 `website/public/CNAME`。
- **仓库链接**优先使用环境变量 `SNAPFIND_REPO`（格式为 `owner/name`），其次使用工作流提供的 `GITHUB_REPOSITORY`。配置后下载入口指向版本发布列表。两者都未配置时，下载入口回到站内安装与本地构建说明。
