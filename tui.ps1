<#
.SYNOPSIS
    Pure PowerShell interactive TUI for base11 v0.6.1.
.DESCRIPTION
    Provides an arrow-key and spacebar console interface with ANSI styling,
    Unicode box-drawing chrome (encoded as pure ASCII char constants for
    PowerShell 5.1 safety), step breadcrumbs, no external dependencies,
    and live progress bar rendering driven by [STAGE X/4][YY%] output from build.ps1.
#>
[CmdletBinding()]
param(
    [string]$WorkDir = "$PSScriptRoot\work"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

try {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $host.UI.RawUI.WindowTitle = "base11 // Windows 11 26H2 Builder"
} catch {}

# Load shared helpers
. (Join-Path $PSScriptRoot "src\Check-Environment.ps1")
. (Join-Path $PSScriptRoot "src\Apply-Tweaks.ps1")

[void](Set-Base11ConsoleFont -FontSize 16)

$ESC         = [char]27
$AnsiReset   = "$ESC[0m"
$AnsiBold    = "$ESC[1m"
$AnsiDim     = "$ESC[2m"
$AnsiCyan    = "$ESC[36m"
$AnsiBlue    = "$ESC[94m"
$AnsiGreen   = "$ESC[92m"
$AnsiYellow  = "$ESC[93m"
$AnsiRed     = "$ESC[91m"
$AnsiWhite   = "$ESC[97m"
$AnsiInverse = "$ESC[7m"

# Pure-ASCII Unicode glyph constants (safe on Windows PowerShell 5.1 regardless of BOM)
$G_TL    = [string][char]0x2554
$G_TR    = [string][char]0x2557
$G_BL    = [string][char]0x255A
$G_BR    = [string][char]0x255D
$G_DH    = [string][char]0x2550
$G_DV    = [string][char]0x2551
$G_STL   = [string][char]0x250C
$G_STR   = [string][char]0x2510
$G_SBL   = [string][char]0x2514
$G_SBR   = [string][char]0x2518
$G_SH    = [string][char]0x2500
$G_SV    = [string][char]0x2502
$G_DOT   = [string][char]0x25CF
$G_BULL  = [string][char]0x2022
$G_PTR   = [string][char]0x25B8
$G_CHK   = [string][char]0x2713
$G_X     = [string][char]0x2715
$G_SEP   = [string][char]0x203A
$G_UP    = [string][char]0x2191
$G_DN    = [string][char]0x2193
$G_FULL  = [string][char]0x2588
$G_EMPTY = [string][char]0x2591
$G_SPIN  = @(
    [string][char]0x280B, [string][char]0x2819, [string][char]0x2839, [string][char]0x2838,
    [string][char]0x283C, [string][char]0x2834, [string][char]0x2826, [string][char]0x2827,
    [string][char]0x2807, [string][char]0x280F
)
$script:TuiSpinIdx = 0
$script:TuiDismActive = $false

function Format-Truncate {
    param(
        [AllowNull()][string]$Value,
        [int]$MaxLength = 50
    )
    if ([string]::IsNullOrEmpty($Value)) { return "" }
    if ($Value.Length -le $MaxLength) { return $Value }
    return ($Value.Substring(0, $MaxLength - 3) + "...")
}

function Write-Banner {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath,
        [int]$ActiveStep = 0
    )

    try { Clear-Host } catch {}
    $adminBadge = if ($IsAdmin) { "${AnsiGreen}[$G_DOT ADMIN]${AnsiReset}" } else { "${AnsiYellow}[$G_DOT STANDARD]${AnsiReset}" }
    $adkBadge   = if (-not [string]::IsNullOrWhiteSpace($OscdimgPath)) { "${AnsiGreen}[$G_DOT ADK READY]${AnsiReset}" } else { "${AnsiRed}[$G_DOT ADK MISSING]${AnsiReset}" }

    $instDir = Join-Path $PSScriptRoot "installers"
    $cachedOffline = if (Test-Path -LiteralPath $instDir -PathType Container) {
        @(Get-ChildItem -LiteralPath $instDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @(".exe", ".msi", ".msixbundle", ".msix") }).Count
    } else { 0 }
    $offlineBadge = if ($cachedOffline -gt 0) {
        "${AnsiCyan}[$G_DOT $cachedOffline OFFLINE APPS]${AnsiReset}"
    } else {
        "${AnsiDim}[$G_DOT 0 OFFLINE APPS]${AnsiReset}"
    }

    $innerW = 70
    $sBar = $G_SH * $innerW

    Write-Base11Logo -Version "0.8.0" -Subtitle "Windows 11 26H2 Interactive TUI  //  KienPC1234/base11"
    Write-Host "   $adminBadge   $adkBadge   $offlineBadge"
    Write-Host ""

    if ($ActiveStep -gt 0) {
        $steps = @("ISO", "Edition", "Profile", "Packages", "Options", "Confirm")
        $crumb = for ($i = 0; $i -lt $steps.Count; $i++) {
            $num = $i + 1
            if ($num -eq $ActiveStep) {
                "${AnsiCyan}${AnsiBold}[$num $($steps[$i])]${AnsiReset}"
            } elseif ($num -lt $ActiveStep) {
                "${AnsiGreen}$G_CHK $($steps[$i])${AnsiReset}"
            } else {
                "${AnsiDim}$num $($steps[$i])${AnsiReset}"
            }
        }
        Write-Host ("   " + ($crumb -join "  ${AnsiDim}$G_SEP${AnsiReset}  "))
        Write-Host "  ${AnsiDim}$sBar${AnsiReset}"
        Write-Host ""
    }
}

function Write-SectionHeader {
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [string]$RightNote = ""
    )
    $innerW = 68
    $label = " $Title "
    $note = if ([string]::IsNullOrWhiteSpace($RightNote)) { "" } else { " $RightNote " }
    $fill = [math]::Max(2, $innerW - $label.Length - $note.Length)
    Write-Host ("  ${AnsiCyan}$G_STL$G_SH${AnsiReset}${AnsiWhite}${AnsiBold}$label${AnsiReset}${AnsiDim}" + ($G_SH * $fill) + "$note${AnsiReset}${AnsiCyan}$G_STR${AnsiReset}")
}

function Write-SectionFooter {
    $innerW = 68
    Write-Host ("  ${AnsiDim}$G_SBL" + ($G_SH * $innerW) + "$G_SBR${AnsiReset}")
}

function Write-KeyHints {
    param([string]$Text)
    Write-Host ""
    Write-Host ("  ${AnsiDim}" + ($G_SH * 70) + "${AnsiReset}")
    Write-Host "   ${AnsiDim}$Text${AnsiReset}"
}

function Select-IsoFilePath {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath
    )

    $options = @(
        [pscustomobject]@{ Key = "Dialog"; Label = "Open Windows File Picker"; Desc = "Browse for a .iso file using standard dialog" },
        [pscustomobject]@{ Key = "Manual"; Label = "Enter Path Manually"; Desc = "Type or paste full path to Windows 11 ISO" },
        [pscustomobject]@{ Key = "Quit";   Label = "Exit"; Desc = "Quit base11 builder" }
    )
    $cursor = 0

    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath -ActiveStep 1
        Write-SectionHeader -Title "Select Source Windows 11 26H2 ISO" -RightNote "Step 1/6"
        Write-Host ""

        for ($i = 0; $i -lt $options.Count; $i++) {
            $o = $options[$i]
            if ($i -eq $cursor) {
                Write-Host ("   ${AnsiInverse} $G_PTR {0,-26} {1,-36} ${AnsiReset}" -f $o.Label, $o.Desc)
            } else {
                Write-Host ("     {0,-26} ${AnsiDim}{1}${AnsiReset}" -f $o.Label, $o.Desc)
            }
        }
        Write-Host ""
        Write-SectionFooter

        Write-KeyHints -Text "[$G_UP/$G_DN] Move   $G_BULL   [Enter] Select   $G_BULL   [Esc] Quit"
        $key = [Console]::ReadKey($true)

        switch ($key.Key) {
            ([ConsoleKey]::UpArrow)   { $cursor = if ($cursor -le 0) { $options.Count - 1 } else { $cursor - 1 } }
            ([ConsoleKey]::DownArrow) { $cursor = if ($cursor -ge ($options.Count - 1)) { 0 } else { $cursor + 1 } }
            ([ConsoleKey]::Escape)    { return $null }
            ([ConsoleKey]::Enter) {
                $choice = $options[$cursor].Key
                if ($choice -eq "Quit") { return $null }
                if ($choice -eq "Dialog") {
                    try {
                        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
                        $dialog = New-Object System.Windows.Forms.OpenFileDialog
                        $dialog.Title = "Select Windows 11 26H2 ISO"
                        $dialog.Filter = "ISO Images (*.iso)|*.iso|All Files (*.*)|*.*"
                        $dialog.Multiselect = $false
                        if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
                            return $dialog.FileName
                        }
                        continue
                    } catch {
                        Write-Host ""
                        Write-Host "   ${AnsiYellow}WinForms dialog unavailable. Falling back to manual input.${AnsiReset}"
                    }
                }
                Write-Host ""
                $manualPath = Read-Host "   ISO path (Enter to cancel)"
                if ([string]::IsNullOrWhiteSpace($manualPath)) { return $null }
                $trimmed = $manualPath.Trim('"').Trim("'")
                if (-not (Test-Path -LiteralPath $trimmed -PathType Leaf)) {
                    Write-Host "   ${AnsiYellow}Warning: file does not exist yet (DryRun still allowed): $trimmed${AnsiReset}"
                    Start-Sleep -Milliseconds 1200
                }
                return $trimmed
            }
        }
    }
}

function Select-EditionMenu {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath,
        [Parameter(Mandatory = $true)][string]$ProfilesDir
    )

    $editionsFile = Join-Path $ProfilesDir "editions.json"
    $editions = @()
    if (Test-Path -LiteralPath $editionsFile -PathType Leaf) {
        $edCfg = Get-Content -LiteralPath $editionsFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $editions = @($edCfg.editions)
    }
    if ($editions.Count -eq 0) {
        return "Windows 11 Pro"
    }

    $cursor = 0
    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath -ActiveStep 2
        Write-SectionHeader -Title "Select Windows 11 Edition (Generic Install Key)" -RightNote "Step 2/6"
        Write-Host ""

        for ($i = 0; $i -lt $editions.Count; $i++) {
            $ed = $editions[$i]
            if ($i -eq $cursor) {
                Write-Host ("   ${AnsiInverse} $G_PTR {0,-34} {1,-24} ${AnsiReset}" -f $ed.name, $ed.edition_id)
            } else {
                Write-Host ("     {0,-34} ${AnsiDim}{1}${AnsiReset}" -f $ed.name, $ed.edition_id)
            }
        }
        Write-Host ""
        Write-Host ("     ${AnsiDim}Info: {0}${AnsiReset}" -f (Format-Truncate ([string]$editions[$cursor].description) 62))
        Write-Host ("     ${AnsiDim}Key : {0} (install-only, does not activate)${AnsiReset}" -f [string]$editions[$cursor].generic_key)
        Write-Host ""
        Write-SectionFooter

        Write-KeyHints -Text "[$G_UP/$G_DN] Move   $G_BULL   [Enter] Select   $G_BULL   [Esc] Cancel"
        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow)   { $cursor = if ($cursor -le 0) { $editions.Count - 1 } else { $cursor - 1 } }
            ([ConsoleKey]::DownArrow) { $cursor = if ($cursor -ge ($editions.Count - 1)) { 0 } else { $cursor + 1 } }
            ([ConsoleKey]::Enter)     { return [string]$editions[$cursor].name }
            ([ConsoleKey]::Escape)    { return $null }
        }
    }
}

function Select-ProfileMenu {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath,
        [Parameter(Mandatory = $true)][string]$ProfilesDir
    )

    $profileFiles = @(Get-ChildItem -LiteralPath $ProfilesDir -Filter "*.json" | Where-Object { $_.Name -ine "editions.json" } | Sort-Object Name)
    if ($profileFiles.Count -eq 0) {
        throw "No profile JSON files found in '$ProfilesDir'."
    }

    $customDir = Join-Path $ProfilesDir "custom"
    $items = [System.Collections.Generic.List[pscustomobject]]::new()
    foreach ($file in $profileFiles) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
        $merged = Get-MergedProfile -ProfileName $name -ProfilesDir $ProfilesDir
        $items.Add([pscustomobject]@{
                IsCustomPicker = $false
                Name           = $name
                ProfilePath    = ""
                Description    = $merged.description
                AppxCount      = $merged.remove_appx.Count
                TweakCount     = $merged.registry_tweaks.Count
                SvcCount       = $merged.disable_services.Count
                WingetCnt      = $merged.winget_packages.Count
                Merged         = $merged
            })
    }
    $customFilesCount = if (Test-Path -LiteralPath $customDir -PathType Container) {
        @(Get-ChildItem -LiteralPath $customDir -Filter "*.json" -File -ErrorAction SilentlyContinue).Count
    } else { 0 }
    $items.Add([pscustomobject]@{
            IsCustomPicker = $true
            Name           = "CUSTOM..."
            ProfilePath    = ""
            Description    = "Browse profiles\custom\ ($customFilesCount file(s)) or pick any external shared .json profile"
            AppxCount      = 0
            TweakCount     = 0
            SvcCount       = 0
            WingetCnt      = 0
            Merged         = $null
        })

    $cursor = 0
    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath -ActiveStep 3
        Write-SectionHeader -Title "Choose Build Profile" -RightNote "Step 3/6"
        Write-Host ""

        for ($i = 0; $i -lt $items.Count; $i++) {
            $item = $items[$i]
            $stats = if ($item.IsCustomPicker) {
                "import external .json profile"
            } else {
                ("appx:{0}  svc:{1}  tweaks:{2}  apps:{3}" -f $item.AppxCount, $item.SvcCount, $item.TweakCount, $item.WingetCnt)
            }
            if ($i -eq $cursor) {
                Write-Host ("   ${AnsiInverse} $G_PTR {0,-10}  {1,-44} ${AnsiReset}" -f $item.Name.ToUpper(), $stats)
            } else {
                Write-Host ("     {0,-10}  ${AnsiDim}{1}${AnsiReset}" -f $item.Name.ToUpper(), $stats)
            }
            if (-not [string]::IsNullOrWhiteSpace($item.Description)) {
                Write-Host ("                 ${AnsiDim}{0}${AnsiReset}" -f $item.Description)
            }
            Write-Host ""
        }
        Write-SectionFooter

        Write-KeyHints -Text "[$G_UP/$G_DN] Move   $G_BULL   [Enter] Select   $G_BULL   [Esc] Cancel"
        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow)   { $cursor = if ($cursor -le 0) { $items.Count - 1 } else { $cursor - 1 } }
            ([ConsoleKey]::DownArrow) { $cursor = if ($cursor -ge ($items.Count - 1)) { 0 } else { $cursor + 1 } }
            ([ConsoleKey]::Escape)    { return $null }
            ([ConsoleKey]::Enter) {
                $sel = $items[$cursor]
                if (-not $sel.IsCustomPicker) {
                    return [pscustomobject]@{ Merged = $sel.Merged; ProfilePath = "" }
                }
                $customJson = $null
                try {
                    Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
                    $dlg = New-Object System.Windows.Forms.OpenFileDialog
                    $dlg.Title = "Select Custom Base11 Profile JSON"
                    $dlg.Filter = "Profile JSON (*.json)|*.json|All Files (*.*)|*.*"
                    $dlg.InitialDirectory = if (Test-Path -LiteralPath $customDir -PathType Container) { $customDir } else { $ProfilesDir }
                    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
                        $customJson = $dlg.FileName
                    }
                } catch {
                    $customJson = Read-Host "   Custom profile .json path"
                }
                if (-not [string]::IsNullOrWhiteSpace($customJson) -and (Test-Path -LiteralPath $customJson -PathType Leaf)) {
                    try {
                        $loaded = Get-MergedProfile -ProfileName $customJson -ProfilesDir $ProfilesDir
                        return [pscustomobject]@{ Merged = $loaded; ProfilePath = $customJson }
                    } catch {
                        Write-Host "   ${AnsiRed}Invalid profile JSON: $($_.Exception.Message)${AnsiReset}"
                        Start-Sleep -Milliseconds 1800
                    }
                }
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
        return [pscustomobject]@{ SelectedPackages = @(); Changed = $false }
    }

    $checked = [bool[]]::new($packages.Count)
    for ($i = 0; $i -lt $packages.Count; $i++) { $checked[$i] = $true }

    $cursor = 0
    while ($true) {
        $selectedCount = @($checked | Where-Object { $_ }).Count
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath -ActiveStep 4
        Write-SectionHeader -Title "Customize Winget Packages" -RightNote "$selectedCount/$($packages.Count) selected"
        Write-Host ""

        for ($i = 0; $i -lt $packages.Count; $i++) {
            $mark = if ($checked[$i]) { "${AnsiGreen}[$G_CHK]${AnsiReset}" } else { "${AnsiDim}[ ]${AnsiReset}" }
            $rawMark = if ($checked[$i]) { "[$G_CHK]" } else { "[ ]" }
            if ($i -eq $cursor) {
                Write-Host ("   ${AnsiInverse} $G_PTR {0} {1,-48} ${AnsiReset}" -f $rawMark, $packages[$i])
            } else {
                Write-Host ("     $mark $($packages[$i])")
            }
        }
        Write-Host ""
        Write-SectionFooter

        Write-KeyHints -Text "[$G_UP/$G_DN] Move  [Space] Toggle  [A] All  [N] None  [Enter] Next  [Esc] Cancel"
        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow)   { $cursor = if ($cursor -le 0) { $packages.Count - 1 } else { $cursor - 1 } }
            ([ConsoleKey]::DownArrow) { $cursor = if ($cursor -ge ($packages.Count - 1)) { 0 } else { $cursor + 1 } }
            ([ConsoleKey]::Spacebar)  { $checked[$cursor] = -not $checked[$cursor] }
            ([ConsoleKey]::A)         { for ($i = 0; $i -lt $checked.Count; $i++) { $checked[$i] = $true } }
            ([ConsoleKey]::N)         { for ($i = 0; $i -lt $checked.Count; $i++) { $checked[$i] = $false } }
            ([ConsoleKey]::Escape)    { return $null }
            ([ConsoleKey]::Enter) {
                $selected = [System.Collections.Generic.List[string]]::new()
                $changed = $false
                for ($i = 0; $i -lt $packages.Count; $i++) {
                    if ($checked[$i]) { $selected.Add([string]$packages[$i]) } else { $changed = $true }
                }
                return [pscustomobject]@{ SelectedPackages = $selected.ToArray(); Changed = $changed }
            }
        }
    }
}

function Select-BuildOptions {
    param(
        [Parameter(Mandatory = $true)][bool]$IsAdmin,
        [AllowNull()][string]$OscdimgPath
    )

    $modeOptions = @(
        [pscustomobject]@{ Mode = "Build";  UseEsd = $false; BundleOffline = $true;  Label = "Build ISO (WIM + Offline Apps)"; Desc = "Fast build + bundle Firefox/7-Zip/VCRedist offline" },
        [pscustomobject]@{ Mode = "Build";  UseEsd = $false; BundleOffline = $false; Label = "Build ISO (WIM standard)";       Desc = "Fastest build (apps via winget at first logon)" },
        [pscustomobject]@{ Mode = "Build";  UseEsd = $true;  BundleOffline = $true;  Label = "Build ISO (ESD + Offline Apps)"; Desc = "Smallest ISO (/Compress:recovery) + offline apps" },
        [pscustomobject]@{ Mode = "DryRun"; UseEsd = $false; BundleOffline = $false; Label = "DryRun (Validate Only)";         Desc = "Check prerequisites & print plan without mounting" }
    )
    $cursor = 0

    while ($true) {
        Write-Banner -IsAdmin $IsAdmin -OscdimgPath $OscdimgPath -ActiveStep 5
        Write-SectionHeader -Title "Execution Mode & Compression" -RightNote "Step 5/6"
        Write-Host ""

        for ($i = 0; $i -lt $modeOptions.Count; $i++) {
            $m = $modeOptions[$i]
            if ($i -eq $cursor) {
                Write-Host ("   ${AnsiInverse} $G_PTR {0,-32} {1,-36} ${AnsiReset}" -f $m.Label, (Format-Truncate $m.Desc 36))
            } else {
                Write-Host ("     {0,-32} ${AnsiDim}{1}${AnsiReset}" -f $m.Label, $m.Desc)
            }
        }
        Write-Host ""
        Write-SectionFooter

        Write-KeyHints -Text "[$G_UP/$G_DN] Move   $G_BULL   [Enter] Select   $G_BULL   [Esc] Cancel"
        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            ([ConsoleKey]::UpArrow)   { $cursor = if ($cursor -le 0) { $modeOptions.Count - 1 } else { $cursor - 1 } }
            ([ConsoleKey]::DownArrow) { $cursor = if ($cursor -ge ($modeOptions.Count - 1)) { 0 } else { $cursor + 1 } }
            ([ConsoleKey]::Enter)     { return $modeOptions[$cursor] }
            ([ConsoleKey]::Escape)    { return $null }
        }
    }
}

function Render-ProgressBar {
    param(
        [Parameter(Mandatory = $true)][int]$Stage,
        [Parameter(Mandatory = $true)][int]$Percent,
        [Parameter(Mandatory = $true)][string]$Message
    )

    if ($script:TuiDismActive) {
        try { [Console]::WriteLine("") } catch {}
        $script:TuiDismActive = $false
    }
    $barWidth = 30
    $clamped = [math]::Max(0, [math]::Min(100, $Percent))
    $filled = [int][math]::Floor(($clamped / 100.0) * $barWidth)
    $empty = $barWidth - $filled
    $bar = ("${AnsiGreen}" + ($G_FULL * $filled) + "${AnsiDim}" + ($G_EMPTY * $empty) + "${AnsiReset}")
    $icon = if ($clamped -ge 100) { "${AnsiGreen}$G_CHK${AnsiReset}" } else { "${AnsiCyan}$($G_SPIN[$script:TuiSpinIdx % $G_SPIN.Count])${AnsiReset}" }
    $script:TuiSpinIdx++
    Write-Host ("  $icon ${AnsiCyan}[STAGE {0}/4]{AnsiReset} [{1}] {2,3}%  {3}" -f $Stage, $bar, $clamped, $Message)
}

function Render-DismSubProgress {
    param(
        [Parameter(Mandatory = $true)][int]$Percent,
        [Parameter(Mandatory = $true)][string]$Label
    )

    $barWidth = 24
    $clamped = [math]::Max(0, [math]::Min(100, $Percent))
    $filled = [int][math]::Floor(($clamped / 100.0) * $barWidth)
    $empty = $barWidth - $filled
    $bar = ("${AnsiBlue}" + ($G_FULL * $filled) + "${AnsiDim}" + ($G_EMPTY * $empty) + "${AnsiReset}")
    $icon = if ($clamped -ge 100) { "${AnsiGreen}$G_CHK${AnsiReset}" } else { "${AnsiCyan}$($G_SPIN[$script:TuiSpinIdx % $G_SPIN.Count])${AnsiReset}" }
    $script:TuiSpinIdx++
    $lineText = ("`r    $icon [DISM] [{0}] {1,3}%  {2,-34}" -f $bar, $clamped, (Format-Truncate $Label 34))
    try {
        [Console]::Write($lineText)
        if ($clamped -ge 100) {
            [Console]::WriteLine("")
            $script:TuiDismActive = $false
        } else {
            $script:TuiDismActive = $true
        }
    } catch {
        Write-Host $lineText.TrimStart("`r")
    }
}

function Invoke-Tui {
    $cursorWasVisible = $true
    try {
        $cursorWasVisible = [Console]::CursorVisible
        [Console]::CursorVisible = $false
    } catch {}

    try {
        $isAdmin = Test-IsAdministrator
        $oscdimgPath = Find-OscdimgPath
        $profilesDir = Join-Path $PSScriptRoot "profiles"

        $isoPath = Select-IsoFilePath -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
        if ([string]::IsNullOrWhiteSpace($isoPath)) { return 0 }

        $selectedEdition = Select-EditionMenu -IsAdmin $isAdmin -OscdimgPath $oscdimgPath -ProfilesDir $profilesDir
        if ([string]::IsNullOrWhiteSpace($selectedEdition)) { return 0 }

        $profileSelection = Select-ProfileMenu -IsAdmin $isAdmin -OscdimgPath $oscdimgPath -ProfilesDir $profilesDir
        if ($null -eq $profileSelection) { return 0 }
        $mergedProfile = $profileSelection.Merged
        $selectedProfilePath = $profileSelection.ProfilePath

        $pkgResult = Select-WingetPackages -IsAdmin $isAdmin -OscdimgPath $oscdimgPath -MergedProfile $mergedProfile
        if ($null -eq $pkgResult) { return 0 }

        $opts = Select-BuildOptions -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
        if ($null -eq $opts) { return 0 }

        $customPackagesPath = ""
        if ($pkgResult.Changed) {
            if (-not (Test-Path -LiteralPath $WorkDir)) {
                New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null
            }
            $customPackagesPath = Join-Path $WorkDir "custom_packages.json"
            [ordered]@{
                profile         = $mergedProfile.name
                generated_at    = (Get-Date -Format "o")
                winget_packages = @($pkgResult.SelectedPackages)
            } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $customPackagesPath -Encoding UTF8
        }

        $outputPath = Join-Path $PSScriptRoot ("output\Base11_26H2_{0}.iso" -f $mergedProfile.name)

        $boxBar = $G_SH * 68
        Write-Banner -IsAdmin $isAdmin -OscdimgPath $oscdimgPath -ActiveStep 6
        Write-Host "  ${AnsiWhite}${AnsiBold}Confirm Build Configuration${AnsiReset}"
        Write-Host ""
        Write-Host "  $G_STL$boxBar$G_STR" -ForegroundColor DarkGray
        Write-Host ("  $G_SV  Source ISO   : {0,-50} $G_SV" -f (Format-Truncate ([System.IO.Path]::GetFileName($isoPath)) 50))
        Write-Host ("  $G_SV  Edition      : {0,-50} $G_SV" -f (Format-Truncate $selectedEdition 50))
        Write-Host ("  $G_SV  Profile      : {0,-50} $G_SV" -f (Format-Truncate "$($mergedProfile.name) ($($mergedProfile.chain -join ' -> '))" 50))
        Write-Host ("  $G_SV  Mode         : {0,-50} $G_SV" -f (Format-Truncate "$($opts.Mode) / $(if ($opts.UseEsd) { 'ESD recovery' } else { 'WIM standard' })" 50))
        Write-Host ("  $G_SV  Winget Apps  : {0,-50} $G_SV" -f (Format-Truncate "$($pkgResult.SelectedPackages.Count) selected$(if ($pkgResult.Changed) { ' (custom)' } else { ' (profile default)' })" 50))
        Write-Host ("  $G_SV  Output ISO   : {0,-50} $G_SV" -f (Format-Truncate ([System.IO.Path]::GetFileName($outputPath)) 50))
        Write-Host "  $G_SBL$boxBar$G_SBR" -ForegroundColor DarkGray
        Write-Host ""
        Write-KeyHints -Text "Y Start Build   $G_BULL   N / Esc Cancel"

        $confirm = [Console]::ReadKey($true)
        if ($confirm.Key -ne [ConsoleKey]::Y) {
            return 0
        }

        $buildScript = Join-Path $PSScriptRoot "build.ps1"
        $buildArgs = @{
            IsoPath    = $isoPath
            Profile    = $mergedProfile.name
            Edition    = $selectedEdition
            WorkDir    = $WorkDir
            OutputPath = $outputPath
        }
        if (-not [string]::IsNullOrWhiteSpace($selectedProfilePath)) { $buildArgs.ProfilePath = $selectedProfilePath }
        if (-not [string]::IsNullOrWhiteSpace($customPackagesPath)) { $buildArgs.CustomPackagesPath = $customPackagesPath }
        if ($opts.Mode -eq "DryRun") { $buildArgs.DryRun = $true }
        if ($opts.UseEsd) { $buildArgs.UseEsd = $true }
        if ($opts.BundleOffline) { $buildArgs.BundleOfflineApps = $true }

        Write-Banner -IsAdmin $isAdmin -OscdimgPath $oscdimgPath
        Write-Host "  ${AnsiWhite}${AnsiBold}Build Progress${AnsiReset}"
        Write-Host ""

        $global:LASTEXITCODE = 0
        $stagePattern = '^\[STAGE (\d+)/4\]\[(\d+)%\]\s*(.*)$'
        $dismPattern  = '^\[DISM_PCT\]\[(\d+)\]\[(.*)\]$'
        & $buildScript @buildArgs *>&1 | ForEach-Object {
            $line = [string]$_
            if ($line -match $dismPattern) {
                Render-DismSubProgress -Percent ([int]$Matches[1]) -Label $Matches[2]
            } elseif ($line -match $stagePattern) {
                Render-ProgressBar -Stage ([int]$Matches[1]) -Percent ([int]$Matches[2]) -Message $Matches[3]
            } else {
                if ($script:TuiDismActive) {
                    try { [Console]::WriteLine("") } catch {}
                    $script:TuiDismActive = $false
                }
                if ($line -match '^WARNING:') {
                    Write-Host "   ${AnsiYellow}$line${AnsiReset}"
                } elseif ($line -match '^\[OK\]') {
                    Write-Host "   ${AnsiGreen}$line${AnsiReset}"
                } else {
                    Write-Host "   ${AnsiDim}$line${AnsiReset}"
                }
            }
        }
        if ($script:TuiDismActive) {
            try { [Console]::WriteLine("") } catch {}
            $script:TuiDismActive = $false
        }
        $lastExit = $LASTEXITCODE

        Write-Host ""
        if ($lastExit -eq 0) {
            Write-Host "  ${AnsiGreen}${AnsiBold}$G_CHK Completed successfully (exit code 0).${AnsiReset}"
        } else {
            Write-Host "  ${AnsiRed}${AnsiBold}$G_X Failed (exit code $lastExit). Inspect logs/ for details.${AnsiReset}"
        }

        return $lastExit
    } finally {
        try { [Console]::CursorVisible = $cursorWasVisible } catch {}
    }
}

$exitCode = Invoke-Tui
exit $exitCode
