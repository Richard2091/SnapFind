# SnapFind UI 主题、插件协议与 JSONC 配置规格书

> 所属项目：`SnapFind.App` + `SnapFind.Core` + `SnapFind.PluginSdk`
> 设计原则：渐进式暴露（默认极简优雅、零配置即用；极客支持保留注释的 JSONC 配置、JSON Token 热重载、C# DLL + 前缀脚本插件）

## 1. 四套内置主题与渲染降级策略

首次启动自动检测操作系统版本（`Environment.OSVersion.Version.Build`）：
- Windows 10（Build < 22000）默认启用 **`win10`** 主题；
- Windows 11（Build >= 22000）默认启用 **`win11`** 主题；
- 所有主题均默认跟随系统深浅色（`SystemTheme`），用户可随时切换至任意内置主题或自定义主题。

| 主题 ID | 展示名称 | 视觉美学与材质实现 | 渲染降级链（高帧率保障） |
| :--- | :--- | :--- | :--- |
| `win10` | Windows 10 | 经典 Win10 Acrylic 磨砂、小圆角（4px）、利落 1px 边框与高对比选中条 | Win10 `SetWindowCompositionAttribute(Acrylic)`（拖动期间自动降级）→ 关闭透明时降级半透明纯色 |
| `win11` | Windows 11 | 原生 Fluent 2 美学、Mica 柔和底色、系统 8px 圆角（`DWMWCP_ROUND`）、克制选中指示条 | Win11 `DWMWA_SYSTEMBACKDROP_TYPE = Mica` → Win10 降级为低饱和 Acrylic |
| `win-acrylic` | Win 毛玻璃 | 通透柔和的经典 Windows 毛玻璃质感、大面积背景模糊、轻盈层次 | Win11 `TransientWindow (Acrylic)` → Win10 `Acrylic` → 降级高透磨砂纯色 |
| `liquid-glass` | 液态玻璃 | **DWM 原生硬加速毛玻璃底座 + WPF 矢量高光折射层**：1px 对角渐变亮边（模拟玻璃折光）、顶部微弱内高光漫反射、系统圆角与悬浮光晕 | Win11 `Acrylic` + 系统圆角 + 高光层 → Win10 `Acrylic` + 高光层 → 禁透明时降级软件玻璃渐变底 + 高光层 |

**DWM 合成约束与拖动流畅度优化**：
- **原生 DWM 与圆角取舍**：WPF 中开启 `AllowsTransparency=True` 会导致 Win11 原生 Mica/Acrylic 失效。因此硬件材质模式下统一使用 `AllowsTransparency="False"` + `WindowChrome`（`GlassFrameThickness="-1"`）+ `DWMWA_WINDOW_CORNER_PREFERENCE`（优先使用 Win11 原生 `8px` 系统圆角 `DWMWCP_ROUND`，保障 60+ FPS 与零裁剪撕裂）；自定义大圆角仅在非 DWM 软件降级模式下生效。
- **Win10 Acrylic 拖动防掉帧**：Win10 的 `ACCENT_ENABLE_ACRYLICBLURBEHIND` 存在系统级拖动卡顿（5–10 FPS）缺陷。窗口进入拖动窗口期（`WM_ENTERSIZEMOVE`）时自动临时切为 `ACCENT_ENABLE_BLURBEHIND` 或纯色半透明，松手（`WM_EXITSIZEMOVE`）后瞬时恢复。
- **动效与列表**：主搜索浮窗与 Quick Switch 侧边栏采用自绘精雕 WPF 窗口 + `VirtualizingStackPanel` 虚拟化列表；微动效控制在 **120–180ms**（CubicEaseOut），设置页统一使用 `WPF-UI (lepoco/wpfui)`。

## 2. 主题定制与崩溃隔离热重载

### 2.1 P0 主轨：JSON Token 主题（轻度/中度定制，零代码）
存放目录：`%AppData%\SnapFind\themes\<theme-id>\theme.json`（便携版为 `./data/themes/`）。
```json
{
  "$schema": "../theme.schema.json",
  "id": "my-glass",
  "name": "My Custom Glass",
  "base": "liquid-glass",
  "backdrop": "Acrylic",
  "dark": {
    "surfaceBg": "#66181A20",
    "surfaceBorder": "#55FFFFFF",
    "specularHighlight": "#77FFFFFF",
    "accent": "#60CDFF",
    "itemHoverBg": "#22FFFFFF",
    "itemSelectedBg": "#38FFFFFF",
    "textPrimary": "#F8FAFC",
    "textSecondary": "#94A3B8"
  },
  "metrics": {
    "cornerStyle": "round",
    "fallbackCornerRadius": 12,
    "itemCornerRadius": 10,
    "itemHeight": 46,
    "fontFamily": "Segoe UI Variable, Microsoft YaHei UI",
    "specularOpacity": 0.65
  }
}
```
注：`cornerStyle` 支持 `"none" | "small" | "round"`（映射至 Win11 DWM `DWMWA_WINDOW_CORNER_PREFERENCE`），`fallbackCornerRadius` 仅在非 DWM 软件降级模式生效。

### 2.2 原子校验与崩溃隔离热重载
1. `FileSystemWatcher` 监听当前主题文件改动（200ms 防抖）。
2. 热重载时先在内存隔离路径执行 `JsonDocument` 语法校验与必备 Token 键检查（如 `surfaceBg`、`textPrimary` 等），并验证映射后的画刷字典可实例化。
3. **校验通过**才一次性原子替换 `Application.Current.Resources.MergedDictionaries` 中的主题字典；**校验失败**则弹出非阻塞 Toast 提示具体报错位置，维持当前有效主题（启动阶段失败则自动回退到系统默认 `win10`/`win11` 主题），绝不白屏或闪退。

### 2.3 v1.1 路线图：`override.xaml` 深度模板覆盖
- 将 WPF `ResourceDictionary`（`override.xaml`）深度 `ControlTemplate` 覆盖延后至 **v1.1**，集中保障 P0 渲染稳定性。
- **安全边界提示**：`XamlReader.Parse` 仅提供**语法解析崩溃隔离（Crash Isolation），并非安全沙箱**（XAML 可实例化任意 CLR 类型）；v1.1 启用第三方 `override.xaml` 时需明确标注其与第三方 C# 插件处于同等信任级别。

## 3. 双模式插件系统（`SnapFind.PluginSdk`）

### 3.1 重插件（C# DLL + `AssemblyLoadContext` 隔离）
核心内置能力（文件、应用、系统命令、计算器）均实现同一套 `ISnapFindPlugin` 接口，第三方插件放入 `plugins/<plugin-id>/` 并通过独立 `PluginLoadContext : AssemblyLoadContext` 加载，隔离第三方依赖版本冲突（运行时动态热卸载与重加载延后至 **v1.1**，P0 更改第三方 DLL 后提示重启生效）。

```csharp
public interface ISnapFindPlugin : IAsyncDisposable
{
    PluginMetadata Metadata { get; }          // Id, Name, Version, TriggerKeywords, Priority
    Task InitializeAsync(IPluginContext ctx, CancellationToken ct);
    Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken ct);
    Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken ct);
    Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken ct);
}
```
**容错与生命周期**：插件必须实现 `IAsyncDisposable` 释放定时器、文件句柄或后台任务；单插件查询硬超时 **500ms**；连续抛出未处理异常 3 次自动临时熔断并通知用户，不影响其他插件与主界面。

### 3.2 轻插件（极客脚本：Python / PowerShell / Node / CLI）
存放目录：`plugins/<script-id>/plugin.json` + 脚本文件。
- **强制前缀触发约束**：脚本插件在 `plugin.json` 中**必须声明非空 `trigger` 前缀**（如 `"gh"`），**严禁参与无前缀的全局键入热搜**，避免每次敲字拉起外部解释器进程拖垮打字延迟。
- **P0 运行模式（`oneshot`）**：每次命中触发词（带 100ms 防抖）启动子进程，通过 `stdin` 写入单行 JSON 请求，读取 `stdout` 返回的 JSON 结果并退出；内置 **1500ms 硬超时强杀**防止死循环。（常驻 `"mode": "persistent"` NDJSON 模式及请求 `id` 乱序丢弃协议规划至 **v1.1**。）
- **编码与管道防死锁硬约束**：
  - 宿主创建子进程时必须强制 `StandardInputEncoding` / `StandardOutputEncoding` / `StandardErrorEncoding` 为 UTF-8，并注入环境变量 `PYTHONUTF8=1`、`PYTHONIOENCODING=utf-8`（PowerShell 脚本注入 UTF-8 输出前缀），防止 Windows 中文系统下默认 GBK 乱码；
  - 必须**异步持续排空 `StandardError`**（严禁同步等待退出后再读），防止脚本输出警告填满 4 KB 管道缓冲区导致永久死锁；
  - 动作执行 `exec.kind = "openUrl"` 必须严格校验协议白名单仅允许 `http://` 与 `https://`，阻断命令注入。

**标准脚本协议示例**：
```json
// stdin -> 脚本
{ "id": 12, "type": "query", "trigger": "gh", "query": "snapfind", "scopePath": "D:\\Work" }

// stdout <- 脚本
{
  "id": 12,
  "items": [
    { "id": "repo-1", "title": "snapfind/core", "subtitle": "GitHub Repository", "score": 900, "exec": { "kind": "openUrl", "target": "https://github.com/..." } }
  ]
}
```

## 4. JSONC 配置体系（单一真相源，保留注释）

- **唯一配置文件**：`settings.jsonc`（允许 `//` 注释与尾逗号，使用 `System.Text.Json` `ReadCommentHandling.Skip` + `AllowTrailingCommas = true` 读取）。
- **无损局部修补写回（Comment-Preserving Patch）**：从 WPF-UI 设置页保存改动时，**严禁直接全量反序列化后再序列化覆盖文件**（否则会抹掉用户手写的所有 `//` 注释与排版）。必须利用 `Utf8JsonReader` 扫描原文字节偏移，仅对发生变更的字段值做精准区间替换（新增字段插入对应对象末尾）。
- **自动 Schema 提示**：启动时自动在同目录生成/更新 `settings.schema.json`，VS Code 打开 `settings.jsonc` 即享字段补全、枚举提示与类型校验。
- **防循环热重载**：外部编辑器保存 `settings.jsonc` 后 200ms 防抖热重载并刷新设置页绑定；WPF-UI 设置页修改保存时标记内部写入抑制窗口（300ms），避免触发自我循环重载，并尽量采用节点级更新。
- **核心配置域**：`general`（快捷键、开机自启）、`appearance`（主题 ID、深浅色策略、窗口宽度/圆角微调）、`search`（收藏目录、快捷搜索空查询时的最近使用条数 `recentCount`（默认 0 = 不显示，最大 50）、排除路径、拼音设置）、`quickSwitch`（自动跟随开关、空白处双击开关）、`plugins`（启用/禁用、触发关键词覆盖）。

## 5. 验收标准

1. **主题切换、拖动与降级**：4 套内置主题在 Win10 / Win11 深浅色模式下无缝切换，Win10 下拖动浮窗流畅无卡顿掉帧；关闭 Windows 透明效果后自动降级且文字对比度清晰可读。
2. **崩溃隔离热重载**：故意在自定义 `theme.json` 中引入语法错误或缺失必备键并保存，应用不崩溃、不白屏，并弹出带错误提示的通知。
3. **前缀脚本与中文编码安全**：编写一个 30 行含中文标题的 Python `oneshot` 脚本插件（配置 `trigger: "py"`），无前缀全局搜索时不触发拉起进程；输入 `py 中文` 能正确返回 UTF-8 结果并执行；脚本死循环或连续向 `stderr` 大量写入时 1.5s 内安全终止且不死锁、不卡死 UI。
4. **保留注释配置联动**：在包含多条 `//` 注释的 `settings.jsonc` 中通过设置页修改某项开关后，原有注释与缩进 100% 保留；在 VS Code 修改保存后 1 秒内生效且设置页同步刷新。
