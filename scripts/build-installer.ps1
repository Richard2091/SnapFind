$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    Write-Host '==> 1. Stopping running SnapFind processes if any...'
    Stop-Process -Name SnapFind.App -Force -ErrorAction SilentlyContinue
    Stop-Process -Name SnapFind.Service -Force -ErrorAction SilentlyContinue

    Write-Host '==> 2. Running Release build & full test suite...'
    dotnet build SnapFind.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE" }

    dotnet test SnapFind.sln -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Release test suite failed with exit code $LASTEXITCODE" }

    $publishAppDir = Join-Path $repoRoot 'artifacts\publish\win-x64'
    $publishSvcDir = Join-Path $repoRoot 'artifacts\publish\service-win-x64'
    $installerDir = Join-Path $repoRoot 'artifacts\installer'

    if (Test-Path $publishAppDir) { Remove-Item $publishAppDir -Recurse -Force }
    if (Test-Path $publishSvcDir) { Remove-Item $publishSvcDir -Recurse -Force }
    New-Item -ItemType Directory -Path $installerDir -Force | Out-Null

    Write-Host '==> 3. Publishing SnapFind.App (win-x64 self-contained ReadyToRun)...'
    dotnet publish src\SnapFind.App\SnapFind.App.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishReadyToRun=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $publishAppDir
    if ($LASTEXITCODE -ne 0) { throw "SnapFind.App publish failed with exit code $LASTEXITCODE" }

    Write-Host '==> 4. Publishing SnapFind.Service (win-x64 self-contained ReadyToRun)...'
    dotnet publish src\SnapFind.Service\SnapFind.Service.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishReadyToRun=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $publishSvcDir
    if ($LASTEXITCODE -ne 0) { throw "SnapFind.Service publish failed with exit code $LASTEXITCODE" }

    Write-Host '==> 5. Merging SnapFind.Service artifacts into shared publish folder...'
    Get-ChildItem -Path $publishSvcDir -File | ForEach-Object {
        $dest = Join-Path $publishAppDir $_.Name
        if (-not (Test-Path $dest)) {
            Copy-Item -Path $_.FullName -Destination $dest -Force
        }
    }

    # Remove debug symbols if any leaked from dependencies
    Get-ChildItem -Path $publishAppDir -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

    Write-Host '==> 6. Locating Inno Setup 6 compiler (ISCC.exe)...'
    $isccCandidates = @(
        (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    ) | Where-Object { $_ -and (Test-Path $_) }

    $isccPath = $isccCandidates | Select-Object -First 1
    if (-not $isccPath) {
        throw 'ISCC.exe (Inno Setup 6) not found. Please install Inno Setup 6 first.'
    }

    Write-Host "    Using ISCC: $isccPath"
    $issPath = Join-Path $repoRoot 'installer\SnapFind.iss'
    & $isccPath $issPath
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

    $setupExe = Join-Path $installerDir 'SnapFind-Setup-0.9.0-x64.exe'
    if (-not (Test-Path $setupExe)) {
        throw "Expected installer was not produced: $setupExe"
    }

    $sizeMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 2)
    Write-Host "==> SUCCESS: Installer created at $setupExe ($sizeMb MB)"
}
finally {
    Pop-Location
}
