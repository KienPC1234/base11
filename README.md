# base11

Offline Windows 11 26H2 x64 ISO customizer in pure PowerShell for developers and IT technicians.

All image servicing runs strictly offline against `/Image:<MountDir>` (`/Online` is never used). Core OS components are preserved: Windows Defender, Windows Update, Edge WebView2, Microsoft Store, .NET Framework, Print Spooler, LAN sharing, and virtualization.

## Requirements

- Windows 10/11 x64 with PowerShell 5.1 or 7+ (run as **Administrator**)
- **25 GB** free disk space on the `-WorkDir` volume
- Official Windows 11 26H2 x64 ISO from Microsoft
- Windows ADK Deployment Tools (`oscdimg.exe`):

```powershell
winget install --id Microsoft.WindowsADK --exact
```

## Quick Start

```powershell
git clone https://github.com/KienPC1234/base11.git
cd base11
```

**Interactive TUI** (ISO picker, profile selector, `winget` checkboxes, live progress):

```powershell
.\build.ps1
```

**Headless CLI:**

```powershell
# Preview merged plan without mounting
.\build.ps1 -IsoPath "C:\ISO\Win11_26H2.iso" -Profile dev -DryRun

# Build bootable ISO (BIOS + UEFI) + SHA-256 checksum
.\build.ps1 -IsoPath "C:\ISO\Win11_26H2.iso" -Profile dev -Edition "Windows 11 Pro"
```

**Test in VM** (auto-detects Hyper-V Gen 2 or VMware Workstation):

```powershell
.\scripts\Test-VM.ps1 -IsoPath ".\output\Base11_26H2_dev.iso" -SimulateLegacyHardware -Start
```

## Profiles

| Profile | Extends | Optional Features | Key Optimizations | First-Logon `winget` Apps |
| --- | --- | --- | --- | --- |
| `base` | None | None | Removes 28 consumer Appx, Edge browser (keeps WebView2), Copilot/Recall/Widgets/Telemetry policies, 16 unused services, 14 telemetry tasks; Dark Mode, clean taskbar, Classic Context Menu, Fast Startup off | `7zip.7zip`, `Microsoft.VCRedist.2015+.x64`, `Mozilla.Firefox` |
| `dev` | `base` | `WSL`, `VirtualMachinePlatform` | NTFS Long Paths, Developer Mode | Base + `Git`, `VSCode`, `WindowsTerminal`, `PowerShell`, `DockerDesktop`, `NodeJS.LTS`, `Python 3.12`, `ripgrep`, `fzf` |
| `tech` | `base` | `TelnetClient` | Inherits `base` | Base + `Notepad++`, `Sysinternals`, `Wireshark`, `PuTTY`, `WinSCP`, `Rufus`, `CrystalDiskInfo`, `Everything` |

## CLI Parameters

| Parameter | Default | Description |
| --- | --- | --- |
| `-IsoPath` | `""` | Source Windows 11 ISO. If omitted, launches `tui.ps1` |
| `-Profile` | `dev` | Built-in profile name (`base`, `dev`, `tech`) or any custom `profiles\<name>.json` |
| `-ProfilePath` | `""` | Path to any external shareable profile `.json` (supports `extends`, `exclude_winget_packages`, `exclude_appx`) |
| `-Edition` | `Windows 11 Pro` | Target edition inside `install.wim` / `install.esd` |
| `-WorkDir` | `.\work` | Temporary extraction and mount directory |
| `-OutputPath` | `.\output\Base11_26H2_<Profile>.iso` | Output ISO path (`.sha256` written alongside) |
| `-CustomPackagesPath` | `""` | Custom JSON manifest overriding `winget_packages` |
| `-DriversPath` | `.\drivers` | Contains `boot\` (WinPE + OS) and `install\` (OS only) `.inf` drivers |
| `-InstallersPath` | `.\installers` | Folder for offline `.exe`/`.msi` installers staged into the ISO |
| `-BundleOfflineApps` | `$false` | Download official Firefox, 7-Zip, VC++ Redist, PowerShell 7, and Windows Terminal into `installers\` with SHA-256 verification |
| `-UseEsd` | `$false` | Compress `install.wim` to `install.esd` (`/Compress:recovery`) |
| `-DryRun` | `$false` | Validate prerequisites and print plan without modifying images |

## Customization

- **Drivers:** Drop extracted `.inf` folders into `drivers/boot/` (NVMe/VMD/RST, injected into `boot.wim` and `install.wim`) or `drivers/install/` (Wi-Fi/LAN/Chipset, injected into `install.wim`).
- **Branding:** Replace `assets/wallpaper.png`, `assets/lockscreen.png`, or `assets/oemlogo.bmp` (120x120 24-bit BMP), or toggle `branding.enabled` in `profiles/*.json`. Regenerate defaults with `.\src\Generate-DefaultAssets.ps1 -Force`.
- **Progress Protocol:** `build.ps1` writes `[STAGE <1..4>/4][<0..100>%] <Message>` to `stdout` for TUI/GUI/CI parsing.
- **Post-Install & Benchmark:** `C:\Base11\post-install.ps1` runs at first logon (logs to `C:\Base11\install.log`). Run `C:\Base11\Benchmark-Base11.ps1` inside the VM to generate a footprint report on Desktop.

## Structure

```text
build.ps1          CLI entry point, transcript logging, fail-safe cleanup
tui.ps1            Pure PowerShell interactive TUI
profiles/          Built-in profiles (base.json, dev.json, tech.json)
profiles/custom/   User/shared custom JSON profiles (see example.json)
src/               Check-Environment, Image-Handler, Apply-Tweaks, Build-Iso, Generate-DefaultAssets
templates/         autounattend.xml (edition-matched key, BypassNRO, manual disk picker), post-install.ps1
scripts/           Test-VM.ps1, Benchmark-Base11.ps1
```

## Disclaimer & License

This repository contains automation scripts and templates only. It does not distribute Windows ISOs or copyrighted Microsoft binaries. Licensed under [MIT](LICENSE).
