<#
.SYNOPSIS
Checks JS syntax, publishes LuminaControl (self-contained), and builds LuminaMobile debug APK
with automatic web asset sync.
#>
[CmdletBinding()]
param(
    [switch]$SkipMobile,
    [switch]$StopRunning
)

$ErrorActionPreference = 'Stop'

$pcRoot = Split-Path -Parent $PSScriptRoot
$mobileRoot = Join-Path (Split-Path -Parent $pcRoot) 'LuminaMobile'
$dotnetExe = 'C:\Users\Neuron\dotnet\dotnet.exe'
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = 'dotnet'
}

Write-Host '=== 1/3: Checking web JS syntax ===' -ForegroundColor Cyan
$jsFiles = Get-ChildItem -Path (Join-Path $pcRoot 'web') -Recurse -Filter '*.js' | Select-Object -ExpandProperty FullName
foreach ($file in $jsFiles) {
    & node --check $file
    if ($LASTEXITCODE -ne 0) {
        throw "node --check failed for $file"
    }
}
Write-Host "Checked $($jsFiles.Count) JS files." -ForegroundColor Green

Write-Host '=== 2/3: Publishing LuminaControl (win-x64 self-contained) ===' -ForegroundColor Cyan
$runningProcs = Get-Process -Name 'LuminaControl' -ErrorAction SilentlyContinue
if ($runningProcs -and $StopRunning) {
    Write-Host "Stopping running LuminaControl ($($runningProcs.Id -join ', '))..." -ForegroundColor Yellow
    $runningProcs | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    $runningProcs = $null
}

$tempPublishDir = $null
Push-Location $pcRoot
try {
    if ($runningProcs) {
        $tempPublishDir = Join-Path ([System.IO.Path]::GetTempPath()) "LuminaControl-publish-check-$PID"
        Write-Host "LuminaControl.exe is running (PID $($runningProcs.Id -join ', ')). Publishing check build to temp folder (pass -StopRunning to overwrite live exe)." -ForegroundColor Yellow
        & $dotnetExe publish 'LuminaControl.csproj' -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o $tempPublishDir
    } else {
        & $dotnetExe publish 'LuminaControl.csproj' -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
    }
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
} finally {
    Pop-Location
    if ($tempPublishDir -and (Test-Path $tempPublishDir)) {
        Remove-Item -Path $tempPublishDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $SkipMobile) {
    Write-Host '=== 3/3: Building LuminaMobile debug APK (includes syncWebAssets) ===' -ForegroundColor Cyan
    if (-not (Test-Path $mobileRoot)) {
        throw "LuminaMobile folder not found at $mobileRoot"
    }
    Push-Location $mobileRoot
    try {
        & .\gradlew.bat assembleDebug --console=plain
        if ($LASTEXITCODE -ne 0) {
            throw "gradlew assembleDebug failed with exit code $LASTEXITCODE"
        }
    } finally {
        Pop-Location
    }
}

Write-Host 'All checks and builds succeeded!' -ForegroundColor Green
