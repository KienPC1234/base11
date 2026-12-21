<#
.SYNOPSIS
    base11 first-logon provisioning script (fault-tolerant, safe-skip, modern console UI).
.DESCRIPTION
    Applies desktop wallpaper, adaptive power plan, telemetry task disables,
    Microsoft Edge browser removal (preserving WebView2), connectivity check,
    winget bootstrap, and silent package installation.
    Every step is isolated with try/catch so no single failure aborts the run.
#>
[CmdletBinding()]
param(
    [string]$BaseDir = $PSScriptRoot,
    [string]$PackagesFile = (Join-Path $PSScriptRoot "packages.json"),
    [string]$ReleaseFile = (Join-Path $PSScriptRoot "release.json"),
    [string]$LogFile = (Join-Path $PSScriptRoot "install.log"),
    [int]$NetworkWaitSeconds = 60,
    [int]$NetworkPollIntervalSeconds = 5,
    [string]$WingetDownloadUrl = "https://aka.ms/getwinget",
    [int]$AutoCloseSeconds = 12,
    [switch]$SkipPause
)

# Deliberately use Continue at script scope so non-terminating errors do not crash the window.
$ErrorActionPreference = "Continue"
$ProgressPreference = "SilentlyContinue"

try {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $host.UI.RawUI.WindowTitle = "base11 // Post-Install Provisioning"
} catch {
    # Ignore if running in a non-interactive host
}

if ([string]::IsNullOrWhiteSpace($BaseDir)) {
    $BaseDir = "C:\Base11"
}
if ([string]::IsNullOrWhiteSpace($PackagesFile)) {
    $PackagesFile = Join-Path $BaseDir "packages.json"
}
if ([string]::IsNullOrWhiteSpace($ReleaseFile)) {
    $ReleaseFile = Join-Path $BaseDir "release.json"
}
if ([string]::IsNullOrWhiteSpace($LogFile)) {
    $LogFile = Join-Path $BaseDir "install.log"
}

try {
    if (-not (Test-Path -LiteralPath $BaseDir)) {
        New-Item -ItemType Directory -Path $BaseDir -Force | Out-Null
    }
} catch {
    $fallbackDir = Join-Path $env:TEMP "Base11"
    New-Item -ItemType Directory -Path $fallbackDir -Force -ErrorAction SilentlyContinue | Out-Null
    $LogFile = Join-Path $fallbackDir "install.log"
}

$script:Stats = @{
    Ok     = 0
    Skip   = 0
    Warn   = 0
    Failed = 0
}
$script:FailedItems = [System.Collections.Generic.List[string]]::new()
$transcriptStarted = $false

function Write-Log {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet("INFO", "OK", "SKIP", "WARN", "ERROR")][string]$Level = "INFO"
    )

    $ts = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $logLine = "[$ts] [$Level] $Message"
    try {
        Add-Content -LiteralPath $LogFile -Value $logLine -Encoding UTF8 -ErrorAction SilentlyContinue
    } catch {
        # Never crash on log write
    }

    $color = switch ($Level) {
        "OK"    { "Green" }
        "SKIP"  { "DarkGray" }
        "WARN"  { "Yellow" }
        "ERROR" { "Red" }
        default { "Gray" }
    }
    $badge = switch ($Level) {
        "OK"    { "[OK]    " }
        "SKIP"  { "[SKIP]  " }
        "WARN"  { "[WARN]  " }
        "ERROR" { "[FAILED]" }
        default { "        " }
    }

    switch ($Level) {
        "OK"    { $script:Stats.Ok++ }
        "SKIP"  { $script:Stats.Skip++ }
        "WARN"  { $script:Stats.Warn++ }
        "ERROR" { $script:Stats.Failed++ }
    }

    Write-Host "  $badge $Message" -ForegroundColor $color
}

function Write-Header {
    param(
        [string]$Model = "Base11 26H2",
        [string]$ProfileName = "default",
        [string]$Version = "0.6.0"
    )

    try { Clear-Host } catch {}
    Write-Host ""
    Write-Host "  ╔══════════════════════════════════════════════════════════════╗" -ForegroundColor Cyan
    Write-Host "  ║  BASE11  //  Post-Install Provisioning                       ║" -ForegroundColor Cyan
    Write-Host ("  ║  {0,-42}  base11 v{1,-7} ║" -f $Model, $Version) -ForegroundColor DarkCyan
    Write-Host "  ╚══════════════════════════════════════════════════════════════╝" -ForegroundColor Cyan
    Write-Host ("   Profile: {0}   |   Log: {1}" -f $ProfileName, $LogFile) -ForegroundColor DarkGray
    Write-Host ""
}

function Invoke-SafeStep {
    param(
        [Parameter(Mandatory = $true)][int]$Step,
        [Parameter(Mandatory = $true)][int]$Total,
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )

    Write-Host ""
    Write-Host ("  ┌─ [{0}/{1}] {2}" -f $Step, $Total, $Title) -ForegroundColor White
    try {
        & $Action
    } catch {
        Write-Log -Message "Step '$Title' encountered an error and was skipped: $($_.Exception.Message)" -Level "WARN"
    }
    Write-Host "  └──────────────────────────────────────────────────────────────" -ForegroundColor DarkGray
}

function Set-DesktopWallpaperNow {
    $candidates = @(
        "C:\Windows\Web\Wallpaper\Base11\wallpaper.png",
        "C:\Windows\Web\Wallpaper\Base11\wallpaper.jpg"
    )
    $wpPath = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($wpPath)) {
        Write-Log -Message "Custom wallpaper not found under C:\Windows\Web\Wallpaper\Base11\" -Level "SKIP"
        return
    }

    if (-not ("Base11Native.Wallpaper" -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace Base11Native {
    public static class Wallpaper {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);
    }
}
"@ -ErrorAction Stop
    }

    $res = [Base11Native.Wallpaper]::SystemParametersInfo(20, 0, $wpPath, 3)
    if ($res -ne 0) {
        Write-Log -Message "Wallpaper applied immediately: $wpPath" -Level "OK"
    } else {
        Write-Log -Message "SystemParametersInfo returned 0 for $wpPath" -Level "WARN"
    }
}

function Set-AdaptivePowerPlan {
    $batteries = @(Get-CimInstance -ClassName Win32_Battery -ErrorAction SilentlyContinue)
    if ($batteries.Count -gt 0) {
        & powercfg.exe /setactive 381b4222-f694-41f0-9685-ff5bb260df2e 2>&1 | Out-Null
        Write-Log -Message "Laptop battery detected: keeping Balanced power plan." -Level "OK"
    } else {
        & powercfg.exe /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c 2>&1 | Out-Null
        Write-Log -Message "Desktop/VM detected: activated High Performance power plan." -Level "OK"
    }
}

function Disable-TelemetryTasks {
    param([string[]]$TaskPaths)

    if ($null -eq $TaskPaths -or $TaskPaths.Count -eq 0) {
        Write-Log -Message "No scheduled tasks configured." -Level "SKIP"
        return
    }

    $disabled = 0
    $skipped = 0
    foreach ($fullPath in $TaskPaths) {
        if ([string]::IsNullOrWhiteSpace($fullPath)) { continue }
        $splitIdx = $fullPath.LastIndexOf("\")
        if ($splitIdx -lt 0) {
            $skipped++
            continue
        }
        $taskPath = $fullPath.Substring(0, $splitIdx + 1)
        $taskName = $fullPath.Substring($splitIdx + 1)
        try {
            $task = Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue
            if ($null -eq $task) {
                $skipped++
                continue
            }
            Disable-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction Stop | Out-Null
            $disabled++
        } catch {
            Write-Log -Message "Could not disable task '$taskName': $($_.Exception.Message)" -Level "WARN"
        }
    }
    Write-Log -Message "Telemetry scheduled tasks: disabled=$disabled, skipped=$skipped" -Level "OK"
}

function Remove-EdgeBrowserSafe {
    # Uninstalls ONLY Microsoft Edge Browser. Edge WebView2 Runtime is strictly preserved.
    $edgeRoot = Join-Path ${env:ProgramFiles(x86)} "Microsoft\Edge\Application"
    if (-not (Test-Path -LiteralPath $edgeRoot -PathType Container)) {
        Write-Log -Message "Microsoft Edge browser not installed (WebView2 preserved)." -Level "SKIP"
        return
    }

    $setupExes = @(Get-ChildItem -LiteralPath $edgeRoot -Filter "setup.exe" -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like "*\Installer\setup.exe" } |
        Sort-Object LastWriteTime -Descending)

    if ($setupExes.Count -eq 0) {
        Write-Log -Message "Edge Installer setup.exe not found; skipping." -Level "SKIP"
        return
    }

    $setupExe = $setupExes[0].FullName
    $proc = Start-Process -FilePath $setupExe -ArgumentList "--uninstall --system-level --verbose-logging --force-uninstall" -Wait -PassThru -ErrorAction Stop
    Write-Log -Message "Edge browser uninstall finished (exit code $($proc.ExitCode)). WebView2 preserved." -Level "OK"

    foreach ($lnk in @(
            (Join-Path $env:PUBLIC "Desktop\Microsoft Edge.lnk"),
            (Join-Path $env:USERPROFILE "Desktop\Microsoft Edge.lnk")
        )) {
        if (Test-Path -LiteralPath $lnk) {
            Remove-Item -LiteralPath $lnk -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-InternetFast {
    foreach ($endpoint in @("winget.azureedge.net", "aka.ms", "www.microsoft.com")) {
        try {
            $tcp = [System.Net.Sockets.TcpClient]::new()
            $async = $tcp.BeginConnect($endpoint, 443, $null, $null)
            $connected = $async.AsyncWaitHandle.WaitOne(2000, $false) -and $tcp.Connected
            $tcp.Close()
            if ($connected) { return $true }
        } catch {
            continue
        }
    }
    return $false
}

function Wait-ForInternetSafe {
    param(
        [int]$TimeoutSeconds = 60,
        [int]$PollSeconds = 5
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $attempt = 0
    while ((Get-Date) -lt $deadline) {
        $attempt++
        if (Test-InternetFast) {
            Write-Log -Message "Internet connectivity confirmed (attempt $attempt)." -Level "OK"
            return $true
        }
        $remaining = [int][math]::Max(0, ($deadline - (Get-Date)).TotalSeconds)
        if ($remaining -le 0) { break }
        $sleepFor = [math]::Min($PollSeconds, $remaining)
        Write-Host ("         Waiting for network... ({0}s left)" -f $remaining) -ForegroundColor DarkGray
        Start-Sleep -Seconds $sleepFor
    }

    Write-Log -Message "No internet after ${TimeoutSeconds}s. Skipping winget installs safely." -Level "SKIP"
    return $false
}

function Resolve-WingetExe {
    $cmd = Get-Command "winget.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd) { return $cmd.Source }

    $localApp = Join-Path $env:LOCALAPPDATA "Microsoft\WindowsApps\winget.exe"
    if (Test-Path -LiteralPath $localApp -PathType Leaf) { return $localApp }

    $found = Get-ChildItem -Path "$env:ProgramFiles\WindowsApps" -Filter "winget.exe" -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    return $found
}

function Ensure-WingetSafe {
    param([string]$DownloadUrl)

    $exe = Resolve-WingetExe
    if (-not [string]::IsNullOrWhiteSpace($exe)) {
        return $exe
    }

    Write-Log -Message "Registering Microsoft.DesktopAppInstaller..." -Level "INFO"
    try {
        Add-AppxPackage -RegisterByFamilyName -MainPackage "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe" -ErrorAction Stop
    } catch {
        Write-Log -Message "RegisterByFamilyName skipped: $($_.Exception.Message)" -Level "WARN"
    }

    $exe = Resolve-WingetExe
    if (-not [string]::IsNullOrWhiteSpace($exe)) {
        return $exe
    }

    $tempBundle = Join-Path $BaseDir "Microsoft.DesktopAppInstaller.msixbundle"
    try {
        Write-Log -Message "Downloading winget bundle from $DownloadUrl..." -Level "INFO"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $tempBundle -UseBasicParsing -ErrorAction Stop
        Add-AppxPackage -Path $tempBundle -ErrorAction Stop
    } catch {
        Write-Log -Message "Could not download/install App Installer: $($_.Exception.Message)" -Level "WARN"
    } finally {
        if (Test-Path -LiteralPath $tempBundle) {
            Remove-Item -LiteralPath $tempBundle -Force -ErrorAction SilentlyContinue
        }
    }

    return (Resolve-WingetExe)
}

function Install-PackagesSafe {
    param(
        [string]$WingetExe,
        [string[]]$Packages
    )

    $idx = 0
    $total = $Packages.Count
    foreach ($pkgId in $Packages) {
        if ([string]::IsNullOrWhiteSpace($pkgId)) { continue }
        $idx++
        $pct = [int][math]::Floor(($idx / [double]$total) * 100)
        $barWidth = 22
        $filled = [int][math]::Floor(($pct / 100.0) * $barWidth)
        $bar = ("█" * $filled) + ("░" * ($barWidth - $filled))
        Write-Host ("         [{0}] {1,3}%  ({2}/{3}) {4}" -f $bar, $pct, $idx, $total, $pkgId) -ForegroundColor Cyan

        $ok = $false
        for ($attempt = 1; $attempt -le 2; $attempt++) {
            try {
                $out = & $WingetExe install --id $pkgId --exact --silent --accept-package-agreements --accept-source-agreements 2>&1
                $exitCode = $LASTEXITCODE
                $out | ForEach-Object {
                    Add-Content -LiteralPath $LogFile -Value "    $_" -Encoding UTF8 -ErrorAction SilentlyContinue
                }
                if ($exitCode -eq 0 -or $exitCode -eq -1978335189) {
                    # -1978335189 = already installed / no applicable update
                    $ok = $true
                    break
                }
                if ($attempt -eq 1) {
                    Start-Sleep -Seconds 3
                }
            } catch {
                if ($attempt -eq 1) { Start-Sleep -Seconds 3 }
            }
        }

        if ($ok) {
            Write-Log -Message "$pkgId" -Level "OK"
        } else {
            Write-Log -Message "$pkgId (will retry manually via winget install --id $pkgId)" -Level "ERROR"
            $script:FailedItems.Add($pkgId)
        }
    }
}

function Show-SummaryAndWait {
    param([switch]$NoPause)

    Write-Host ""
    Write-Host "  ╔══════════════════════════════════════════════════════════════╗" -ForegroundColor Cyan
    Write-Host "  ║  PROVISIONING SUMMARY                                        ║" -ForegroundColor Cyan
    Write-Host "  ╠══════════════════════════════════════════════════════════════╣" -ForegroundColor Cyan
    Write-Host ("  ║  OK: {0,-4}   SKIP: {1,-4}   WARN: {2,-4}   FAILED: {3,-4}             ║" -f $script:Stats.Ok, $script:Stats.Skip, $script:Stats.Warn, $script:Stats.Failed) -ForegroundColor White
    Write-Host "  ╚══════════════════════════════════════════════════════════════╝" -ForegroundColor Cyan

    if ($script:FailedItems.Count -gt 0) {
        Write-Host ""
        Write-Host ("  Failed packages: " + ($script:FailedItems -join ", ")) -ForegroundColor Red
        Write-Host "  Inspect log: $LogFile" -ForegroundColor Yellow
    }

    if ($NoPause) {
        return
    }

    Write-Host ""
    if ($script:Stats.Failed -gt 0 -or $script:Stats.Warn -gt 0) {
        Write-Host "  Warnings/errors detected. Window will stay open for review." -ForegroundColor Yellow
        [void](Read-Host "  Press Enter to close")
    } else {
        Write-Host ("  Closing automatically in {0}s (press any key to close now)..." -f $AutoCloseSeconds) -ForegroundColor DarkGray
        for ($s = $AutoCloseSeconds; $s -gt 0; $s--) {
            try {
                if ([Console]::KeyAvailable) {
                    [void][Console]::ReadKey($true)
                    break
                }
            } catch {
                break
            }
            Start-Sleep -Seconds 1
        }
    }
}

# =====================================================================
# MAIN EXECUTION (Global fail-safe wrapper - never flashes shut silently)
# =====================================================================
try {
    try {
        Start-Transcript -Path (Join-Path $BaseDir "transcript.log") -Force | Out-Null
        $transcriptStarted = $true
    } catch {
        # Transcript is optional
    }

    $modelName = "Base11 26H2"
    $profileName = "default"
    $b11Version = "0.6.0"
    if (Test-Path -LiteralPath $ReleaseFile -PathType Leaf) {
        try {
            $rel = Get-Content -LiteralPath $ReleaseFile -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($rel.name) { $modelName = [string]$rel.name }
            if ($rel.profile) { $profileName = [string]$rel.profile }
            if ($rel.base11_version) { $b11Version = [string]$rel.base11_version }
        } catch {
            # Ignore metadata parse errors
        }
    }

    Write-Header -Model $modelName -ProfileName $profileName -Version $b11Version
    Write-Log -Message "Starting base11 post-install provisioning (v$b11Version, profile=$profileName)." -Level "INFO"

    $packages = @()
    $disableTasks = @()
    if (Test-Path -LiteralPath $PackagesFile -PathType Leaf) {
        try {
            $manifest = Get-Content -LiteralPath $PackagesFile -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($manifest -is [System.Array]) {
                $packages = @($manifest)
            } else {
                if ($null -ne $manifest.PSObject.Properties["winget_packages"]) {
                    $packages = @($manifest.winget_packages)
                }
                if ($null -ne $manifest.PSObject.Properties["disable_scheduled_tasks"]) {
                    $disableTasks = @($manifest.disable_scheduled_tasks)
                }
            }
        } catch {
            Write-Log -Message "Failed to parse packages.json: $($_.Exception.Message)" -Level "WARN"
        }
    } else {
        Write-Log -Message "Manifest not found: $PackagesFile (continuing system tweaks only)." -Level "WARN"
    }

    $totalSteps = 6

    Invoke-SafeStep -Step 1 -Total $totalSteps -Title "Apply Desktop Wallpaper" -Action {
        Set-DesktopWallpaperNow
    }

    Invoke-SafeStep -Step 2 -Total $totalSteps -Title "Configure Adaptive Power Plan" -Action {
        Set-AdaptivePowerPlan
    }

    Invoke-SafeStep -Step 3 -Total $totalSteps -Title "Disable Telemetry Scheduled Tasks" -Action {
        Disable-TelemetryTasks -TaskPaths $disableTasks
    }

    Invoke-SafeStep -Step 4 -Total $totalSteps -Title "Remove Microsoft Edge Browser (keep WebView2)" -Action {
        Remove-EdgeBrowserSafe
    }

    $hasNet = $false
    Invoke-SafeStep -Step 5 -Total $totalSteps -Title "Check Internet Connectivity" -Action {
        $script:hasNet = Wait-ForInternetSafe -TimeoutSeconds $NetworkWaitSeconds -PollSeconds $NetworkPollIntervalSeconds
    }

    Invoke-SafeStep -Step 6 -Total $totalSteps -Title "Install Configured Winget Packages ($($packages.Count))" -Action {
        if ($packages.Count -eq 0) {
            Write-Log -Message "No winget packages configured." -Level "SKIP"
            return
        }
        if (-not $script:hasNet) {
            Write-Log -Message "Offline mode: re-run C:\Base11\post-install.ps1 once connected." -Level "SKIP"
            return
        }
        $wingetExe = Ensure-WingetSafe -DownloadUrl $WingetDownloadUrl
        if ([string]::IsNullOrWhiteSpace($wingetExe)) {
            Write-Log -Message "winget.exe unavailable. Update App Installer from Store and re-run C:\Base11\post-install.ps1." -Level "WARN"
            return
        }
        Write-Log -Message "Using winget: $wingetExe" -Level "INFO"
        Install-PackagesSafe -WingetExe $wingetExe -Packages $packages
    }
} catch {
    Write-Log -Message "Unexpected fatal error: $($_.Exception.Message)" -Level "ERROR"
} finally {
    if ($transcriptStarted) {
        try { Stop-Transcript | Out-Null } catch {}
    }
    Show-SummaryAndWait -NoPause:$SkipPause
}

exit 0
