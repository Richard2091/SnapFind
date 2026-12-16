# 第三方组件与分发声明

第三方代码、数据和字体保留各自的许可条款。本文依据 SnapFind 0.9.1 的项目文件、本地发布清单和[网站依赖锁定文件](https://github.com/Richard2091/SnapFind/blob/main/website/package-lock.json)整理，列出主要组件。分发前请核对实际版本和文件，随产物提供适用的许可全文、版权和署名声明。本文及其链接不能替代这些材料。

## 待核实的拼音数据

[拼音表](https://github.com/Richard2091/SnapFind/blob/main/src/SnapFind.Engine/Pinyin/PinyinTableData.cs)标有自动生成说明，原始数据来源和授权尚未确认。SnapFind 不对该表重新授权。分发该表或包含该表的程序前，请核实数据来源、再分发权限和署名要求，或换用授权明确的数据。

## 桌面程序与便携版

[构建脚本](https://github.com/Richard2091/SnapFind/blob/main/scripts/build-installer.ps1)以自包含方式发布主程序和索引服务。[安装脚本](https://github.com/Richard2091/SnapFind/blob/main/installer/SnapFind.iss)将合并后的发布目录装入安装包。安装版和便携版都应核对该目录中的运行时、程序集和原生库。

| 组件及上游来源 | 许可与分发核对 |
| --- | --- |
| [WPF-UI](https://github.com/lepoco/wpfui/blob/153baadeaf475875a81a4605881ca5c2dbe53972/LICENSE.md) 与 WPF-UI.Abstractions 4.3.0 | MIT。保留 Leszek Pomianowski 和 WPF UI 贡献者的版权声明，附包内 `LICENSE.md` 和[第三方声明](https://github.com/lepoco/wpfui/blob/153baadeaf475875a81a4605881ca5c2dbe53972/ThirdPartyNotices.txt)原文。 |
| [Microsoft.Data.Sqlite 和 Microsoft.Data.Sqlite.Core](https://github.com/dotnet/efcore/blob/v10.0.0/LICENSE.txt) 10.0.0 | MIT。包内版权声明为 `© Microsoft Corporation. All rights reserved.`。同时保留上游许可中的 .NET 基金会及贡献者版权声明和许可全文。 |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw/blob/v2.1.11/LICENSE.TXT) 2.1.11 的 `bundle_e_sqlite3`、`core`、`lib.e_sqlite3`、`provider.e_sqlite3` | Apache-2.0。包内版权声明为 `Copyright 2014-2024 SourceGear, LLC`。附许可全文，按第 4 条处理适用的 `NOTICE` 和修改标记。[SQLite 上游](https://www.sqlite.org/copyright.html)将其核心代码置于公有领域，封装库和其他随附代码各按自身条款处理。 |
| [.NET 运行时](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT)与 [Windows 桌面运行时](https://github.com/dotnet/windowsdesktop/blob/main/LICENSE) | 本次核对的两个运行时包均为 10.0.12，标注 MIT。随实际版本保留许可、版权及适用的第三方声明，包括运行时包中的 `THIRD-PARTY-NOTICES.TXT`。 |

本地发布的 `Wpf.Ui.dll` 内含 [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE) 的填充和常规两款字体，采用 MIT 许可。WPF-UI 的声明还列出 Segoe Fluent Icons 的单独限制。本次未在该程序集资源中发现独立的 Segoe 字体文件。若另行打包相关字体或字形，请先确认分发权限。

## 安装器与译文

[简体中文译文](https://github.com/Richard2091/SnapFind/blob/main/installer/ChineseSimplified.isl)由 SnapFind 根据 [Inno Setup 上游文件](https://github.com/jrsoftware/issrc/blob/6ef32198ef1f7b7b375cd4b6b90896c2a58eb4c2/Files/Languages/ChineseSimplified.isl)修订，移除了部分界面快捷键标记。分发源码时保留原署名、修改说明和 [Inno Setup 许可](installer/InnoSetup-LICENSE.txt)全文。分发编译后的安装器时保留原有版权声明和网址。

## 文档站与开发工具

文档站随附的字体、图标和脚本的版权声明与许可全文见[网站第三方声明](https://richard2091.github.io/SnapFind/third-party-notices.txt)。

- 文档站使用 [VitePress 1.6.4](https://github.com/vuejs/vitepress/blob/v1.6.4/LICENSE)、[Vue 3.5.47](https://github.com/vuejs/core/blob/v3.5.47/LICENSE) 和 [MiniSearch 7.2.0](https://github.com/lucaong/minisearch/blob/v7.2.0/LICENSE.txt)，均采用 MIT 许可。发布网站时核对浏览器实际下载的脚本及其版权和许可声明。
- 本地网站构建产物包含 [Inter 字体](https://github.com/rsms/inter/blob/master/LICENSE.txt)的网页字体文件。分发这些文件时保留字体作者的版权声明和 SIL 开放字体许可证 1.1 全文。
- 测试框架、图标生成工具和网站构建工具与桌面程序分别核对。若另行分发工具或其代码，请同时核对对应许可。
