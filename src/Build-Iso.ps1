[CmdletBinding()]
param()

function Test-ValidInstallerBinary {
    param([Parameter(Mandatory = $true)][string]$FilePath)
    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) { return $false }
    $fi = Get-Item -LiteralPath $FilePath
    if ($fi.Length -lt 512KB) { return $false }
    $hdr = [byte[]]::new(4)
    $fs = [System.IO.File]::OpenRead($FilePath)
    try { [void]$fs.Read($hdr, 0, 4) } finally { $fs.Dispose() }
    if ($fi.Extension -ieq ".exe") {
        return ($hdr[0] -eq 0x4D -and $hdr[1] -eq 0x5A)  # MZ
    }
    if ($fi.Extension -ieq ".msi") {
        return ($hdr[0] -eq 0xD0 -and $hdr[1] -eq 0xCF -and $hdr[2] -eq 0x11 -and $hdr[3] -eq 0xE0)  # OLE MSI
    }
    if ($fi.Extension -in @(".msixbundle", ".msix")) {
        return ($hdr[0] -eq 0x50 -and $hdr[1] -eq 0x4B -and $hdr[2] -eq 0x03 -and $hdr[3] -eq 0x04)  # ZIP / MSIX
    }
    return $false
}

function Invoke-BuildIso {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [Parameter(Mandatory = $true)][pscustomobject]$MergedProfile
    )

    if ([string]::IsNullOrWhiteSpace($Context.OscdimgPath) -or -not (Test-Path -LiteralPath $Context.OscdimgPath -PathType Leaf)) {
        throw "oscdimg.exe path is missing or invalid: $($Context.OscdimgPath)"
    }

    $extractDir = $Context.ExtractDir
    $templatesDir = Join-Path $Context.RepoRoot "templates"
    $autounattendSrc = Join-Path $templatesDir "autounattend.xml"
    $postInstallSrc = Join-Path $templatesDir "post-install.ps1"

    if (-not (Test-Path -LiteralPath $autounattendSrc -PathType Leaf)) {
        throw "Template not found: $autounattendSrc"
    }
    if (-not (Test-Path -LiteralPath $postInstallSrc -PathType Leaf)) {
        throw "Template not found: $postInstallSrc"
    }

    Write-BuildProgress -Stage 4 -Percent 90 -Message "Staging autounattend.xml and OEM post-install payload..."
    Write-Output "[ISO] Staging autounattend.xml to ISO root..."
    $autounattendDst = Join-Path $extractDir "autounattend.xml"

    # Lookup EditionID and official generic install key from profiles/editions.json
    # (does NOT activate Windows; only selects edition and skips Product Key prompt)
    $editionId = ""
    $genericKey = ""
    $editionsFile = Join-Path $Context.RepoRoot "profiles\editions.json"
    if (Test-Path -LiteralPath $editionsFile -PathType Leaf) {
        $edCfg = Get-Content -LiteralPath $editionsFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $matchedEd = @($edCfg.editions) | Where-Object { $_.name -ieq $Context.Edition } | Select-Object -First 1
        if ($null -ne $matchedEd) {
            $editionId = [string]$matchedEd.edition_id
            $genericKey = [string]$matchedEd.generic_key
        }
    }
    if ([string]::IsNullOrWhiteSpace($editionId) -and $Context.Edition -ieq "Windows 11 Pro") {
        $editionId = "Professional"
        $genericKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T"
    }

    [xml]$unattendXml = Get-Content -LiteralPath $autounattendSrc -Raw -Encoding UTF8
    $nsMgr = [System.Xml.XmlNamespaceManager]::new($unattendXml.NameTable)
    $nsMgr.AddNamespace("u", "urn:schemas-microsoft-com:unattend")
    $pkNode = $unattendXml.SelectSingleNode("//u:UserData/u:ProductKey", $nsMgr)
    if ($null -ne $pkNode) {
        if ([string]::IsNullOrWhiteSpace($genericKey)) {
            [void]$pkNode.ParentNode.RemoveChild($pkNode)
            Write-Output "[ISO] Removed ProductKey node for custom edition '$($Context.Edition)'."
        } else {
            $keyElem = $pkNode.SelectSingleNode("u:Key", $nsMgr)
            if ($null -ne $keyElem) {
                $keyElem.InnerText = $genericKey
            }
            Write-Output "[ISO] Set generic install key in autounattend.xml for edition '$($Context.Edition)' ($editionId)."
        }
    }
    $unattendXml.Save($autounattendDst)

    # Write sources\ei.cfg to avoid Setup prompting for edition/retail key
    if (-not [string]::IsNullOrWhiteSpace($editionId)) {
        $eiCfgPath = Join-Path $extractDir "sources\ei.cfg"
        @(
            "[EditionID]",
            $editionId,
            "[Channel]",
            "Retail",
            "[VL]",
            "0"
        ) | Set-Content -LiteralPath $eiCfgPath -Encoding ASCII
        Write-Output "[ISO] Wrote sources\ei.cfg (EditionID=$editionId)"
    }

    $oemBase11Dir = Join-Path $extractDir '$OEM$\$1\Base11'
    New-Item -ItemType Directory -Path $oemBase11Dir -Force | Out-Null

    Write-Output '[ISO] Staging post-install.ps1 and packages.json into $OEM$\$1\Base11...'
    Copy-Item -LiteralPath $postInstallSrc -Destination (Join-Path $oemBase11Dir "post-install.ps1") -Force

    $wallpaperCsSrc = Join-Path $Context.RepoRoot "src\native\Wallpaper.cs"
    if (Test-Path -LiteralPath $wallpaperCsSrc -PathType Leaf) {
        Copy-Item -LiteralPath $wallpaperCsSrc -Destination (Join-Path $oemBase11Dir "Wallpaper.cs") -Force
    }

    $benchmarkSrc = Join-Path $Context.RepoRoot "scripts\Benchmark-Base11.ps1"
    if (Test-Path -LiteralPath $benchmarkSrc -PathType Leaf) {
        Copy-Item -LiteralPath $benchmarkSrc -Destination (Join-Path $oemBase11Dir "Benchmark-Base11.ps1") -Force
        Write-Output '[ISO] Staged Benchmark-Base11.ps1 into $OEM$\$1\Base11\'
    } else {
        Write-Warning "[ISO] Benchmark script not found at '$benchmarkSrc'. Skipping."
    }

    $packageList = @($MergedProfile.winget_packages)
    if (-not [string]::IsNullOrWhiteSpace($Context.CustomPackagesPath) -and (Test-Path -LiteralPath $Context.CustomPackagesPath -PathType Leaf)) {
        Write-Output "[ISO] Loading custom winget package selection from: $($Context.CustomPackagesPath)"
        $customRaw = Get-Content -LiteralPath $Context.CustomPackagesPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($customRaw -is [System.Array]) {
            $packageList = @($customRaw)
        } elseif ($null -ne $customRaw.PSObject.Properties["winget_packages"]) {
            $packageList = @($customRaw.winget_packages)
        } else {
            throw "Invalid custom packages manifest format in '$($Context.CustomPackagesPath)'."
        }
    }

    $disableTasks = @()
    if ($null -ne $MergedProfile.PSObject.Properties["disable_scheduled_tasks"]) {
        $disableTasks = @($MergedProfile.disable_scheduled_tasks)
    }

    # Optional offline app installer bundling (downloads official vendor binaries if -BundleOfflineApps is set,
    # and stages any .exe/.msi present in InstallersPath into $OEM$\$1\Base11\installers\)
    $stagedOfflineList = [System.Collections.Generic.List[object]]::new()
    $installersRoot = if ($Context.ContainsKey("InstallersPath") -and -not [string]::IsNullOrWhiteSpace([string]$Context.InstallersPath)) {
        [string]$Context.InstallersPath
    } else {
        Join-Path $Context.RepoRoot "installers"
    }
    $configuredOffline = @()
    if ($null -ne $MergedProfile.PSObject.Properties["offline_installers"]) {
        $configuredOffline = @($MergedProfile.offline_installers)
    }

    if ($Context.ContainsKey("BundleOfflineApps") -and [bool]$Context.BundleOfflineApps -and $configuredOffline.Count -gt 0) {
        if (-not (Test-Path -LiteralPath $installersRoot)) {
            New-Item -ItemType Directory -Path $installersRoot -Force | Out-Null
        }
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        foreach ($item in $configuredOffline) {
            if ([string]::IsNullOrWhiteSpace([string]$item.url) -or [string]::IsNullOrWhiteSpace([string]$item.filename)) { continue }
            $cachedFile = Join-Path $installersRoot ([string]$item.filename)
            if (-not (Test-ValidInstallerBinary -FilePath $cachedFile)) {
                $partFile = "$cachedFile.part"
                if (Test-Path -LiteralPath $partFile) { Remove-Item -LiteralPath $partFile -Force -ErrorAction SilentlyContinue }
                Write-Output "[ISO] Downloading offline installer '$($item.name)' -> $cachedFile..."
                try {
                    Invoke-WebRequest -Uri ([string]$item.url) -OutFile $partFile -UseBasicParsing -ErrorAction Stop
                    Move-Item -LiteralPath $partFile -Destination $cachedFile -Force
                    if (-not (Test-ValidInstallerBinary -FilePath $cachedFile)) {
                        Remove-Item -LiteralPath $cachedFile -Force -ErrorAction SilentlyContinue
                        throw "Downloaded file failed binary header/size validation."
                    }
                    $szMB = [math]::Round(((Get-Item -LiteralPath $cachedFile).Length / 1MB), 1)
                    Write-Output "[ISO] Downloaded $($item.filename) (${szMB} MB)"
                } catch {
                    Write-Warning "[ISO] Failed to download '$($item.name)': $($_.Exception.Message). Skipping offline bundle for this app."
                    if (Test-Path -LiteralPath $partFile) { Remove-Item -LiteralPath $partFile -Force -ErrorAction SilentlyContinue }
                }
            } else {
                Write-Output "[ISO] Using verified cached offline installer: $($item.filename)"
            }
        }
    }

    if (Test-Path -LiteralPath $installersRoot -PathType Container) {
        $localBinaries = @(Get-ChildItem -LiteralPath $installersRoot -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in @(".exe", ".msi", ".msixbundle", ".msix") -and (Test-ValidInstallerBinary -FilePath $_.FullName) })
        if ($localBinaries.Count -gt 0) {
            $oemInstallersDir = Join-Path $oemBase11Dir "installers"
            New-Item -ItemType Directory -Path $oemInstallersDir -Force | Out-Null

            # Load existing checksums if present to verify integrity before staging
            $knownHashes = @{}
            $localShaFile = Join-Path $installersRoot "checksums.sha256"
            if (Test-Path -LiteralPath $localShaFile -PathType Leaf) {
                foreach ($line in @(Get-Content -LiteralPath $localShaFile -ErrorAction SilentlyContinue)) {
                    if ($line -match '^([0-9A-Fa-f]{64})\s+\*?(.+)$') {
                        $knownHashes[$Matches[2].Trim().ToLowerInvariant()] = $Matches[1].ToUpperInvariant()
                    }
                }
            }

            $stagedShaLines = [System.Collections.Generic.List[string]]::new()
            foreach ($bin in $localBinaries) {
                $actualHash = (Get-FileHash -LiteralPath $bin.FullName -Algorithm SHA256).Hash.ToUpperInvariant()
                $keyName = $bin.Name.ToLowerInvariant()
                if ($knownHashes.ContainsKey($keyName) -and $knownHashes[$keyName] -ne $actualHash) {
                    Write-Warning "[ISO] SHA-256 mismatch for cached installer '$($bin.Name)' (expected $($knownHashes[$keyName]), got $actualHash). Skipping."
                    continue
                }

                Copy-Item -LiteralPath $bin.FullName -Destination (Join-Path $oemInstallersDir $bin.Name) -Force
                $stagedShaLines.Add("$actualHash  $($bin.Name)")

                $meta = $configuredOffline | Where-Object { $_.filename -ieq $bin.Name } | Select-Object -First 1
                if ($null -ne $meta) {
                    $stagedOfflineList.Add([ordered]@{
                            name      = [string]$meta.name
                            winget_id = [string]$meta.winget_id
                            filename  = $bin.Name
                            args      = [string]$meta.args
                            sha256    = $actualHash
                        })
                } else {
                    $defaultArgs = if ($bin.Extension -ieq ".msi") { "/qn /norestart" } else { "/S" }
                    $stagedOfflineList.Add([ordered]@{
                            name      = [System.IO.Path]::GetFileNameWithoutExtension($bin.Name)
                            winget_id = ""
                            filename  = $bin.Name
                            args      = $defaultArgs
                            sha256    = $actualHash
                        })
                }
            }
            if ($stagedShaLines.Count -gt 0) {
                $stagedShaLines | Set-Content -LiteralPath (Join-Path $oemInstallersDir "checksums.sha256") -Encoding ASCII
                $stagedShaLines | Set-Content -LiteralPath $localShaFile -Encoding ASCII
            }
            Write-Output ('[ISO] Staged ' + $stagedOfflineList.Count + ' verified offline installer(s) + checksums.sha256 into $OEM$\$1\Base11\installers\')
        }
    }

    $packagesPayload = [ordered]@{
        profile                 = $MergedProfile.name
        generated_at            = (Get-Date -Format "o")
        offline_installers      = @($stagedOfflineList.ToArray())
        winget_packages         = @($packageList)
        disable_scheduled_tasks = @($disableTasks)
    }
    $packagesJsonPath = Join-Path $oemBase11Dir "packages.json"
    $packagesPayload | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $packagesJsonPath -Encoding UTF8

    $modelName = "Base11 26H2"
    if ($null -ne $MergedProfile.PSObject.Properties["branding"] -and $null -ne $MergedProfile.branding.PSObject.Properties["oem_model"]) {
        $modelName = [string]$MergedProfile.branding.oem_model
    }
    $releasePayload = [ordered]@{
        name           = $modelName
        profile        = $MergedProfile.name
        edition        = $Context.Edition
        base11_version = "0.8.0"
        built_at       = (Get-Date -Format "o")
    }
    $releaseJsonPath = Join-Path $oemBase11Dir "release.json"
    $releasePayload | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $releaseJsonPath -Encoding UTF8
    Write-Output "[ISO] Wrote release metadata -> $releaseJsonPath"

    $biosBoot = Join-Path $extractDir "boot\etfsboot.com"
    $uefiBoot = Join-Path $extractDir "efi\microsoft\boot\efisys.bin"
    if (-not (Test-Path -LiteralPath $biosBoot -PathType Leaf)) {
        throw "BIOS boot sector file missing: $biosBoot"
    }
    if (-not (Test-Path -LiteralPath $uefiBoot -PathType Leaf)) {
        throw "UEFI boot image file missing: $uefiBoot"
    }

    $outputPath = [System.IO.Path]::GetFullPath($Context.OutputPath)
    $outputDir = Split-Path -Path $outputPath -Parent
    if (-not (Test-Path -LiteralPath $outputDir)) {
        New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
    }
    if (Test-Path -LiteralPath $outputPath) {
        Remove-Item -LiteralPath $outputPath -Force
    }

    $bootDataArg = "-bootdata:2#p0,e,b$biosBoot#pEF,e,b$uefiBoot"
    $argLine = "-m -o -u2 -udfver102 -bootdata:2#p0,e,b`"$biosBoot`"#pEF,e,b`"$uefiBoot`" `"$extractDir`" `"$outputPath`""
    if (-not ($biosBoot -match '\s' -or $uefiBoot -match '\s')) {
        $argLine = "-m -o -u2 -udfver102 $bootDataArg `"$extractDir`" `"$outputPath`""
    }

    Write-BuildProgress -Stage 4 -Percent 93 -Message "Building dual-boot ISO with oscdimg.exe..."
    Write-Output "[ISO] Building dual-boot (BIOS + UEFI) ISO: $outputPath"
    $oscdimgCode = Invoke-OscdimgWithProgress -OscdimgPath $Context.OscdimgPath -ArgumentLine $argLine -Label "Building ISO"
    if ($oscdimgCode -ne 0) {
        throw "oscdimg.exe failed with exit code $oscdimgCode."
    }

    if (-not (Test-Path -LiteralPath $outputPath -PathType Leaf)) {
        throw "Expected output ISO was not created: $outputPath"
    }

    Write-BuildProgress -Stage 4 -Percent 98 -Message "Computing SHA-256 checksum..."
    Write-Output "[ISO] Computing SHA-256 checksum..."
    $hash = Get-FileSha256WithProgress -FilePath $outputPath -Label "Computing SHA-256"
    $shaFile = "$outputPath.sha256"
    $fileName = [System.IO.Path]::GetFileName($outputPath)
    "$hash  $fileName" | Set-Content -LiteralPath $shaFile -Encoding ASCII

    $srcSizeBytes = (Get-Item -LiteralPath $Context.IsoPath).Length
    $dstSizeBytes = (Get-Item -LiteralPath $outputPath).Length
    $srcSizeGB = [math]::Round(($srcSizeBytes / 1GB), 2)
    $dstSizeGB = [math]::Round(($dstSizeBytes / 1GB), 2)
    $deltaGB = [math]::Round((($dstSizeBytes - $srcSizeBytes) / 1GB), 2)

    Write-BuildProgress -Stage 4 -Percent 100 -Message "ISO build and checksum completed."
    Write-Output ""
    Write-Output "=== Build Summary ==="
    Write-Output "Profile     : $($MergedProfile.name)"
    Write-Output "Edition     : $($Context.Edition)"
    Write-Output "Source ISO  : $($Context.IsoPath) ($srcSizeGB GB)"
    Write-Output "Output ISO  : $outputPath ($dstSizeGB GB, delta $deltaGB GB)"
    Write-Output "SHA-256     : $hash"
    Write-Output "Checksum    : $shaFile"
}
