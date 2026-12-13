# SnapFind 对话框快速跳转（Quick Switch）与资源管理器增强规格书

> 所属项目：`SnapFind.Platform.Win32` + `SnapFind.App`（纯无 DLL 注入方案：Win32 消息 + COM `IShellWindows` + UI Automation）
> 核心底线：所有 Win32/COM/UIA 调用均隔离在专用 STA 线程并强制 400ms 超时熔断，绝不阻塞目标应用或拖死 `explorer.exe`。

## 1. 对话框检测与右侧边栏贴靠（Quick Switch）

### 1.1 事件驱动检测（零轮询开销）
通过 `SetWinEventHook` 订阅系统窗口事件（`EVENT_SYSTEM_FOREGROUND`、`EVENT_OBJECT_CREATE`、`EVENT_OBJECT_LOCATIONCHANGE`、`EVENT_OBJECT_DESTROY`）：
1. 仅当前台窗口变化或新顶层窗口出现时，向后台 STA Worker 投递一次防抖检测任务（50ms 防抖）。
2. **文件对话框判定规则**（满足其一即命中）：
   - 窗口类名为 `#32770` 且内部包含标准 `DirectUIHWND` / `SHELLDLL_DefView`（现代 `IFileDialog`）或经典 `ComboBoxEx32` + `SysListView32` 文件列表控件。
   - 覆盖 Chrome / Edge / VS Code / Electron / Office / 微信等调用系统原生文件对话框的第三方应用。
   - 排除非文件类 `#32770`（如属性页、确认弹窗、打印对话框）。

### 1.2 右侧边栏布局方向与窗口跟随
- **停靠方向**：默认贴靠在文件对话框**右侧外缘**，高度自动对齐对话框主窗口（留 4~6px 精致视觉间距，宽度建议 240–280px，具体视觉细节按主题微调）。
- **边缘防遮挡**：检测对话框所在显示器的工作区（`MonitorFromWindow` + `rcWork`），若右侧剩余宽度不足以容纳侧边栏，自动翻转贴靠至对话框**左侧**。
- **实时跟随**：监听目标对话框的 `EVENT_OBJECT_LOCATIONCHANGE` 与最小化/隐藏/关闭事件，同步移动/缩放/显隐侧边栏；目标对话框失去焦点且焦点未转入 SnapFind 侧边栏时自动隐藏（`Topmost` 层级跟随目标窗口，不遮挡其他无关软件）。
- **两态交互**：
  - **默认态（无输入）**：顶部为目录搜索框，下方直接展示 **“已打开的文件夹”**（来源于 `IShellWindows`），下方可顺延展示“收藏目录 / 最近访问”。
  - **搜索态（输入关键词）**：实时调用索引引擎（限定 `filter=Folder`）展示匹配目录列表，支持上下方向键与回车直接跳转。

## 2. 无 DLL 注入的目录跳转与路径抓取

### 2.1 触发时机（绝不在弹窗刚打开时擅自跳转）
仅在以下用户主动操作时执行目录跳转：
1. 在右侧边栏**点选或回车确认**某个目标目录；
2. 对话框激活时按下 **`Ctrl+G`**（抓取当前或最近激活的资源管理器目录并跳转）；
3. 若用户在设置中显式开启 **“自动跟随”**，当用户切到某个资源管理器窗口再切回对话框时，提示或自动同步至该目录。

### 2.2 三级降级目录跳转协议（保留原文件名）
```text
[目标路径 targetDir]
   │
   ▼
[步骤 0] 读取并暂存对话框“文件名输入框”里的原始文本（如 "Orchid 交付稿.txt"），仅当其不含路径分隔符时保留
   │
   ├─► Tier 1（主路径，<20ms）：Win32 控件消息
   │     定位 Edit / ComboBoxEx32 → WM_SETTEXT 写入 targetDir → 发送回车(WM_KEYDOWN VK_RETURN)触发跳转
   │     → 等待对话框目录切换完成（轮询 10ms×最多 15 次）→ WM_SETTEXT 还原暂存的原文件名
   │
   ├─► Tier 2（兜底，<400ms）：UI Automation
   │     通过 AutomationElement 定位 Address Bar / File Name Edit 的 ValuePattern → SetValue(targetDir) + 回车
   │     → 还原原文件名
   │
   └─► Tier 3（超时/非标弹窗熔断）：
         超过 400ms 立即放弃并记录降级日志，在侧边栏显示轻提示“当前窗口不支持自动跳转（已复制路径）”，绝不卡死原程序。
```
**硬约束**：Tier 1 与 Tier 2 全程**不修改用户系统剪贴板**。

### 2.3 当前已打开资源管理器路径抓取（`IShellWindows`）
- 在专用 STA 线程中调用 COM `ShellWindows` 枚举所有 `CabinetWClass`（资源管理器窗口，兼容 Win11 多标签页的当前激活 Tab），读取 `LocationURL` 并解码为本地路径。
- 按窗口 Z-Order（最近使用顺序）排序去重，提供给右侧边栏“已打开的文件夹”与 `Ctrl+G` 使用；单次抓取硬超时 300ms。

## 3. 资源管理器直接打字搜索与中文 IME 状态机

### 3.1 严格焦点白名单（避免干扰原生输入框）
按下字母/数字键时，先执行轻量焦点检测（<2ms）：
- **允许触发**：前景窗口为 `CabinetWClass`（资源管理器）或 `Progman`/`WorkerW`（桌面），且当前焦点控件为文件列表区（`DirectUIHWND` / `SysListView32`）。
- **必须放行（严禁介入）**：
  - 焦点在**右上角 Windows 原生搜索框**（`SearchEditBoxWrapperClass` / `DirectUIHWND` 搜索输入态）；
  - 焦点在**地址栏**（`Edit` / `Address Band`）或**正在重命名文件**（内联 `Edit` 控件）；
  - 按下了任意修饰键（`Ctrl` / `Alt` / `Win`，防止与快捷键冲突）。

### 3.2 独立浮窗接管 IME 状态机（根治抢焦点、候选框飞走、误退格）
```text
[Idle（焦点在 Explorer 文件列表）]
   │ 拦截到有效首字母/数字键（Hook 线程 <1ms 投递并吞掉该键，阻止 Explorer 原生首字母跳转）
   ▼
[Active（SnapFind 迷你搜索浮窗弹出在 Explorer 右下角，并主动取得前台输入焦点）]
   │ - 中文输入法（微软拼音/搜狗等）自然附着在 SnapFind WPF TextBox 下方
   │ - 实时在当前目录（及可选子目录）内做拼音/首字母/模糊过滤
   │ - 按 Backspace 只删搜索框文字，绝不触发 Explorer“返回上一级”
   ├─► 按 Enter：选中并打开/定位目标项 → 关闭浮窗 → 焦点归还 Explorer
   ├─► 按 Esc / 失焦：关闭浮窗 → 焦点平滑归还 Explorer
   └─► 按 Tab / →：平滑展开至完整 Launcher 二级动作菜单
```

## 4. 资源管理器空白处双击快捷菜单

- **精准空白区命中检测（Hit-Test）**：通过全局低级鼠标钩子（`WH_MOUSE_LL` 非阻塞入队）检测左键双击，双击间隔与像素抖动半径严格读取系统参数（`GetDoubleClickTime`、`SM_CXDOUBLECLK` / `SM_CYDOUBLECLK`）。
- **防误触过滤**：仅当双击坐标命中**文件列表空白背景**或**桌面空白背景**时触发；明确排除文件/文件夹图标本身、列表头分隔线、滚动条、左侧导航树和工具栏。
- **菜单分组**：鼠标旁弹出轻量菜单，固定包含 **收藏目录 / 当前已打开的文件夹 / 最近访问目录**，点击即让当前资源管理器窗口跳转至目标路径。设置页提供独立开关（默认开启）。

## 5. 验收标准

1. **主流弹窗兼容**：记事本、Chrome/Edge、VS Code、Office 的“打开/另存为”弹窗均能在 100ms 内正确贴靠右侧边栏，右侧空间不足时自动翻至左侧。
2. **文件名保全**：在“另存为”弹窗中已有默认文件名（如 `Orchid 交付稿.txt`）时，点击侧边栏切换目录后，目录成功变更且原文件名完整保留，系统剪贴板未被污染。
3. **中文 IME 零错位**：在开启微软拼音/搜狗输入法时，于资源管理器文件区直接输入 `dy` 搜“电影”，不触发原生字母跳转、候选框不飞离输入框、按 `Backspace` 不退回上一级目录；点击右上角原生搜索框时 SnapFind 完全静默。
4. **防卡死**：在断网或打开失效网络映射盘时，所有跳转与路径抓取操作在 400ms 内安全降级，目标应用与 `explorer.exe` 无卡顿。
