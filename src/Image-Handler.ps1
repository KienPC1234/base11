[CmdletBinding()]
param()

function Reset-Directory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path
    )

    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
    }
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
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
                [GC]::Collect()
                [GC]::WaitForPendingFinalizers()
                Start-Sleep -Milliseconds 300
                & reg.exe unload $hiveKey 2>&1 | Out-Null
                if ($LASTEXITCODE -eq 0) {
                    Write-Output "[Cleanup] Unloaded registry hive: $hiveKey"
                } else {
                    Write-Warning "[Cleanup] reg unload returned exit code $LASTEXITCODE for $hiveKey"
                }
            } catch {
                Write-Warning "[Cleanup] Failed to unload registry hive '$hiveKey': $($_.Exception.Message)"
            } finally {
                [void]$Context.LoadedHives.Remove($hiveKey)
            }
        }
    }

    $mountDir = $Context.MountDir
    $shouldDiscard = [bool]$Context.ImageMounted
    if (-not $shouldDiscard -and -not [string]::IsNullOrWhiteSpace($mountDir) -and (Test-Path -LiteralPath $mountDir)) {
        try {
            $mountedImages = @(Get-WindowsImage -Mounted -ErrorAction SilentlyContinue)
            foreach ($img in $mountedImages) {
                if ($img.Path -ieq $mountDir) {
                    $shouldDiscard = $true
                    break
                }
            }
        } catch {
            Write-Warning "[Cleanup] Unable to query mounted WIM images: $($_.Exception.Message)"
        }
    }

    if ($shouldDiscard) {
        try {
            Write-Output "[Cleanup] Discarding mounted offline image at: $mountDir"
            & dism.exe /Unmount-Image "/MountDir:$mountDir" /Discard | Out-Host
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "[Cleanup] DISM /Unmount-Image /Discard exited with code $LASTEXITCODE"
            }
        } catch {
            Write-Warning "[Cleanup] Error discarding mounted image: $($_.Exception.Message)"
        } finally {
            $Context.ImageMounted = $false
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

    & dism.exe /Export-Image "/SourceImageFile:$sourceImagePath" "/SourceIndex:$($targetImage.ImageIndex)" "/DestinationImageFile:$exportedWim" /Compress:max /CheckIntegrity | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "DISM /Export-Image failed with exit code $LASTEXITCODE."
    }

    Remove-Item -LiteralPath $sourceImagePath -Force
    Move-Item -LiteralPath $exportedWim -Destination $installWim -Force
    & attrib.exe -R $installWim | Out-Null

    $Context.WimPath = $installWim
    Write-BuildProgress -Stage 2 -Percent 40 -Message "Mounting offline WIM image..."
    Write-Output "[Image] Mounting offline WIM image ($installWim, index 1) to $mountDir..."
    & dism.exe /Mount-Image "/ImageFile:$installWim" /Index:1 "/MountDir:$mountDir" | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "DISM /Mount-Image failed with exit code $LASTEXITCODE."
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
    & dism.exe /Unmount-Image "/MountDir:$($Context.MountDir)" /Commit | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "DISM /Unmount-Image /Commit failed with exit code $LASTEXITCODE."
    }

    $Context.ImageMounted = $false
    Write-BuildProgress -Stage 4 -Percent 88 -Message "Offline WIM image committed."
    Write-Output "[Image] Image committed and unmounted successfully."
}
