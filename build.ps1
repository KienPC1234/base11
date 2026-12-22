<#
.SYNOPSIS
    base11 CLI entry point for offline Windows 11 26H2 ISO customization.
.DESCRIPTION
    Orchestrates environment validation, offline WIM extraction and mounting,
    profile-driven debloating/tweaking, unattended staging, and dual-boot ISO rebuilding.
    When invoked without -IsoPath, launches the interactive TUI (tui.ps1).
#>
[CmdletBinding()]
param(
    [string]$IsoPath = "",
    [string]$Profile = "dev",
    [string]$ProfilePath = "",
    [string]$Edition = "Windows 11 Pro",
    [string]$WorkDir = "$PSScriptRoot\work",
    [string]$OutputPath = "",
    [string]$CustomPackagesPath = "",
    [string]$DriversPath = (Join-Path $PSScriptRoot "drivers"),
    [string]$InstallersPath = (Join-Path $PSScriptRoot "installers"),
    [switch]$BundleOfflineApps,
    [switch]$UseEsd,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Launch interactive TUI when invoked without -IsoPath
if ([string]::IsNullOrWhiteSpace($IsoPath)) {
    $tuiScript = Join-Path $PSScriptRoot "tui.ps1"
    if (-not (Test-Path -LiteralPath $tuiScript -PathType Leaf)) {
        Write-Error "Interactive TUI script not found: $tuiScript"
        exit 1
    }
    & $tuiScript
    exit $LASTEXITCODE
}

$logsDir = Join-Path $PSScriptRoot "logs"
if (-not (Test-Path -LiteralPath $logsDir)) {
    New-Item -ItemType Directory -Path $logsDir -Force | Out-Null
}
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$logFile = Join-Path $logsDir "build_$timestamp.log"

$transcriptStarted = $false
try {
    Start-Transcript -Path $logFile -Force | Out-Null
    $transcriptStarted = $true
} catch {
    Write-Warning "Could not start transcript at '$logFile': $($_.Exception.Message)"
}

# Load modules
. (Join-Path $PSScriptRoot "src\Check-Environment.ps1")
. (Join-Path $PSScriptRoot "src\Image-Handler.ps1")
. (Join-Path $PSScriptRoot "src\Apply-Tweaks.ps1")
. (Join-Path $PSScriptRoot "src\Build-Iso.ps1")

$resolvedIsoPath = $IsoPath
if (Test-Path -LiteralPath $IsoPath) {
    $resolvedIsoPath = (Resolve-Path -LiteralPath $IsoPath).Path
}

$resolvedCustomPackagesPath = $CustomPackagesPath
if (-not [string]::IsNullOrWhiteSpace($CustomPackagesPath) -and (Test-Path -LiteralPath $CustomPackagesPath)) {
    $resolvedCustomPackagesPath = (Resolve-Path -LiteralPath $CustomPackagesPath).Path
}

$profileTarget = if (-not [string]::IsNullOrWhiteSpace($ProfilePath)) { $ProfilePath } else { $Profile }
$profileSlug = if (-not [string]::IsNullOrWhiteSpace($ProfilePath)) {
    [System.IO.Path]::GetFileNameWithoutExtension($ProfilePath)
} else {
    $Profile
}
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $PSScriptRoot ("output\Base11_26H2_{0}.iso" -f $profileSlug)
}

$context = @{
    RepoRoot           = $PSScriptRoot
    IsoPath            = $resolvedIsoPath
    Profile            = $profileSlug
    ProfileTarget      = $profileTarget
    Edition            = $Edition
    WorkDir            = $WorkDir
    ExtractDir         = (Join-Path $WorkDir "iso_extract")
    MountDir           = (Join-Path $WorkDir "mount")
    BootMountDir       = (Join-Path $WorkDir "mount_boot")
    OutputPath         = $OutputPath
    CustomPackagesPath = $resolvedCustomPackagesPath
    DriversPath        = $DriversPath
    InstallersPath     = $InstallersPath
    BundleOfflineApps  = [bool]$BundleOfflineApps
    WimPath            = $null
    OscdimgPath        = $null
    SourceIsoMounted   = $false
    SourceDriveLetter  = $null
    ImageMounted       = $false
    BootImageMounted   = $false
    LoadedHives        = [System.Collections.Generic.List[string]]::new()
    UseEsd             = [bool]$UseEsd
    DryRun             = [bool]$DryRun
}

$exitCode = 0

try {
    try {
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $host.UI.RawUI.WindowTitle = "base11 // Building $Profile ($Edition)"
        [void](Set-Base11ConsoleFont -FontSize 16)
    } catch {}

    $gTL = [string][char]0x2554; $gTR = [string][char]0x2557
    $gBL = [string][char]0x255A; $gBR = [string][char]0x255D
    $gDH = [string][char]0x2550; $gDV = [string][char]0x2551
    $innerWidth = 66
    $bar = $gDH * $innerWidth
    $titleLeft = "  BASE11  //  Windows 11 26H2 Offline ISO Builder"
    $titleRight = "v0.8.0  "
    $titlePad = " " * [math]::Max(1, ($innerWidth - $titleLeft.Length - $titleRight.Length))
    $modeLabel = if ($DryRun) { "DryRun" } elseif ($UseEsd) { "Build (ESD)" } else { "Build (WIM)" }

    Write-Host ""
    Write-Host "  $gTL$bar$gTR" -ForegroundColor Cyan
    Write-Host "  $gDV$titleLeft$titlePad$titleRight$gDV" -ForegroundColor Cyan
    Write-Host "  $gBL$bar$gBR" -ForegroundColor Cyan
    Write-Host ("   Profile : {0,-12}  Edition : {1,-20}  Mode : {2}" -f $profileSlug, $Edition, $modeLabel) -ForegroundColor White
    Write-Host ("   Source  : {0}" -f $resolvedIsoPath) -ForegroundColor DarkGray
    Write-Host ("   Output  : {0}" -f $OutputPath) -ForegroundColor DarkGray
    Write-Host ("   Log     : {0}" -f $logFile) -ForegroundColor DarkGray
    if (-not [string]::IsNullOrWhiteSpace($ProfilePath)) {
        Write-Host ("   Custom  : {0}" -f $ProfilePath) -ForegroundColor DarkGray
    }
    if ($BundleOfflineApps) {
        Write-Host ("   Offline : Enabled (bundling vendor installers from {0})" -f $InstallersPath) -ForegroundColor DarkGray
    }
    if (-not [string]::IsNullOrWhiteSpace($resolvedCustomPackagesPath)) {
        Write-Host ("   Pkgs    : {0}" -f $resolvedCustomPackagesPath) -ForegroundColor DarkGray
    }
    Write-Host ""

    # Step 1: Environment check (Stage 1: 0% -> 15%)
    Write-BuildProgress -Stage 1 -Percent 0 -Message "Starting base11 v0.8.0 build pipeline..."
    $envResult = $null
    Test-BuildEnvironment -Context $context -AllowMissingPrerequisites:$DryRun | ForEach-Object {
        if ($_ -is [pscustomobject] -and $null -ne $_.PSObject.Properties["Passed"]) {
            $envResult = $_
        } else {
            Write-Output $_
        }
    }

    # Step 2: Load and merge profile JSON (supports built-in name or external -ProfilePath)
    $profilesDir = Join-Path $PSScriptRoot "profiles"
    $mergedProfile = Get-MergedProfile -ProfileName $profileTarget -ProfilesDir $profilesDir

    $effectivePackages = @($mergedProfile.winget_packages)
    if (-not [string]::IsNullOrWhiteSpace($resolvedCustomPackagesPath)) {
        if (-not (Test-Path -LiteralPath $resolvedCustomPackagesPath -PathType Leaf)) {
            throw "Custom packages file not found: $resolvedCustomPackagesPath"
        }
        $customRaw = Get-Content -LiteralPath $resolvedCustomPackagesPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($customRaw -is [System.Array]) {
            $effectivePackages = @($customRaw)
        } elseif ($null -ne $customRaw.PSObject.Properties["winget_packages"]) {
            $effectivePackages = @($customRaw.winget_packages)
        } else {
            throw "Invalid custom packages manifest format in '$resolvedCustomPackagesPath'."
        }
    }

    if ($DryRun) {
        $bootDriversCount = Get-DriverInfCount -DriverDir (Join-Path $DriversPath "boot")
        $installDriversCount = Get-DriverInfCount -DriverDir (Join-Path $DriversPath "install")
        Write-BuildProgress -Stage 2 -Percent 45 -Message "DryRun skipping ISO mount and extraction."
        Write-BuildProgress -Stage 3 -Percent 80 -Message "DryRun skipping offline image modifications."
        Write-Output ""
        Write-Output "=== DryRun Execution Plan ==="
        Write-Output "Profile chain       : $($mergedProfile.chain -join ' -> ')"
        Write-Output "Remove Appx count   : $($mergedProfile.remove_appx.Count)"
        Write-Output "  $($mergedProfile.remove_appx -join ', ')"
        Write-Output "Optional features   : $($mergedProfile.enable_features.Count)"
        if ($mergedProfile.enable_features.Count -gt 0) {
            Write-Output "  $($mergedProfile.enable_features -join ', ')"
        }
        Write-Output "Disabled features   : $($mergedProfile.disable_features.Count)"
        if ($mergedProfile.disable_features.Count -gt 0) {
            Write-Output "  $($mergedProfile.disable_features -join ', ')"
        }
        Write-Output "Disabled services   : $($mergedProfile.disable_services.Count)"
        if ($mergedProfile.disable_services.Count -gt 0) {
            Write-Output "  $($mergedProfile.disable_services -join ', ')"
        }
        Write-Output "Scheduled tasks off : $($mergedProfile.disable_scheduled_tasks.Count)"
        if ($mergedProfile.disable_scheduled_tasks.Count -gt 0) {
            Write-Output "  $($mergedProfile.disable_scheduled_tasks -join ', ')"
        }
        Write-Output "Drivers (.inf)      : boot=$bootDriversCount, install=$installDriversCount"
        if ($null -ne $mergedProfile.branding) {
            $b = $mergedProfile.branding
            $wpExists = if ($null -ne $b.PSObject.Properties["wallpaper_file"]) { Test-Path -LiteralPath (Join-Path $context.RepoRoot ([string]$b.wallpaper_file)) -PathType Leaf } else { $false }
            $lsExists = if ($null -ne $b.PSObject.Properties["lockscreen_file"]) { Test-Path -LiteralPath (Join-Path $context.RepoRoot ([string]$b.lockscreen_file)) -PathType Leaf } else { $false }
            $logoExists = if ($null -ne $b.PSObject.Properties["oem_logo_file"]) { Test-Path -LiteralPath (Join-Path $context.RepoRoot ([string]$b.oem_logo_file)) -PathType Leaf } else { $false }
            Write-Output "Branding            : enabled=$($b.enabled), dark_mode=$($b.dark_mode), clean_taskbar=$($b.clean_taskbar)"
            Write-Output "  OEM Model         : $($b.oem_model)"
            Write-Output "  Assets            : wallpaper=$wpExists, lockscreen=$lsExists, oemlogo=$logoExists"
        }
        Write-Output "Registry tweaks     : $($mergedProfile.registry_tweaks.Count)"
        foreach ($tweak in $mergedProfile.registry_tweaks) {
            if ($tweak.action -eq "delete") {
                Write-Output "  [$($tweak.hive)] DELETE $($tweak.path)\$($tweak.name)"
            } else {
                Write-Output "  [$($tweak.hive)] $($tweak.path)\$($tweak.name) = $($tweak.value) ($($tweak.type))"
            }
        }
        $cachedInstallers = if (Test-Path -LiteralPath $InstallersPath -PathType Container) {
            @(Get-ChildItem -LiteralPath $InstallersPath -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @(".exe", ".msi", ".msixbundle", ".msix") }).Count
        } else { 0 }
        Write-Output "Offline installers  : bundle=$([bool]$BundleOfflineApps), configured=$($mergedProfile.offline_installers.Count), cached=$cachedInstallers"
        Write-Output "Winget packages     : $($effectivePackages.Count)"
        Write-Output "  $($effectivePackages -join ', ')"
        Write-Output "Staged autounattend : $(Join-Path $context.ExtractDir 'autounattend.xml')"
        Write-Output "Staged OEM payload  : $(Join-Path $context.ExtractDir '$OEM$\$1\Base11')"
        Write-Output "Image compression   : $(if ($UseEsd) { 'ESD (/Compress:recovery, slower, smaller ISO)' } else { 'WIM (default, faster build)' })"
        Write-Output "Environment ready   : $($envResult.Passed)"
        Write-Output ""
        Write-BuildProgress -Stage 4 -Percent 100 -Message "DryRun complete. No images were mounted or modified."
        $exitCode = 0
    } else {
        # Step 3: Mount ISO, extract, export target edition, mount offline WIM (Stage 2: 15% -> 45%)
        Mount-AndPrepareImage -Context $context

        # Step 4: Apply offline tweaks (Stage 3: 45% -> 80%)
        Invoke-ApplyTweaks -Context $context -MergedProfile $mergedProfile

        # Step 5: Commit and unmount WIM image (Stage 4: 80% -> 88%)
        Dismount-AndCommitImage -Context $context

        # Step 5b: Inject boot drivers into boot.wim index 2 if present
        Invoke-InjectBootDrivers -Context $context -BootWimIndex 2

        # Step 5c: Optional recovery ESD compression
        if ($UseEsd) {
            Convert-WimToEsd -Context $context
        }

        # Step 6: Stage unattended files and build dual-boot ISO (Stage 4: 88% -> 100%)
        Invoke-BuildIso -Context $context -MergedProfile $mergedProfile

        Write-Output ""
        Write-Output "Build completed successfully."
        $exitCode = 0
    }
} catch {
    Write-Error "Build failed: $($_.Exception.Message)"
    $exitCode = 1
} finally {
    if (-not $DryRun) {
        Invoke-SafeCleanup -Context $context
    }
    if ($transcriptStarted) {
        try {
            Stop-Transcript | Out-Null
        } catch {
            Write-Warning "Failed to stop transcript cleanly."
        }
    }
}

exit $exitCode
