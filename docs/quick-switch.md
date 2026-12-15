# SnapFind 对话框快速跳转（Quick Switch）与资源管理器增强规格书

> 所属项目：`SnapFind.Platform.Win32` + `SnapFind.App`（纯无 DLL 注入方案：Win32 消息 + COM `IShellWindows` + UI Automation）
> 核心底线：所有 Win32/COM/UIA 调用均隔离在专用 STA 线程并强制 400ms 超时熔断，绝不阻塞目标应用或拖死 `explorer.exe`。
> 权限边界（UIPI）：普通权限（Medium IL）的 `SnapFind.App` 无法跨权限控制管理员权限（High IL）弹窗或拦截其快捷键；遇管理员弹窗时自动降级为路径复制与轻提示（签名 `uiAccess` 支持规划至 v1.1+）。

## 1. 对话框检测与右侧边栏贴靠（Quick Switch）

### 1.1 事件驱动检测（零轮询开销）
通过 `SetWinEventHook`（`WINEVENT_OUTOFCONTEXT`，专用消息循环线程）订阅窗口事件，**按需收窄钩子范围**：
1. **全局**仅订阅 `EVENT_SYSTEM_FOREGROUND` 与 `EVENT_OBJECT_SHOW`（后者只对 `#32770` 触发检测）。
2. `EVENT_OBJECT_DESTROY` / `EVENT_OBJECT_HIDE` / `EVENT_OBJECT_LOCATIONCHANGE` **只在文件对话框激活期间、只挂在该对话框所属线程上**；对话框关闭或失焦即卸载，平时不接收全系统的鼠标/光标位置事件。
3. 前台 `#32770` 尚未可见或子控件未就绪时，每 35ms 复检一次，**同一 HWND 最多 28 次（约 1 秒）**，之后停止；聚焦的消息框 / TaskDialog 不会被持续轮询。
4. **文件对话框判定规则**（仅以下两类命中）：
   - 现代 `IFileDialog`（打开 / 保存 / 选择文件夹）：`#32770` 直接包含 `DUIViewWndClassName`。
   - 经典 Explorer 风格 `GetOpenFileName`：`#32770` 包含 `SHELLDLL_DefView`，且存在文件名框（控件 ID `1148` cmb13 或 `1152` edt1），且**无** `SysTabControl32`。
   - **不命中**：TaskDialog 类提示框（`#32770` → `DirectUIHWND`，如应用的“是否允许打开此文件”确认框）、`MessageBox`、属性页，以及打印对话框（`PrintDlgEx` 带标签页，其打印机列表也是 `SHELLDLL_DefView`）。仅有 `DirectUIHWND` 不再视为文件对话框。
   - 覆盖 Chrome / Edge / VS Code / Electron / Office / 微信等调用系统原生文件对话框的第三方应用，并检测目标进程是否处于 UIPI 隔离的高权限状态。
5. 激活 / 失活通知按发生顺序串行派发，快速的“出现 → 关闭”不会被乱序成“关闭 → 出现”而残留侧边栏。
6. 在设置中关闭 Quick Switch 时彻底卸载全部钩子并释放 `Ctrl+G` 拦截目标，而不仅是隐藏侧边栏。

### 1.2 多屏 DPI 贴靠布局与焦点隔离
- **DPI 与真实可视边界（防 7px 隐形边框缝隙）**：`SnapFind.App` 声明 `PerMonitorV2` DPI 感知；读取目标对话框坐标必须调用 `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` 剔除 Win10/11 约 7px 不可见阴影边框，再结合 `GetDpiForWindow` 换算物理像素与 WPF 逻辑像素（DIP）。
- **停靠方向与防遮挡**：默认贴靠在文件对话框**右侧可视外缘**，高度对齐对话框（留 4~6px 精致间距，宽度 240–280px）；通过 `MonitorFromWindow` + `rcWork` 检测右侧工作区宽度，不足时自动翻转至**左侧**。
- **不抢焦点的模态兼容**：侧边栏窗口默认设置 `WS_EX_NOACTIVATE`，用户点击列表项跳转目录时绝不抢夺原生模态文件对话框的活动焦点；仅当用户显式点击侧边栏顶部目录搜索框时才临时激活输入焦点。
- **实时跟随**：监听目标对话框的 `EVENT_OBJECT_LOCATIONCHANGE` 与最小化/隐藏/关闭事件，同步移动/缩放/显隐侧边栏；目标对话框失去焦点且焦点未转入 SnapFind 侧边栏时自动隐藏（Z-Order 跟随目标窗口，不遮挡无关软件）。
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
[步骤 0] 检测 UIPI 权限（若目标为管理员弹窗或拒绝访问直接走 Tier 3 降级）；
         读取并暂存“文件名输入框”原始文本（如 "Orchid 交付稿.txt"），仅当其不含路径分隔符时保留
   │
   ├─► Tier 1（主路径，<30ms）：Win32 控件消息
   │     - 优先定位对话框顶部地址栏（Breadcrumb Parent / ToolbarWindow32 → Edit）写入 targetDir + 回车，避免对“选择文件夹(FOS_PICKFOLDERS)”弹窗误触发确认关闭；
   │     - 无可用地址栏时回退文件名 Edit（0x47C / 1148）：写入末尾补 `\` 的 targetDir + WM_KEYDOWN VK_RETURN；
   │     - 确认目录切换完成（轮询 10ms×最多 15 次，直至地址栏已更新为 targetDir 或文件名框被清空消化）→ WM_SETTEXT 还原暂存的原文件名
   │
   ├─► Tier 2（兜底，<400ms）：UI Automation
   │     通过 AutomationElement 定位 Address Bar / File Name Edit 的 ValuePattern → SetValue(targetDir) + 回车
   │     → 确认目录切换完成后还原原文件名
   │
   └─► Tier 3（超时/UIPI/非标弹窗熔断）：
         超过 400ms 或遇高权限窗口立即放弃并记录降级日志，复制路径至剪贴板并轻提示“当前窗口不支持自动跳转（已复制路径）”，绝不卡死原程序。
```
**硬约束**：Tier 1 与 Tier 2 全程**不修改用户系统剪贴板**。

### 2.3 当前已打开资源管理器路径抓取（`IShellWindows` + Win11 多标签兼容）
- 在专用 STA 线程中调用 COM `ShellWindows` 枚举所有 `CabinetWClass`（资源管理器窗口），读取 `LocationURL` 并解码为本地路径。
- **Win11 多标签当前 Tab 精准识别**：Win11 所有标签页共享同一个顶级 `CabinetWClass` 句柄。识别激活标签页时，先在目标 `CabinetWClass` 下查找当前可见的 `ShellTabWindowClass` 子窗口句柄，再通过各 Shell 对象的 `IServiceProvider → IShellBrowser → IOleWindow::GetWindow()` 比对子句柄精准锁定当前激活 Tab（Win10 直接回退顶层 HWND 匹配）。
- 按窗口 Z-Order（最近使用顺序）排序去重，提供给右侧边栏“已打开的文件夹”与 `Ctrl+G` 使用；单次抓取硬超时 300ms。

## 3. 资源管理器直接打字搜索与输入法状态机

### 3.1 严格焦点白名单（避免干扰原生输入框）
按下字母/数字键时，先执行轻量焦点检测（<2ms）：
- **允许触发**：前景窗口为 `CabinetWClass`（资源管理器）或 `Progman`/`WorkerW`（桌面），且当前焦点控件为文件列表区（`DirectUIHWND` / `SysListView32`）。
- **必须放行（严禁介入）**：
  - 焦点在**右上角 Windows 原生搜索框**（`SearchEditBoxWrapperClass` / `DirectUIHWND` 搜索输入态）；
  - 焦点在**地址栏**（`Edit` / `Address Band`）或**正在重命名文件**（内联 `Edit` 控件）；
  - 按下了任意修饰键（`Ctrl` / `Alt` / `Win`，防止与快捷键冲突）。

### 3.2 默认英文直输 + 内置拼音秒出（根治首键吞噬 IME 竞态）
```text
[Idle（焦点在 Explorer 文件列表）]
   │ 拦截到有效首字母/数字键（Hook 线程 <1ms 吞掉该键并写入激活期 FIFO 按键缓冲队列）
   ▼
[Active（SnapFind 迷你搜索浮窗弹出在 Explorer 右下角，并取得前台输入焦点）]
   │ - 默认策略：浮窗文本框默认关闭 IME（InputMethod.PreferredImeState = Off），直接英文 ASCII 输入
   │ - 窗口激活过渡期（~15-30ms）内的快速连续按键按 FIFO 顺序无损注入文本框，绝不丢键或乱序（如快速敲 dy 稳出 "dy"）
   │ - 直接由 SnapFind 内置拼音/首字母引擎在当前目录（及可选子目录）内毫秒命中“电影”（零 IME 状态机竞态与飞框风险）
   │ - 若用户手动切换中文输入法：订阅 TextCompositionManager.PreviewTextInputUpdate 实时检索预编辑串，候选框自然锚定在 WPF TextBox 下方
   │ - 按 Backspace 只删搜索框文字，绝不触发 Explorer“返回上一级”
   ├─► 按 Enter：选中并打开/定位目标项 → 关闭浮窗 → 焦点归还 Explorer
   ├─► 按 Esc / 失焦：关闭浮窗 → 焦点平滑归还 Explorer
   └─► 按 Tab / →：平滑展开至完整 Launcher 二级动作菜单
```

## 4. 资源管理器空白处双击快捷菜单

- **精准空白区命中检测（UIA `ElementFromPoint`）**：通过全局低级鼠标钩子（`WH_MOUSE_LL` 非阻塞入队）检测左键双击，双击间隔与像素抖动半径严格读取系统参数（`GetDoubleClickTime`、`SM_CXDOUBLECLK` / `SM_CYDOUBLECLK`）。在 STA Worker（<400ms 超时）中调用 **UI Automation `ElementFromPoint`** 判定命中元素，**严禁跨进程向 `explorer.exe` 注入 `VirtualAllocEx` / `LVM_HITTEST`**。
- **防误触过滤**：仅当双击坐标命中的 UIA 控件类型为文件列表空白容器（`UIItemsView` / `List` 背景或桌面空白区）时触发；明确排除 `ListItem`（文件/文件夹图标）、`Header`（列表头）、`ScrollBar`、左侧 `TreeItem` 导航树与工具栏。
- **菜单分组**：鼠标旁弹出轻量菜单，固定包含 **收藏目录 / 当前已打开的文件夹 / 最近访问目录**，点击即让当前资源管理器窗口跳转至目标路径。设置页提供独立开关（默认开启）。

## 5. 验收标准

1. **主流弹窗与多屏多标签兼容**：记事本、Chrome/Edge、VS Code、Office 的“打开/另存为”弹窗在多屏混合 DPI 下均能在 100ms 内无缝紧贴右侧边栏（无 7px 隐形边框缝隙），右侧空间不足时自动翻至左侧；Win11 多标签资源管理器按下 `Ctrl+G` 100% 抓取当前激活标签页路径。
2. **文件名保全**：在“另存为”弹窗中已有默认文件名（如 `Orchid 交付稿.txt`）时，点击侧边栏切换目录后，目录成功变更且原文件名完整保留，系统剪贴板未被污染；“选择文件夹”弹窗跳转时不误关窗口。
3. **直接打字与输入法体验**：开启微软拼音/搜狗输入法时，于资源管理器文件区快速连敲 `dy` 搜“电影”，不触发原生字母跳转、不丢首键不乱序、按 `Backspace` 不退回上一级；手动切换中文输入时候选框紧贴浮窗；点击右上角原生搜索框时 SnapFind 完全静默。
4. **防卡死与 UIPI 降级**：断网或打开失效网络映射盘时，所有跳转与路径抓取在 400ms 内安全降级，不卡死 `explorer.exe`；遇到管理员权限弹窗时安全降级为路径复制提示，不崩溃不假死。
