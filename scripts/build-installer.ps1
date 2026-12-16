#requires -Version 7.2
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repoRoot 'artifacts'
$stage = Join-Path $artifacts ("staging-" + [guid]::NewGuid().ToString('N'))
$lock = $null
$projectNotices = @('LICENSE', 'LICENSING.md', 'TRADEMARK.md', 'THIRD-PARTY-NOTICES.md', 'docs/LICENSE')

function Get-BuildInputHash {
    # Include uncommitted and new sources. A commit ID alone cannot identify a local build.
    $files = Get-ChildItem -LiteralPath 'src','tests','samples','installer' -File -Recurse -Force |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|TestResults|__pycache__)[\\/]' }
    $files += Get-Item -LiteralPath 'SnapFind.sln','Directory.Build.props',$PSCommandPath
    $files += Get-Item -LiteralPath $projectNotices
    $lines = foreach ($file in ($files | Sort-Object FullName)) {
        $name = [IO.Path]::GetRelativePath($repoRoot, $file.FullName).Replace('\','/')
        "$name $((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)"
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($lines -join [char]10))
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}

function Copy-PublishNotices {
    param([string]$Directory, [string]$Project)

    $notices = Join-Path $Directory 'licenses'
    $files = $projectNotices + @('src/SnapFind.PluginSdk/LICENSE', 'installer/InnoSetup-LICENSE.txt')
    foreach ($file in $files) {
        $dest = Join-Path $notices $file
        [IO.Directory]::CreateDirectory((Split-Path -Parent $dest)) | Out-Null
        Copy-Item -LiteralPath $file -Destination $dest
    }
    $source = 'https://github.com/Richard2091/SnapFind'
    if ($revision) { $source += "/tree/$revision" }
    @(
        "SnapFind $productVersion"
        "上游源码及许可说明见 $source"
        '如分发版本包含此处未收录的更改，请向分发者获取对应源码。'
    ) | Set-Content -LiteralPath "$notices/SOURCE.txt" -Encoding utf8

    # 按实际发布版本从还原目录复制许可，不依赖构建机上安装的其他版本。
    $deps = Get-Content -LiteralPath "$Directory/$Project.deps.json" -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    $assets = Get-Content -LiteralPath "$output/obj/$Project/project.assets.json" -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    $packageFiles = @{
        'Microsoft.NETCore.App.Runtime.win-x64' = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
        'Microsoft.WindowsDesktop.App.Runtime.win-x64' = @('LICENSE')
        'WPF-UI' = @('LICENSE.md', 'ThirdPartyNotices.txt')
        'WPF-UI.Abstractions' = @('LICENSE.md', 'ThirdPartyNotices.txt')
    }
    foreach ($library in $deps.libraries.Keys) {
        $id, $ver = ($library -replace '^runtimepack\.', '') -split '/', 2
        if (!$packageFiles.ContainsKey($id)) { continue }
        $path = "$($id.ToLowerInvariant())/$ver"
        $folder = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $path } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$folder) { throw "未找到许可来源 $library" }
        $target = Join-Path $notices "$id-$ver"
        [IO.Directory]::CreateDirectory($target) | Out-Null
        foreach ($file in $packageFiles[$id]) {
            Copy-Item -LiteralPath (Join-Path $folder $file) -Destination $target
        }
    }
    if ($Project -eq 'SnapFind.App') {
        Copy-Item -LiteralPath 'installer/licenses/Microsoft.Data.Sqlite.txt','installer/licenses/SQLitePCLRaw.txt' -Destination $notices
    }
}

function Invoke-DotnetBuildStep {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "构建步骤失败，退出代码 $LASTEXITCODE" }
}

Push-Location $repoRoot
try {
    $iscc = @(
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (!$iscc) { throw '未找到安装程序编译器，请先安装 Inno Setup 6。' }

    $version = ([xml](Get-Content -LiteralPath Directory.Build.props -Raw -Encoding utf8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '请检查项目版本号。' }
    $digest = Get-BuildInputHash
    $revision = if (Get-Command git -ErrorAction SilentlyContinue) { git rev-parse --verify HEAD 2>$null }
    $buildId = if ($revision) { "$revision.$($digest.Substring(0,16))" } else { $digest.Substring(0,16) }
    $productVersion = "$version+$buildId"
    $publishRoot = Join-Path $stage 'publish'
    $app = Join-Path $publishRoot 'win-x64'
    $service = Join-Path $publishRoot 'service-win-x64'
    $setupDir = Join-Path $stage 'installer'
    $setupName = "SnapFind-Setup-$version-x64.exe"
    $setup = Join-Path $setupDir $setupName
    $output = Join-Path $stage 'build'
    foreach ($dir in @($artifacts, "$artifacts\publish", "$artifacts\installer", "$artifacts\archive")) {
        if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "为防止写入其他目录，停止处理重定向路径 $dir"
        }
    }
    New-Item -ItemType Directory -Path $setupDir -Force | Out-Null
    $lock = [IO.FileStream]::new((Join-Path $artifacts '.release.lock'), [IO.FileMode]::OpenOrCreate,
        [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)

    Write-Host "开始构建和测试 $productVersion"
    $common = @('-c','Release','--artifacts-path',$output,"-p:InformationalVersion=$productVersion",'-p:IncludeSourceRevisionInInformationalVersion=false')
    Invoke-DotnetBuildStep build SnapFind.sln @common
    # Run test projects sequentially so the latency benchmark does not compete with other test hosts.
    $testProjects = Get-ChildItem -Path 'tests\*\*.Tests.csproj' -File
    if (!$testProjects) { throw '未找到测试项目。' }
    foreach ($project in $testProjects) {
        $report = "$($project.BaseName).trx"
        Invoke-DotnetBuildStep test $project.FullName @common --no-build --logger "trx;LogFileName=$report" --results-directory "$stage\TestResults" '--' 'xUnit.ParallelizeTestCollections=false'
        $result = [xml](Get-Content -LiteralPath "$stage\TestResults\$report" -Raw -Encoding utf8)
        if ([int]$result.TestRun.ResultSummary.Counters.passed -lt 1) { throw "未运行测试 $($project.BaseName)" }
    }

    Write-Host '正在发布主程序和索引服务'
    $runtime = @('-r','win-x64','--self-contained','true','-p:PublishReadyToRun=true','-p:DebugType=none','-p:DebugSymbols=false')
    Invoke-DotnetBuildStep publish src\SnapFind.App\SnapFind.App.csproj @common @runtime -o $app
    Invoke-DotnetBuildStep publish src\SnapFind.Service\SnapFind.Service.csproj @common @runtime -o $service
    Copy-PublishNotices -Directory $service -Project 'SnapFind.Service'
    Copy-PublishNotices -Directory $app -Project 'SnapFind.App'
    foreach ($file in (Get-ChildItem -LiteralPath $service -File -Recurse)) {
        $dest = Join-Path $app ([IO.Path]::GetRelativePath($service,$file.FullName))
        if (!(Test-Path -LiteralPath $dest)) {
            [IO.Directory]::CreateDirectory((Split-Path -Parent $dest)) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $dest
        }
    }
    Get-ChildItem -LiteralPath $app -File -Filter '*.pdb' -Recurse | Remove-Item -Force
    $payload = [ordered]@{}
    foreach ($name in 'SnapFind.App.exe','SnapFind.Service.exe','SnapFind.App.dll','SnapFind.Platform.Win32.dll','SnapFind.Service.dll','SnapFind.Core.dll','SnapFind.Engine.dll','SnapFind.Protocol.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $app $name) -PathType Leaf)) { throw "发布文件缺失 $name" }
    }
    foreach ($file in (Get-ChildItem -LiteralPath $app -File -Filter 'SnapFind.*' | Where-Object { $_.Extension -in '.dll','.exe' })) {
        if ($file.VersionInfo.ProductVersion -ne $productVersion) { throw "发布文件版本不一致 $($file.Name)" }
        $payload[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }

    Write-Host '正在生成中文安装包'
    & $iscc '/Q' "/DMyAppVersion=$version" "/DMyPublishDir=$app" "/O$setupDir" "$repoRoot\installer\SnapFind.iss"
    if ($LASTEXITCODE -ne 0) { throw "安装包编译失败，退出代码 $LASTEXITCODE" }
    # Inno Setup pads version resources with trailing spaces.
    if ((Get-Item -LiteralPath $setup).VersionInfo.ProductVersion.Trim() -ne $version) { throw '安装包版本与项目不一致。' }
    if ((Get-BuildInputHash) -ne $digest) { throw '构建期间源码发生变更，请重新运行打包脚本。' }
    $manifest = [ordered]@{
        version = $version
        revision = $revision
        sourceSha256 = $digest
        productVersion = $productVersion
        payloadSha256 = $payload
        installer = $setupName
        installerSha256 = (Get-FileHash -LiteralPath $setup).Hash
    }
    $manifest | ConvertTo-Json | Set-Content -LiteralPath "$setup.json" -Encoding utf8

    # Keep existing files available until the compiler and all checks have succeeded.
    $backup = Join-Path "$artifacts\archive" ("build-" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    $target = Join-Path $artifacts 'installer'
    New-Item -ItemType Directory -Path $target,$backup -Force | Out-Null
    $replaced = @()
    $promoted = @()
    $newFiles = @('publish\win-x64','publish\service-win-x64','TestResults',"installer\$setupName.json","installer\$setupName")
    $oldFiles = Get-ChildItem -LiteralPath $target -File | Where-Object {
        $_.Name -match '^SnapFind-Setup-\d+\.\d+\.\d+-x64\.exe(\.json)?$' -and "installer\$($_.Name)" -notin $newFiles
    } | ForEach-Object { "installer\$($_.Name)" }
    try {
        foreach ($name in ($newFiles + @($oldFiles))) {
            if (!$name) { continue }
            $dest = Join-Path $artifacts $name
            $old = Join-Path $backup $name
            $source = Join-Path $stage $name
            if ((Test-Path -LiteralPath $dest) -and (Get-Item -LiteralPath $dest -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                throw "目标路径被重定向 $dest"
            }
            [IO.Directory]::CreateDirectory((Split-Path -Parent $dest)) | Out-Null
            if (Test-Path -LiteralPath $dest) {
                [IO.Directory]::CreateDirectory((Split-Path -Parent $old)) | Out-Null
                Move-Item -LiteralPath $dest -Destination $old
                $replaced += $name
            }
            if ($name -in $newFiles) {
                Move-Item -LiteralPath $source -Destination $dest
                $promoted += $name
            }
        }
    }
    catch {
        foreach ($name in $promoted) { Move-Item -LiteralPath (Join-Path $artifacts $name) -Destination (Join-Path $stage $name) }
        foreach ($name in $replaced) { Move-Item -LiteralPath (Join-Path $backup $name) -Destination (Join-Path $artifacts $name) }
        throw
    }
    Write-Host "已生成 $target\$setupName"
    Write-Host "安装包校验值 $($manifest.installerSha256)"
}
finally {
    if ($lock) { $lock.Dispose() }
    if ((Test-Path -LiteralPath $stage) -and (Resolve-Path -LiteralPath $stage).Path -eq $stage -and
        (Split-Path -Parent $stage) -eq $artifacts -and (Split-Path -Leaf $stage) -match '^staging-[0-9a-f]{32}$' -and
        !((Get-Item -LiteralPath $stage -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
    Pop-Location
}
