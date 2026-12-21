[CmdletBinding()]
param(
    [string]$BaseDir = $PSScriptRoot,
    [string]$PackagesFile = (Join-Path $PSScriptRoot "packages.json"),
    [string]$LogFile = (Join-Path $PSScriptRoot "install.log"),
    [int]$NetworkWaitSeconds = 60,
    [int]$NetworkPollIntervalSeconds = 5,
    [string]$WingetDownloadUrl = "https://aka.ms/getwinget"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-InstallLog {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet("INFO", "WARN", "ERROR")][string]$Level = "INFO"
    )
    $timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $entry = "[$timestamp] [$Level] $Message"
    Write-Output $entry
    Add-Content -Path $LogFile -Value $entry -Encoding UTF8
}

function Test-InternetConnectivity {
    $endpoints = @("winget.azureedge.net", "aka.ms", "www.microsoft.com")
    foreach ($endpoint in $endpoints) {
        try {
            $result = Test-NetConnection -ComputerName $endpoint -Port 443 -WarningAction SilentlyContinue -ErrorAction Stop
            if ($result.TcpTestSucceeded) {
                return $true
            }
        } catch {
            continue
        }
    }
    return $false
}

function Wait-ForInternet {
    param(
        [int]$TimeoutSeconds = 60,
        [int]$PollSeconds = 5
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $attempt = 0

    while ((Get-Date) -lt $deadline) {
        $attempt++
        Write-InstallLog -Message "Checking internet connectivity (attempt $attempt)..."
        if (Test-InternetConnectivity) {
            Write-InstallLog -Message "Internet connectivity confirmed."
            return $true
        }
        $remaining = [int][math]::Max(0, ($deadline - (Get-Date)).TotalSeconds)
        if ($remaining -le 0) {
            break
        }
        $sleepFor = [math]::Min($PollSeconds, $remaining)
        Write-InstallLog -Message "No connectivity yet. Retrying in ${sleepFor}s (${remaining}s remaining)..." -Level "WARN"
        Start-Sleep -Seconds $sleepFor
    }

    return $false
}

function Resolve-WingetPath {
    $cmd = Get-Command "winget.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return $cmd.Source
    }

    $localAppDataWinget = Join-Path $env:LOCALAPPDATA "Microsoft\WindowsApps\winget.exe"
    if (Test-Path -LiteralPath $localAppDataWinget -PathType Leaf) {
        return $localAppDataWinget
    }

    $candidates = Get-ChildItem -Path "$env:ProgramFiles\WindowsApps" -Filter "winget.exe" -Recurse -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty FullName
    if ($candidates) {
        return $candidates | Select-Object -First 1
    }

    return $null
}

function Ensure-WingetAvailable {
    param(
        [Parameter(Mandatory = $true)][string]$DownloadUrl
    )

    $existing = Resolve-WingetPath
    if (-not [string]::IsNullOrWhiteSpace($existing)) {
        return $existing
    }

    Write-InstallLog -Message "winget.exe not found. Attempting to register Microsoft.DesktopAppInstaller..." -Level "WARN"
    try {
        Add-AppxPackage -RegisterByFamilyName -MainPackage "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe" -ErrorAction Stop
    } catch {
        Write-InstallLog -Message "RegisterByFamilyName failed: $($_.Exception.Message)" -Level "WARN"
    }

    $afterRegister = Resolve-WingetPath
    if (-not [string]::IsNullOrWhiteSpace($afterRegister)) {
        Write-InstallLog -Message "winget.exe registered successfully: $afterRegister"
        return $afterRegister
    }

    Write-InstallLog -Message "Downloading latest App Installer bundle from $DownloadUrl..." -Level "WARN"
    $tempBundle = Join-Path $BaseDir "Microsoft.DesktopAppInstaller.msixbundle"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $tempBundle -UseBasicParsing -ErrorAction Stop
        Add-AppxPackage -Path $tempBundle -ErrorAction Stop
    } catch {
        Write-InstallLog -Message "Failed to download or install App Installer bundle: $($_.Exception.Message)" -Level "ERROR"
    } finally {
        if (Test-Path -LiteralPath $tempBundle) {
            Remove-Item -LiteralPath $tempBundle -Force -ErrorAction SilentlyContinue
        }
    }

    return (Resolve-WingetPath)
}

function Install-WingetPackageWithRetry {
    param(
        [Parameter(Mandatory = $true)][string]$WingetExe,
        [Parameter(Mandatory = $true)][string]$PackageId,
        [int]$MaxAttempts = 2
    )

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        Write-InstallLog -Message "Installing '$PackageId' (attempt $attempt/$MaxAttempts)..."
        try {
            & $WingetExe install --id $PackageId --exact --silent --accept-package-agreements --accept-source-agreements 2>&1 |
                ForEach-Object { Write-InstallLog -Message "  $_" }

            if ($LASTEXITCODE -eq 0) {
                Write-InstallLog -Message "[OK] $PackageId"
                return $true
            }

            Write-InstallLog -Message "winget exited with code $LASTEXITCODE for '$PackageId' on attempt $attempt." -Level "WARN"
        } catch {
            Write-InstallLog -Message "Exception installing '$PackageId' on attempt $attempt`: $($_.Exception.Message)" -Level "WARN"
        }

        if ($attempt -lt $MaxAttempts) {
            Write-InstallLog -Message "Retrying '$PackageId' in 5s..."
            Start-Sleep -Seconds 5
        }
    }

    Write-InstallLog -Message "[FAILED] $PackageId" -Level "ERROR"
    return $false
}

function Remove-EdgeBrowser {
    # Uninstalls ONLY Microsoft Edge Browser. Edge WebView2 Runtime is explicitly preserved.
    Write-InstallLog -Message "Checking Microsoft Edge browser installation (preserving WebView2)..."
    $edgeRoot = Join-Path ${env:ProgramFiles(x86)} "Microsoft\Edge\Application"
    if (-not (Test-Path -LiteralPath $edgeRoot -PathType Container)) {
        Write-InstallLog -Message "[SKIP] Microsoft Edge browser directory not found."
        return
    }

    $setupExes = @(Get-ChildItem -LiteralPath $edgeRoot -Filter "setup.exe" -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like "*\Installer\setup.exe" } |
        Sort-Object LastWriteTime -Descending)

    if ($setupExes.Count -eq 0) {
        Write-InstallLog -Message "[SKIP] Edge Installer setup.exe not found."
        return
    }

    $setupExe = $setupExes[0].FullName
    try {
        Write-InstallLog -Message "Running Edge uninstaller: $setupExe"
        $proc = Start-Process -FilePath $setupExe -ArgumentList "--uninstall --system-level --verbose-logging --force-uninstall" -Wait -PassThru -ErrorAction Stop
        Write-InstallLog -Message "[OK] Edge uninstall completed (exit code $($proc.ExitCode)). WebView2 preserved."
    } catch {
        Write-InstallLog -Message "[WARN] Edge uninstall failed: $($_.Exception.Message)" -Level "WARN"
    }

    $shortcuts = @(
        (Join-Path $env:PUBLIC "Desktop\Microsoft Edge.lnk"),
        (Join-Path $env:USERPROFILE "Desktop\Microsoft Edge.lnk")
    )
    foreach ($lnk in $shortcuts) {
        if (Test-Path -LiteralPath $lnk) {
            Remove-Item -LiteralPath $lnk -Force -ErrorAction SilentlyContinue
            Write-InstallLog -Message "[OK] Removed shortcut: $lnk"
        }
    }
}

function Set-DesktopWallpaperNow {
    param(
        [string[]]$CandidatePaths = @(
            "C:\Windows\Web\Wallpaper\Base11\wallpaper.png",
            "C:\Windows\Web\Wallpaper\Base11\wallpaper.jpg"
        )
    )

    $WallpaperPath = $CandidatePaths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($WallpaperPath)) {
        Write-InstallLog -Message "[SKIP] Custom wallpaper not found under C:\Windows\Web\Wallpaper\Base11\"
        return
    }

    try {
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
        $result = [Base11Native.Wallpaper]::SystemParametersInfo(20, 0, $WallpaperPath, 3)
        if ($result -ne 0) {
            Write-InstallLog -Message "[OK] Applied wallpaper immediately: $WallpaperPath"
        } else {
            Write-InstallLog -Message "[WARN] SystemParametersInfo returned 0 for wallpaper: $WallpaperPath" -Level "WARN"
        }
    } catch {
        Write-InstallLog -Message "[WARN] Failed to apply wallpaper via Win32 API: $($_.Exception.Message)" -Level "WARN"
    }
}

function Set-AdaptivePowerPlan {
    try {
        $batteries = @(Get-CimInstance -ClassName Win32_Battery -ErrorAction Stop)
        if ($batteries.Count -gt 0) {
            Write-InstallLog -Message "Battery detected (laptop). Keeping Balanced power plan."
            & powercfg.exe /setactive 381b4222-f694-41f0-9685-ff5bb260df2e | Out-Null
        } else {
            Write-InstallLog -Message "No battery detected (desktop/VM). Activating High Performance power plan."
            & powercfg.exe /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c | Out-Null
        }
    } catch {
        Write-InstallLog -Message "Could not configure power plan: $($_.Exception.Message)" -Level "WARN"
    }
}

function Disable-TelemetryScheduledTasks {
    param([string[]]$TaskPaths)

    if ($null -eq $TaskPaths -or $TaskPaths.Count -eq 0) {
        return
    }

    foreach ($fullPath in $TaskPaths) {
        if ([string]::IsNullOrWhiteSpace($fullPath)) {
            continue
        }

        $splitIdx = $fullPath.LastIndexOf("\")
        if ($splitIdx -lt 0) {
            Write-InstallLog -Message "[SKIP] Invalid scheduled task path: $fullPath" -Level "WARN"
            continue
        }

        $taskPath = $fullPath.Substring(0, $splitIdx + 1)
        $taskName = $fullPath.Substring($splitIdx + 1)
        try {
            $task = Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue
            if ($null -eq $task) {
                Write-InstallLog -Message "[SKIP] Scheduled task not found: $fullPath"
                continue
            }
            Disable-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction Stop | Out-Null
            Write-InstallLog -Message "[OK] Disabled scheduled task: $fullPath"
        } catch {
            Write-InstallLog -Message "[WARN] Failed to disable task '$fullPath': $($_.Exception.Message)" -Level "WARN"
        }
    }
}

if (-not (Test-Path -LiteralPath $BaseDir)) {
    New-Item -ItemType Directory -Path $BaseDir -Force | Out-Null
}

Write-InstallLog -Message "Starting base11 post-install provisioning."

if (-not (Test-Path -LiteralPath $PackagesFile)) {
    Write-InstallLog -Message "Packages manifest not found: $PackagesFile" -Level "ERROR"
    exit 1
}

try {
    $manifest = Get-Content -LiteralPath $PackagesFile -Raw -Encoding UTF8 | ConvertFrom-Json
} catch {
    Write-InstallLog -Message "Failed to parse packages manifest: $($_.Exception.Message)" -Level "ERROR"
    exit 1
}

$packages = @()
$disableTasks = @()
if ($manifest -is [System.Array]) {
    $packages = $manifest
} else {
    if ($null -ne $manifest.PSObject.Properties["winget_packages"]) {
        $packages = @($manifest.winget_packages)
    }
    if ($null -ne $manifest.PSObject.Properties["disable_scheduled_tasks"]) {
        $disableTasks = @($manifest.disable_scheduled_tasks)
    }
}

Set-DesktopWallpaperNow
Set-AdaptivePowerPlan
Disable-TelemetryScheduledTasks -TaskPaths $disableTasks
Remove-EdgeBrowser

if ($packages.Count -eq 0) {
    Write-InstallLog -Message "No winget packages configured. Exiting cleanly."
    exit 0
}

if (-not (Wait-ForInternet -TimeoutSeconds $NetworkWaitSeconds -PollSeconds $NetworkPollIntervalSeconds)) {
    Write-InstallLog -Message "No active internet connectivity after ${NetworkWaitSeconds}s. Exiting cleanly. Re-run C:\Base11\post-install.ps1 once connected." -Level "WARN"
    exit 0
}

$wingetExe = Ensure-WingetAvailable -DownloadUrl $WingetDownloadUrl
if ([string]::IsNullOrWhiteSpace($wingetExe)) {
    Write-InstallLog -Message "winget.exe could not be located or installed. Re-run C:\Base11\post-install.ps1 after updating App Installer from Microsoft Store." -Level "ERROR"
    exit 0
}

Write-InstallLog -Message "Using winget executable: $wingetExe"

$succeeded = @()
$failed = @()
foreach ($packageId in $packages) {
    if ([string]::IsNullOrWhiteSpace($packageId)) {
        continue
    }

    if (Install-WingetPackageWithRetry -WingetExe $wingetExe -PackageId $packageId -MaxAttempts 2) {
        $succeeded += $packageId
    } else {
        $failed += $packageId
    }
}

Write-InstallLog -Message ("Summary: ok={0}, failed={1}" -f $succeeded.Count, $failed.Count)
if ($failed.Count -gt 0) {
    Write-InstallLog -Message ("Failed packages: " + ($failed -join ", ")) -Level "WARN"
}

exit 0
