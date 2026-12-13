# SnapFind UI 主题、双轨定制、插件协议与配置规格书

> 所属项目：`SnapFind.App` + `SnapFind.Core` + `SnapFind.PluginSdk`
> 设计原则：渐进式暴露（默认极简优雅、零配置即用；极客支持 JSONC 配置即代码、双轨主题热重载、C# DLL + 脚本双模式插件）

## 1. 四套内置主题与渲染降级策略

首次启动自动检测操作系统版本（`Environment.OSVersion.Version.Build`）：
- Windows 10（Build < 22000）默认启用 **`win10`** 主题；
- Windows 11（Build >= 22000）默认启用 **`win11`** 主题；
- 所有主题均默认跟随系统深浅色（`SystemTheme`），用户可随时切换至任意内置主题或自定义主题。

| 主题 ID | 展示名称 | 视觉美学与材质实现 | 渲染降级链（高帧率保障） |
| :--- | :--- | :--- | :--- |
| `win10` | Windows 10 | 经典 Win10 Acrylic 磨砂、小圆角（4px）、利落 1px 边框与高对比选中条 | Win10 `SetWindowCompositionAttribute(Acrylic)` → 关闭透明时降级半透明纯色 |
| `win11` | Windows 11 | 原生 Fluent 2 美学、Mica 柔和底色、8–12px 系统圆角、克制选中指示条 | Win11 `DWMWA_SYSTEMBACKDROP_TYPE = Mica` → Win10 降级为低饱和 Acrylic |
| `win-acrylic` | Win 毛玻璃 | 通透柔和的经典 Windows 毛玻璃质感、大面积背景模糊、轻盈层次 | Win11 `TransientWindow (Acrylic)` → Win10 `Acrylic` → 降级高透磨砂纯色 |
| `liquid-glass` | 液态玻璃 | **DWM 原生硬加速毛玻璃底座 + WPF 矢量高光折射层**：1px 对角渐变亮边（模拟玻璃折光）、顶部微弱内高光漫反射、柔和多层环境阴影与灵动悬浮光晕 | Win11 `Acrylic` + 高光层 → Win10 `Acrylic` + 高光层 → 系统禁透明时降级半透明玻璃渐变底 + 高光层 |

**动效与性能约束**：
- 主搜索浮窗与 Quick Switch 侧边栏采用自绘精雕 WPF 窗口 + `VirtualizingStackPanel` 虚拟化列表。
- 所有微动效控制在 **120–180ms**（CubicEaseOut），无花哨弹性拖尾；设置页统一使用 `WPF-UI (lepoco/wpfui)`。

## 2. 双轨主题系统与防崩溃热重载

### 2.1 轨道一：JSON Token 主题（轻度/中度定制，零代码）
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
    "windowCornerRadius": 16,
    "itemCornerRadius": 10,
    "itemHeight": 46,
    "fontFamily": "Segoe UI Variable, Microsoft YaHei UI",
    "specularOpacity": 0.65
  }
}
```

### 2.2 轨道二：WPF `ResourceDictionary` (`.xaml`) 深度覆盖
在同主题目录下放置可选 `override.xaml`，加载顺序严格为：`内置基线主题` → `theme.json Token 映射` → `override.xaml`。
允许主题作者重写 `ControlTemplate`（如重排搜索框与结果项布局、自定义角标/动效/图标样式），实现不限于默认布局的深度改造。

### 2.3 原子校验与防崩溃回退机制
1. `FileSystemWatcher` 监听当前主题文件改动（200ms 防抖）。
2. 热重载时先在内存沙箱执行 `JsonDocument` 校验与 `XamlReader.Parse` 试解析，并验证必须存在的根 Key（如 `SurfaceBrush`、`PrimaryTextBrush`）。
3. **校验通过**才一次性原子替换 `Application.Current.Resources.MergedDictionaries` 中的主题字典；**校验失败**则弹出非阻塞 Toast 提示具体报错行号，维持当前有效主题（启动阶段失败则自动回退到系统默认 `win10`/`win11` 主题），绝不白屏或闪退。

## 3. 双模式插件系统（`SnapFind.PluginSdk`）

### 3.1 重插件（C# DLL + `AssemblyLoadContext` 隔离）
核心内置能力（文件、应用、系统命令、计算器）均实现同一套 `ISnapFindPlugin` 接口，第三方插件放入 `plugins/<plugin-id>/` 并通过独立可卸载的 `PluginLoadContext : AssemblyLoadContext` 加载，隔离第三方依赖版本冲突。

```csharp
public interface ISnapFindPlugin
{
    PluginMetadata Metadata { get; }          // Id, Name, Version, TriggerKeywords, Priority
    Task InitializeAsync(IPluginContext ctx, CancellationToken ct);
    Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken ct);
    Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken ct);
    Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken ct);
}
```
**容错隔离**：单插件查询硬超时 **500ms**；连续抛出未处理异常 3 次自动临时熔断并通知用户，不影响其他插件与主界面。

### 3.2 轻插件（极客脚本：Python / PowerShell / Node / CLI）
存放目录：`plugins/<script-id>/plugin.json` + 脚本文件。支持两种运行模式：
- **一次性模式（默认，`"mode": "oneshot"`）**：每次触发启动子进程，通过 `stdin` 写入单行 JSON 请求，读取 `stdout` 返回的 JSON 结果并退出；内置 **1500ms 硬超时强杀**防止死循环。
- **常驻模式（可选，`"mode": "persistent"`）**：首次触发启动后台常驻子进程，按 **NDJSON（每行一条 JSON）** 持续收发请求与响应，消除 Python/PowerShell 解释器冷启动延迟；空闲 5 分钟可自动回收。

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

## 4. JSONC 配置体系（单一真相源）

- **唯一配置文件**：`settings.jsonc`（允许 `//` 注释与尾逗号，使用 `System.Text.Json` `ReadCommentHandling.Skip` + `AllowTrailingCommas = true` 读取）。
- **自动 Schema 提示**：启动时自动在同目录生成/更新 `settings.schema.json`，VS Code 打开 `settings.jsonc` 即享字段补全、枚举提示与类型校验。
- **防循环热重载**：外部编辑器保存 `settings.jsonc` 后 200ms 防抖热重载并刷新设置页绑定；WPF-UI 设置页修改保存时标记内部写入抑制窗口（300ms），避免触发自我循环重载，并尽量采用节点级更新。
- **核心配置域**：`general`（快捷键、开机自启）、`appearance`（主题 ID、深浅色策略、窗口宽度/圆角微调）、`search`（排除路径、拼音设置）、`quickSwitch`（自动跟随开关、空白处双击开关）、`plugins`（启用/禁用、触发关键词覆盖）。

## 5. 验收标准

1. **主题切换与降级**：4 套内置主题在 Win10 / Win11 深浅色模式下无缝切换，拖动浮窗帧率稳定无明显掉帧；关闭 Windows 透明效果后自动降级且文字对比度清晰可读。
2. **防崩溃热重载**：故意在自定义 `theme.json` 或 `override.xaml` 中引入语法错误并保存，应用不崩溃、不白屏，并弹出带错误提示的通知。
3. **双模式插件**：编写一个 30 行 Python 脚本插件（分别测试 `oneshot` 与 `persistent` 模式），输入触发词能在 Launcher 正常返回结果并执行打开动作；脚本死循环时 1.5s 内自动终止且不卡死 UI。
4. **配置联动**：在 VS Code 修改 `settings.jsonc` 主题或快捷键并保存，1 秒内生效且设置页同步刷新。
