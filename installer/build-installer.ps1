$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) not found. Install it via: winget install JRSoftware.InnoSetup"
}

$stageDir = Join-Path $repoRoot "obj\installer-stage"
$publishDir = Join-Path $repoRoot "publish"
$oldPortable = Join-Path $publishDir "ShotSense"

# Remove any legacy portable artifacts completely
if (Test-Path $oldPortable) { Remove-Item $oldPortable -Recurse -Force }
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

Write-Host "==> Staging ReadyToRun app payload for installer..." -ForegroundColor Cyan
& $dotnet publish (Join-Path $repoRoot "src\ShotSense.App\ShotSense.App.csproj") `
    -c Release -r win-x64 --self-contained true --no-restore `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishReadyToRun=true `
    -p:Platform=x64 `
    -p:UseSharedCompilation=false -m:1 -nr:false `
    -o $stageDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Write-Host "==> Compiling Inno Setup installer (publish\ShotSense-Setup-1.4.1.exe)..." -ForegroundColor Cyan
& $iscc (Join-Path $PSScriptRoot "ShotSense.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

# Clean staging folder so no portable binary remains anywhere in the project
Remove-Item $stageDir -Recurse -Force

$installerPath = Join-Path $publishDir "ShotSense-Setup-1.4.1.exe"
$hash = (Get-FileHash $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$installerPath.sha256" -Value "$hash  ShotSense-Setup-1.4.1.exe" -NoNewline

Write-Host "==> Installer ready: $installerPath" -ForegroundColor Green
Write-Host "==> SHA256: $hash" -ForegroundColor Green
