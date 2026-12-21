# base11

**base11** is a PowerShell CLI tool for customizing and repackaging Windows 11 26H2 ISO images offline for developers and IT technicians.

All image servicing runs strictly offline against a mounted WIM image (`/Image:<MountDir>`). The tool never modifies the running host OS (`/Online` is never used) and does not bundle or distribute proprietary Microsoft binaries or ISO images.

## Profiles

Profiles are data-driven JSON files under `profiles/` with single-inheritance support via `extends`.

| Profile | Extends | Optional Features Enabled | Extra Registry / UX Tweaks | Winget Packages (First Logon) |
| --- | --- | --- | --- | --- |
| `base` | None | None | AI/Copilot/Recall/Widgets/Telemetry off, OneDrive setup removed, Update no auto-reboot, Classic Context Menu, Fast Startup off, 16 safe services disabled, minimal Start pins, Edge browser removed (WebView2 preserved) | `7zip.7zip`, `Microsoft.VCRedist.2015+.x64`, `Mozilla.Firefox` |
| `dev` | `base` | `Microsoft-Windows-Subsystem-Linux`, `VirtualMachinePlatform` | NTFS Long Paths, Developer Mode | Base + `Git.Git`, `Microsoft.VisualStudioCode`, `Microsoft.WindowsTerminal`, `Microsoft.PowerShell`, `Docker.DockerDesktop`, `OpenJS.NodeJS.LTS`, `Python.Python.3.12`, `BurntSushi.ripgrep.MSVC`, `junegunn.fzf` |
| `tech` | `base` | `TelnetClient` | Inherits `base` | Base + `Notepad++.Notepad++`, `Sysinternals.Suite`, `WiresharkFoundation.Wireshark`, `PuTTY.PuTTY`, `WinSCP.WinSCP`, `Rufus.Rufus`, `CrystalDewWorld.CrystalDiskInfo`, `voidtools.Everything` |

All profiles preserve core OS components: Windows Defender, Windows Update, Edge WebView2, Microsoft Store, .NET Framework, Print Spooler, LAN file sharing, and virtualization platforms.

## Requirements

- Windows 10/11 x64 host running PowerShell 5.1 or PowerShell 7+
- Administrator privileges (required for `Mount-DiskImage`, `DISM`, and offline registry hive loading)
- At least **25 GB** free disk space on the volume containing `-WorkDir`
- Windows ADK Deployment Tools (`oscdimg.exe`):

```powershell
winget install --id Microsoft.WindowsADK --exact
```

During installation, ensure **Deployment Tools** is selected.

## Quick Start

### Interactive TUI Mode

Run `build.ps1` with no arguments (or run `tui.ps1` directly) to launch the pure PowerShell interactive interface:

```powershell
.\build.ps1
```

The TUI lets you pick a Windows 11 ISO, select a profile with arrow keys, toggle individual `winget` packages with Spacebar, choose between `Build ISO` and `DryRun`, and monitor live `[STAGE X/4][YY%]` progress.

### Headless CLI Mode

1. Download an official Windows 11 26H2 x64 ISO from Microsoft.
2. Validate your environment and preview the merged execution plan with `-DryRun`:

```powershell
.\build.ps1 -IsoPath "C:\ISO\Win11_26H2_x64.iso" -Profile dev -DryRun
```

3. Build the customized bootable ISO (BIOS + UEFI):

```powershell
.\build.ps1 -IsoPath "C:\ISO\Win11_26H2_x64.iso" -Profile dev -Edition "Windows 11 Pro"
```

Outputs are written to `output/Base11_26H2_<Profile>.iso` along with a `.sha256` checksum file. Execution logs are stored in `logs/build_<timestamp>.log`.

## CLI Parameters

| Parameter | Required | Default | Description |
| --- | --- | --- | --- |
| `-IsoPath` | No | `""` | Path to the source Windows 11 ISO image. If omitted, launches `tui.ps1` |
| `-Profile` | No | `dev` | Profile name (`base`, `dev`, `tech`) |
| `-Edition` | No | `Windows 11 Pro` | Target edition name inside `install.wim` or `install.esd` |
| `-WorkDir` | No | `.\work` | Working directory for extracted ISO files and mount point |
| `-OutputPath` | No | `.\output\Base11_26H2_<Profile>.iso` | Destination path for the rebuilt ISO |
| `-CustomPackagesPath` | No | `""` | Optional JSON manifest overriding the profile's `winget_packages` list |
| `-DriversPath` | No | `.\drivers` | Root directory containing `boot\` and `install\` driver folders |
| `-UseEsd` | No | `$false` | Re-compress `install.wim` to `install.esd` (`/Compress:recovery`) for smaller ISO size |
| `-DryRun` | No | `$false` | Validate environment and print the merged plan without mounting or modifying images |

## Deep Optimizations (v0.3.0)

| Category | Scope | Details |
| --- | --- | --- |
| AI / Privacy Policies | Offline `SOFTWARE` / `DEFAULT` | Disables Copilot, Recall / AI Snapshots, Widgets (`AllowNewsAndInterests`), Telemetry (`AllowTelemetry = 0`), Advertising ID, and Tailored Experiences |
| Startup / Update | Offline `DEFAULT` / `SOFTWARE` | Deletes `OneDriveSetup` from `Run`; sets `NoAutoRebootWithLoggedOnUsers = 1` for Windows Update |
| UX / Power | Offline `DEFAULT` / `SYSTEM` + First Logon | Classic single-tier Context Menu, disables Fast Startup (`HiberbootEnabled = 0`), sets High Performance on desktops/VMs or keeps Balanced on laptops |
| Disabled Services | Offline `SYSTEM\ControlSet001\Services` | Sets `Start = 4` for 16 safe unused/telemetry services (`DiagTrack`, `dmwappushservice`, `MapsBroker`, `RetailDemo`, `WerSvc`, `DPS`, `PhoneSvc`, `XblAuthManager`, `XblGameSave`, `XboxGipSvc`, `XboxNetApiSvc`, `lfsvc`, `WpcMonSvc`, `WalletService`, `SEMgrSvc`, `wisvc`) |
| Telemetry Tasks | First Logon (`post-install.ps1`) | Disables 14 telemetry, CEIP, feedback, Family Safety, and sustainability tasks |
| Developer Settings | Offline (`dev` profile) | Enables NTFS Long Paths (`LongPathsEnabled = 1`) and Developer Mode (`AllowDevelopmentWithoutDevLicense = 1`) |

## Driver Injection

Place extracted driver folders (containing `.inf`, `.sys`, `.cat` files) under `drivers/`:

- `drivers/boot/`: Storage controllers (Intel VMD/RST, NVMe). Automatically injected into both `boot.wim` (index 2) and `install.wim` (index 1).
- `drivers/install/`: Runtime drivers (Wi-Fi, LAN, Chipset, Audio). Automatically injected into `install.wim` (index 1).

Empty directories are skipped cleanly. Binary driver files are ignored by `.gitignore`.

## Customization & Branding (v0.4.0)

Branding is controlled by the `branding` object in `profiles/*.json` and supports single-field overrides through `extends` (`enabled`, `dark_mode`, `clean_taskbar`, `oem_manufacturer`, `oem_model`, `oem_support_url`, `oem_support_hours`, `wallpaper_file`, `lockscreen_file`, `oem_logo_file`).

- **Dark Mode & Clean Taskbar:** Applied offline to the `Default` user hive (`AppsUseLightTheme = 0`, `SystemUsesLightTheme = 0`, icon-only search box, hidden Task View/Widgets/Chat).
- **Wallpaper & Lockscreen:** Custom images are copied to `C:\Windows\Web\Wallpaper\Base11\` without overwriting locked system files (`img0.jpg`). At first logon, `post-install.ps1` refreshes the desktop wallpaper immediately via `SystemParametersInfo` and `C:\Base11\release.json` records build metadata.
- **OEM About Info:** `assets/oemlogo.bmp` is copied to `C:\Windows\System32\oemlogo.bmp` and registered under `SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation`.

To replace default visuals, drop your own `wallpaper.png` (lossless recommended), optional `lockscreen.png`, and 120x120 24-bit `oemlogo.bmp` into `assets/`. `JPEGImportQuality = 100` is also set offline so Windows does not down-compress wallpapers. To regenerate defaults:

```powershell
.\src\Generate-DefaultAssets.ps1 -Force
```

## Progress Log Protocol (GUI / CI Integration)

`build.ps1` emits plain-text progress lines to `stdout` without ANSI escape codes:

```text
[STAGE <Stage>/4][<Percent>%] <Message>
```

| Stage | Range | Operations |
| --- | --- | --- |
| `1/4` | `0%` - `15%` | Admin, free space, source ISO, and Windows ADK checks |
| `2/4` | `15%` - `45%` | ISO mount, extraction, WIM/ESD export, offline WIM mount |
| `3/4` | `45%` - `80%` | Provisioned Appx removal, optional features, offline registry tweaks, DISM cleanup |
| `4/4` | `80%` - `100%` | WIM commit, unattended/OEM staging, `oscdimg` ISO build, SHA-256 checksum |

## Post-Install Behavior

- `templates/autounattend.xml` bypasses TPM, Secure Boot, RAM, and CPU checks, enables `BypassNRO` for local account creation, disables automatic BitLocker device encryption, and keeps the interactive disk partitioning screen so you select target partitions manually.
- `templates/post-install.ps1` and the merged `packages.json` are staged to `\$OEM$\$1\Base11\` and invoked at `FirstLogonCommands`, logging package installation status to `C:\Base11\install.log`.

## Architecture

```text
build.ps1                  Entry point, transcript logging, orchestration, fail-safe cleanup
tui.ps1                    Pure PowerShell interactive TUI (ANSI + arrow keys + progress bar)
profiles/
  base.json                Shared bloatware list, registry tweaks, and base packages
  dev.json                 Developer profile extending base
  tech.json                Technician profile extending base
src/
  Check-Environment.ps1    Admin, free space, source ISO, and ADK oscdimg.exe checks
  Image-Handler.ps1        ISO mount/extract, WIM/ESD export, offline mount, safe cleanup
  Apply-Tweaks.ps1         Profile merge, Appx removal, optional features, offline registry, cleanup
  Build-Iso.ps1            Staging autounattend/OEM payload, dual-boot ISO build, SHA-256 report
templates/
  autounattend.xml         Windows 11 x64 unattended answer file (edition-matched generic key)
  post-install.ps1         Fault-tolerant first-logon provisioning and winget installer
scripts/
  Test-VM.ps1              Auto-detects Hyper-V Gen 2 or VMware Workstation to spin up test VMs
  Benchmark-Base11.ps1     Read-only footprint and verification reporter (staged to C:\Base11\)
```

## Disclaimer

This repository contains only automation scripts and configuration templates. It does not include, host, or redistribute Windows installation media or copyrighted Microsoft software. You must supply your own legally obtained Windows 11 ISO image.

## License

MIT. See [LICENSE](LICENSE).
