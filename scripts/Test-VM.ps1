<#
.SYNOPSIS
    Creates a test VM (Hyper-V Gen 2 or VMware Workstation) for validating base11 ISO images.
.DESCRIPTION
    Auto-detects Hyper-V or VMware Workstation, refuses to overwrite existing VMs/disks,
    stores virtual disks under work\vm\, sets DVD/ISO boot first, and optionally disables
    TPM and Secure Boot to verify hardware-check bypass rules.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$IsoPath,
    [string]$VmName = "Base11-Test",
    [ValidateRange(2, 128)][int]$MemoryGB = 8,
    [ValidateRange(1, 32)][int]$CpuCount = 4,
    [ValidateRange(32, 2048)][int]$DiskGB = 64,
    [ValidateSet("Auto", "HyperV", "VMware")][string]$Provider = "Auto",
    [switch]$SimulateLegacyHardware,
    [switch]$Start
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Path $PSScriptRoot -Parent
$vmDir = Join-Path $repoRoot "work\vm"

if (-not (Test-Path -LiteralPath $IsoPath -PathType Leaf)) {
    Write-Error "ISO file not found: $IsoPath"
    exit 1
}
$resolvedIsoPath = (Resolve-Path -LiteralPath $IsoPath).Path

function Find-VMwareTool {
    param([Parameter(Mandatory = $true)][string]$ExeName)
    $cmd = Get-Command $ExeName -ErrorAction SilentlyContinue
    if ($null -ne $cmd) { return $cmd.Source }
    $candidates = @(
        (Join-Path $env:ProgramFiles "VMware\VMware Workstation\$ExeName"),
        (Join-Path ${env:ProgramFiles(x86)} "VMware\VMware Workstation\$ExeName")
    )
    foreach ($p in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($p) -and (Test-Path -LiteralPath $p -PathType Leaf)) {
            return $p
        }
    }
    return $null
}

$hasHyperV = ($null -ne (Get-Command "New-VM" -ErrorAction SilentlyContinue)) -and
             ($null -ne (Get-Command "Get-VM" -ErrorAction SilentlyContinue))
$vmrunPath = Find-VMwareTool -ExeName "vmrun.exe"
$vdiskMgrPath = Find-VMwareTool -ExeName "vmware-vdiskmanager.exe"
$hasVMware = (-not [string]::IsNullOrWhiteSpace($vmrunPath)) -and (-not [string]::IsNullOrWhiteSpace($vdiskMgrPath))

$selectedProvider = $Provider
if ($selectedProvider -eq "Auto") {
    if ($hasHyperV) {
        $selectedProvider = "HyperV"
    } elseif ($hasVMware) {
        $selectedProvider = "VMware"
    } else {
        $selectedProvider = "None"
    }
}

if ($selectedProvider -eq "VMware") {
    if (-not $hasVMware) {
        Write-Error "VMware Workstation tools (vmrun.exe / vmware-vdiskmanager.exe) were not found."
        exit 1
    }

    $targetDir = Join-Path $vmDir $VmName
    $vmxPath = Join-Path $targetDir "$VmName.vmx"
    $vmdkPath = Join-Path $targetDir "$VmName.vmdk"

    if ((Test-Path -LiteralPath $vmxPath) -or (Test-Path -LiteralPath $vmdkPath)) {
        Write-Error "VMware VM '$VmName' already exists in '$targetDir'. Choose a different -VmName or remove it manually."
        exit 1
    }

    New-Item -ItemType Directory -Path $targetDir -Force | Out-Null

    Write-Output "[VMware] Creating ${DiskGB} GB virtual disk: $vmdkPath"
    & $vdiskMgrPath -c -s "${DiskGB}GB" -a lsilogic -t 0 $vmdkPath | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "vmware-vdiskmanager.exe failed with exit code $LASTEXITCODE."
    }

    $memoryMB = $MemoryGB * 1024
    $secureBootLine = if ($SimulateLegacyHardware) { 'uefi.secureBoot.enabled = "FALSE"' } else { 'uefi.secureBoot.enabled = "TRUE"' }

    $vmxContent = @"
.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "21"
virtualHW.productCompatibility = "hosted"
displayName = "$VmName"
guestOS = "windows11-64"
firmware = "efi"
$secureBootLine
memsize = "$memoryMB"
numvcpus = "$CpuCount"
cpuid.coresPerSocket = "$CpuCount"
pciBridge0.present = "TRUE"
pciBridge0.pciSlotNumber = "17"
pciBridge4.present = "TRUE"
pciBridge4.virtualDev = "pcieRootPort"
pciBridge4.functions = "8"
pciBridge4.pciSlotNumber = "21"
pciBridge5.present = "TRUE"
pciBridge5.virtualDev = "pcieRootPort"
pciBridge5.functions = "8"
pciBridge5.pciSlotNumber = "22"
pciBridge6.present = "TRUE"
pciBridge6.virtualDev = "pcieRootPort"
pciBridge6.functions = "8"
pciBridge6.pciSlotNumber = "23"
pciBridge7.present = "TRUE"
pciBridge7.virtualDev = "pcieRootPort"
pciBridge7.functions = "8"
pciBridge7.pciSlotNumber = "24"
nvme0.present = "TRUE"
nvme0.pciSlotNumber = "224"
nvme0:0.present = "TRUE"
nvme0:0.fileName = "$VmName.vmdk"
sata0.present = "TRUE"
sata0.pciSlotNumber = "35"
sata0:1.present = "TRUE"
sata0:1.deviceType = "cdrom-image"
sata0:1.fileName = "$resolvedIsoPath"
sata0:1.startConnected = "TRUE"
bios.bootOrder = "cdrom,hdd"
ethernet0.present = "TRUE"
ethernet0.connectionType = "nat"
ethernet0.virtualDev = "e1000e"
ethernet0.addressType = "generated"
ethernet0.pciSlotNumber = "160"
usb_xhci.present = "TRUE"
usb_xhci.pciSlotNumber = "192"
sound.present = "TRUE"
sound.virtualDev = "hdaudio"
sound.autoDetect = "TRUE"
sound.pciSlotNumber = "33"
mks.enable3d = "TRUE"
svga.graphicsMemoryKB = "2097152"
powerType.powerOff = "soft"
powerType.reset = "soft"
powerType.suspend = "soft"
"@

    Set-Content -LiteralPath $vmxPath -Value $vmxContent -Encoding ASCII

    Write-Output ""
    Write-Output "=== VMware VM Ready ==="
    Write-Output "VMX            : $vmxPath"
    Write-Output "Memory / CPU   : ${MemoryGB} GB / ${CpuCount} vCPU"
    Write-Output "VMDK           : $vmdkPath (${DiskGB} GB NVMe)"
    Write-Output "ISO (Boot #1)  : $resolvedIsoPath"
    Write-Output "Legacy Bypass  : $([bool]$SimulateLegacyHardware) (no vTPM, Secure Boot=$(if ($SimulateLegacyHardware) { 'OFF' } else { 'ON' }))"
    Write-Output ""

    if ($Start) {
        Write-Output "[VMware] Starting VM..."
        & $vmrunPath -T ws start $vmxPath gui | Out-Host
    } else {
        Write-Output "Start VM with:"
        Write-Output "  `"$vmrunPath`" -T ws start `"$vmxPath`" gui"
    }
    exit 0
}

if ($selectedProvider -ne "HyperV" -or -not $hasHyperV) {
    Write-Warning "Neither Hyper-V nor VMware Workstation tools are available on this machine."
    Write-Output ""
    Write-Output "Equivalent manual VM configuration (VMware / VirtualBox):"
    Write-Output "  Firmware       : UEFI (Gen 2 equivalent)"
    Write-Output "  RAM            : ${MemoryGB} GB"
    Write-Output "  vCPU           : ${CpuCount}"
    Write-Output "  Disk           : ${DiskGB} GB (NVMe/SATA, dynamic)"
    Write-Output "  ISO            : $resolvedIsoPath (set CD/DVD as first boot device)"
    if ($SimulateLegacyHardware) {
        Write-Output "  TPM            : Disabled (testing LabConfig bypass)"
        Write-Output "  Secure Boot    : Disabled (testing LabConfig bypass)"
    } else {
        Write-Output "  TPM            : vTPM 2.0 enabled"
        Write-Output "  Secure Boot    : Enabled"
    }
    exit 1
}

$vhdxPath = Join-Path $vmDir "$VmName.vhdx"

$existingVm = Get-VM -Name $VmName -ErrorAction SilentlyContinue
if ($null -ne $existingVm) {
    Write-Error "A Hyper-V VM named '$VmName' already exists. Choose a different -VmName or remove it manually before retrying."
    exit 1
}

if (Test-Path -LiteralPath $vhdxPath) {
    Write-Error "VHDX already exists at '$vhdxPath'. Move/remove it or choose a different -VmName."
    exit 1
}

if (-not (Test-Path -LiteralPath $vmDir)) {
    New-Item -ItemType Directory -Path $vmDir -Force | Out-Null
}

$switchName = (Get-VMSwitch -SwitchType External -ErrorAction SilentlyContinue | Select-Object -First 1).Name
if ([string]::IsNullOrWhiteSpace($switchName)) {
    $switchName = (Get-VMSwitch -Name "Default Switch" -ErrorAction SilentlyContinue | Select-Object -First 1).Name
}

Write-Output "[Hyper-V] Creating Gen 2 VM '$VmName'..."
$newVmParams = @{
    Name               = $VmName
    Generation         = 2
    MemoryStartupBytes = ($MemoryGB * 1GB)
    NewVHDPath         = $vhdxPath
    NewVHDSizeBytes    = ($DiskGB * 1GB)
}
if (-not [string]::IsNullOrWhiteSpace($switchName)) {
    $newVmParams.SwitchName = $switchName
}

$vm = New-VM @newVmParams -ErrorAction Stop
Set-VMProcessor -VM $vm -Count $CpuCount -ErrorAction Stop
Set-VMMemory -VM $vm -DynamicMemoryEnabled $false -ErrorAction Stop

$dvd = Add-VMDvdDrive -VM $vm -Path $resolvedIsoPath -Passthru -ErrorAction Stop

if ($SimulateLegacyHardware) {
    Write-Output "[Hyper-V] Legacy hardware simulation enabled: disabling Secure Boot and vTPM."
    Set-VMFirmware -VM $vm -EnableSecureBoot Off -FirstBootDevice $dvd -ErrorAction Stop
} else {
    Write-Output "[Hyper-V] Enabling Secure Boot (MicrosoftWindows) and vTPM 2.0."
    Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate "MicrosoftWindows" -FirstBootDevice $dvd -ErrorAction Stop
    try {
        Set-VMKeyProtector -VM $vm -NewLocalKeyProtector -ErrorAction Stop
        Enable-VMTPM -VM $vm -ErrorAction Stop
    } catch {
        Write-Warning "[Hyper-V] Could not enable vTPM automatically: $($_.Exception.Message)"
    }
}

Write-Output ""
Write-Output "=== Hyper-V VM Ready ==="
Write-Output "Name           : $VmName (Generation 2)"
Write-Output "Memory / CPU   : ${MemoryGB} GB / ${CpuCount} vCPU"
Write-Output "VHDX           : $vhdxPath (${DiskGB} GB)"
Write-Output "ISO (Boot #1)  : $resolvedIsoPath"
Write-Output "Legacy Bypass  : $([bool]$SimulateLegacyHardware)"
Write-Output "Switch         : $(if ($switchName) { $switchName } else { 'None attached' })"
Write-Output ""

if ($Start) {
    Start-VM -Name $VmName | Out-Null
    vmconnect.exe localhost $VmName
} else {
    Write-Output "Start VM with:"
    Write-Output "  Start-VM -Name '$VmName' && vmconnect localhost '$VmName'"
}
