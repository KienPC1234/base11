[CmdletBinding()]
param()

function Reset-Directory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path
    )

    if (Test-Path -LiteralPath $Path) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
        } catch {
            Write-Warning "[Image] Standard cleanup blocked on '$Path' (likely interrupted WIM mount). Running DISM /Cleanup-Mountpoints and ACL recovery..."
            & dism.exe /Cleanup-Mountpoints 2>&1 | Out-Null
            if (Test-Path -LiteralPath $Path) {
                & takeown.exe /F $Path /R /D Y 2>&1 | Out-Null
                & icacls.exe $Path /grant "*S-1-5-32-544:F" /T /C /Q 2>&1 | Out-Null
                & cmd.exe /c "rd /s /q `"$Path`"" 2>&1 | Out-Null
            }
            if (Test-Path -LiteralPath $Path) {
                Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            }
        }
    }
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

function Invoke-UnloadHiveWithRetry {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$HiveKey,
        [int]$MaxAttempts = 3,
        [int]$DelayMs = 500
    )

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        [GC]::Collect()
        [GC]::WaitForPendingFinalizers()
        Start-Sleep -Milliseconds $DelayMs
        & reg.exe unload $HiveKey 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) {
            return $true
        }
    }
    return $false
}

function Invoke-SafeCleanup {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context
    )

    Write-Output "[Cleanup] Running fail-safe cleanup..."

    if ($null -ne $Context.LoadedHives -and $Context.LoadedHives.Count -gt 0) {
        $hivesToUnload = @($Context.LoadedHives)
        foreach ($hiveKey in $hivesToUnload) {
            try {
                $unloaded = Invoke-UnloadHiveWithRetry -HiveKey $hiveKey -MaxAttempts 3 -DelayMs 500
                if ($unloaded) {
                    Write-Output "[Cleanup] Unloaded registry hive: $hiveKey"
                } else {
                    Write-Warning "[Cleanup] reg unload failed after 3 attempts for $hiveKey"
                }
            } catch {
                Write-Warning "[Cleanup] Failed to unload registry hive '$hiveKey': $($_.Exception.Message)"
            } finally {
                [void]$Context.LoadedHives.Remove($hiveKey)
            }
        }
    }

    $mountedImages = @()
    try {
        $mountedImages = @(Get-WindowsImage -Mounted -ErrorAction SilentlyContinue)
    } catch {
        Write-Warning "[Cleanup] Unable to query mounted WIM images: $($_.Exception.Message)"
    }

    $mountDir = $Context.MountDir
    $shouldDiscard = [bool]$Context.ImageMounted
    if (-not $shouldDiscard -and -not [string]::IsNullOrWhiteSpace($mountDir)) {
        foreach ($img in $mountedImages) {
            if ($img.Path -ieq $mountDir) {
                $shouldDiscard = $true
                break
            }
        }
    }

    if ($shouldDiscard) {
        try {
            Write-Output "[Cleanup] Discarding mounted offline image at: $mountDir"
            $dismCode = Invoke-DismClean -Arguments @("/Unmount-Image", "/MountDir:$mountDir", "/Discard") -Label "Discarding install.wim"
            if ($dismCode -ne 0) {
                Write-Warning "[Cleanup] DISM /Unmount-Image /Discard exited with code $dismCode"
            }
        } catch {
            Write-Warning "[Cleanup] Error discarding mounted image: $($_.Exception.Message)"
        } finally {
            $Context.ImageMounted = $false
        }
    }

    $bootMountDir = $Context.BootMountDir
    $shouldDiscardBoot = [bool]$Context.BootImageMounted
    if (-not $shouldDiscardBoot -and -not [string]::IsNullOrWhiteSpace($bootMountDir)) {
        foreach ($img in $mountedImages) {
            if ($img.Path -ieq $bootMountDir) {
                $shouldDiscardBoot = $true
                break
            }
        }
    }

    if ($shouldDiscardBoot) {
        try {
            Write-Output "[Cleanup] Discarding mounted boot.wim image at: $bootMountDir"
            $dismCode = Invoke-DismClean -Arguments @("/Unmount-Image", "/MountDir:$bootMountDir", "/Discard") -Label "Discarding boot.wim"
            if ($dismCode -ne 0) {
                Write-Warning "[Cleanup] DISM /Unmount-Image /Discard (boot.wim) exited with code $dismCode"
            }
        } catch {
            Write-Warning "[Cleanup] Error discarding mounted boot.wim image: $($_.Exception.Message)"
        } finally {
            $Context.BootImageMounted = $false
        }
    }

    if ($Context.SourceIsoMounted -and -not [string]::IsNullOrWhiteSpace($Context.IsoPath)) {
        try {
            Write-Output "[Cleanup] Dismounting source ISO: $($Context.IsoPath)"
            Dismount-DiskImage -ImagePath $Context.IsoPath -ErrorAction Stop | Out-Null
        } catch {
            Write-Warning "[Cleanup] Failed to dismount source ISO: $($_.Exception.Message)"
        } finally {
            $Context.SourceIsoMounted = $false
            $Context.SourceDriveLetter = $null
        }
    }

    Write-Output "[Cleanup] Fail-safe cleanup complete."
}

function Mount-AndPrepareImage {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context
    )

    $extractDir = $Context.ExtractDir
    $mountDir = $Context.MountDir
    $isoPath = $Context.IsoPath
    $edition = $Context.Edition

    Reset-Directory -Path $extractDir
    Reset-Directory -Path $mountDir

    Write-BuildProgress -Stage 2 -Percent 18 -Message "Mounting source ISO image..."
    Write-Output "[Image] Mounting source ISO: $isoPath"
    $diskImage = Mount-DiskImage -ImagePath $isoPath -StorageType ISO -Access ReadOnly -PassThru -ErrorAction Stop
    $Context.SourceIsoMounted = $true

    $volume = $diskImage | Get-Volume | Select-Object -First 1
    if ($null -eq $volume -or [string]::IsNullOrWhiteSpace($volume.DriveLetter)) {
        throw "Failed to resolve drive letter for mounted ISO: $isoPath"
    }
    $sourceRoot = "$($volume.DriveLetter):\"
    $Context.SourceDriveLetter = $volume.DriveLetter
    Write-Output "[Image] Mounted source ISO at $sourceRoot"

    Write-BuildProgress -Stage 2 -Percent 24 -Message "Extracting ISO contents to working directory..."
    Write-Output "[Image] Copying ISO contents to $extractDir..."
    & robocopy.exe $sourceRoot $extractDir /E /NFL /NDL /NJH /NJS /NP /R:2 /W:2 | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "Robocopy failed with exit code $LASTEXITCODE while extracting ISO contents."
    }

    Write-Output "[Image] Clearing read-only attributes on extracted files..."
    & attrib.exe -R "$extractDir\*.*" /S /D | Out-Null

    Write-Output "[Image] Dismounting source ISO after extraction..."
    Dismount-DiskImage -ImagePath $isoPath -ErrorAction Stop | Out-Null
    $Context.SourceIsoMounted = $false
    $Context.SourceDriveLetter = $null

    $sourcesDir = Join-Path $extractDir "sources"
    $installWim = Join-Path $sourcesDir "install.wim"
    $installEsd = Join-Path $sourcesDir "install.esd"
    $sourceImagePath = $null

    if (Test-Path -LiteralPath $installWim -PathType Leaf) {
        $sourceImagePath = $installWim
    } elseif (Test-Path -LiteralPath $installEsd -PathType Leaf) {
        $sourceImagePath = $installEsd
    } else {
        throw "Neither install.wim nor install.esd was found in $sourcesDir"
    }

    Write-Output "[Image] Inspecting editions in $sourceImagePath..."
    $images = @(Get-WindowsImage -ImagePath $sourceImagePath -ErrorAction Stop)
    $targetImage = $images | Where-Object { $_.ImageName -ieq $edition } | Select-Object -First 1

    if ($null -eq $targetImage) {
        $available = ($images | ForEach-Object { "  [$($_.ImageIndex)] $($_.ImageName)" }) -join [Environment]::NewLine
        throw "Edition '$edition' not found in $sourceImagePath. Available editions:`n$available"
    }

    Write-BuildProgress -Stage 2 -Percent 32 -Message "Exporting target edition '$edition' to compact install.wim..."
    Write-Output "[Image] Exporting index $($targetImage.ImageIndex) ('$($targetImage.ImageName)') to compact install.wim..."
    $exportedWim = Join-Path $sourcesDir "install_export.wim"
    if (Test-Path -LiteralPath $exportedWim) {
        Remove-Item -LiteralPath $exportedWim -Force
    }

    $dismCode = Invoke-DismClean -Arguments @(
        "/Export-Image",
        "/SourceImageFile:$sourceImagePath",
        "/SourceIndex:$($targetImage.ImageIndex)",
        "/DestinationImageFile:$exportedWim",
        "/Compress:max",
        "/CheckIntegrity"
    ) -Label "Exporting $edition"
    if ($dismCode -ne 0) {
        throw "DISM /Export-Image failed with exit code $dismCode."
    }

    Remove-Item -LiteralPath $sourceImagePath -Force
    Move-Item -LiteralPath $exportedWim -Destination $installWim -Force
    & attrib.exe -R $installWim | Out-Null

    $Context.WimPath = $installWim
    Write-BuildProgress -Stage 2 -Percent 40 -Message "Mounting offline WIM image..."
    Write-Output "[Image] Mounting offline WIM image ($installWim, index 1) to $mountDir..."
    $dismCode = Invoke-DismClean -Arguments @(
        "/Mount-Image",
        "/ImageFile:$installWim",
        "/Index:1",
        "/MountDir:$mountDir"
    ) -Label "Mounting install.wim"
    if ($dismCode -ne 0) {
        throw "DISM /Mount-Image failed with exit code $dismCode."
    }

    $Context.ImageMounted = $true
    Write-BuildProgress -Stage 2 -Percent 45 -Message "Offline WIM image mounted and ready."
    Write-Output "[Image] Offline image mounted successfully."
}

function Dismount-AndCommitImage {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context
    )

    if (-not $Context.ImageMounted) {
        Write-Output "[Image] No mounted image to commit."
        return
    }

    Write-BuildProgress -Stage 4 -Percent 82 -Message "Committing and unmounting offline WIM image..."
    Write-Output "[Image] Committing and unmounting offline image at $($Context.MountDir)..."
    $dismCode = Invoke-DismClean -Arguments @(
        "/Unmount-Image",
        "/MountDir:$($Context.MountDir)",
        "/Commit"
    ) -Label "Committing install.wim"
    if ($dismCode -ne 0) {
        throw "DISM /Unmount-Image /Commit failed with exit code $dismCode."
    }

    $Context.ImageMounted = $false
    Write-BuildProgress -Stage 4 -Percent 88 -Message "Offline WIM image committed."
    Write-Output "[Image] Image committed and unmounted successfully."
}

function Convert-WimToEsd {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context
    )

    $sourcesDir = Join-Path $Context.ExtractDir "sources"
    $installWim = Join-Path $sourcesDir "install.wim"
    $installEsd = Join-Path $sourcesDir "install.esd"

    if (-not (Test-Path -LiteralPath $installWim -PathType Leaf)) {
        throw "Cannot compress to ESD: source file not found at '$installWim'."
    }

    if (Test-Path -LiteralPath $installEsd) {
        Remove-Item -LiteralPath $installEsd -Force
    }

    Write-BuildProgress -Stage 4 -Percent 89 -Message "Compressing install.wim to install.esd (recovery mode; this may take several minutes)..."
    Write-Output "[ESD] Starting recovery compression: $installWim -> $installEsd"
    Write-Output "[ESD] Note: /Compress:recovery is CPU-intensive and typically takes several extra minutes."

    $dismCode = Invoke-DismClean -Arguments @(
        "/Export-Image",
        "/SourceImageFile:$installWim",
        "/SourceIndex:1",
        "/DestinationImageFile:$installEsd",
        "/Compress:recovery",
        "/CheckIntegrity"
    ) -Label "Compressing install.esd"
    if ($dismCode -ne 0) {
        throw "DISM /Export-Image (ESD compression) failed with exit code $dismCode."
    }

    Remove-Item -LiteralPath $installWim -Force
    $Context.WimPath = $installEsd
    $esdSizeGB = [math]::Round(((Get-Item -LiteralPath $installEsd).Length / 1GB), 2)
    Write-Output "[ESD] Compression complete: $installEsd (${esdSizeGB} GB). Removed temporary install.wim."
}

function Invoke-InjectBootDrivers {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [int]$BootWimIndex = 2
    )

    if ([string]::IsNullOrWhiteSpace($Context.DriversPath)) {
        return
    }

    $bootDriversDir = Join-Path $Context.DriversPath "boot"
    if (-not (Test-Path -LiteralPath $bootDriversDir -PathType Container)) {
        return
    }

    $infFiles = @(Get-ChildItem -LiteralPath $bootDriversDir -Filter "*.inf" -Recurse -File -ErrorAction SilentlyContinue)
    if ($infFiles.Count -eq 0) {
        Write-Output "[Drivers] No .inf files found in '$bootDriversDir'. Skipping boot.wim injection."
        return
    }

    $bootWim = Join-Path $Context.ExtractDir "sources\boot.wim"
    if (-not (Test-Path -LiteralPath $bootWim -PathType Leaf)) {
        Write-Warning "[Drivers] boot.wim not found at '$bootWim'. Skipping boot driver injection."
        return
    }

    $bootMountDir = $Context.BootMountDir
    Reset-Directory -Path $bootMountDir

    Write-Output "[Drivers] Mounting boot.wim (index $BootWimIndex) to $bootMountDir..."
    $dismCode = Invoke-DismClean -Arguments @(
        "/Mount-Image",
        "/ImageFile:$bootWim",
        "/Index:$BootWimIndex",
        "/MountDir:$bootMountDir"
    ) -Label "Mounting boot.wim"
    if ($dismCode -ne 0) {
        throw "DISM /Mount-Image for boot.wim failed with exit code $dismCode."
    }
    $Context.BootImageMounted = $true

    try {
        Write-Output "[Drivers] Injecting $($infFiles.Count) storage/boot .inf driver(s) into boot.wim..."
        $dismCode = Invoke-DismClean -Arguments @(
            "/Image:$bootMountDir",
            "/Add-Driver",
            "/Driver:$bootDriversDir",
            "/Recurse"
        ) -Label "Injecting boot drivers"
        if ($dismCode -ne 0) {
            Write-Warning "[Drivers] DISM /Add-Driver (boot.wim) returned exit code $dismCode"
        }

        Write-Output "[Drivers] Committing boot.wim..."
        $dismCode = Invoke-DismClean -Arguments @(
            "/Unmount-Image",
            "/MountDir:$bootMountDir",
            "/Commit"
        ) -Label "Committing boot.wim"
        if ($dismCode -ne 0) {
            throw "DISM /Unmount-Image /Commit for boot.wim failed with exit code $dismCode."
        }
        $Context.BootImageMounted = $false
        Write-Output "[Drivers] boot.wim driver injection completed."
    } catch {
        if ($Context.BootImageMounted) {
            [void](Invoke-DismClean -Arguments @("/Unmount-Image", "/MountDir:$bootMountDir", "/Discard") -Label "Discarding boot.wim")
            $Context.BootImageMounted = $false
        }
        throw
    }
}
