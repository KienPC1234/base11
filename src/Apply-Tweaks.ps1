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
        param([string]$CurrentTarget)

        $profilePath = $null
        $displayName = $CurrentTarget
        if (($CurrentTarget -like "*.json") -or (Test-Path -LiteralPath $CurrentTarget -PathType Leaf)) {
            $profilePath = (Resolve-Path -LiteralPath $CurrentTarget -ErrorAction Stop).Path
            $displayName = [System.IO.Path]::GetFileNameWithoutExtension($profilePath)
        } else {
            $builtInCandidate = Join-Path $ProfilesDir "$CurrentTarget.json"
            $customCandidate = Join-Path (Join-Path $ProfilesDir "custom") "$CurrentTarget.json"
            if (Test-Path -LiteralPath $builtInCandidate -PathType Leaf) {
                $profilePath = $builtInCandidate
            } elseif (Test-Path -LiteralPath $customCandidate -PathType Leaf) {
                $profilePath = $customCandidate
            } else {
                throw "Profile file not found in '$ProfilesDir' or '$ProfilesDir\custom': $CurrentTarget.json"
            }
        }

        if (-not $visited.Add($profilePath)) {
            throw "Circular profile inheritance detected involving '$displayName'."
        }

        $data = Get-Content -LiteralPath $profilePath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $data.PSObject.Properties["name"] -and -not [string]::IsNullOrWhiteSpace([string]$data.name)) {
            $displayName = [string]$data.name
        }
        $extendsProp = $data.PSObject.Properties["extends"]
        if ($null -ne $extendsProp -and -not [string]::IsNullOrWhiteSpace([string]$extendsProp.Value)) {
            & $collectProfiles ([string]$extendsProp.Value)
        }

        $loadChain.Add($displayName)
        $orderedProfiles.Add($data)
    }

    & $collectProfiles $ProfileName

    $removeAppx = [System.Collections.Generic.List[string]]::new()
    $seenAppx = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $enableFeatures = [System.Collections.Generic.List[string]]::new()
    $seenFeatures = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $disableFeatures = [System.Collections.Generic.List[string]]::new()
    $seenDisableFeatures = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $disableServices = [System.Collections.Generic.List[string]]::new()
    $seenServices = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $disableTasks = [System.Collections.Generic.List[string]]::new()
    $seenTasks = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $wingetPackages = [System.Collections.Generic.List[string]]::new()
    $seenPackages = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $offlineByFile = [ordered]@{}
    $tweaksByKey = [ordered]@{}
    $brandingMerged = [ordered]@{}

    foreach ($p in $orderedProfiles) {
        if ($null -ne $p.PSObject.Properties["branding"] -and $null -ne $p.branding) {
            foreach ($prop in $p.branding.PSObject.Properties) {
                $brandingMerged[$prop.Name] = $prop.Value
            }
        }
        if ($null -ne $p.PSObject.Properties["remove_appx"]) {
            Add-UniqueValues -TargetList $removeAppx -SeenSet $seenAppx -Values @($p.remove_appx)
        }
        if ($null -ne $p.PSObject.Properties["exclude_appx"]) {
            foreach ($ex in @($p.exclude_appx)) {
                if ([string]::IsNullOrWhiteSpace([string]$ex)) { continue }
                for ($ri = $removeAppx.Count - 1; $ri -ge 0; $ri--) {
                    if ($removeAppx[$ri] -ieq [string]$ex) { $removeAppx.RemoveAt($ri) }
                }
                [void]$seenAppx.Remove([string]$ex)
            }
        }
        if ($null -ne $p.PSObject.Properties["enable_features"]) {
            Add-UniqueValues -TargetList $enableFeatures -SeenSet $seenFeatures -Values @($p.enable_features)
        }
        if ($null -ne $p.PSObject.Properties["disable_features"]) {
            Add-UniqueValues -TargetList $disableFeatures -SeenSet $seenDisableFeatures -Values @($p.disable_features)
        }
        if ($null -ne $p.PSObject.Properties["disable_services"]) {
            Add-UniqueValues -TargetList $disableServices -SeenSet $seenServices -Values @($p.disable_services)
        }
        if ($null -ne $p.PSObject.Properties["disable_scheduled_tasks"]) {
            Add-UniqueValues -TargetList $disableTasks -SeenSet $seenTasks -Values @($p.disable_scheduled_tasks)
        }
        if ($null -ne $p.PSObject.Properties["winget_packages"]) {
            Add-UniqueValues -TargetList $wingetPackages -SeenSet $seenPackages -Values @($p.winget_packages)
        }
        if ($null -ne $p.PSObject.Properties["exclude_winget_packages"]) {
            foreach ($exPkg in @($p.exclude_winget_packages)) {
                if ([string]::IsNullOrWhiteSpace([string]$exPkg)) { continue }
                for ($wi = $wingetPackages.Count - 1; $wi -ge 0; $wi--) {
                    if ($wingetPackages[$wi] -ieq [string]$exPkg) { $wingetPackages.RemoveAt($wi) }
                }
                [void]$seenPackages.Remove([string]$exPkg)
            }
        }
        if ($null -ne $p.PSObject.Properties["offline_installers"]) {
            foreach ($inst in @($p.offline_installers)) {
                if ($null -eq $inst -or [string]::IsNullOrWhiteSpace([string]$inst.filename)) { continue }
                $fKey = ([string]$inst.filename).ToLowerInvariant()
                $offlineByFile[$fKey] = [pscustomobject]@{
                    name      = if ($null -ne $inst.PSObject.Properties["name"]) { [string]$inst.name } else { [string]$inst.filename }
                    winget_id = if ($null -ne $inst.PSObject.Properties["winget_id"]) { [string]$inst.winget_id } else { "" }
                    filename  = [string]$inst.filename
                    url       = if ($null -ne $inst.PSObject.Properties["url"]) { [string]$inst.url } else { "" }
                    args      = if ($null -ne $inst.PSObject.Properties["args"]) { [string]$inst.args } else { "/S" }
                }
            }
        }
        if ($null -ne $p.PSObject.Properties["registry_tweaks"]) {
            foreach ($tweak in @($p.registry_tweaks)) {
                if ($null -eq $tweak) {
                    continue
                }
                $action = "set"
                if ($null -ne $tweak.PSObject.Properties["action"] -and -not [string]::IsNullOrWhiteSpace([string]$tweak.action)) {
                    $action = ([string]$tweak.action).ToLowerInvariant()
                }
                $tweakType = ""
                if ($null -ne $tweak.PSObject.Properties["type"] -and $null -ne $tweak.type) {
                    $tweakType = [string]$tweak.type
                }
                $tweakValue = $null
                if ($null -ne $tweak.PSObject.Properties["value"]) {
                    $tweakValue = $tweak.value
                }
                $tweakDesc = ""
                if ($null -ne $tweak.PSObject.Properties["description"] -and $null -ne $tweak.description) {
                    $tweakDesc = [string]$tweak.description
                }

                $keyId = ("{0}\{1}\{2}" -f $tweak.hive, $tweak.path, $tweak.name).ToUpperInvariant()
                $tweaksByKey[$keyId] = [pscustomobject]@{
                    hive        = ([string]$tweak.hive).ToUpperInvariant()
                    path        = [string]$tweak.path
                    name        = [string]$tweak.name
                    action      = $action
                    type        = $tweakType
                    value       = $tweakValue
                    description = $tweakDesc
                }
            }
        }
    }

    $lastProfile = $orderedProfiles[$orderedProfiles.Count - 1]
    $description = ""
    if ($null -ne $lastProfile.PSObject.Properties["description"]) {
        $description = [string]$lastProfile.description
    }

    $resolvedName = if ($loadChain.Count -gt 0) { $loadChain[$loadChain.Count - 1] } else { $ProfileName }

    return [pscustomobject]@{
        name                    = $resolvedName
        description             = $description
        chain                   = $loadChain.ToArray()
        branding                = [pscustomobject]$brandingMerged
        remove_appx             = $removeAppx.ToArray()
        enable_features         = $enableFeatures.ToArray()
        disable_features        = $disableFeatures.ToArray()
        disable_services        = $disableServices.ToArray()
        disable_scheduled_tasks = $disableTasks.ToArray()
        registry_tweaks         = @($tweaksByKey.Values)
        offline_installers      = @($offlineByFile.Values)
        winget_packages         = $wingetPackages.ToArray()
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
        "DEFAULT"  = Join-Path $Context.MountDir "Users\Default\NTUSER.DAT"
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
                $action = if ($null -ne $tweak.PSObject.Properties["action"] -and -not [string]::IsNullOrWhiteSpace($tweak.action)) {
                    $tweak.action.ToLowerInvariant()
                } else {
                    "set"
                }

                if ($action -eq "delete") {
                    if (Test-Path -LiteralPath $fullKeyPath) {
                        $existing = Get-ItemProperty -LiteralPath $fullKeyPath -Name $tweak.name -ErrorAction SilentlyContinue
                        if ($null -ne $existing) {
                            Remove-ItemProperty -LiteralPath $fullKeyPath -Name $tweak.name -Force -ErrorAction Stop
                            Write-Output "[Registry] Deleted $mountKey\$($tweak.path)\$($tweak.name)"
                        } else {
                            Write-Output "[Registry] Skip delete (not found): $mountKey\$($tweak.path)\$($tweak.name)"
                        }
                    } else {
                        Write-Output "[Registry] Skip delete (key missing): $mountKey\$($tweak.path)"
                    }
                    continue
                }

                $onlyIfExists = $false
                if ($null -ne $tweak.PSObject.Properties["only_if_exists"]) {
                    $onlyIfExists = [bool]$tweak.only_if_exists
                }

                if (-not (Test-Path -LiteralPath $fullKeyPath)) {
                    if ($onlyIfExists) {
                        Write-Output "[Registry] Skip (key not found): $mountKey\$($tweak.path)"
                        continue
                    }
                    New-Item -Path $fullKeyPath -Force | Out-Null
                }

                $regValueName = $tweak.name
                try {
                    Set-ItemProperty -LiteralPath $fullKeyPath -Name $regValueName -Value $tweak.value -Type $tweak.type -Force -ErrorAction Stop
                    Write-Output "[Registry] Set $mountKey\$($tweak.path)\$regValueName = $($tweak.value) ($($tweak.type))"
                } catch {
                    if ($onlyIfExists -or ($_.Exception -is [System.UnauthorizedAccessException]) -or ($_.Exception.Message -match 'Requested registry access is not allowed')) {
                        Write-Warning "[Registry] Skip (ACL protected): $mountKey\$($tweak.path)\$regValueName"
                    } else {
                        throw
                    }
                }
            }
        } finally {
            Write-Output "[Registry] Unloading hive $mountKey"
            $unloaded = $false
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                [GC]::Collect()
                [GC]::WaitForPendingFinalizers()
                Start-Sleep -Milliseconds 500
                & reg.exe unload $mountKey | Out-Host
                if ($LASTEXITCODE -eq 0) {
                    $unloaded = $true
                    break
                }
            }
            if ($unloaded) {
                [void]$Context.LoadedHives.Remove($mountKey)
            } else {
                Write-Warning "[Registry] reg unload failed after 3 attempts for $mountKey; fail-safe cleanup will retry."
            }
        }
    }
}

function Get-DriverInfCount {
    [CmdletBinding()]
    param(
        [AllowNull()][string]$DriverDir
    )

    if ([string]::IsNullOrWhiteSpace($DriverDir) -or -not (Test-Path -LiteralPath $DriverDir -PathType Container)) {
        return 0
    }

    return @(Get-ChildItem -LiteralPath $DriverDir -Filter "*.inf" -Recurse -File -ErrorAction SilentlyContinue).Count
}

function Invoke-InjectOfflineDrivers {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$MountDir,
        [AllowNull()][string]$DriverDir,
        [string]$Label = "install"
    )

    $infCount = Get-DriverInfCount -DriverDir $DriverDir
    if ($infCount -eq 0) {
        Write-Output "[Drivers] No .inf files found in '$DriverDir' ($Label). Skipping."
        return
    }

    Write-Output "[Drivers] Injecting $infCount .inf driver(s) from '$DriverDir' ($Label) into $MountDir..."
    $dismCode = Invoke-DismClean -Arguments @(
        "/Image:$MountDir",
        "/Add-Driver",
        "/Driver:$DriverDir",
        "/Recurse"
    ) -Label "Injecting $Label drivers"
    if ($dismCode -ne 0) {
        Write-Warning "[Drivers] DISM /Add-Driver ($Label) returned exit code $dismCode"
    } else {
        Write-Output "[Drivers] Successfully injected $Label drivers."
    }
}

function Get-BrandingTweaksList {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [Parameter(Mandatory = $true)][pscustomobject]$MergedProfile
    )

    $tweaks = [System.Collections.Generic.List[object]]::new()
    $branding = $MergedProfile.branding
    if ($null -eq $branding) {
        return $tweaks.ToArray()
    }
    $enabled = $false
    if ($null -ne $branding.PSObject.Properties["enabled"]) {
        $enabled = [bool]$branding.enabled
    }
    if (-not $enabled) {
        return $tweaks.ToArray()
    }

    if ($null -ne $branding.PSObject.Properties["dark_mode"] -and [bool]$branding.dark_mode) {
        $tweaks.Add([pscustomobject]@{
                hive = "DEFAULT"; path = "Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"
                name = "AppsUseLightTheme"; action = "set"; type = "DWord"; value = 0
                description = "Enable Dark Mode for apps"
            })
        $tweaks.Add([pscustomobject]@{
                hive = "DEFAULT"; path = "Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"
                name = "SystemUsesLightTheme"; action = "set"; type = "DWord"; value = 0
                description = "Enable Dark Mode for Windows shell"
            })
    }

    if ($null -ne $branding.PSObject.Properties["clean_taskbar"] -and [bool]$branding.clean_taskbar) {
        $tweaks.Add([pscustomobject]@{
                hive = "DEFAULT"; path = "Software\Microsoft\Windows\CurrentVersion\Search"
                name = "SearchboxTaskbarMode"; action = "set"; type = "DWord"; value = 1
                description = "Set taskbar search to icon-only"
            })
        $tweaks.Add([pscustomobject]@{
                hive = "DEFAULT"; path = "Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
                name = "ShowTaskViewButton"; action = "set"; type = "DWord"; value = 0
                description = "Hide Task View button"
            })
        $tweaks.Add([pscustomobject]@{
                hive = "DEFAULT"; path = "Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
                name = "TaskbarDa"; action = "set"; type = "DWord"; value = 0
                description = "Hide Widgets button on taskbar"
            })
        $tweaks.Add([pscustomobject]@{
                hive = "DEFAULT"; path = "Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
                name = "TaskbarMn"; action = "set"; type = "DWord"; value = 0
                description = "Hide Chat button on taskbar"
            })
    }

    $oemFields = @(
        @{ Prop = "oem_manufacturer"; Name = "Manufacturer" },
        @{ Prop = "oem_model";        Name = "Model" },
        @{ Prop = "oem_support_url";  Name = "SupportURL" },
        @{ Prop = "oem_support_hours";Name = "SupportHours" }
    )
    foreach ($f in $oemFields) {
        if ($null -ne $branding.PSObject.Properties[$f.Prop] -and -not [string]::IsNullOrWhiteSpace([string]$branding.($f.Prop))) {
            $tweaks.Add([pscustomobject]@{
                    hive = "SOFTWARE"; path = "Microsoft\Windows\CurrentVersion\OEMInformation"
                    name = $f.Name; action = "set"; type = "String"; value = [string]$branding.($f.Prop)
                    description = "Set OEM Information $($f.Name)"
                })
        }
    }

    if ($null -ne $branding.PSObject.Properties["oem_logo_file"] -and -not [string]::IsNullOrWhiteSpace([string]$branding.oem_logo_file)) {
        $srcLogo = Join-Path $Context.RepoRoot ([string]$branding.oem_logo_file)
        if (Test-Path -LiteralPath $srcLogo -PathType Leaf) {
            $tweaks.Add([pscustomobject]@{
                    hive = "SOFTWARE"; path = "Microsoft\Windows\CurrentVersion\OEMInformation"
                    name = "Logo"; action = "set"; type = "String"; value = "C:\Windows\System32\oemlogo.bmp"
                    description = "Set OEM logo path in System > About"
                })
        }
    }

    if ($null -ne $branding.PSObject.Properties["wallpaper_file"] -and -not [string]::IsNullOrWhiteSpace([string]$branding.wallpaper_file)) {
        $srcWp = Join-Path $Context.RepoRoot ([string]$branding.wallpaper_file)
        if (Test-Path -LiteralPath $srcWp -PathType Leaf) {
            $wpExt = [System.IO.Path]::GetExtension($srcWp)
            if ([string]::IsNullOrWhiteSpace($wpExt)) { $wpExt = ".png" }
            $tweaks.Add([pscustomobject]@{
                    hive = "DEFAULT"; path = "Control Panel\Desktop"
                    name = "Wallpaper"; action = "set"; type = "String"; value = "C:\Windows\Web\Wallpaper\Base11\wallpaper$wpExt"
                    description = "Set default desktop wallpaper"
                })
        }
    }

    if ($null -ne $branding.PSObject.Properties["lockscreen_file"] -and -not [string]::IsNullOrWhiteSpace([string]$branding.lockscreen_file)) {
        $srcLs = Join-Path $Context.RepoRoot ([string]$branding.lockscreen_file)
        if (Test-Path -LiteralPath $srcLs -PathType Leaf) {
            $lsExt = [System.IO.Path]::GetExtension($srcLs)
            if ([string]::IsNullOrWhiteSpace($lsExt)) { $lsExt = ".png" }
            $lsWinPath = "C:\Windows\Web\Wallpaper\Base11\lockscreen$lsExt"
            $tweaks.Add([pscustomobject]@{
                    hive = "SOFTWARE"; path = "Microsoft\Windows\CurrentVersion\PersonalizationCSP"
                    name = "LockScreenImagePath"; action = "set"; type = "String"; value = $lsWinPath
                    description = "Set lock screen image path"
                })
            $tweaks.Add([pscustomobject]@{
                    hive = "SOFTWARE"; path = "Microsoft\Windows\CurrentVersion\PersonalizationCSP"
                    name = "LockScreenImageUrl"; action = "set"; type = "String"; value = $lsWinPath
                    description = "Set lock screen image URL"
                })
            $tweaks.Add([pscustomobject]@{
                    hive = "SOFTWARE"; path = "Microsoft\Windows\CurrentVersion\PersonalizationCSP"
                    name = "LockScreenImageStatus"; action = "set"; type = "DWord"; value = 1
                    description = "Enable custom lock screen image"
                })
        }
    }

    return $tweaks.ToArray()
}

function Copy-BrandingAssets {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [Parameter(Mandatory = $true)][pscustomobject]$MergedProfile
    )

    $branding = $MergedProfile.branding
    if ($null -eq $branding -or $null -eq $branding.PSObject.Properties["enabled"] -or -not [bool]$branding.enabled) {
        Write-Output "[Branding] Branding is disabled for profile '$($MergedProfile.name)'. Skipping."
        return
    }

    $mountDir = $Context.MountDir
    $wallpaperTargetDir = Join-Path $mountDir "Windows\Web\Wallpaper\Base11"

    if ($null -ne $branding.PSObject.Properties["oem_logo_file"] -and -not [string]::IsNullOrWhiteSpace([string]$branding.oem_logo_file)) {
        $srcLogo = Join-Path $Context.RepoRoot ([string]$branding.oem_logo_file)
        if (Test-Path -LiteralPath $srcLogo -PathType Leaf) {
            $dstLogo = Join-Path $mountDir "Windows\System32\oemlogo.bmp"
            Copy-Item -LiteralPath $srcLogo -Destination $dstLogo -Force
            Write-Output "[Branding] Copied OEM logo -> $dstLogo"
        } else {
            Write-Warning "[Branding] OEM logo not found: $srcLogo"
        }
    }

    if ($null -ne $branding.PSObject.Properties["wallpaper_file"] -and -not [string]::IsNullOrWhiteSpace([string]$branding.wallpaper_file)) {
        $srcWp = Join-Path $Context.RepoRoot ([string]$branding.wallpaper_file)
        if (Test-Path -LiteralPath $srcWp -PathType Leaf) {
            if (-not (Test-Path -LiteralPath $wallpaperTargetDir)) {
                New-Item -ItemType Directory -Path $wallpaperTargetDir -Force | Out-Null
            }
            $wpExt = [System.IO.Path]::GetExtension($srcWp)
            if ([string]::IsNullOrWhiteSpace($wpExt)) { $wpExt = ".png" }
            $dstWp = Join-Path $wallpaperTargetDir "wallpaper$wpExt"
            Copy-Item -LiteralPath $srcWp -Destination $dstWp -Force
            Write-Output "[Branding] Copied wallpaper -> $dstWp"
        } else {
            Write-Warning "[Branding] Wallpaper not found: $srcWp"
        }
    }

    if ($null -ne $branding.PSObject.Properties["lockscreen_file"] -and -not [string]::IsNullOrWhiteSpace([string]$branding.lockscreen_file)) {
        $srcLs = Join-Path $Context.RepoRoot ([string]$branding.lockscreen_file)
        if (Test-Path -LiteralPath $srcLs -PathType Leaf) {
            if (-not (Test-Path -LiteralPath $wallpaperTargetDir)) {
                New-Item -ItemType Directory -Path $wallpaperTargetDir -Force | Out-Null
            }
            $lsExt = [System.IO.Path]::GetExtension($srcLs)
            if ([string]::IsNullOrWhiteSpace($lsExt)) { $lsExt = ".png" }
            $dstLs = Join-Path $wallpaperTargetDir "lockscreen$lsExt"
            Copy-Item -LiteralPath $srcLs -Destination $dstLs -Force
            Write-Output "[Branding] Copied lockscreen -> $dstLs"
        } else {
            Write-Warning "[Branding] Lockscreen image not found: $srcLs"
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

        $totalTargets = $MergedProfile.remove_appx.Count
        $targetIdx = 0
        $isInteractive = $false
        try { $isInteractive = (-not [Console]::IsOutputRedirected) -and ($null -ne $Host.UI.RawUI) } catch {}

        foreach ($target in $MergedProfile.remove_appx) {
            $targetIdx++
            $pct = [int][math]::Floor(($targetIdx / [double]$totalTargets) * 100)
            if ($isInteractive) {
                Write-InlineProgressBar -Percent $pct -Label "Removing Appx" -Extra "$targetIdx/$totalTargets" -SpinIndex $targetIdx
            }

            $matches = @($provisioned | Where-Object {
                    $_.DisplayName -ieq $target -or $_.PackageName -like "*$target*"
                })

            if ($matches.Count -eq 0) {
                $skippedCount++
                continue
            }

            foreach ($pkg in $matches) {
                try {
                    Remove-AppxProvisionedPackage -Path $mountDir -PackageName $pkg.PackageName -ErrorAction Stop | Out-Null
                    $removedCount++
                } catch {
                    if ($isInteractive) { [Console]::WriteLine("") }
                    Write-Warning "[Appx] Failed to remove $($pkg.PackageName): $($_.Exception.Message)"
                }
            }
        }
        if ($isInteractive) {
            Write-InlineProgressBar -Percent 100 -Label "Removing Appx" -Extra "removed=$removedCount, skip=$skippedCount" -Done
        }

        Write-Output "[Appx] Summary: removed=$removedCount, skipped=$skippedCount"
    }

    Write-BuildProgress -Stage 3 -Percent 58 -Message "Configuring optional Windows features..."
    # 2. Enable optional Windows features (offline only, with live DISM progress)
    if ($MergedProfile.enable_features.Count -gt 0) {
        foreach ($feature in $MergedProfile.enable_features) {
            Write-Output "[Features] Enabling offline feature: $feature"
            $featCode = Invoke-DismClean -Arguments @(
                "/Image:$mountDir",
                "/Enable-Feature",
                "/FeatureName:$feature",
                "/All",
                "/NoRestart"
            ) -Label "Enabling $feature"
            if ($featCode -eq 0) {
                Write-Output "[Features] Enabled: $feature"
            } else {
                Write-Warning "[Features] Could not enable '$feature' offline (exit code $featCode; may require external source/FoD)."
            }
        }
    } else {
        Write-Output "[Features] No optional features configured to enable for this profile."
    }

    # 2b. Disable and remove unwanted optional features offline (e.g. Recall)
    if ($null -ne $MergedProfile.PSObject.Properties["disable_features"] -and $MergedProfile.disable_features.Count -gt 0) {
        foreach ($feature in $MergedProfile.disable_features) {
            if ([string]::IsNullOrWhiteSpace($feature)) { continue }
            Write-Output "[Features] Removing offline optional feature: $feature"
            $remCode = Invoke-DismClean -Arguments @(
                "/Image:$mountDir",
                "/Disable-Feature",
                "/FeatureName:$feature",
                "/Remove",
                "/NoRestart"
            ) -Label "Removing $feature"
            if ($remCode -eq 0) {
                Write-Output "[Features] Removed: $feature"
            } else {
                Write-Output "[Features] Skip removing '$feature' (not present or already removed, code $remCode)."
            }
        }
    }

    Write-BuildProgress -Stage 3 -Percent 66 -Message "Applying offline registry tweaks, branding, and service settings..."
    # 3. Stage branding assets (wallpaper, lockscreen, OEM logo)
    Copy-BrandingAssets -Context $Context -MergedProfile $MergedProfile

    # 4. Single-pass offline registry tweaks (profile + disabled services + branding)
    $combinedTweaks = [System.Collections.Generic.List[object]]::new()
    foreach ($t in @($MergedProfile.registry_tweaks)) {
        $combinedTweaks.Add($t)
    }
    if ($null -ne $MergedProfile.PSObject.Properties["disable_services"]) {
        foreach ($svc in @($MergedProfile.disable_services)) {
            if ([string]::IsNullOrWhiteSpace($svc)) {
                continue
            }
            $combinedTweaks.Add([pscustomobject]@{
                    hive           = "SYSTEM"
                    path           = "ControlSet001\Services\$svc"
                    name           = "Start"
                    action         = "set"
                    type           = "DWord"
                    value          = 4
                    only_if_exists = $true
                    description    = "Disable safe unused service '$svc'"
                })
        }
    }
    foreach ($bt in @(Get-BrandingTweaksList -Context $Context -MergedProfile $MergedProfile)) {
        $combinedTweaks.Add($bt)
    }
    Invoke-OfflineRegistryTweaks -Context $Context -Tweaks $combinedTweaks.ToArray()

    # 5. Inject offline drivers into install.wim if present
    if (-not [string]::IsNullOrWhiteSpace($Context.DriversPath)) {
        $bootDriversDir = Join-Path $Context.DriversPath "boot"
        $installDriversDir = Join-Path $Context.DriversPath "install"
        Invoke-InjectOfflineDrivers -MountDir $mountDir -DriverDir $bootDriversDir -Label "boot-for-os"
        Invoke-InjectOfflineDrivers -MountDir $mountDir -DriverDir $installDriversDir -Label "install"
    }

    Write-BuildProgress -Stage 3 -Percent 74 -Message "Running offline DISM component cleanup..."
    # 6. Component store cleanup (strictly offline)
    Write-Output "[DISM] Running offline component cleanup on $mountDir..."
    $dismCode = Invoke-DismClean -Arguments @(
        "/Image:$mountDir",
        "/Cleanup-Image",
        "/StartComponentCleanup"
    ) -Label "Cleaning component store"
    if ($dismCode -ne 0) {
        Write-Warning "[DISM] /StartComponentCleanup returned exit code $dismCode"
    }
    Write-BuildProgress -Stage 3 -Percent 80 -Message "Offline image tweaks and cleanup completed."
}
