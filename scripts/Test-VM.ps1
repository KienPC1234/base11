<#
.SYNOPSIS
    Creates a Hyper-V Gen 2 test VM for validating base11 ISO images.
.DESCRIPTION
    Checks Hyper-V availability (printing VMware/VirtualBox equivalents if absent),
    refuses to overwrite existing VMs, stores the VHDX under work\vm\, sets DVD boot
    first, and optionally disables TPM and Secure Boot to verify bypass rules.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$IsoPath,
    [string]$VmName = "Base11-Test",
    [ValidateRange(2, 128)][int]$MemoryGB = 8,
    [ValidateRange(1, 32)][int]$CpuCount = 4,
    [ValidateRange(32, 2048)][int]$DiskGB = 64,
    [switch]$SimulateLegacyHardware
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Path $PSScriptRoot -Parent
$vhdxDir = Join-Path $repoRoot "work\vm"
$vhdxPath = Join-Path $vhdxDir "$VmName.vhdx"

if (-not (Test-Path -LiteralPath $IsoPath -PathType Leaf)) {
    Write-Error "ISO file not found: $IsoPath"
    exit 1
}
$resolvedIsoPath = (Resolve-Path -LiteralPath $IsoPath).Path

$hasHyperV = ($null -ne (Get-Command "New-VM" -ErrorAction SilentlyContinue)) -and
             ($null -ne (Get-Command "Get-VM" -ErrorAction SilentlyContinue))

if (-not $hasHyperV) {
    Write-Warning "Hyper-V PowerShell cmdlets are not available on this machine."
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

# Refuse to delete or overwrite existing VM
$existingVm = Get-VM -Name $VmName -ErrorAction SilentlyContinue
if ($null -ne $existingVm) {
    Write-Error "A Hyper-V VM named '$VmName' already exists. Choose a different -VmName or remove it manually before retrying."
    exit 1
}

if (Test-Path -LiteralPath $vhdxPath) {
    Write-Error "VHDX already exists at '$vhdxPath'. Move/remove it or choose a different -VmName."
    exit 1
}

if (-not (Test-Path -LiteralPath $vhdxDir)) {
    New-Item -ItemType Directory -Path $vhdxDir -Force | Out-Null
}

$switchName = (Get-VMSwitch -SwitchType External -ErrorAction SilentlyContinue | Select-Object -First 1).Name
if ([string]::IsNullOrWhiteSpace($switchName)) {
    $switchName = (Get-VMSwitch -Name "Default Switch" -ErrorAction SilentlyContinue | Select-Object -First 1).Name
}

Write-Output "[VM] Creating Hyper-V Gen 2 VM '$VmName'..."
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
    Write-Output "[VM] Legacy hardware simulation enabled: disabling Secure Boot and vTPM."
    Set-VMFirmware -VM $vm -EnableSecureBoot Off -FirstBootDevice $dvd -ErrorAction Stop
} else {
    Write-Output "[VM] Enabling Secure Boot (MicrosoftWindows) and vTPM 2.0."
    Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate "MicrosoftWindows" -FirstBootDevice $dvd -ErrorAction Stop
    try {
        Set-VMKeyProtector -VM $vm -NewLocalKeyProtector -ErrorAction Stop
        Enable-VMTPM -VM $vm -ErrorAction Stop
    } catch {
        Write-Warning "[VM] Could not enable vTPM automatically: $($_.Exception.Message)"
    }
}

Write-Output ""
Write-Output "=== VM Ready ==="
Write-Output "Name           : $VmName (Generation 2)"
Write-Output "Memory / CPU   : ${MemoryGB} GB / ${CpuCount} vCPU"
Write-Output "VHDX           : $vhdxPath (${DiskGB} GB)"
Write-Output "ISO (Boot #1)  : $resolvedIsoPath"
Write-Output "Legacy Bypass  : $([bool]$SimulateLegacyHardware)"
Write-Output "Switch         : $(if ($switchName) { $switchName } else { 'None attached' })"
Write-Output ""
Write-Output "Start VM with:"
Write-Output "  Start-VM -Name '$VmName' && vmconnect localhost '$VmName'"
