---
title: 主题
description: 切换内置主题与深浅色，为搜索结果的应用、文件、目录和插件类型设置标签颜色。
---

# 主题

输入 `>settings` 打开「偏好设置」，进入「外观与主题」，点击主题卡片即可预览实际效果。托盘右键菜单中的「深浅外观」可以快速切换浅色、深色或跟随系统。

::: info 版本说明
本地生成的 0.9.1 安装包已包含自定义标签配色和文件类型扩展。旧版本的可用选项可能不同。
:::

## 内置主题

| 名称 | 配置标识 | 特点 |
| --- | --- | --- |
| 曜石蓝（默认） | `obsidian-fluent` | 蓝色强调色，明暗对比清晰 |
| 柔和云母 | `win11-mica` | 偏紫的强调色，背景柔和 |
| 经典磨砂 | `win10-classic` | 经典蓝色和清晰描边 |
| 液态玻璃 | `liquid-glass` | 渐变亮边和顶部高光 |

也可以编辑 [配置文件](./config) 的 `appearance` 部分。将 `theme` 设为上表中的标识或自定义主题的文件夹名。`colorMode` 可选 `System`（默认，跟随系统应用模式）、`Light`（浅色）或 `Dark`（深色）。

```json
{
  "appearance": {
    "theme": "liquid-glass",
    "colorMode": "System"
  }
}
```

## 创建自定义主题

点击「打开主题文件夹」。安装模式使用 `%AppData%\SnapFind\themes\`，便携模式使用程序目录下的 `data\themes\`。新建 `my-glass` 子目录，把下面的内容保存为其中的 `theme.json`，然后选择「夜色玻璃」并切至深色。

```json
{
  "$schema": "../theme.schema.json",
  "id": "my-glass",
  "name": "夜色玻璃",
  "base": "liquid-glass",
  "dark": {
    "surfaceBg": "#F0181A20",
    "surfaceBorder": "#55FFFFFF",
    "specularHighlight": "#77FFFFFF",
    "accent": "#60CDFF",
    "itemHoverBg": "#22FFFFFF",
    "itemSelectedBg": "#38FFFFFF",
    "textPrimary": "#F8FAFC",
    "textSecondary": "#B8C4D4",
    "resultBadges": {
      "app": { "foreground": "#ACD4FF", "background": "#163457", "border": "#476D96" },
      "folder": { "foreground": "#FFD493" },
      "plugin:guid": { "foreground": "#A4F3E4" },
      "type:design:artwork": { "foreground": "#F0C5FF", "background": "#432252" }
    }
  }
}
```

- 文件夹名是主题标识。若填写 `id`，它必须与文件夹名一致，且不得与内置主题重名。以 `.` 或 `_` 开头的文件夹会被忽略。
- `base` 继承一套内置主题，不填时使用曜石蓝。至少提供 `light` 或 `dark` 中的一套。本例只修改深色，浅色沿用液态玻璃。
- 每套已声明的配色都要提供示例中从 `surfaceBg` 到 `textSecondary` 的八个颜色字段。颜色支持 `#RRGGBB`、`#AARRGGBB` 以及三位或四位简写，开头的透明度分量越大越不透明。
- 保存后约 200 毫秒自动重新加载。编辑当前主题时，颜色会直接更新。语法错误、缺少必填项或无效颜色会触发提示，并保留上次有效的主题。

## 搜索结果的类型标签 {#result-badges}

主搜索框在名称后显示类型标签。应用旁的小圆点表示运行状态，绿色表示正在运行，警告色表示有窗口无响应。标签配色和运行状态各自独立。

在 `light` 或 `dark` 内添加可选的 `resultBadges`，按下表中的标识设置颜色。旧主题可以省略整个字段，继续使用适合当前深浅外观的默认颜色。

| 搜索结果 | 配色标识 |
| --- | --- |
| 应用、目录、文件 | `app`、`folder`、`file` |
| 图片、视频、音频 | `image`、`video`、`audio` |
| 文档、压缩包、程序、代码 | `document`、`archive`、`executable`、`code` |
| 计算、命令、插件、未知 | `calc`、`system`、`plugin`、`unknown` |
| 指定插件返回的结果 | `plugin:插件标识`，例如 `plugin:guid` |
| 插件声明的文件类型 | `type:插件清单标识:类型标识`，例如 `type:design:artwork` |

每项可单独填写 `foreground`（文字）、`background`（底色）、`border`（描边）。只修改文字时，请检查文字在普通、悬停和选中状态下是否依然清楚。

上例中，「目录」保留默认底色和描边。指定插件的未填颜色继承 `plugin`，插件声明的文件类型继承 `file`。安装[设计稿示例](./plugins#file-types)后，搜索 `.psd` 文件即可看到「设计稿」标签。只改颜色时保存主题即可，修改插件声明则需要重启应用。
