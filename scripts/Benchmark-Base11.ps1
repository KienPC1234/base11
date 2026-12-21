<#
.SYNOPSIS
    Read-only benchmark and verification reporter for Windows 11 and base11 VMs.
.DESCRIPTION
    Collects OS metadata, OEM branding, Dark Mode state, RAM/Process/Thread/Service
    counts, C: disk usage, core feature states, and C:\Base11\install.log summary.
    Writes a Markdown report to Desktop\base11_benchmark_<timestamp>.md.
#>
[CmdletBinding()]
param(
    [switch]$SkipWaitPrompt
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Continue"

if (-not $SkipWaitPrompt) {
    Write-Output "Ensure Windows has been idle for 2-3 minutes after logon for fair comparison."
    [void](Read-Host "Press Enter when ready to collect benchmark metrics")
}

$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$desktopDir = [Environment]::GetFolderPath("Desktop")
if ([string]::IsNullOrWhiteSpace($desktopDir)) {
    $desktopDir = Join-Path $env:USERPROFILE "Desktop"
}
$reportPath = Join-Path $desktopDir "base11_benchmark_$timestamp.md"

# OS & Hardware
$os = Get-CimInstance -ClassName Win32_OperatingSystem
$totalRamBytes = [double]$os.TotalVisibleMemorySize * 1KB
$freeRamBytes = [double]$os.FreePhysicalMemory * 1KB
$usedRamBytes = $totalRamBytes - $freeRamBytes
$totalRamGB = [math]::Round(($totalRamBytes / 1GB), 2)
$usedRamGB = [math]::Round(($usedRamBytes / 1GB), 2)
$ramPercent = if ($totalRamBytes -gt 0) { [math]::Round(($usedRamBytes / $totalRamBytes) * 100, 1) } else { 0 }

$processes = @(Get-Process)
$processCount = $processes.Count
$threadCount = ($processes | ForEach-Object { $_.Threads.Count } | Measure-Object -Sum).Sum
$runningServices = @(Get-Service | Where-Object { $_.Status -eq "Running" }).Count

$cDrive = Get-PSDrive -Name "C" -PSProvider FileSystem -ErrorAction SilentlyContinue
$cUsedGB = if ($null -ne $cDrive) { [math]::Round(($cDrive.Used / 1GB), 2) } else { "N/A" }

# OEM About & Dark Mode
$oemKey = Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation" -ErrorAction SilentlyContinue
$oemMfr = if ($oemKey -and $oemKey.Manufacturer) { $oemKey.Manufacturer } else { "N/A" }
$oemModel = if ($oemKey -and $oemKey.Model) { $oemKey.Model } else { "N/A" }

$themeKey = Get-ItemProperty -LiteralPath "HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize" -ErrorAction SilentlyContinue
$appsTheme = if ($themeKey -and $null -ne $themeKey.AppsUseLightTheme) { if ($themeKey.AppsUseLightTheme -eq 0) { "Dark" } else { "Light" } } else { "Unknown" }
$sysTheme = if ($themeKey -and $null -ne $themeKey.SystemUsesLightTheme) { if ($themeKey.SystemUsesLightTheme -eq 0) { "Dark" } else { "Light" } } else { "Unknown" }

# Core state checks (read-only)
function Get-RegValueOrNA {
    param([string]$Path, [string]$Name)
    $item = Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue
    if ($null -ne $item) { return [string]$item.$Name }
    return "Not set"
}

function Get-ServiceStateOrNA {
    param([string]$Name)
    $svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -ne $svc) { return "$($svc.Status) ($($svc.StartType))" }
    return "Not found"
}

function Get-FeatureStateOrNA {
    param([string]$Name)
    try {
        $feat = Get-WindowsOptionalFeature -FeatureName $Name -Online -ErrorAction Stop
        return [string]$feat.State
    } catch {
        return "Requires elevation / unavailable"
    }
}

$longPaths = Get-RegValueOrNA -Path "HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem" -Name "LongPathsEnabled"
$devMode = Get-RegValueOrNA -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -Name "AllowDevelopmentWithoutDevLicense"
$wslState = Get-FeatureStateOrNA -Name "Microsoft-Windows-Subsystem-Linux"
$vmpState = Get-FeatureStateOrNA -Name "VirtualMachinePlatform"
$defenderState = Get-ServiceStateOrNA -Name "WinDefend"
$spoolerState = Get-ServiceStateOrNA -Name "Spooler"
$diagTrackState = Get-ServiceStateOrNA -Name "DiagTrack"

# Post-install log summary
$installLog = "C:\Base11\install.log"
$logSection = "Not present (``$installLog`` not found)."
if (Test-Path -LiteralPath $installLog -PathType Leaf) {
    $okCount = @(Select-String -LiteralPath $installLog -Pattern '\[OK\]' -AllMatches).Count
    $failCount = @(Select-String -LiteralPath $installLog -Pattern '\[FAILED\]' -AllMatches).Count
    $logSection = "Found ``$installLog``: **[OK]** = $okCount, **[FAILED]** = $failCount"
}

$markdown = @"
# base11 Benchmark Report

Generated: $(Get-Date -Format "yyyy-MM-dd HH:mm:ss")

## System Identity

| Field | Value |
| --- | --- |
| OS Caption | $($os.Caption) |
| Version / Build | $($os.Version) (Build $($os.BuildNumber)) |
| OEM Manufacturer | $oemMfr |
| OEM Model | $oemModel |
| Apps Theme | $appsTheme |
| System Theme | $sysTheme |

## Resource Footprint

| Metric | Value |
| --- | --- |
| RAM Used / Total | $usedRamGB GB / $totalRamGB GB ($ramPercent%) |
| Processes Running | $processCount |
| Threads Total | $threadCount |
| Services Running | $runningServices |
| Drive C: Used | $cUsedGB GB |

## Core Feature & Service States

| Item | State |
| --- | --- |
| LongPathsEnabled | $longPaths |
| Developer Mode (`AllowDevelopmentWithoutDevLicense`) | $devMode |
| WSL (`Microsoft-Windows-Subsystem-Linux`) | $wslState |
| VirtualMachinePlatform | $vmpState |
| Windows Defender (`WinDefend`) | $defenderState |
| Print Spooler (`Spooler`) | $spoolerState |
| Telemetry (`DiagTrack`) | $diagTrackState |

## Post-Install Log Summary

$logSection
"@

Set-Content -LiteralPath $reportPath -Value $markdown -Encoding UTF8
Write-Output "Benchmark report saved to: $reportPath"
