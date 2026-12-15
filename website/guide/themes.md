---
title: 主题
description: SnapFind 的四套内置主题（Obsidian Fluent、Win11 Mica、Win10 Acrylic、液态玻璃）、深浅色切换，以及即将推出的 theme.json 自定义主题。
---

# 主题

SnapFind 的搜索框与 Quick Switch 侧边栏直接使用 Windows DWM 的 **Mica** 与 **Acrylic** 硬件材质，而不是用图片模拟毛玻璃，因此在 Win11 上拖动和呼出都保持流畅。每套主题都同时提供浅色与深色两种调色板。

## 四套内置主题

<div class="sf-nowrap-code">

| 主题 | ID | 材质 | 风格 |
| --- | --- | --- | --- |
| **Obsidian Fluent**（默认） | `obsidian-fluent` | Acrylic | 沉稳的曜石底色与 Fluent 蓝强调色 |
| **Win11 Mica** | `win11-mica` | Mica | 原生 Fluent 2 美学与 Mica 柔和底色，系统 8px 圆角，安静克制 |
| **Win10 Acrylic** | `win10-classic` | Acrylic | 经典 Win10 磨砂、小圆角与利落边框，熟悉又高效 |
| **液态玻璃** Liquid Glass | `liquid-glass` | Acrylic | 硬件毛玻璃底座叠加对角折光亮边与顶部内高光，通透而有层次 |

</div>

想先看看效果？[官网首页](/#themes) 的主题预览使用与产品完全相同的调色板渲染，可以逐个切换并对比浅色与深色。

::: tip 怎么选
- 用 **Windows 11**：推荐 **Win11 Mica**，与系统设置、资源管理器的观感最统一；喜欢更通透的玻璃质感就选 **液态玻璃**。
- 用 **Windows 10**：推荐 **Win10 Acrylic** 或默认的 **Obsidian Fluent**。Mica 是 Win11 独有的材质。
:::

## 切换主题

**方式一：设置中心**。在搜索框输入 `>settings` 回车，进入「外观与主题」页，点击主题卡片即可实时切换。

**方式二：配置文件**。编辑 [`settings.jsonc`](./config)，保存后自动生效：

```jsonc
{
  "appearance": {
    // 主题 ID：obsidian-fluent / win11-mica / win10-classic / liquid-glass
    "theme": "liquid-glass",
    // 深浅色策略：System（跟随系统）/ Light / Dark
    "colorMode": "System"
  }
}
```

## 深浅色模式

`appearance.colorMode` 控制使用哪一套调色板：

| 值 | 行为 |
| --- | --- |
| `System`（默认） | 跟随 Windows“选择你的默认应用模式”设置，系统切换时 SnapFind 立即同步 |
| `Light` | 始终使用浅色 |
| `Dark` | 始终使用深色 |

也可以在托盘图标的右键菜单中快速切换深浅色。

## 自定义主题 theme.json <Badge type="warning" text="即将推出" />

::: info 开发中
`theme.json` 自定义主题正在开发中，尚未包含在当前发布的版本里。下面的格式以设计规格为准，正式发布时字段可能微调，届时本页会同步更新。
:::

自定义主题将放在 `%AppData%\SnapFind\themes\<主题 ID>\theme.json`（便携模式为 `data\themes\`），只需填写颜色 Token，无需写任何代码：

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
  }
}
```

规划中的行为：

- `id` 与文件夹同名，且不能与内置主题 ID 重复；`light` 与 `dark` 至少提供一套。
- 每套调色板必须包含 `surfaceBg`、`surfaceBorder`、`specularHighlight`、`accent`、`itemHoverBg`、`itemSelectedBg`、`textPrimary`、`textSecondary` 八个 Token，颜色使用 `#RRGGBB` 或带透明度的 `#AARRGGBB`（也支持 3 / 4 位简写）。
- **保存即热重载**：修改并保存 `theme.json` 后约 200 ms 自动应用。
- **崩溃隔离**：若文件有语法错误或缺少必备 Token，SnapFind 不会白屏或闪退，而是保留当前主题并提示出错位置。

### v1.1 路线图：override.xaml

更深度的外观定制（用 WPF `override.xaml` 覆盖控件模板）计划在 v1.1 提供。由于 XAML 可以实例化任意 .NET 类型，届时第三方 `override.xaml` 将与第三方 C# 插件处于同等信任级别，请只安装你信任的来源。
