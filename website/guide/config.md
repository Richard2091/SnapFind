---
title: 配置文件 settings.jsonc
description: SnapFind 的 settings.jsonc 配置文件：位置、完整字段说明、Schema 自动补全、热重载与出错时的恢复机制。
---

# 配置文件 settings.jsonc

按主搜索框中的齿轮按钮或输入 `>settings` 打开「偏好设置」。你可以在这里调整热键、搜索、结果排序、快速切换、外观、收藏目录和系统集成，也可以在编辑器里修改 `settings.jsonc`。

## 文件位置

| 模式 | 路径 |
| --- | --- |
| 安装模式 | `%AppData%\SnapFind\settings.jsonc` |
| 便携模式 | `<程序目录>\data\settings.jsonc` |

首次启动时会自动生成一份带中文注释的默认配置。在资源管理器地址栏输入 `%AppData%\SnapFind` 即可打开所在文件夹。

同一目录下的 `window-layout.json` 由应用自动维护，记录主搜索框的位置、宽度和结果区高度，偏好设置窗口的位置、大小和最大化状态，以及文件对话框侧边栏的宽度。

## JSONC 是什么

JSONC 即“带注释的 JSON”：在标准 JSON 的基础上允许 `//` 单行注释、`/* */` 块注释和尾逗号。

- **保留手写注释**。在「偏好设置」中修改选项时，SnapFind 会更新配置中的对应字段，保留已有注释和排版。
- **保存即生效**：用外部编辑器保存后约 200 ms，SnapFind 自动热重载新配置，无需重启（第三方插件相关的设置除外，见下文）。

## Schema 自动补全

每次启动时，SnapFind 都会在同目录重新生成 `settings.schema.json`，配置文件第一行通过 `$schema` 引用它。用 VS Code 打开 `settings.jsonc` 即可获得：

- 字段名自动补全与中文悬停说明；
- 主题 ID、深浅色模式等枚举值的下拉选择；
- 类型错误、拼写错误的实时波浪线提示。

## 完整示例

下面的配置使用默认值，收藏目录、文件优先级和插件项使用示例值。要保留内置文件优先级规则，请省略 `priorityRules`。

```jsonc
// SnapFind 配置文件（JSONC：支持 // 注释与尾逗号）
{
  "$schema": "./settings.schema.json",

  // 常规
  "general": {
    // 呼出主搜索框的全局热键
    "hotKey": "Alt+Space",
    // 连按两次 Ctrl 呼出搜索框
    "doubleCtrlHotKey": true,
    // 开机自启（静默驻留托盘）
    "launchAtStartup": false
  },

  // 外观
  "appearance": {
    // 主题 ID：obsidian-fluent / win11-mica / win10-classic / liquid-glass
    "theme": "obsidian-fluent",
    // 深浅色策略：System（跟随系统）/ Light / Dark
    "colorMode": "System",
    "animations": true
  },

  // 搜索
  "search": {
    // 收藏目录，用于文件对话框侧边栏和资源管理器快捷菜单
    "favoriteFolders": ["D:\\Work", "D:\\设计稿"],
    // 主搜索框未输入时显示的最近使用条目数
    "recentCount": 0,
    // 主搜索框最多显示 1 至 50 条结果
    "resultLimit": 50,
    "showResultType": true,
    "enableFolderFilter": true,
    "enableFileFilter": true,
    "enableCalculator": true,
    "enableCommands": true,
    "enableCommonTools": true,
    // 单独停用指定工具
    "disabledCommonTools": []
  },

  // 结果排序
  "sorting": {
    "categoryPriority": ["Application", "Folder"],
    "priorityRules": [
      { "priority": "High", "pattern": "%USERPROFILE%\\工作" },
      { "priority": "Normal", "pattern": "%USERPROFILE%\\工作\\归档" },
      { "priority": "Low", "pattern": "\\.tmp$", "isRegex": true }
    ],
    "deprioritizeHiddenAndSystem": true,
    "globalRules": ["SmartScore"]
  },

  // 快速切换与资源管理器增强
  "quickSwitch": {
    "enabled": true,
    "showType": true,
    "explorerDirectTyping": true,
    "blankSpaceDoubleClick": true
  },

  // 第三方插件（plugins/<插件 ID>/，修改后重启 SnapFind 生效）
  "plugins": {
    // 停用的插件 ID 列表
    "disabled": ["guid"],
    // 触发词覆盖：{ "插件 ID": "新触发词" }
    "triggerOverrides": { "web-search": "s" }
  }
}
```

## 字段说明

### general：常规

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `general.hotKey` | string | `"Alt+Space"` | 呼出主搜索框的全局快捷键，可在设置中录制，例如 `"Ctrl+Shift+K"` |
| `general.doubleCtrlHotKey` | boolean | `true` | 连按两次 <kbd>Ctrl</kbd> 呼出搜索框 |
| `general.launchAtStartup` | boolean | `false` | 当前用户登录后自动驻留托盘。安装时也可选中此项，与文件索引服务分开管理 |

在「偏好设置 → 常规与热键」点击「全局呼出快捷键」输入框，按下新组合，点击空白处或按 <kbd>Tab</kbd> 移开焦点即可保存。切换页面、切换窗口或关闭设置也会提交。录制中按 <kbd>Esc</kbd> 取消。本次录制的快捷键被占用时会保留原组合。主搜索框底栏和托盘显示实际生效的组合。

组合至少包含一个修饰键（`Ctrl`、`Alt`、`Shift` 或 `Win`），再加一个字母、数字、空格、常用导航键、数字小键盘按键或功能键。系统保留键、`F12` 以及程序的固定快捷操作不能录制。双击 <kbd>Ctrl</kbd> 的开关单独生效。

### appearance：外观

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `appearance.theme` | string | `"obsidian-fluent"` | 内置或自定义主题的 ID，详见 [主题](./themes) |
| `appearance.colorMode` | string | `"System"` | 深浅色策略：`System`（跟随系统）、`Light`、`Dark` |
| `appearance.animations` | boolean | `true` | 窗口弹出、选中高亮、列表渐入和平滑滚动等动效。Windows 关闭「动画效果」时也会停用 |

### search：搜索

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `search.favoriteFolders` | string[] | `[]` | 文件对话框侧边栏与资源管理器双击菜单中的收藏目录。也可在搜索框选中文件夹后按 <kbd>Ctrl</kbd> + <kbd>D</kbd> 收藏 |
| `search.recentCount` | integer | `0` | 搜索框没有关键词时显示的最近使用条目数，范围为 0 至 50，设为 0 时隐藏 |
| `search.resultLimit` | integer | `50` | 「最多显示结果数」适用于主搜索框，范围为 1 至 50。超出范围的整数会调整到最近的边界 |
| `search.showResultType` | boolean | `true` | 在快捷搜索结果的名称旁显示类型标签 |
| `search.enableFolderFilter` | boolean | `true` | 只搜文件夹，识别 `f:` 和 `folder:` |
| `search.enableFileFilter` | boolean | `true` | 只搜文件，识别 `file:` |
| `search.enableCalculator` | boolean | `true` | 计算以 `=` 开头的表达式 |
| `search.enableCommands` | boolean | `true` | 执行以 `>` 开头的命令 |
| `search.enableCommonTools` | boolean | `true` | 启用常用工具，关闭时保留各工具的开关状态 |
| `search.disabledCommonTools` | string[] | `[]` | 已停用的工具标识。内置工具和插件工具都可以逐项设置 |

在「偏好设置 → 快捷搜索 → 结果显示」调整结果上限，立即生效。例如将上限设为 8、最近使用设为 12，空搜索框最多显示 8 条记录。文件对话框侧边栏和迷你搜索框不受此限制。

「搜索语法与工具」里的五项功能可分别开关。关闭「执行命令」后，仍可通过齿轮打开偏好设置。下方「常用工具列表」中每个开关控制一项工具及其所有别名。例如 `"disabledCommonTools": ["cmda", "psha"]` 仅关闭两项管理员工具。详见[内置工具与别名](./search-syntax#tools)。

插件工具的标识为 `plugin:<插件标识>:<工具标识>`。安装或修改插件后需要重启，已加载工具的开关即时生效。旧配置只有 `search.commonTools: false` 时，读取后会停用全部内置工具。两个字段并存时以新列表为准。

### sorting：结果排序

在「偏好设置 → 结果排序」可拖动调整类型和全局规则的顺序。默认先显示应用程序，其次是文件夹，最后是其余结果。同一类型分组中先比较文件优先级，再按全局排序规则逐项比较。旧配置若已保存空的类型列表，点击「恢复默认」即可重置个人排序并使用新顺序。

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `sorting.categoryPriority` | string[] | `["Application", "Folder"]` | 列出的类型按顺序排在前面。设为 `[]` 后不分组，已有的空列表也会保留 |
| `sorting.priorityRules` | object[] | 内置规则 | 按文件夹或名称正则指定优先级，设为 `[]` 清空规则 |
| `sorting.deprioritizeHiddenAndSystem` | boolean | `true` | 将隐藏文件和系统文件归入不常用文件 |
| `sorting.globalRules` | string[] | `["SmartScore"]` | 依序比较规则。支持升降序的规则可写成 `"Name:asc"` 或 `"ModifiedTime:desc"` |

类型可选 `Application`（应用程序）、`Folder`（文件夹）、`File`（全部文件）、`Document`（文档）、`Image`（图片）、`Video`（视频）、`Audio`（音频）、`Archive`（压缩包）、`Executable`（可执行程序）、`Code`（代码与配置）。

规则可选 `SmartScore`（综合相关度）、`MatchQuality`（匹配程度）、`UsageFrequency`（使用频率）、`RecentlyUsed`（最近使用）、`ModifiedTime`（修改时间）、`Name`（名称）、`PathDepth`（路径层级）。综合相关度与匹配程度固定高分优先。名称和路径层级默认升序，其余规则默认降序。

#### 文件优先级与共享索引 {#file-priority}

在「文件优先级」中选择「高」「正常」或「不常用文件」，选择「文件夹」或「名称正则」，填入规则并点击「添加」。把同一条规则添加到另一组即可更改优先级，点击行末的 × 可移除。JSONC 中的 `priority` 分别写作 `High`、`Normal`、`Low`。

- **文件夹**可浏览选择，也可填写本地绝对路径，支持 `%USERPROFILE%` 等环境变量。规则适用于目录和其中的内容，子目录规则优先。上例将「工作」调高，同时让其中的「归档」保持正常。
- **名称正则**按文件或文件夹的名称匹配，忽略大小写，最多 512 个字符，不支持环视和反向引用。在设置页输入 `\.tmp$`，JSONC 中写作 `"\\.tmp$"` 并设 `"isRegex": true`。已匹配文件夹规则的项优先使用文件夹规则。
- **不常用文件**仍可搜到。内置规则会调低部分系统目录、应用数据目录和临时文件的优先级。在这一组还可单独开关「降低隐藏文件和系统文件的优先级」。

::: warning 不索引会影响本机所有用户
「不索引」从共享文件索引的检索范围中排除匹配项，匹配文件夹时一并排除其下内容。添加或移除规则需要管理员授权。环境变量在保存时展开为绝对路径。共享规则单独保存，恢复个人默认排序或删除 `settings.jsonc` 都不会清空它们。

索引快照中仍可能保留被排除的节点。此功能只控制检索范围，不能用于清除隐私数据。
:::

### quickSwitch：快速切换与资源管理器增强

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `quickSwitch.enabled` | boolean | `true` | 在打开、保存文件或选择文件夹时自动显示快速切换侧边栏 |
| `quickSwitch.showType` | boolean | `true` | 在侧边栏显示类型或来源标签，与 `search.showResultType` 独立 |
| `quickSwitch.explorerDirectTyping` | boolean | `true` | 在资源管理器中直接打字即弹出迷你搜索框 |
| `quickSwitch.blankSpaceDoubleClick` | boolean | `true` | 双击资源管理器空白处弹出快捷菜单 |

前两项在「快速切换」页调整，后两项在「系统集成」页调整。详见[快速切换与资源管理器增强](./quick-switch)。

### plugins：第三方插件

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `plugins.disabled` | string[] | `[]` | 停用的插件 ID 列表，如 `["gh-search"]` |
| `plugins.triggerOverrides` | object | `{}` | 触发词覆盖，格式为 `{ "插件 ID": "新触发词" }`。触发词须以字母或数字开头，最长 16 个字符，只能包含字母、数字、`_` 与 `-` |

::: warning 插件设置需要重启
`plugins` 下的改动会被保存，但插件只在启动时加载，修改后请输入 `>quit` 退出并重新打开 SnapFind。详见 [插件开发](./plugins)。
:::

## 出错了怎么办

SnapFind 对配置文件的容错设计保证你**不会因为一个手误而丢失设置或无法启动**：

| 情况 | SnapFind 的处理 |
| --- | --- |
| 编辑器保存了有语法错误的文件 | 保留当前正在使用的配置，在搜索框底部提示“settings.jsonc 解析失败，已保留当前配置”，并指出出错的**行号** |
| 启动时文件有语法错误 | 本次使用默认配置运行并给出同样的提示；文件本身保持原样，等你修正 |
| 在文件仍有语法错误时于设置中心修改选项 | 先把出错的文件备份为 `settings.jsonc.corrupt-<时间戳>.bak`，再写入一份完整的新配置 |
| 从旧版本升级 | 自动把旧的 `settings.json` 迁移为 `settings.jsonc`，原文件保留为 `settings.json.bak` |

想恢复个人默认设置？退出 SnapFind 后删除或重命名 `settings.jsonc`，下次启动会重新生成默认配置。
