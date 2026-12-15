---
title: 更新日志
description: SnapFind 各版本的新功能、改进与修复记录。
outline: [2, 3]
---

<script setup>
import { useData } from "vitepress"

const { theme } = useData()
</script>

# 更新日志

SnapFind 目前处于 **v0.9 预览版** 阶段：核心功能已经可以日常使用，v1.0 正式版之前仍可能调整配置格式与插件协议。安装包请前往 <a :href="theme.releases" target="_blank" rel="noopener">GitHub Releases</a> 下载。

## v0.9.0 预览版 <Badge type="tip" text="最新" />

首个公开预览版，按开发里程碑整理如下。

### 插件生态与 settings.jsonc（2026-12-15）

- **第三方插件**：支持从 `plugins/<插件 ID>/` 加载 C# DLL 插件，每个插件运行在独立的 `AssemblyLoadContext` 中，初始化超时与加载失败都会被隔离。
- **前缀脚本插件**：用 Python、PowerShell 等任意语言编写 oneshot 脚本插件，通过 stdin / stdout 的 JSON 协议通信，内置防抖、超时强杀与连续失败熔断。附带 `web-search` 与 `guid` 两个示例。详见 [插件开发](/guide/plugins)。
- **settings.jsonc**：配置文件改为支持注释的 JSONC 格式，设置中心修改时精准保留手写注释；外部编辑保存后约 200 ms 自动热重载；自动生成 `settings.schema.json` 提供编辑器补全；旧版 `settings.json` 自动迁移。详见 [配置文件](/guide/config)。
- **界面**：设置中心采用沉浸式标题栏；胶囊标签改为真正的圆角胶囊；浮层阴影改为柔和的渐变投影，不再被裁切。

### 主题、设置中心与安装包（2026-12-13）

- **四套内置主题**：Obsidian Fluent、Win11 Mica、Win10 Acrylic、液态玻璃，每套都提供浅色与深色调色板，并可跟随系统深浅色自动切换。详见 [主题](/guide/themes)。
- **设置中心**：基于 WPF-UI 的 Fluent 2 设置界面，涵盖热键、外观、收藏目录、系统集成与索引服务管理。
- **效率习惯**：连按两次 <kbd>Ctrl</kbd> 呼出、收藏目录、托盘图标；结果操作菜单（<kbd>Tab</kbd> / <kbd>→</kbd>）；`f:` / `folder:` / `file:` 筛选前缀。
- **一次授权的索引任务**：安装时可注册以最高权限运行的登录任务，之后每次登录都无需再确认 UAC。
- **发布**：应用图标、开机静默自启、单实例唤醒，以及 Inno Setup 安装程序。

### Quick Switch 与资源管理器增强（2026-12-13）

- **对话框侧边栏**：在“打开 / 另存为”对话框旁自动贴靠，列出已打开的资源管理器目录（含 Win11 多标签）、收藏与最近目录，点击跳转并保留原文件名；<kbd>Ctrl</kbd> + <kbd>G</kbd> 同步当前资源管理器路径。
- **三级降级跳转**：每一步都有超时保护，管理员权限的对话框自动降级为复制路径。
- **资源管理器直接打字**：默认英文直输、内置拼音秒出的迷你搜索框；<kbd>Backspace</kbd> 不会触发“返回上一级”。
- **空白处双击菜单**：基于 UI Automation 精确判断空白区域，快速跳转到常用目录。
- 全程不向任何进程注入 DLL。详见 [Quick Switch 与资源管理器增强](/guide/quick-switch)。

### 索引引擎与搜索框（2026-12-13）

- **双进程架构**：NTFS 索引运行在独立的 `SnapFind.Service` 进程中，通过命名管道与界面通信。
- **NTFS 索引引擎**：直接枚举 MFT 初扫，USN 日志实时增量，二进制快照冷启动并追平离线变化。
- **零 GC 内存布局**：紧凑的文件节点与 UTF-8 名称池，并行检索。
- **中文拼音**：全拼、首字母与多音字检索。
- **渐进式搜索**：本地使用频率（Frecency）热表与内置插件先上屏，全盘文件结果随后合并；内置文件、应用、计算器与系统命令插件。
- **原生 WPF 搜索框**：极简、精致的启动器界面。
