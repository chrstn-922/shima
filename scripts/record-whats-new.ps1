<#
.SYNOPSIS
Records deterministic 960x540 MP4, GIF, and PNG promotional assets from Shima's 6 live What's New WPF demo scenes.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File .\scripts\record-whats-new.ps1 -Format all -Fps 30
#>
[CmdletBinding()]
param(
    [ValidateSet('mp4', 'gif', 'png', 'all')]
    [string]$Format = 'all',

    [ValidateRange(10, 60)]
    [int]$Fps = 30
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$outputDir = Join-Path $repoRoot 'artifacts\whats-new'

if (-not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}

$ffmpegCmd = Get-Command ffmpeg -ErrorAction SilentlyContinue
if (($Format -ne 'png') -and (-not $ffmpegCmd)) {
    Write-Warning "ffmpeg not found on PATH; PNG hero keyframes will still be generated. Install ffmpeg via: winget install Gyan.FFmpeg"
}

Write-Host "Building Shima.UI.Tests (Release)..." -ForegroundColor Cyan
dotnet build (Join-Path $repoRoot 'tests\Shima.UI.Tests\Shima.UI.Tests.csproj') -c Release

$prevOptIn = $env:SHIMA_RECORD_WHATSNEW
$prevFormat = $env:SHIMA_WHATSNEW_FORMAT
$prevFps = $env:SHIMA_WHATSNEW_FPS
$prevOut = $env:SHIMA_WHATSNEW_OUTPUT_DIR

try {
    $env:SHIMA_RECORD_WHATSNEW = '1'
    $env:SHIMA_WHATSNEW_FORMAT = $Format
    $env:SHIMA_WHATSNEW_FPS = "$Fps"
    $env:SHIMA_WHATSNEW_OUTPUT_DIR = $outputDir

    Write-Host "Capturing What's New scenes (Format=$Format, Fps=$Fps) -> $outputDir" -ForegroundColor Cyan
    dotnet test (Join-Path $repoRoot 'tests\Shima.UI.Tests\Shima.UI.Tests.csproj') `
        -c Release `
        --no-build `
        --filter "Category=WhatsNewRecord" `
        --logger "console;verbosity=normal"
}
finally {
    $env:SHIMA_RECORD_WHATSNEW = $prevOptIn
    $env:SHIMA_WHATSNEW_FORMAT = $prevFormat
    $env:SHIMA_WHATSNEW_FPS = $prevFps
    $env:SHIMA_WHATSNEW_OUTPUT_DIR = $prevOut
}

Write-Host "Completed! Generated assets in ${outputDir}:" -ForegroundColor Green
Get-ChildItem -Path $outputDir | Select-Object Name, Length | Format-Table -AutoSize
