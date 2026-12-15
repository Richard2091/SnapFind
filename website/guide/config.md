---
title: 配置文件 settings.jsonc
description: SnapFind 的 settings.jsonc 配置文件：位置、完整字段说明、Schema 自动补全、热重载与出错时的恢复机制。
---

# 配置文件 settings.jsonc

SnapFind 的全部设置都保存在一个人类可读的 `settings.jsonc` 文件中。你可以在设置中心里点选修改，也可以直接用 VS Code 等编辑器手写——两种方式随时混用，互不覆盖。

## 文件位置

| 模式 | 路径 |
| --- | --- |
| 安装模式 | `%AppData%\SnapFind\settings.jsonc` |
| 便携模式 | `<程序目录>\data\settings.jsonc` |

首次启动时会自动生成一份带中文注释的默认配置。在资源管理器地址栏输入 `%AppData%\SnapFind` 即可打开所在文件夹。

## JSONC 是什么

JSONC 即“带注释的 JSON”：在标准 JSON 的基础上允许 `//` 单行注释、`/* */` 块注释和尾逗号。

- **你的注释永远不会丢**：在设置中心修改某个选项时，SnapFind 只精准替换对应字段的值，你手写的注释、空行与排版原样保留。
- **保存即生效**：用外部编辑器保存后约 200 ms，SnapFind 自动热重载新配置，无需重启（第三方插件相关的设置除外，见下文）。

## Schema 自动补全

每次启动时，SnapFind 都会在同目录重新生成 `settings.schema.json`，配置文件第一行通过 `$schema` 引用它。用 VS Code 打开 `settings.jsonc` 即可获得：

- 字段名自动补全与中文悬停说明；
- 主题 ID、深浅色模式等枚举值的下拉选择；
- 类型错误、拼写错误的实时波浪线提示。

## 完整示例

下面是一份包含全部字段的配置，值均为默认值（收藏夹与插件部分为示例）：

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
    "colorMode": "System"
  },

  // 搜索
  "search": {
    // 收藏目录：出现在 Quick Switch、资源管理器快捷菜单与空查询列表顶部
    "favoriteFolders": ["D:\\Work", "D:\\设计稿"]
  },

  // Quick Switch 与资源管理器增强
  "quickSwitch": {
    "enabled": true,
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
| `general.hotKey` | string | `"Alt+Space"` | 呼出主搜索框的全局快捷键。可选 `"Alt+Space"`、`"Ctrl+Space"`、`"Ctrl+Shift+Space"`、`"Alt+F"` |
| `general.doubleCtrlHotKey` | boolean | `true` | 连按两次 <kbd>Ctrl</kbd> 呼出搜索框 |
| `general.launchAtStartup` | boolean | `false` | 开机自启，并静默驻留托盘 |

### appearance：外观

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `appearance.theme` | string | `"obsidian-fluent"` | 主题 ID，可选 `obsidian-fluent`、`win11-mica`、`win10-classic`、`liquid-glass`，详见 [主题](./themes) |
| `appearance.colorMode` | string | `"System"` | 深浅色策略：`System`（跟随系统）、`Light`、`Dark` |

### search：搜索

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `search.favoriteFolders` | string[] | `[]` | 收藏目录，置顶出现在 Quick Switch 侧边栏、资源管理器双击菜单与空查询列表中。也可以在搜索框选中文件夹后按 <kbd>Ctrl</kbd> + <kbd>D</kbd> 收藏 |

### quickSwitch：Quick Switch 与资源管理器增强

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `quickSwitch.enabled` | boolean | `true` | 打开 / 保存对话框时自动贴靠显示 Quick Switch 侧边栏 |
| `quickSwitch.explorerDirectTyping` | boolean | `true` | 在资源管理器中直接打字即弹出迷你搜索框 |
| `quickSwitch.blankSpaceDoubleClick` | boolean | `true` | 双击资源管理器空白处弹出快捷菜单 |

详见 [Quick Switch 与资源管理器增强](./quick-switch)。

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

想恢复全部默认设置？退出 SnapFind 后删除或重命名 `settings.jsonc`，下次启动会重新生成默认配置。
