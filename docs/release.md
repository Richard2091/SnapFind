# SnapFind 0.9.1 本地发布与验证

当前目标为 64 位 Windows（`win-x64`）。版本号取自 [Directory.Build.props](../Directory.Build.props)，程序集和文件版本为 `0.9.1.0`。安装器与程序使用同一个版本来源。本文只说明本地生成和核验流程，实际对外发布情况以维护者提供的文件为准。

## 从源码生成安装包

在 Windows 上准备 .NET 10 SDK、PowerShell 7.2 或更高版本，以及支持动态深浅色向导的 Inno Setup 6。本地预演使用 Inno Setup 6.7.3。首次构建需要能还原项目依赖。脚本会从命令搜索路径、当前用户程序目录和系统程序目录查找 `ISCC.exe`。

在仓库根目录执行以下命令。

```powershell
pwsh -NoProfile -File .\scripts\build-installer.ps1
```

[发布脚本](../scripts/build-installer.ps1) 会完成以下步骤。

1. 读取版本和可用的提交标识，计算构建输入的 SHA-256 摘要。摘要覆盖 `src`、`tests`、`samples`、`installer`、解决方案、版本配置、随包提供的项目许可文件和发布脚本，包含工作区尚未提交的源码，并跳过生成目录。
2. 使用独立的 `artifacts\staging-<随机标识>\` 构建整个解决方案，按项目串行运行发布配置测试。运行测试集合时也关闭并行，避免其他测试干扰搜索延迟测量。
3. 分别以自包含、预编译模式发布主程序和索引进程，把服务所需的额外文件合并到主程序目录，并核对关键程序集和可执行文件的产品版本。
4. 从本次合并目录编译[中文安装器](../installer/SnapFind.iss)，核对安装包版本，重新计算构建输入摘要。构建期间输入发生变化时，脚本会中止发布。
5. 写入校验清单，再将旧产物移到带时间戳的归档目录，替换正式输出。替换出错时脚本尝试恢复旧文件。构建和打包本身不会安装程序、停止现有进程或注册系统服务。

构建失败时，先检查错误信息和退出码。正式目录可能仍保留上次成功生成的文件。请在修正错误或等源码稳定后重新运行脚本。直接编译安装器脚本时缺少本次构建的版本和输入目录，编译器会拒绝生成安装包。

## 输出与核对

| 路径 | 内容 |
| --- | --- |
| `artifacts\installer\SnapFind-Setup-0.9.1-x64.exe` | 中文安装包 |
| `artifacts\installer\SnapFind-Setup-0.9.1-x64.exe.json` | 版本、提交、构建输入摘要、关键程序摘要和安装包摘要 |
| `artifacts\publish\win-x64\` | 含主程序、索引进程和运行时依赖的完整发布目录 |
| `artifacts\publish\service-win-x64\` | 索引进程单独发布目录 |
| `artifacts\TestResults\` | 本次成功发布的各测试项目报告 |
| `artifacts\archive\build-<时间戳>\` | 替换前的程序目录、旧安装包和已有测试报告 |

### 随包许可和对应源码

安装目录、便携版和索引进程发布目录均有 `licenses\` 子目录。请随程序保留该目录。里面有[授权说明](../LICENSING.md)、许可正文、品牌规则、第三方声明和 `SOURCE.txt`。打包脚本从实际还原的运行时和界面组件包中复制相关许可。更新数据库依赖时，请同时核对 `installer/licenses/` 中的上游许可。

对外分发前，请核实[拼音数据来源及第三方条款](../THIRD-PARTY-NOTICES.md)，并检查 `SOURCE.txt` 所指的公开源码与程序版本是否一致。若本地存在未提交的修改、使用了其他仓库或无法取得提交编号，请另行提供对应源码或可用的下载链接。

### 构建标识

同一版本号可以对应多个本地构建。清单的 `revision` 记录可用的提交标识，`sourceSha256` 记录实际输入摘要。程序的 `productVersion` 含版本和构建标识，构建标识包含输入摘要的前 16 个十六进制字符。有版本库时，还包含提交标识。

在仓库根目录核对本地文件。这个检查不会启动安装器。

```powershell
$ErrorActionPreference = 'Stop'
$version = ([xml](Get-Content .\Directory.Build.props -Raw -Encoding utf8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$setup = ".\artifacts\installer\SnapFind-Setup-$version-x64.exe"
$manifest = Get-Content -LiteralPath "$setup.json" -Raw -Encoding utf8 | ConvertFrom-Json
if ($manifest.version -ne $version -or (Get-FileHash -LiteralPath $setup).Hash -ne $manifest.installerSha256) {
    throw '安装包版本或摘要与清单不一致。'
}
foreach ($entry in $manifest.payloadSha256.PSObject.Properties) {
    $file = Get-Item -LiteralPath (Join-Path '.\artifacts\publish\win-x64' $entry.Name)
    if ($file.VersionInfo.ProductVersion -ne $manifest.productVersion -or
        (Get-FileHash -LiteralPath $file.FullName).Hash -ne $entry.Value) {
        throw "发布文件与清单不一致 $($entry.Name)"
    }
}
$manifest | Select-Object version, revision, productVersion, sourceSha256, installerSha256
```

以上检查比较安装包及发布目录里的关键文件与本地清单。清单不包含运行时所有依赖的逐文件摘要。安装、升级、卸载和跨账户行为需在单独的测试环境中验证。

## 安装、登录与索引

安装向导需要管理员授权。升级时会关闭主程序并暂停索引。向导提供三个独立选项，分别控制桌面快捷方式、登录启动和开机运行的文件索引服务。

| 入口 | 行为 |
| --- | --- |
| 登录后自动启动并驻留系统托盘 | 设置运行安装器的账户的登录启动项，使用 `SnapFind.App.exe --minimized` 启动。主程序下次启动时会读取可确认的注册状态，并同步「常规与热键」中的开关 |
| 安装文件索引服务 | 注册或更新系统服务 `SnapFindService`，使用 `SnapFind.Service.exe --service`，由系统在开机时启动。升级时取消勾选会移除原有服务 |
| 「索引与服务」中的「安装索引计划任务」 | 手动注册备用任务 `SnapFind.IndexService`，在登录时以提升的权限启动 `SnapFind.Service.exe --standalone --pipe SnapFind.Ipc.v1`。安装向导会清理旧任务 |
| 主程序临时启动索引 | 找不到共享索引且备用任务不可用时，请求管理员授权，以 `--standalone --parent-pid` 模式启动与主程序关联的独立索引进程 |

启动时先探测共享管道 `SnapFind.Ipc.v1`。连接失败且发现备用任务时，主程序会尝试启动该任务。仍未连通时才启动独立索引进程，并继续尝试共享连接。取消授权仍可搜索应用、计算和使用内置命令。需要排查时，输入 `>diag` 并按回车复制诊断报告。

### 跨账户授权与安装结果

登录启动项写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `SnapFind` 值。若标准用户安装时输入另一位管理员的凭据，安装器操作的是管理员账户的启动项。请以日常使用的账户打开主程序，在「常规与热键」中开启托盘启动。若管理员账户不需要该启动项，请登录该账户，在同一设置页关闭。卸载后仍有启动项时，可在对应账户的系统启动应用列表里禁用。

交互式安装勾选文件索引服务后，向导会在完成页检查 `SnapFindService` 的运行状态。若服务仍在启动，最多再等待约两秒。无法确认时显示「索引服务待确认」，请稍后检查「索引与服务」中的连接状态，并在系统的服务管理器中核对「SnapFind 文件索引服务」。若服务缺失或反复停止，可重新运行安装包，勾选安装服务并授权。静默安装不显示这条提示。部署脚本可另行只读检查服务，运行状态和索引扫描完成是两个不同的检查项。

```powershell
Get-Service -Name SnapFindService | Select-Object Name, Status, StartType
```

**便携模式**可将完整的 `artifacts\publish\win-x64\` 复制到可写目录，在 `SnapFind.App.exe` 旁创建 `portable.flag` 后运行主程序。个人数据放在同级 `data\` 目录，文件索引快照仍保存在 `%ProgramData%\SnapFind\cache\`。详细个人数据目录见[快速开始](../website/guide/getting-started.md)。
