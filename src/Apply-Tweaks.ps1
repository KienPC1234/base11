[CmdletBinding()]
param()

function Add-UniqueValues {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][System.Collections.Generic.List[string]]$TargetList,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][System.Collections.Generic.HashSet[string]]$SeenSet,
        [AllowEmptyCollection()][object[]]$Values
    )

    if ($null -eq $Values) {
        return
    }

    foreach ($value in $Values) {
        if ($null -eq $value) {
            continue
        }
        $str = [string]$value
        if (-not [string]::IsNullOrWhiteSpace($str) -and $SeenSet.Add($str)) {
            $TargetList.Add($str)
        }
    }
}

function Get-MergedProfile {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$ProfileName,
        [Parameter(Mandatory = $true)][string]$ProfilesDir
    )

    $visited = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $loadChain = [System.Collections.Generic.List[string]]::new()
    $orderedProfiles = [System.Collections.Generic.List[object]]::new()
    $collectProfiles = {
        param([string]$CurrentName)

        if (-not $visited.Add($CurrentName)) {
            throw "Circular profile inheritance detected involving '$CurrentName'."
        }

        $profilePath = Join-Path $ProfilesDir "$CurrentName.json"
        if (-not (Test-Path -LiteralPath $profilePath -PathType Leaf)) {
            throw "Profile file not found: $profilePath"
        }

        $data = Get-Content -LiteralPath $profilePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $extendsProp = $data.PSObject.Properties["extends"]
        if ($null -ne $extendsProp -and -not [string]::IsNullOrWhiteSpace([string]$extendsProp.Value)) {
            & $collectProfiles ([string]$extendsProp.Value)
        }

        $loadChain.Add($CurrentName)
        $orderedProfiles.Add($data)
    }

    & $collectProfiles $ProfileName

    $removeAppx = [System.Collections.Generic.List[string]]::new()
    $seenAppx = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $enableFeatures = [System.Collections.Generic.List[string]]::new()
    $seenFeatures = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $wingetPackages = [System.Collections.Generic.List[string]]::new()
    $seenPackages = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $tweaksByKey = [ordered]@{}

    foreach ($p in $orderedProfiles) {
        if ($null -ne $p.PSObject.Properties["remove_appx"]) {
            Add-UniqueValues -TargetList $removeAppx -SeenSet $seenAppx -Values @($p.remove_appx)
        }
        if ($null -ne $p.PSObject.Properties["enable_features"]) {
            Add-UniqueValues -TargetList $enableFeatures -SeenSet $seenFeatures -Values @($p.enable_features)
        }
        if ($null -ne $p.PSObject.Properties["winget_packages"]) {
            Add-UniqueValues -TargetList $wingetPackages -SeenSet $seenPackages -Values @($p.winget_packages)
        }
        if ($null -ne $p.PSObject.Properties["registry_tweaks"]) {
            foreach ($tweak in @($p.registry_tweaks)) {
                if ($null -eq $tweak) {
                    continue
                }
                $keyId = ("{0}\{1}\{2}" -f $tweak.hive, $tweak.path, $tweak.name).ToUpperInvariant()
                $tweaksByKey[$keyId] = [pscustomobject]@{
                    hive        = ([string]$tweak.hive).ToUpperInvariant()
                    path        = [string]$tweak.path
                    name        = [string]$tweak.name
                    type        = [string]$tweak.type
                    value       = $tweak.value
                    description = [string]$tweak.description
                }
            }
        }
    }

    $lastProfile = $orderedProfiles[$orderedProfiles.Count - 1]
    $description = ""
    if ($null -ne $lastProfile.PSObject.Properties["description"]) {
        $description = [string]$lastProfile.description
    }

    return [pscustomobject]@{
        name            = $ProfileName
        description     = $description
        chain           = $loadChain.ToArray()
        remove_appx     = $removeAppx.ToArray()
        enable_features = $enableFeatures.ToArray()
        registry_tweaks = @($tweaksByKey.Values)
        winget_packages = $wingetPackages.ToArray()
    }
}

function Invoke-OfflineRegistryTweaks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [Parameter(Mandatory = $true)][object[]]$Tweaks
    )

    if ($Tweaks.Count -eq 0) {
        Write-Output "[Registry] No registry tweaks configured."
        return
    }

    $hiveFileMap = @{
        "SOFTWARE" = Join-Path $Context.MountDir "Windows\System32\config\SOFTWARE"
        "DEFAULT"  = Join-Path $Context.MountDir "Windows\System32\config\DEFAULT"
        "SYSTEM"   = Join-Path $Context.MountDir "Windows\System32\config\SYSTEM"
    }

    $grouped = $Tweaks | Group-Object -Property hive
    foreach ($group in $grouped) {
        $hiveName = $group.Name.ToUpperInvariant()
        if (-not $hiveFileMap.ContainsKey($hiveName)) {
            Write-Warning "[Registry] Unsupported offline hive '$hiveName'. Skipping $($group.Count) tweak(s)."
            continue
        }

        $hiveFile = $hiveFileMap[$hiveName]
        if (-not (Test-Path -LiteralPath $hiveFile -PathType Leaf)) {
            throw "Offline registry hive file not found: $hiveFile"
        }

        $mountKey = "HKLM\BASE11_$hiveName"
        $psRegistryRoot = "Registry::$mountKey"

        Write-Output "[Registry] Loading hive $hiveFile -> $mountKey"
        & reg.exe load $mountKey $hiveFile | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to load offline registry hive '$hiveFile' into '$mountKey' (exit code $LASTEXITCODE)."
        }

        [void]$Context.LoadedHives.Add($mountKey)

        try {
            foreach ($tweak in $group.Group) {
                $fullKeyPath = Join-Path $psRegistryRoot $tweak.path
                if (-not (Test-Path -LiteralPath $fullKeyPath)) {
                    New-Item -Path $fullKeyPath -Force | Out-Null
                }

                Set-ItemProperty -LiteralPath $fullKeyPath -Name $tweak.name -Value $tweak.value -Type $tweak.type -Force -ErrorAction Stop
                Write-Output "[Registry] Set $mountKey\$($tweak.path)\$($tweak.name) = $($tweak.value) ($($tweak.type))"
            }
        } finally {
            Write-Output "[Registry] Unloading hive $mountKey"
            [GC]::Collect()
            [GC]::WaitForPendingFinalizers()
            Start-Sleep -Milliseconds 300
            & reg.exe unload $mountKey | Out-Host
            if ($LASTEXITCODE -eq 0) {
                [void]$Context.LoadedHives.Remove($mountKey)
            } else {
                Write-Warning "[Registry] reg unload exited with code $LASTEXITCODE for $mountKey; fail-safe cleanup will retry."
            }
        }
    }
}

function Invoke-ApplyTweaks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [Parameter(Mandatory = $true)][pscustomobject]$MergedProfile
    )

    $mountDir = $Context.MountDir
    $system32Check = Join-Path $mountDir "Windows\System32"
    if (-not (Test-Path -LiteralPath $system32Check -PathType Container)) {
        throw "Offline mount validation failed: '$system32Check' does not exist."
    }

    Write-Output "[Tweaks] Applying profile '$($MergedProfile.name)' (chain: $($MergedProfile.chain -join ' -> '))"

    Write-BuildProgress -Stage 3 -Percent 47 -Message "Removing provisioned bloatware Appx packages..."
    # 1. Remove provisioned bloatware Appx packages (offline only)
    if ($MergedProfile.remove_appx.Count -gt 0) {
        Write-Output "[Appx] Querying provisioned packages from offline image..."
        $provisioned = @(Get-AppxProvisionedPackage -Path $mountDir -ErrorAction Stop)
        $removedCount = 0
        $skippedCount = 0

        foreach ($target in $MergedProfile.remove_appx) {
            $matches = @($provisioned | Where-Object {
                    $_.DisplayName -ieq $target -or $_.PackageName -like "*$target*"
                })

            if ($matches.Count -eq 0) {
                Write-Output "[Appx] Skip (not found): $target"
                $skippedCount++
                continue
            }

            foreach ($pkg in $matches) {
                try {
                    Remove-AppxProvisionedPackage -Path $mountDir -PackageName $pkg.PackageName -ErrorAction Stop | Out-Null
                    Write-Output "[Appx] Removed: $($pkg.PackageName)"
                    $removedCount++
                } catch {
                    Write-Warning "[Appx] Failed to remove $($pkg.PackageName): $($_.Exception.Message)"
                }
            }
        }

        Write-Output "[Appx] Summary: removed=$removedCount, skipped=$skippedCount"
    }

    Write-BuildProgress -Stage 3 -Percent 58 -Message "Configuring optional Windows features..."
    # 2. Enable optional Windows features (offline only)
    if ($MergedProfile.enable_features.Count -gt 0) {
        foreach ($feature in $MergedProfile.enable_features) {
            try {
                Write-Output "[Features] Enabling offline feature: $feature"
                Enable-WindowsOptionalFeature -Path $mountDir -FeatureName $feature -All -NoRestart -ErrorAction Stop | Out-Null
                Write-Output "[Features] Enabled: $feature"
            } catch {
                Write-Warning "[Features] Could not enable '$feature' offline (may require external source/FoD): $($_.Exception.Message)"
            }
        }
    } else {
        Write-Output "[Features] No optional features configured for this profile."
    }

    Write-BuildProgress -Stage 3 -Percent 66 -Message "Applying offline registry tweaks..."
    # 3. Apply offline registry tweaks
    Invoke-OfflineRegistryTweaks -Context $Context -Tweaks $MergedProfile.registry_tweaks

    Write-BuildProgress -Stage 3 -Percent 74 -Message "Running offline DISM component cleanup..."
    # 4. Component store cleanup (strictly offline)
    Write-Output "[DISM] Running offline component cleanup on $mountDir..."
    & dism.exe "/Image:$mountDir" /Cleanup-Image /StartComponentCleanup | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "[DISM] /StartComponentCleanup returned exit code $LASTEXITCODE"
    }
    Write-BuildProgress -Stage 3 -Percent 80 -Message "Offline image tweaks and cleanup completed."
}
