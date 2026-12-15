---
title: 快速开始
description: 下载安装 SnapFind、了解首次索引过程，并掌握呼出搜索框与结果操作的核心快捷键。
---

<script setup>
import { useData } from "vitepress"

const { theme } = useData()
</script>

# 快速开始

SnapFind 是一款免费开源的 Windows 效率启动器：按下快捷键呼出搜索框，输入几个字母（或拼音首字母）即可秒开文件、文件夹与应用。本页带你在 3 分钟内完成安装并上手。

## 系统要求

| 项目 | 要求 |
| --- | --- |
| 操作系统 | Windows 10 / Windows 11，64 位（x64） |
| 文件系统 | 本地固定磁盘上的 **NTFS** 分区（U 盘、网络驱动器与 FAT/exFAT 分区暂不建立索引） |
| 权限 | 安装需要管理员权限；读取 NTFS 主文件表（MFT）同样需要一次管理员授权 |

## 下载与安装

前往 <a :href="theme.releases" target="_blank" rel="noopener">GitHub Releases</a> 下载最新的安装程序 `SnapFind-Setup-<版本号>-x64.exe`，双击运行并按向导完成安装。安装向导提供三个可选任务：

| 安装选项 | 作用 |
| --- | --- |
| 创建桌面快捷方式 | 在桌面放置 SnapFind 图标 |
| 开机自动启动并静默驻留托盘 | 写入当前用户的开机启动项，登录后以 `--minimized` 静默启动 |
| 注册后台 NTFS 极速索引任务 | **推荐勾选**。注册一个以最高权限运行的登录任务 `SnapFind.IndexService`，只需在安装时授权一次，以后每次登录都不会再弹出 UAC |

::: tip 没有勾选“极速索引任务”会怎样？
SnapFind 启动时会通过 UAC 请求以管理员身份启动索引服务。若你拒绝授权，**应用、计算器和系统命令仍然可用**，只是文件搜索区域会显示重新授权的提示，点击即可再次请求。之后也可以在设置中心「索引与服务」页点击“安装免 UAC 计划任务”补装该任务。
:::

### 便携模式

不想安装？在 `SnapFind.exe` 所在目录放置一个名为 `portable.flag` 的空文件，SnapFind 即进入便携模式：所有配置、日志、主题与插件都保存在程序目录下的 `data\` 文件夹中，方便放进同步盘或在多台电脑间拷贝。

### 数据存放位置

| 内容 | 安装模式 | 便携模式 |
| --- | --- | --- |
| 配置 `settings.jsonc` 与 `settings.schema.json` | `%AppData%\SnapFind\` | `<程序目录>\data\` |
| 使用频率数据 `frecency.db`、日志 `logs\` | `%AppData%\SnapFind\` | `<程序目录>\data\` |
| 第三方插件 `plugins\`、自定义主题目录 `themes\` | `%AppData%\SnapFind\` | `<程序目录>\data\` |
| 文件索引快照 | `%ProgramData%\SnapFind\cache\` | `%ProgramData%\SnapFind\cache\` |

## 首次索引

SnapFind 的文件搜索由独立的后台索引服务（`SnapFind.Service`）完成，界面进程只负责显示与交互：

1. **首次扫描**：服务直接枚举每个 NTFS 分区的主文件表（MFT），而不是逐个遍历文件夹（设计目标：NVMe 固态盘上 100 万条目初扫 < 2 秒，机械硬盘会更久）。扫描期间你已经可以搜索应用、使用计算器和系统命令。
2. **实时增量**：扫描完成后，服务持续监听 NTFS 的 USN 变更日志，新建、重命名、删除的文件会即时出现在搜索结果中。
3. **快照冷启动**：初扫完成后，索引会原子写入二进制快照。下次启动时直接加载快照，再从 USN 日志补齐离线期间的变化（设计目标 < 200 ms），无需重新全盘扫描；若日志已被重置，会自动回退为全量扫描。

如果你怀疑索引不完整（例如更换了硬盘），在搜索框输入 `>reindex` 并回车即可让服务重新扫描全部分区。

## 呼出搜索框

| 操作 | 说明 |
| --- | --- |
| <kbd>Alt</kbd> + <kbd>Space</kbd> | 默认全局快捷键，可在设置中改为 <kbd>Ctrl</kbd> + <kbd>Space</kbd>、<kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>Space</kbd> 或 <kbd>Alt</kbd> + <kbd>F</kbd> |
| 连按两次 <kbd>Ctrl</kbd> | 默认开启，适合单手操作 |
| <kbd>Esc</kbd> | 隐藏搜索框 |

搜索框为空时，会列出你的收藏文件夹与最近、最常用的项目。

## 核心快捷键

在搜索结果中：

| 快捷键 | 作用 |
| --- | --- |
| <kbd>↑</kbd> / <kbd>↓</kbd> | 在结果间移动 |
| <kbd>Enter</kbd> | 打开选中项（计算结果为复制到剪贴板，系统命令为执行） |
| <kbd>Tab</kbd> 或 <kbd>→</kbd> | 展开当前项的操作菜单 |
| <kbd>Ctrl</kbd> + <kbd>Enter</kbd> | 在资源管理器中定位（打开所在文件夹并选中） |
| <kbd>Ctrl</kbd> + <kbd>C</kbd> | 复制完整路径 |
| <kbd>Ctrl</kbd> + <kbd>T</kbd> | 在该位置打开终端 |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>Enter</kbd> | 以管理员身份运行（文件） |
| <kbd>Ctrl</kbd> + <kbd>D</kbd> | 添加 / 移除收藏（文件夹） |
| <kbd>Alt</kbd> + <kbd>Enter</kbd> | 打开属性对话框 |
| <kbd>Esc</kbd> | 关闭操作菜单或隐藏搜索框 |

## 常用前缀与命令

| 输入 | 作用 |
| --- | --- |
| `f:` 或 `folder:` | 只搜索文件夹，例如 `f: 合同` |
| `file:` | 只搜索文件 |
| `=` | 计算器，例如 `=1920*1080/4`，回车复制结果 |
| `>settings` | 打开设置中心 |
| `>diag` | 生成并复制自诊断报告（NTFS 卷状态、IPC 延迟、服务模式、插件加载状态） |
| `>reindex` | 重建文件索引 |
| `>quit` | 退出 SnapFind |

更多搜索技巧（拼音、路径片段、扩展名过滤、排序规则）见 [搜索语法](./search-syntax)。

## 下一步

- 在“打开 / 另存为”对话框中秒跳目录：[Quick Switch 与资源管理器增强](./quick-switch)
- 用 `settings.jsonc` 精细调整行为：[配置文件](./config)
- 换一套喜欢的外观：[主题](./themes)
- 写一个自己的脚本插件：[插件开发](./plugins)
