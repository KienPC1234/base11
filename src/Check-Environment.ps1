[CmdletBinding()]
param()

function Write-BuildProgress {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][ValidateRange(1, 4)][int]$Stage,
        [Parameter(Mandatory = $true)][ValidateRange(0, 100)][int]$Percent,
        [Parameter(Mandatory = $true)][string]$Message
    )

    Write-Output ("[STAGE {0}/4][{1}%] {2}" -f $Stage, $Percent, $Message)
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Find-OscdimgPath {
    [CmdletBinding()]
    param(
        [string[]]$CandidatePaths = @(
            (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe"),
            (Join-Path $env:ProgramFiles "Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe")
        )
    )

    foreach ($path in $CandidatePaths) {
        if (-not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path -PathType Leaf)) {
            return $path
        }
    }

    $fromPath = Get-Command "oscdimg.exe" -ErrorAction SilentlyContinue
    if ($null -ne $fromPath) {
        return $fromPath.Source
    }

    return $null
}

function Get-VolumeFreeSpaceGB {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$TargetPath
    )

    $resolvedRoot = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($TargetPath))
    if ([string]::IsNullOrWhiteSpace($resolvedRoot)) {
        throw "Unable to determine drive root for path: $TargetPath"
    }

    $driveLetter = $resolvedRoot.TrimEnd("\", ":")
    $psDrive = Get-PSDrive -Name $driveLetter -PSProvider FileSystem -ErrorAction Stop
    return [math]::Round(($psDrive.Free / 1GB), 2)
}

function Test-BuildEnvironment {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [int]$MinFreeSpaceGB = 25,
        [switch]$AllowMissingPrerequisites
    )

    $issues = [System.Collections.Generic.List[string]]::new()

    Write-BuildProgress -Stage 1 -Percent 2 -Message "Checking administrator privileges..."
    $isAdmin = Test-IsAdministrator
    if (-not $isAdmin) {
        $msg = "Administrator privileges are required to mount ISOs, service WIM images with DISM, and load offline registry hives."
        $issues.Add($msg)
        Write-Warning $msg
    } else {
        Write-Host "[OK] Running with Administrator privileges."
    }

    Write-BuildProgress -Stage 1 -Percent 6 -Message "Checking free disk space for WorkDir..."
    $freeSpaceGB = $null
    try {
        $freeSpaceGB = Get-VolumeFreeSpaceGB -TargetPath $Context.WorkDir
        if ($freeSpaceGB -lt $MinFreeSpaceGB) {
            $msg = "Insufficient disk space on volume for '$($Context.WorkDir)': ${freeSpaceGB} GB free (minimum ${MinFreeSpaceGB} GB required)."
            $issues.Add($msg)
            Write-Warning $msg
        } else {
            Write-Host "[OK] Disk space check passed: ${freeSpaceGB} GB free (minimum ${MinFreeSpaceGB} GB)."
        }
    } catch {
        $msg = "Failed to inspect free disk space for '$($Context.WorkDir)': $($_.Exception.Message)"
        $issues.Add($msg)
        Write-Warning $msg
    }

    Write-BuildProgress -Stage 1 -Percent 10 -Message "Checking source ISO and Windows ADK oscdimg.exe..."
    $isoExists = Test-Path -LiteralPath $Context.IsoPath -PathType Leaf
    if (-not $isoExists) {
        $msg = "Source ISO file not found: $($Context.IsoPath)"
        $issues.Add($msg)
        Write-Warning $msg
    } elseif ([System.IO.Path]::GetExtension($Context.IsoPath) -ine ".iso") {
        $msg = "Source file does not have a .iso extension: $($Context.IsoPath)"
        $issues.Add($msg)
        Write-Warning $msg
    } else {
        $isoSizeGB = [math]::Round(((Get-Item -LiteralPath $Context.IsoPath).Length / 1GB), 2)
        Write-Host "[OK] Source ISO found: $($Context.IsoPath) (${isoSizeGB} GB)."
    }

    $oscdimgPath = Find-OscdimgPath
    if ([string]::IsNullOrWhiteSpace($oscdimgPath)) {
        $msg = @"
oscdimg.exe was not found in standard Windows ADK Deployment Tools paths.
Install Windows ADK using winget and select 'Deployment Tools':
  winget install --id Microsoft.WindowsADK --exact
"@
        $issues.Add($msg)
        Write-Warning $msg
    } else {
        $Context.OscdimgPath = $oscdimgPath
        Write-Host "[OK] Found oscdimg.exe: $oscdimgPath"
    }

    $result = [pscustomobject]@{
        Passed      = ($issues.Count -eq 0)
        IsAdmin     = $isAdmin
        FreeSpaceGB = $freeSpaceGB
        IsoExists   = $isoExists
        OscdimgPath = $oscdimgPath
        Issues      = $issues.ToArray()
    }

    if (-not $result.Passed -and -not $AllowMissingPrerequisites) {
        throw "Environment check failed with $($issues.Count) issue(s). Resolve the reported prerequisites and retry."
    }

    Write-BuildProgress -Stage 1 -Percent 15 -Message "Environment check completed."
    return $result
}
