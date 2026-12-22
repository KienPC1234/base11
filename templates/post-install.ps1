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
    [string]$CustomProfilePath = "",
    [string]$ReleaseFile = (Join-Path $PSScriptRoot "release.json"),
    [string]$LogFile = (Join-Path $PSScriptRoot "install.log"),
    [int]$NetworkWaitSeconds = 30,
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

# Pure-ASCII Unicode glyph constants (safe on Windows PowerShell 5.1 regardless of BOM)
$G_TL    = [string][char]0x2554  # Double top-left
$G_TR    = [string][char]0x2557  # Double top-right
$G_BL    = [string][char]0x255A  # Double bottom-left
$G_BR    = [string][char]0x255D  # Double bottom-right
$G_DH    = [string][char]0x2550  # Double horizontal
$G_DV    = [string][char]0x2551  # Double vertical
$G_ML    = [string][char]0x2560  # Double tee-right
$G_MR    = [string][char]0x2563  # Double tee-left
$G_STL   = [string][char]0x250C  # Single top-left
$G_SBL   = [string][char]0x2514  # Single bottom-left
$G_SH    = [string][char]0x2500  # Single horizontal
$G_FULL  = [string][char]0x2588  # Full block
$G_EMPTY = [string][char]0x2591  # Light shade

function Write-Header {
    param(
        [string]$Model = "Base11 26H2",
        [string]$ProfileName = "default",
        [string]$Version = "0.6.1"
    )

    try { Clear-Host } catch {}
    $innerW = 62
    $dBar = $G_DH * $innerW
    $line1 = "  BASE11  //  Post-Install Provisioning"
    $line1Pad = " " * [math]::Max(1, ($innerW - $line1.Length))
    $mTrim = if ($Model.Length -gt 40) { $Model.Substring(0, 37) + "..." } else { $Model }
    $line2Left = "  $mTrim"
    $line2Right = "base11 v$Version  "
    $line2Pad = " " * [math]::Max(1, ($innerW - $line2Left.Length - $line2Right.Length))

    Write-Host ""
    Write-Host "  $G_TL$dBar$G_TR" -ForegroundColor Cyan
    Write-Host "  $G_DV$line1$line1Pad$G_DV" -ForegroundColor Cyan
    Write-Host "  $G_DV$line2Left$line2Pad$line2Right$G_DV" -ForegroundColor DarkCyan
    Write-Host "  $G_BL$dBar$G_BR" -ForegroundColor Cyan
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
    Write-Host ("  $G_STL$G_SH [{0}/{1}] {2}" -f $Step, $Total, $Title) -ForegroundColor White
    try {
        & $Action
    } catch {
        Write-Log -Message "Step '$Title' encountered an error and was skipped: $($_.Exception.Message)" -Level "WARN"
    }
    Write-Host ("  $G_SBL" + ($G_SH * 62)) -ForegroundColor DarkGray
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

    # Wait briefly for Explorer shell to initialize during FirstLogonCommands
    for ($w = 0; $w -lt 15; $w++) {
        if ($null -ne (Get-Process -Name "explorer" -ErrorAction SilentlyContinue)) {
            break
        }
        Start-Sleep -Seconds 1
    }

    try {
        $deskKey = "HKCU:\Control Panel\Desktop"
        Set-ItemProperty -LiteralPath $deskKey -Name "Wallpaper" -Value $wpPath -Force -ErrorAction SilentlyContinue
        Set-ItemProperty -LiteralPath $deskKey -Name "WallpaperStyle" -Value "10" -Force -ErrorAction SilentlyContinue
        Set-ItemProperty -LiteralPath $deskKey -Name "TileWallpaper" -Value "0" -Force -ErrorAction SilentlyContinue
    } catch {
        # Best-effort registry sync
    }

    if (-not ("Base11Native.Wallpaper" -as [type])) {
        $wallpaperCs = @(
            (Join-Path $BaseDir "Wallpaper.cs"),
            (Join-Path (Split-Path -Path $PSScriptRoot -Parent) "src\native\Wallpaper.cs")
        ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1

        if ([string]::IsNullOrWhiteSpace($wallpaperCs)) {
            Write-Log -Message "Native helper Wallpaper.cs not found; registry wallpaper synced for next logon." -Level "WARN"
            return
        }
        Add-Type -Path $wallpaperCs -ErrorAction Stop
    }

    $applied = [Base11Native.Wallpaper]::Apply($wpPath)
    if ($applied) {
        Write-Log -Message "Wallpaper applied immediately: $wpPath" -Level "OK"
    } else {
        Write-Log -Message "SystemParametersInfo returned 0 for $wpPath" -Level "WARN"
    }
}

function Set-AdaptivePowerPlan {
    $schemeList = (& powercfg.exe /list 2>&1) -join "`n"
    $ultimateGuid = $null
    $highPerfGuid = $null

    if ($schemeList -match '([0-9a-fA-F-]{36})\s+\(Ultimate Performance\)') {
        $ultimateGuid = $Matches[1]
    } else {
        $dupUlt = (& powercfg.exe /duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61 2>&1) -join " "
        if ($dupUlt -match '([0-9a-fA-F-]{36})') {
            $ultimateGuid = $Matches[1]
            Write-Log -Message "Unlocked Ultimate Performance power plan ($ultimateGuid)." -Level "OK"
        }
    }

    if ($schemeList -match '([0-9a-fA-F-]{36})\s+\(High performance\)') {
        $highPerfGuid = $Matches[1]
    } else {
        $dupHigh = (& powercfg.exe /duplicatescheme 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c 2>&1) -join " "
        if ($dupHigh -match '([0-9a-fA-F-]{36})') {
            $highPerfGuid = $Matches[1]
            Write-Log -Message "Unlocked High Performance power plan ($highPerfGuid)." -Level "OK"
        }
    }

    # Unhide useful advanced power attributes (Processor boost mode, PCIe ASPM, Min processor state)
    $hiddenAttrs = @(
        @("54533251-82be-4824-96c1-47b60b740d00", "be337238-0d82-4146-a960-4f3749d470c7"),
        @("501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5"),
        @("54533251-82be-4824-96c1-47b60b740d00", "893dee8e-2bef-41e0-89c6-b55d0929964c")
    )
    foreach ($attr in $hiddenAttrs) {
        & powercfg.exe -attributes $attr[0] $attr[1] -ATTRIB_HIDE 2>&1 | Out-Null
    }
    Write-Log -Message "Unlocked hidden Advanced Power Settings (CPU Boost Mode, PCIe ASPM)." -Level "OK"

    $batteries = @(Get-CimInstance -ClassName Win32_Battery -ErrorAction SilentlyContinue)
    if ($batteries.Count -gt 0) {
        & powercfg.exe /setactive 381b4222-f694-41f0-9685-ff5bb260df2e 2>&1 | Out-Null
        Write-Log -Message "Laptop battery detected: active plan = Balanced (Ultimate & High Performance unlocked)." -Level "OK"
    } elseif (-not [string]::IsNullOrWhiteSpace($ultimateGuid)) {
        & powercfg.exe /setactive $ultimateGuid 2>&1 | Out-Null
        Write-Log -Message "Desktop/VM detected: activated Ultimate Performance power plan." -Level "OK"
    } elseif (-not [string]::IsNullOrWhiteSpace($highPerfGuid)) {
        & powercfg.exe /setactive $highPerfGuid 2>&1 | Out-Null
        Write-Log -Message "Desktop/VM detected: activated High Performance power plan." -Level "OK"
    } else {
        & powercfg.exe /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c 2>&1 | Out-Null
        Write-Log -Message "Desktop/VM detected: activated High Performance power plan." -Level "OK"
    }
}

function Install-OfflineAppsSafe {
    param(
        [string]$InstallersDir,
        [object[]]$ManifestEntries
    )

    $installedIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    if (-not (Test-Path -LiteralPath $InstallersDir -PathType Container)) {
        Write-Log -Message "No offline installers folder staged ($InstallersDir)." -Level "SKIP"
        return $installedIds
    }

    $files = @(Get-ChildItem -LiteralPath $InstallersDir -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -in @(".exe", ".msi", ".msixbundle", ".msix") } |
        Sort-Object Name)
    if ($files.Count -eq 0) {
        Write-Log -Message "No .exe/.msi/.msixbundle files found in $InstallersDir." -Level "SKIP"
        return $installedIds
    }

    $expectedHashes = @{}
    $shaFile = Join-Path $InstallersDir "checksums.sha256"
    if (Test-Path -LiteralPath $shaFile -PathType Leaf) {
        foreach ($line in @(Get-Content -LiteralPath $shaFile -ErrorAction SilentlyContinue)) {
            if ($line -match '^([0-9A-Fa-f]{64})\s+\*?(.+)$') {
                $expectedHashes[$Matches[2].Trim().ToLowerInvariant()] = $Matches[1].ToUpperInvariant()
            }
        }
    }

    $idx = 0
    $total = $files.Count
    foreach ($file in $files) {
        $idx++
        $meta = $null
        if ($null -ne $ManifestEntries) {
            $meta = $ManifestEntries | Where-Object { $_.filename -ieq $file.Name } | Select-Object -First 1
        }
        $displayName = if ($null -ne $meta -and -not [string]::IsNullOrWhiteSpace([string]$meta.name)) { [string]$meta.name } else { $file.BaseName }
        $wingetId = if ($null -ne $meta -and $null -ne $meta.PSObject.Properties["winget_id"]) { [string]$meta.winget_id } else { "" }
        $argsStr = if ($null -ne $meta -and -not [string]::IsNullOrWhiteSpace([string]$meta.args)) {
            [string]$meta.args
        } elseif ($file.Extension -ieq ".msi") {
            "/qn /norestart"
        } else {
            "/S"
        }

        $pct = [int][math]::Floor(($idx / [double]$total) * 100)
        $barWidth = 22
        $filled = [int][math]::Floor(($pct / 100.0) * $barWidth)
        $bar = ($G_FULL * $filled) + ($G_EMPTY * ($barWidth - $filled))
        Write-Host ("         [{0}] {1,3}%  ({2}/{3}) {4}" -f $bar, $pct, $idx, $total, $displayName) -ForegroundColor Cyan

        # Verify SHA-256 against checksums.sha256 if present
        $keyName = $file.Name.ToLowerInvariant()
        if ($expectedHashes.ContainsKey($keyName)) {
            $actualHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash
            if ([string]::IsNullOrWhiteSpace($actualHash) -or $actualHash.ToUpperInvariant() -ne $expectedHashes[$keyName]) {
                Write-Log -Message "SHA-256 mismatch for '$($file.Name)'; skipping corrupted installer." -Level "WARN"
                continue
            }
        }

        try {
            if ($file.Extension -in @(".msixbundle", ".msix")) {
                Add-AppxPackage -Path $file.FullName -ErrorAction Stop
                Write-Log -Message "Offline installed (MSIX): $displayName" -Level "OK"
                if (-not [string]::IsNullOrWhiteSpace($wingetId)) {
                    [void]$installedIds.Add($wingetId)
                }
            } else {
                if ($file.Extension -ieq ".msi") {
                    $msiArgs = "/i `"$($file.FullName)`" $argsStr"
                    $proc = Start-Process -FilePath "msiexec.exe" -ArgumentList $msiArgs -Wait -PassThru -ErrorAction Stop
                } else {
                    $proc = Start-Process -FilePath $file.FullName -ArgumentList $argsStr -Wait -PassThru -ErrorAction Stop
                }

                if ($proc.ExitCode -in @(0, 3010, 1638)) {
                    Write-Log -Message "Offline installed: $displayName (exit $($proc.ExitCode))" -Level "OK"
                    if (-not [string]::IsNullOrWhiteSpace($wingetId)) {
                        [void]$installedIds.Add($wingetId)
                    }
                } else {
                    Write-Log -Message "Offline installer '$displayName' exited with code $($proc.ExitCode)" -Level "WARN"
                }
            }
        } catch {
            Write-Log -Message "Failed to run offline installer '$displayName': $($_.Exception.Message)" -Level "WARN"
        }
    }

    return $installedIds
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
    if ($proc.ExitCode -eq 0 -or $proc.ExitCode -eq 19) {
        Write-Log -Message "Edge browser uninstall finished (exit code $($proc.ExitCode)). WebView2 preserved." -Level "OK"
    } else {
        Write-Log -Message "Edge browser uninstall exited with code $($proc.ExitCode) (WebView2 preserved)." -Level "WARN"
    }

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
        $tcp = $null
        try {
            $tcp = [System.Net.Sockets.TcpClient]::new()
            $async = $tcp.BeginConnect($endpoint, 443, $null, $null)
            $connected = $async.AsyncWaitHandle.WaitOne(2000, $false) -and $tcp.Connected
            if ($connected) { return $true }
        } catch {
            continue
        } finally {
            if ($null -ne $tcp) {
                try { $tcp.Dispose() } catch {}
            }
        }
    }
    return $false
}

function Wait-ForInternetSafe {
    param(
        [int]$TimeoutSeconds = 30,
        [int]$PollSeconds = 5,
        [int]$PendingWingetCount = 0,
        [switch]$NonInteractive
    )

    while ($true) {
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

        if ($PendingWingetCount -le 0 -or $NonInteractive) {
            Write-Log -Message "No internet after ${TimeoutSeconds}s. Skipping winget installs safely." -Level "SKIP"
            return $false
        }

        $wBar = $G_DH * 58
        Write-Host ""
        Write-Host "    $G_TL$wBar$G_TR" -ForegroundColor Yellow
        Write-Host "    $G_DV  NO INTERNET CONNECTION DETECTED                         $G_DV" -ForegroundColor Yellow
        Write-Host ("    $G_DV  {0,-54}  $G_DV" -f "$PendingWingetCount winget package(s) require internet to continue.") -ForegroundColor White
        Write-Host "    $G_DV  Connect Wi-Fi / Ethernet now, then press [R] to Retry   $G_DV" -ForegroundColor DarkGray
        Write-Host "    $G_DV  or press [S] to Skip (re-run C:\Base11\post-install.ps1)$G_DV" -ForegroundColor DarkGray
        Write-Host "    $G_BL$wBar$G_BR" -ForegroundColor Yellow

        try {
            $choice = (Read-Host "    Choose [R] Retry or [S] Skip").Trim().ToUpperInvariant()
            if ($choice -eq "R") {
                Write-Log -Message "Retrying internet connection check..." -Level "INFO"
                continue
            }
        } catch {
            # Non-interactive host fallback
        }

        Write-Log -Message "User skipped online winget installs (offline mode)." -Level "SKIP"
        return $false
    }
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

function Test-WingetHealth {
    param([AllowNull()][string]$ExePath)
    if ([string]::IsNullOrWhiteSpace($ExePath)) { return $null }
    try {
        $verOut = (& $ExePath --version 2>&1) -join " "
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($verOut)) { return $null }

        $srcOut = (& $ExePath source list 2>&1) -join "`n"
        if ($LASTEXITCODE -ne 0 -or ($srcOut -notmatch '(?i)\bwinget\b')) {
            Write-Log -Message "winget source catalog missing/corrupted; resetting sources..." -Level "WARN"
            & $ExePath source reset --force --disable-interactivity 2>&1 | Out-Null
            & $ExePath source update --disable-interactivity 2>&1 | Out-Null
        }
        return $verOut.Trim()
    } catch {
        return $null
    }
}

function Ensure-WingetSafe {
    param([string]$DownloadUrl)

    $exe = Resolve-WingetExe
    $ver = Test-WingetHealth -ExePath $exe
    if (-not [string]::IsNullOrWhiteSpace($ver)) {
        Write-Log -Message "winget health check passed ($ver)." -Level "OK"
        return $exe
    }

    Write-Log -Message "Registering Microsoft.DesktopAppInstaller..." -Level "INFO"
    try {
        Add-AppxPackage -RegisterByFamilyName -MainPackage "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe" -ErrorAction Stop
        Start-Sleep -Seconds 2
    } catch {
        Write-Log -Message "RegisterByFamilyName skipped: $($_.Exception.Message)" -Level "WARN"
    }

    $exe = Resolve-WingetExe
    $ver = Test-WingetHealth -ExePath $exe
    if (-not [string]::IsNullOrWhiteSpace($ver)) {
        Write-Log -Message "winget ready after AppX registration ($ver)." -Level "OK"
        return $exe
    }

    $tempBundle = Join-Path $BaseDir "Microsoft.DesktopAppInstaller.msixbundle"
    try {
        Write-Log -Message "Downloading winget bundle from $DownloadUrl..." -Level "INFO"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $tempBundle -UseBasicParsing -ErrorAction Stop
        Add-AppxPackage -Path $tempBundle -ErrorAction Stop
        Start-Sleep -Seconds 2
    } catch {
        Write-Log -Message "Could not download/install App Installer: $($_.Exception.Message)" -Level "WARN"
    } finally {
        if (Test-Path -LiteralPath $tempBundle) {
            Remove-Item -LiteralPath $tempBundle -Force -ErrorAction SilentlyContinue
        }
    }

    $exe = Resolve-WingetExe
    $ver = Test-WingetHealth -ExePath $exe
    if (-not [string]::IsNullOrWhiteSpace($ver)) {
        Write-Log -Message "winget ready after GitHub bundle install ($ver)." -Level "OK"
        return $exe
    }
    return $null
}

function Install-PackagesSafe {
    param(
        [string]$WingetExe,
        [string[]]$Packages
    )

    # Refresh winget source catalog once before installing to prevent cold-start failures
    try {
        & $WingetExe source update --disable-interactivity 2>&1 | Out-Null
    } catch {
        # Best-effort source refresh
    }

    $idx = 0
    $total = $Packages.Count
    foreach ($pkgId in $Packages) {
        if ([string]::IsNullOrWhiteSpace($pkgId)) { continue }
        $idx++
        $pct = [int][math]::Floor(($idx / [double]$total) * 100)
        $barWidth = 22
        $filled = [int][math]::Floor(($pct / 100.0) * $barWidth)
        $bar = ($G_FULL * $filled) + ($G_EMPTY * ($barWidth - $filled))
        Write-Host ("         [{0}] {1,3}%  ({2}/{3}) {4}" -f $bar, $pct, $idx, $total, $pkgId) -ForegroundColor Cyan

        $ok = $false
        for ($attempt = 1; $attempt -le 2; $attempt++) {
            try {
                $out = & $WingetExe install --id $pkgId --exact --silent --disable-interactivity --accept-package-agreements --accept-source-agreements 2>&1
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

    $dBar = $G_DH * 62
    Write-Host ""
    Write-Host "  $G_TL$dBar$G_TR" -ForegroundColor Cyan
    Write-Host "  $G_DV  PROVISIONING SUMMARY                                        $G_DV" -ForegroundColor Cyan
    Write-Host "  $G_ML$dBar$G_MR" -ForegroundColor Cyan
    Write-Host ("  $G_DV  OK: {0,-4}   SKIP: {1,-4}   WARN: {2,-4}   FAILED: {3,-4}             $G_DV" -f $script:Stats.Ok, $script:Stats.Skip, $script:Stats.Warn, $script:Stats.Failed) -ForegroundColor White
    Write-Host "  $G_BL$dBar$G_BR" -ForegroundColor Cyan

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
    $b11Version = "0.8.0"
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
    $offlineManifest = @()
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
                if ($null -ne $manifest.PSObject.Properties["offline_installers"]) {
                    $offlineManifest = @($manifest.offline_installers)
                }
            }
        } catch {
            Write-Log -Message "Failed to parse packages.json: $($_.Exception.Message)" -Level "WARN"
        }
    } else {
        Write-Log -Message "Manifest not found: $PackagesFile (continuing system tweaks only)." -Level "WARN"
    }

    # Optional custom profile overlay when user re-runs post-install.ps1 with -CustomProfilePath
    if (-not [string]::IsNullOrWhiteSpace($CustomProfilePath) -and (Test-Path -LiteralPath $CustomProfilePath -PathType Leaf)) {
        try {
            $customJson = Get-Content -LiteralPath $CustomProfilePath -Raw -Encoding UTF8 | ConvertFrom-Json
            $pkgList = [System.Collections.Generic.List[string]]::new()
            foreach ($p in $packages) { if (-not [string]::IsNullOrWhiteSpace([string]$p)) { $pkgList.Add([string]$p) } }
            if ($null -ne $customJson.PSObject.Properties["winget_packages"]) {
                foreach ($addPkg in @($customJson.winget_packages)) {
                    if (-not [string]::IsNullOrWhiteSpace([string]$addPkg) -and -not ($pkgList -contains [string]$addPkg)) {
                        $pkgList.Add([string]$addPkg)
                    }
                }
            }
            if ($null -ne $customJson.PSObject.Properties["exclude_winget_packages"]) {
                foreach ($rmPkg in @($customJson.exclude_winget_packages)) {
                    for ($k = $pkgList.Count - 1; $k -ge 0; $k--) {
                        if ($pkgList[$k] -ieq [string]$rmPkg) { $pkgList.RemoveAt($k) }
                    }
                }
            }
            $packages = $pkgList.ToArray()
            Write-Log -Message "Applied custom profile JSON overlay: $CustomProfilePath ($($packages.Count) packages)." -Level "OK"
        } catch {
            Write-Log -Message "Failed to apply custom profile '$CustomProfilePath': $($_.Exception.Message)" -Level "WARN"
        }
    }

    $totalSteps = 7

    Invoke-SafeStep -Step 1 -Total $totalSteps -Title "Apply Desktop Wallpaper" -Action {
        Set-DesktopWallpaperNow
    }

    Invoke-SafeStep -Step 2 -Total $totalSteps -Title "Unlock & Configure Power Plans" -Action {
        Set-AdaptivePowerPlan
    }

    Invoke-SafeStep -Step 3 -Total $totalSteps -Title "Disable Telemetry Scheduled Tasks" -Action {
        Disable-TelemetryTasks -TaskPaths $disableTasks
    }

    Invoke-SafeStep -Step 4 -Total $totalSteps -Title "Remove Microsoft Edge Browser (keep WebView2)" -Action {
        Remove-EdgeBrowserSafe
    }

    $script:offlineDoneIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    Invoke-SafeStep -Step 5 -Total $totalSteps -Title "Install Bundled Offline Apps (no internet required)" -Action {
        $script:offlineDoneIds = Install-OfflineAppsSafe -InstallersDir (Join-Path $BaseDir "installers") -ManifestEntries $offlineManifest
    }

    $remainingPackages = @($packages | Where-Object { -not $script:offlineDoneIds.Contains([string]$_) })

    $script:hasNet = $false
    Invoke-SafeStep -Step 6 -Total $totalSteps -Title "Check Internet Connectivity" -Action {
        $script:hasNet = Wait-ForInternetSafe -TimeoutSeconds $NetworkWaitSeconds -PollSeconds $NetworkPollIntervalSeconds -PendingWingetCount $remainingPackages.Count -NonInteractive:$SkipPause
    }

    Invoke-SafeStep -Step 7 -Total $totalSteps -Title "Install Remaining Winget Packages ($($remainingPackages.Count))" -Action {
        if ($remainingPackages.Count -eq 0) {
            Write-Log -Message "All configured packages already installed offline (or none configured)." -Level "SKIP"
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
        Install-PackagesSafe -WingetExe $wingetExe -Packages $remainingPackages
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
