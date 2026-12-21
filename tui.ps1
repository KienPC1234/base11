<#
.SYNOPSIS
    Pure PowerShell interactive TUI for base11 v0.2.0.
.DESCRIPTION
    Provides an arrow-key and spacebar console interface with ANSI styling,
    no external dependencies, and live progress bar rendering driven by
    [STAGE X/4][YY%] output from build.ps1.
#>
[CmdletBinding()]
param(
    [string]$WorkDir = "$PSScriptRoot\work"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Load shared helpers
. (Join-Path $PSScriptRoot "src\Check-Environment.ps1")
. (Join-Path $PSScriptRoot "src\Apply-Tweaks.ps1")

$ESC = [char]27
$AnsiReset   = "$ESC[0m"
$AnsiBold    = "$ESC[1m"
$AnsiDim     = "$ESC[2m"
$AnsiCyan    = "$ESC[36m"
$AnsiGreen   = "$ESC[32m"
$AnsiYellow  = "$ESC[33m"
$AnsiRed     = "$ESC[31m"
$AnsiInverse = "$ESC[7m"

function Write-Banner {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath
    )

    Clear-Host
    $adminBadge = if ($IsAdmin) { "${AnsiGreen}ADMIN${AnsiReset}" } else { "${AnsiYellow}STANDARD${AnsiReset}" }
    $adkBadge = if (-not [string]::IsNullOrWhiteSpace($OscdimgPath)) { "${AnsiGreen}READY${AnsiReset}" } else { "${AnsiYellow}MISSING${AnsiReset}" }

    Write-Host "${AnsiCyan}${AnsiBold}====================================================================${AnsiReset}"
    Write-Host "${AnsiCyan}${AnsiBold}  BASE11 // Windows 11 26H2 Builder v0.4.1${AnsiReset}"
    Write-Host "${AnsiCyan}${AnsiBold}====================================================================${AnsiReset}"
    Write-Host "  Privileges: $adminBadge    |    Windows ADK (oscdimg): $adkBadge"
    Write-Host "${AnsiDim}--------------------------------------------------------------------${AnsiReset}"
    Write-Host ""
}

function Select-IsoFilePath {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath
    )

    Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath
    Write-Host "${AnsiBold}[1/5] Select Source Windows 11 ISO${AnsiReset}"
    Write-Host ""
    Write-Host "  [1] Open file picker dialog (WinForms)"
    Write-Host "  [2] Type or paste ISO path manually"
    Write-Host "  [Q] Quit"
    Write-Host ""

    while ($true) {
        Write-Host -NoNewline "  Choose option [1/2/Q]: "
        $key = [Console]::ReadKey($true)
        Write-Host $key.KeyChar

        if ($key.Key -eq [ConsoleKey]::Q) {
            return $null
        }

        if ($key.KeyChar -eq "1") {
            try {
                Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
                $dialog = New-Object System.Windows.Forms.OpenFileDialog
                $dialog.Title = "Select Windows 11 26H2 ISO"
                $dialog.Filter = "ISO Images (*.iso)|*.iso|All Files (*.*)|*.*"
                $dialog.Multiselect = $false
                if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
                    return $dialog.FileName
                }
                Write-Host "  ${AnsiYellow}Dialog cancelled. Choose again or enter path manually.${AnsiReset}"
                continue
            } catch {
                Write-Host "  ${AnsiYellow}WinForms unavailable ($($_.Exception.Message)). Switching to manual input.${AnsiReset}"
                $key = $null
            }
        }

        if ($null -eq $key -or $key.KeyChar -eq "2") {
            Write-Host ""
            $manualPath = Read-Host "  Enter ISO path (or press Enter to cancel)"
            if ([string]::IsNullOrWhiteSpace($manualPath)) {
                return $null
            }
            return $manualPath.Trim('"').Trim("'")
        }
    }
}

function Select-ProfileMenu {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath,
        [Parameter(Mandatory = $true)][string]$ProfilesDir
    )

    $profileFiles = @(Get-ChildItem -LiteralPath $ProfilesDir -Filter "*.json" | Sort-Object Name)
    if ($profileFiles.Count -eq 0) {
        throw "No profile JSON files found in '$ProfilesDir'."
    }

    $items = [System.Collections.Generic.List[pscustomobject]]::new()
    foreach ($file in $profileFiles) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
        $merged = Get-MergedProfile -ProfileName $name -ProfilesDir $ProfilesDir
        $items.Add([pscustomobject]@{
                Name        = $name
                Description = $merged.description
                AppxCount   = $merged.remove_appx.Count
                TweakCount  = $merged.registry_tweaks.Count
                FeatureCnt  = $merged.enable_features.Count
                WingetCnt   = $merged.winget_packages.Count
                Merged      = $merged
            })
    }

    $selectedIndex = 0
    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath
        Write-Host "${AnsiBold}[2/5] Select Profile${AnsiReset}  ${AnsiDim}(Up/Down to move, Enter to select, Esc to cancel)${AnsiReset}"
        Write-Host ""

        for ($i = 0; $i -lt $items.Count; $i++) {
            $item = $items[$i]
            $summary = "appx=$($item.AppxCount) | features=$($item.FeatureCnt) | tweaks=$($item.TweakCount) | winget=$($item.WingetCnt)"
            if ($i -eq $selectedIndex) {
                Write-Host ("  ${AnsiInverse} > {0,-8} {1} ${AnsiReset}" -f $item.Name, $summary)
            } else {
                Write-Host ("    {0,-8} {1}" -f $item.Name, "${AnsiDim}$summary${AnsiReset}")
            }
            if (-not [string]::IsNullOrWhiteSpace($item.Description)) {
                Write-Host ("             ${AnsiDim}{0}${AnsiReset}" -f $item.Description)
            }
        }

        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow) {
                $selectedIndex = if ($selectedIndex -le 0) { $items.Count - 1 } else { $selectedIndex - 1 }
            }
            ([ConsoleKey]::DownArrow) {
                $selectedIndex = if ($selectedIndex -ge ($items.Count - 1)) { 0 } else { $selectedIndex + 1 }
            }
            ([ConsoleKey]::Enter) {
                return $items[$selectedIndex].Merged
            }
            ([ConsoleKey]::Escape) {
                return $null
            }
        }
    }
}

function Select-WingetPackages {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath,
        [Parameter(Mandatory = $true)][pscustomobject]$MergedProfile
    )

    $packages = @($MergedProfile.winget_packages)
    if ($packages.Count -eq 0) {
        return [pscustomobject]@{
            SelectedPackages = @()
            Changed          = $false
        }
    }

    $checked = [bool[]]::new($packages.Count)
    for ($i = 0; $i -lt $packages.Count; $i++) {
        $checked[$i] = $true
    }

    $cursor = 0
    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath
        Write-Host "${AnsiBold}[3/5] Customize Winget Packages (${AnsiCyan}$($MergedProfile.name)${AnsiReset}${AnsiBold})${AnsiReset}"
        Write-Host "${AnsiDim}  Up/Down: move | Space: toggle | A: select all | N: clear all | Enter: continue | Esc: cancel${AnsiReset}"
        Write-Host ""

        for ($i = 0; $i -lt $packages.Count; $i++) {
            $mark = if ($checked[$i]) { "[x]" } else { "[ ]" }
            $line = " $mark $($packages[$i])"
            if ($i -eq $cursor) {
                Write-Host "  ${AnsiInverse} >$line ${AnsiReset}"
            } else {
                Write-Host "   $line"
            }
        }

        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow) {
                $cursor = if ($cursor -le 0) { $packages.Count - 1 } else { $cursor - 1 }
            }
            ([ConsoleKey]::DownArrow) {
                $cursor = if ($cursor -ge ($packages.Count - 1)) { 0 } else { $cursor + 1 }
            }
            ([ConsoleKey]::Spacebar) {
                $checked[$cursor] = -not $checked[$cursor]
            }
            ([ConsoleKey]::A) {
                for ($i = 0; $i -lt $checked.Count; $i++) { $checked[$i] = $true }
            }
            ([ConsoleKey]::N) {
                for ($i = 0; $i -lt $checked.Count; $i++) { $checked[$i] = $false }
            }
            ([ConsoleKey]::Enter) {
                $selected = [System.Collections.Generic.List[string]]::new()
                $changed = $false
                for ($i = 0; $i -lt $packages.Count; $i++) {
                    if ($checked[$i]) {
                        $selected.Add([string]$packages[$i])
                    } else {
                        $changed = $true
                    }
                }
                return [pscustomobject]@{
                    SelectedPackages = $selected.ToArray()
                    Changed          = $changed
                }
            }
            ([ConsoleKey]::Escape) {
                return $null
            }
        }
    }
}

function Select-RunMode {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath
    )

    $modes = @(
        [pscustomobject]@{ Key = "Build";  Label = "Build ISO";  Description = "Mount, customize offline WIM, and package bootable ISO" },
        [pscustomobject]@{ Key = "DryRun"; Label = "DryRun";     Description = "Check prerequisites and print execution plan without modifying images" }
    )
    $cursor = 0

    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath
        Write-Host "${AnsiBold}[4/5] Select Execution Mode${AnsiReset}  ${AnsiDim}(Up/Down, Enter to select, Esc to cancel)${AnsiReset}"
        Write-Host ""

        for ($i = 0; $i -lt $modes.Count; $i++) {
            $m = $modes[$i]
            if ($i -eq $cursor) {
                Write-Host ("  ${AnsiInverse} > {0,-10} - {1} ${AnsiReset}" -f $m.Label, $m.Description)
            } else {
                Write-Host ("    {0,-10} - ${AnsiDim}{1}${AnsiReset}" -f $m.Label, $m.Description)
            }
        }

        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow) {
                $cursor = if ($cursor -le 0) { $modes.Count - 1 } else { $cursor - 1 }
            }
            ([ConsoleKey]::DownArrow) {
                $cursor = if ($cursor -ge ($modes.Count - 1)) { 0 } else { $cursor + 1 }
            }
            ([ConsoleKey]::Enter) {
                return $modes[$cursor].Key
            }
            ([ConsoleKey]::Escape) {
                return $null
            }
        }
    }
}

function Render-ProgressBar {
    param(
        [Parameter(Mandatory = $true)][int]$Stage,
        [Parameter(Mandatory = $true)][int]$Percent,
        [Parameter(Mandatory = $true)][string]$Message
    )

    $barWidth = 36
    $clamped = [math]::Max(0, [math]::Min(100, $Percent))
    $filled = [int][math]::Floor(($clamped / 100.0) * $barWidth)
    $empty = $barWidth - $filled
    $bar = ("#" * $filled) + ("-" * $empty)
    Write-Host ("`r${AnsiCyan}[STAGE {0}/4]{AnsiReset} [{1}{2}{3}] {4,3}% {5}" -f $Stage, $AnsiGreen, $bar, $AnsiReset, $clamped, $Message)
}

function Invoke-Tui {
    $isAdmin = Test-IsAdministrator
    $oscdimgPath = Find-OscdimgPath
    $profilesDir = Join-Path $PSScriptRoot "profiles"

    $isoPath = Select-IsoFilePath -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
    if ([string]::IsNullOrWhiteSpace($isoPath)) {
        Write-Host "${AnsiYellow}Cancelled.${AnsiReset}"
        return 0
    }

    $mergedProfile = Select-ProfileMenu -IsAdmin $isAdmin -OscdimgPath $oscdimgPath -ProfilesDir $profilesDir
    if ($null -eq $mergedProfile) {
        Write-Host "${AnsiYellow}Cancelled.${AnsiReset}"
        return 0
    }

    $pkgResult = Select-WingetPackages -IsAdmin $isAdmin -OscdimgPath $oscdimgPath -MergedProfile $mergedProfile
    if ($null -eq $pkgResult) {
        Write-Host "${AnsiYellow}Cancelled.${AnsiReset}"
        return 0
    }

    $mode = Select-RunMode -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
    if ([string]::IsNullOrWhiteSpace($mode)) {
        Write-Host "${AnsiYellow}Cancelled.${AnsiReset}"
        return 0
    }

    Write-Banner -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
    Write-Host "${AnsiBold}Optional: ESD Compression${AnsiReset}"
    Write-Host "${AnsiDim}  Compresses install.wim -> install.esd (/Compress:recovery) to shrink ISO size.${AnsiReset}"
    Write-Host "${AnsiDim}  Takes several extra minutes. Default is No (faster first build).${AnsiReset}"
    Write-Host ""
    Write-Host -NoNewline "  Enable ESD compression? [y/N]: "
    $esdKey = [Console]::ReadKey($true)
    Write-Host $esdKey.KeyChar
    $useEsd = ($esdKey.Key -eq [ConsoleKey]::Y)

    $customPackagesPath = ""
    if ($pkgResult.Changed) {
        if (-not (Test-Path -LiteralPath $WorkDir)) {
            New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null
        }
        $customPackagesPath = Join-Path $WorkDir "custom_packages.json"
        $payload = [ordered]@{
            profile         = $mergedProfile.name
            generated_at    = (Get-Date -Format "o")
            winget_packages = @($pkgResult.SelectedPackages)
        }
        $payload | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $customPackagesPath -Encoding UTF8
    }

    $outputPath = Join-Path $PSScriptRoot ("output\Base11_26H2_{0}.iso" -f $mergedProfile.name)

    Write-Banner -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
    Write-Host "${AnsiBold}[5/5] Confirm Configuration${AnsiReset}"
    Write-Host ""
    Write-Host "  Source ISO      : $isoPath"
    Write-Host "  Profile         : $($mergedProfile.name) (chain: $($mergedProfile.chain -join ' -> '))"
    Write-Host "  Mode            : $mode"
    Write-Host "  ESD Compression : $(if ($useEsd) { 'Yes (/Compress:recovery)' } else { 'No (install.wim)' })"
    Write-Host "  Output ISO      : $outputPath"
    Write-Host "  Winget packages : $($pkgResult.SelectedPackages.Count) selected$(if ($pkgResult.Changed) { ' (custom)' } else { ' (profile default)' })"
    if ($pkgResult.SelectedPackages.Count -gt 0) {
        Write-Host "                    ${AnsiDim}$($pkgResult.SelectedPackages -join ', ')${AnsiReset}"
    }
    Write-Host ""
    Write-Host -NoNewline "  Start now? [Y/N]: "
    $confirm = [Console]::ReadKey($true)
    Write-Host $confirm.KeyChar

    if ($confirm.Key -ne [ConsoleKey]::Y) {
        Write-Host "${AnsiYellow}Aborted by user.${AnsiReset}"
        return 0
    }

    $buildScript = Join-Path $PSScriptRoot "build.ps1"
    $buildArgs = @{
        IsoPath    = $isoPath
        Profile    = $mergedProfile.name
        WorkDir    = $WorkDir
        OutputPath = $outputPath
    }
    if (-not [string]::IsNullOrWhiteSpace($customPackagesPath)) {
        $buildArgs.CustomPackagesPath = $customPackagesPath
    }
    if ($mode -eq "DryRun") {
        $buildArgs.DryRun = $true
    }
    if ($useEsd) {
        $buildArgs.UseEsd = $true
    }

    Write-Host ""
    Write-Host "${AnsiBold}Executing build.ps1...${AnsiReset}"
    Write-Host ""

    $stagePattern = '^\[STAGE (\d+)/4\]\[(\d+)%\]\s*(.*)$'
    $lastExit = 0
    & $buildScript @buildArgs 2>&1 | ForEach-Object {
        $line = [string]$_
        if ($line -match $stagePattern) {
            Render-ProgressBar -Stage ([int]$Matches[1]) -Percent ([int]$Matches[2]) -Message $Matches[3]
        } else {
            Write-Host "  $line"
        }
    }
    $lastExit = $LASTEXITCODE

    Write-Host ""
    if ($lastExit -eq 0) {
        Write-Host "${AnsiGreen}${AnsiBold}Completed with exit code 0.${AnsiReset}"
    } else {
        Write-Host "${AnsiRed}${AnsiBold}Failed with exit code $lastExit. Inspect logs/ for details.${AnsiReset}"
    }

    return $lastExit
}

$exitCode = Invoke-Tui
exit $exitCode
