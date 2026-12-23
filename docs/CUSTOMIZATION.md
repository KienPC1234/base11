# Base11 Customization Guide

> Language: **English** | [Tiếng Việt](CUSTOMIZATION.vi.md)

Technical reference for customizing Profiles, Registry policies, Appx packages, Optional Capabilities, Offline Installers, Plugins, Branding, Drivers, and ISO build options in **base11** (native `.NET Framework 4.8` C# architecture).

---

## 1. Profile Inheritance Architecture

Built-in profiles live in `profiles/` (`base.json`, `dev.json`, `tech.json`). User-defined profiles placed in `profiles/custom/*.json` are automatically discovered by the interactive TUI.

### Inheritance Rules (`extends`)

- Any profile other than `base.json` implicitly inherits `base.json` when `extends` is omitted.
- Multi-level inheritance is supported: `base` -> `dev` -> `custom-a` -> `custom-b`.
- Set `"extends": "none"` to build a standalone profile without inheriting `base.json`.
- Circular inheritance chains are detected automatically and aborted during profile resolution.

### Merge and Override Semantics

| Field | Behavior When Declared in a Child Profile |
|---|---|
| `remove_appx`, `enable_features`, `disable_features`, `remove_capabilities`, `disable_services`, `disable_scheduled_tasks`, `winget_packages` | Appended and deduplicated (case-insensitive). Use the corresponding `exclude_*` array to drop items inherited from a parent profile. |
| `registry_tweaks` | Keyed by `(hive, path, name)`. Declaring a matching key in a child profile **replaces the parent entry in-place**. |
| `branding` | Merged property-by-property; non-null/non-empty child values override parent values. |
| `offline_installers` | Keyed by `filename`. Matching child entries override parent entries. |
| `plugins` | Keyed by `id`. Child profiles can override plugin settings, set `"enabled": false`, or remove the plugin completely via `exclude_plugins`. |

---

## 2. Profile JSON Schema Reference

| Field | Type | Description |
|---|---|---|
| `name` | `string` | Profile identifier (used in the output ISO filename). |
| `description` | `string` | Short summary displayed in the TUI. |
| `extends` | `string` | Parent profile name (`"base"`, `"dev"`, `"tech"`), relative/absolute `.json` path, or `"none"`. |
| `branding` | `object` | OEM metadata, Dark Mode, Taskbar, Wallpaper, Lockscreen, and OEM Logo paths. |
| `remove_onedrive` | `bool` | Remove offline `OneDriveSetup.exe` stubs and default Start shortcut (`true` by default; set `false` in a child profile to keep OneDrive). |
| `auto_launch_installer` | `bool` | Automatically launch `Base11AppInstaller.exe` on first sign-in via `FirstLogonCommands` when online `winget_packages` exist (`true` by default; set `false` for manual Desktop launch only). |
| `remove_appx` / `exclude_appx` | `string[]` | Substring patterns matched against provisioned Appx `PackageName` (`DISM /Remove-ProvisionedAppxPackage`). |
| `enable_features` | `string[]` | Optional Feature names to enable (`DISM /Enable-Feature /All /NoRestart`), e.g. `Microsoft-Windows-Subsystem-Linux`. |
| `disable_features` / `exclude_features` | `string[]` | Optional Feature names to remove (`DISM /Disable-Feature /Remove /NoRestart`), e.g. `Recall`. |
| `remove_capabilities` / `exclude_capabilities` | `string[]` | Substring patterns matched against `Capability Identity` (`DISM /Remove-Capability`), e.g. `Browser.InternetExplorer~~~~0.0.11.0`. |
| `disable_services` / `exclude_services` | `string[]` | Service names under `SYSTEM\ControlSet001\Services\<Name>` set to `Start = 4` (Disabled). Skipped safely if the service key does not exist. |
| `disable_scheduled_tasks` / `exclude_scheduled_tasks` | `string[]` | Task Scheduler paths disabled during the `specialize` stage. |
| `registry_tweaks` | `object[]` | Registry values written directly to offline hives (`DEFAULT`, `SOFTWARE`, `SYSTEM`). |
| `offline_installers` | `object[]` | `.msi`, `.exe`, or `.msixbundle` installers auto-downloaded, SHA-256 verified, and staged into the ISO. |
| `winget_packages` / `exclude_winget_packages` | `string[]` | Online `winget` package IDs installed at first logon by `Base11AppInstaller.exe`. |
| `plugins` / `exclude_plugins` | `object[]` / `string[]` | Plugin definitions executed during `offline` or `specialize` stages. |

### Example Custom Profile

Create `profiles/custom/workstation.json`:

```json
{
  "name": "workstation",
  "extends": "dev",
  "description": "Developer workstation: keeps Xbox Game Bar, drops Docker, adds Neovim and custom registry tweaks.",
  "branding": {
    "oem_model": "Base11 {VERSION} - Workstation"
  },
  "exclude_appx": [
    "Microsoft.GamingApp",
    "Microsoft.XboxGamingOverlay"
  ],
  "exclude_services": [
    "XblAuthManager",
    "XblGameSave"
  ],
  "registry_tweaks": [
    {
      "hive": "SOFTWARE",
      "path": "Policies\\Microsoft\\Windows\\GameDVR",
      "name": "AllowGameDVR",
      "type": "DWord",
      "value": 1,
      "description": "Override base.json to re-enable GameDVR"
    },
    {
      "hive": "DEFAULT",
      "path": "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced",
      "name": "TaskbarAl",
      "type": "DWord",
      "value": 0,
      "description": "Left-align taskbar icons"
    }
  ],
  "winget_packages": [
    "Neovim.Neovim",
    "Obsidian.Obsidian"
  ],
  "exclude_winget_packages": [
    "Docker.DockerDesktop"
  ]
}
```

### `registry_tweaks` Entry Specification

| Property | Accepted Values | Notes |
|---|---|---|
| `hive` | `"DEFAULT"`, `"SOFTWARE"`, `"SYSTEM"` | `DEFAULT` mounts `Users\Default\NTUSER.DAT` (applies to all new accounts). `SYSTEM` must target `ControlSet001\...` (never `CurrentControlSet`). |
| `path` | Subkey path string | Omit leading backslashes. |
| `name` | Value name or `"(Default)"` | Use `"(Default)"` to set the key's default value. |
| `type` | `"DWord"`, `"QWord"`, `"String"`, `"ExpandString"` | Missing subkeys are created automatically. |
| `value` | Integer or string | Value to write. |
| `action` | `"delete"` (optional) | Deletes the named value instead of writing (`type` and `value` can be omitted). |

---

## 3. Plugin System

Base11 supports multi-format plugins cached under `installers/plugins/<id>/` (gitignored) with mandatory **SHA-256** verification before guest execution.

### Supported Plugin Types

| `type` | Supported `stage` | Execution Command |
|---|---|---|
| `cs` | `specialize` and/or `offline` | Auto-compiled by built-in `csc.exe` into `<name>.exe` at ISO build time, SHA-256 verified, and executed directly. Supports `offline_args` for dual-stage (`offline` + `specialize`) C# modules. |
| `bat` / `cmd` | `specialize` or `offline` | `cmd.exe /c "<script>" <args>` (working directory set to the plugin folder). |
| `ps1` | `specialize` or `offline` | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File "<script>" <args>`. |
| `reg` | `specialize` | `reg.exe import "<file.reg>"`. |
| `msi` | `specialize` | `msiexec.exe /i "<file.msi>" <args>` (defaults to `/qn /norestart`). |
| `exe` | `specialize` | Direct execution: `"<file.exe>" <args>`. |

### Post-Run Verification (`verify` and C# Plugin SDK)

- **Simple plugins (`bat`/`ps1`/`reg`/`msi`/`exe`):** Add an optional `"verify"` object with `"files_absent"` and/or `"files_present"` (supports environment variables like `%ProgramFiles(x86)%` and `*` wildcards). `Base11Provisioner` evaluates them automatically and logs `[OK]`/`[WARN]` to `C:\Base11\setup-complete.log`.
- **Standardized C# Plugin SDK (`src/native/Common/PluginSdk.cs`):** Automatically linked into every `"type": "cs"` plugin by `csc.exe`. Inherit `Base11Plugin`, override any combination of `OnOffline(ctx)`, `OnSpecialize(ctx)`, and `OnVerify(ctx)`, and call `PluginRunner.Run(new MyPlugin(), args)` from `Main()`. Use `"references": ["System.Management.dll", ...]` in JSON to link additional `.NET Framework 4.8` assemblies.

| `PluginContext` Member | Purpose |
|---|---|
| `ctx.Log.Ok / Info / Warn / Error` | Emits structured lines forwarded directly to `C:\Base11\setup-complete.log`. |
| `ctx.Run(exe, args, timeoutMs)` | Runs a hidden subprocess in `ctx.PluginDir` and returns `ExitCode`, `StdOut`, `StdErr`. |
| `ctx.PatchProtectedFile(path, fn)` | Backs up ACL, takes ownership, patches a `TrustedInstaller` file, and always restores ownership + ACL in `finally`. |
| `ctx.MountPath(rel)` / `ctx.PluginFile(name)` | Resolves paths inside the mounted offline WIM (`--offline`) or the plugin folder. |
| `ctx.PathExists / AssertFileAbsent / AssertFilePresent` | Supports `%ENV%` expansion and `*` wildcards for post-run assertions. |
| `ctx.GetRegString / SetRegDWord / SetRegString` | Safe Registry read/write helpers. |

Starter C# plugin template (`plugins/my-plugin/MyPlugin.cs`):

```csharp
using Base11.PluginSdk;

internal sealed class MyPlugin : Base11Plugin
{
    public override int OnOffline(PluginContext ctx)
    {
        ctx.Log.Info("Mounted WIM at: " + ctx.MountDir);
        return 0;
    }

    public override int OnSpecialize(PluginContext ctx)
    {
        ctx.Log.Ok("Applied custom guest logic.");
        return 0;
    }

    public override int OnVerify(PluginContext ctx)
    {
        ctx.AssertFilePresent(@"%SystemRoot%\System32\cmd.exe", "cmd.exe OK", "cmd.exe missing");
        return 0;
    }

    private static int Main(string[] args) { return PluginRunner.Run(new MyPlugin(), args); }
}
```

### Execution Stages (`stage`)

1. **`"stage": "specialize"` (default if omitted):**
   - Staged into `sources\$OEM$\$1\Base11\plugins\<id>\` alongside a generated `checksums.sha256`.
   - `Base11Provisioner.exe` verifies SHA-256 hashes of the main file and every dependency in `files` before execution during Windows Setup (`specialize`).
   - All output and exit codes are logged to `C:\Base11\setup-complete.log`.
2. **`"stage": "offline"`:**
   - Executed on the host machine during Stage 3 while `install.wim` is mounted.
   - Never staged into the output ISO.
   - Supports `{MOUNT}` substitution in `args` and exposes `BASE11_MOUNT_DIR` and `BASE11_REPO_ROOT` environment variables.

### Plugin Sources (Remote URL or Local)

- **Remote URL:** Provide `url` (supports direct `https://...` or dynamic `github-latest://owner/repo/asset-*.msi` to always fetch the latest GitHub Release asset) and optionally a pinned `sha256`. The builder downloads missing files into `installers/plugins/<id>/` automatically.
- **Local Files:** Place files in `plugins/<id>/<filename>` and omit `url`. The builder copies them into the cache and computes SHA-256 hashes during ISO staging.

### Example: C# Plugin Module (`plugins/remove-edge/RemoveEdge.cs`)

```json
{
  "id": "remove-edge",
  "name": "Remove Microsoft Edge (C# module + ShadowWhisperer, preserves WebView2)",
  "enabled": true,
  "type": "cs",
  "filename": "RemoveEdge.cs",
  "offline_args": "--offline \"{MOUNT}\"",
  "args": "-auto",
  "files": [
    {
      "filename": "Edge.bat",
      "url": "https://raw.githubusercontent.com/ShadowWhisperer/Remove-MS-Edge/main/Batch/Edge.bat"
    },
    {
      "filename": "setup.x64.exe",
      "url": "https://raw.githubusercontent.com/ShadowWhisperer/Remove-MS-Edge/main/_Source/setup.x64.exe",
      "sha256": "0950336e0d633eb645e0cf66780d2102a182caa184264d4f62146fe229f636e7"
    }
  ]
}
```

### Example: Simple Script Plugin with Declarative `verify`

```json
{
  "id": "simple-cleanup",
  "name": "Simple batch cleanup with automatic verification",
  "enabled": true,
  "type": "bat",
  "filename": "cleanup.bat",
  "verify": {
    "files_absent": ["%ProgramFiles(x86)%\\Example\\bloat.exe"],
    "files_present": ["%SystemRoot%\\System32\\cmd.exe"]
  }
}
```

### Example: Local `.reg` Plugin and Offline Host Hook

```json
{
  "id": "custom-registry-pack",
  "name": "Import custom registry pack",
  "enabled": true,
  "type": "reg",
  "stage": "specialize",
  "filename": "custom.reg"
}
```

```json
{
  "id": "offline-mount-hook",
  "name": "Custom offline image hook",
  "enabled": true,
  "type": "ps1",
  "stage": "offline",
  "filename": "hook.ps1",
  "args": "-MountDir \"{MOUNT}\""
}
```

---

## 4. Offline Installers and Online Winget Packages

### Offline Installers (`offline_installers`)

- `.msi` and `.exe` binaries are downloaded to `installers/`, validated by binary magic headers (`MZ` or OLE MSI compound header, rejecting HTML error pages), hashed into `checksums.sha256`, and staged into the ISO.
- `url` supports direct `https://...`, `github-latest://owner/repo/asset-*.msi`, and **`winget://<PackageId>`** (or `winget://<PackageId>?type=wix`, which resolves the latest x64 `Installer Url` + official `Installer SHA256` via `winget show` and verifies the hash automatically). If `url` is omitted, `winget_id` is used automatically.
- `Base11Provisioner.exe` enforces a strict manifest allowlist and SHA-256 verification before running any installer.
- Any `.msixbundle`, `.msix`, `.appxbundle`, or `.appx` entry in `offline_installers` (such as `WindowsTerminal.msixbundle`) is provisioned directly into the offline WIM via `DISM /Add-ProvisionedAppxPackage /SkipLicense`.

```json
{
  "name": "7-Zip x64",
  "winget_id": "7zip.7zip",
  "filename": "7z-x64.msi",
  "url": "winget://7zip.7zip",
  "args": "/qn /norestart"
}
```

### Online Winget Packages (`winget_packages`)

- `Base11AppInstaller.exe` and its Desktop shortcut are compiled and staged **only when** the resolved `winget_packages` list contains at least one entry.
- Profiles with zero online packages (such as `base.json`) omit `Base11AppInstaller.exe` completely, leaving the Desktop clean.

---

## 5. Branding and Visual Assets

| Asset | File Path | Technical Requirements |
|---|---|---|
| Desktop Wallpaper | `assets/wallpaper.png` | PNG or JPG (4K 3840x2160 recommended). Applied via `templates/base11.theme`. |
| Lockscreen Image | `assets/lockscreen.png` | PNG or JPG. Applied via `PersonalizationCSP` / `LockScreenImage`. |
| OEM Logo (Settings -> System -> About) | `assets/oemlogo.bmp` | 24-bit BMP, 120x120 px recommended. |
| Builder / Guest Tool Icon | `assets/base11.ico` | Multi-resolution ICO (`16, 32, 48, 64, 256` px), embedded via `/win32icon:`. |
| Default Theme | `templates/base11.theme` | ASCII `.theme` template; wallpaper filename is substituted automatically from `branding.wallpaper_file`. |

Set `"branding": { "enabled": false }` in a profile to disable all branding overrides, or override individual file paths under `branding`. Use `{VERSION}` in `oem_model` (or string registry values) to automatically inject the Windows `DisplayVersion` detected from the source WIM (e.g. `24H2`, `25H2`, `26H2`).

---

## 6. Offline Drivers and Editions

### Driver Injection (`drivers/`)

| Directory | Target Image | Recommended Driver Types |
|---|---|---|
| `drivers/boot/` | `boot.wim` (WinPE Setup) + `install.wim` | Storage controllers: Intel VMD/RST, NVMe, RAID, VirtIO SCSI. |
| `drivers/install/` | `install.wim` only (Windows OS) | Wi-Fi, LAN Ethernet, Chipset, Audio, Touchpad. |

Extract driver packages containing `.inf`, `.sys`, and `.cat` files into subdirectories under the appropriate folder (recursive injection is enabled).

### Editions Catalog (`config/editions.json`)

`config/editions.json` lists supported Windows 11 editions and Microsoft's official generic retail install keys. These keys only select the target edition and skip the Product Key screen during Setup; they do not activate Windows. The builder matches `name` dynamically against `install.wim` / `install.esd` indexes at build time.

---

## 7. Zero-OOBE Accounts and CLI Reference

### Local Account Options

- **Interactive TUI (Step 5):** Selecting `Standard WIM (LZX + Auto User)` or `Compact ESD (Max + Auto User)` prompts for a custom local Administrator username (defaults to `Admin`, blank password, skips OOBE). Selecting `Manual OOBE` lets you create the account interactively during Windows Setup.
- **Headless CLI:** Pass `--username <Name>` to enable Zero-OOBE auto-account creation, or omit it for Manual OOBE.

### CLI Parameters (`tui.bat` / `work\bin\Base11.exe`)

| Flag | Description |
|---|---|
| `--rebuild` | Force recompilation of `work\bin\Base11.exe` (`tui.bat` only; source edits already trigger automatic rebuilds). |
| `--iso <path>` | Path to the source Windows 11 ISO. Launches the TUI if omitted. |
| `--profile <name>` | Built-in profile name in `profiles/` (`base`, `dev`, `tech`). Default: `base`. |
| `--profile-path <path>` | Path to any external or custom profile `.json` file. |
| `--edition <name>` | Target edition inside WIM/ESD. Default: `Windows 11 Pro`. |
| `--username <name>` | Create a Zero-OOBE Local Admin account with a blank password. |
| `--computer-name <name>` | Set Windows `ComputerName` in `specialize` pass (NetBIOS, max 15 chars). |
| `--timezone <tz>` | Windows TimeZone ID (e.g. `SE Asia Standard Time`), `auto` (host timezone, default), or `off`. |
| `--offline` | Bundle verified offline installers from the profile into the ISO. |
| `--esd` | Compress `install.wim` to `install.esd` (`/Compress:recovery`) for minimum ISO size. |
| `--output <path>` | Output ISO file path (a matching `.sha256` file is written alongside). |
| `--work-dir <path>` | Temporary extraction and mount directory (requires >= 25 GB free). |
| `--lang <locale>` | Override `UILanguage` in `autounattend.xml` (auto-detected from WIM by default). |
| `--packages-file <path>` | JSON manifest overriding `offline_installers`, `winget_packages`, and `plugins`. |
| `--keep-work` | Preserve `work\iso_extract` and `work\mount` after build completion for inspection. |
| `--dry-run` | Validate prerequisites and print the merged profile plan without modifying any image. |
| `--pause` | Wait for Enter before exiting. |

### Headless CLI Examples

```bat
:: 1. Preview merged custom profile plan without modifying images
.\tui.bat --iso "C:\ISO\Win11.iso" --profile-path "profiles\custom\workstation.json" --dry-run

:: 2. Build trimmed LZX-compressed base ISO with custom Zero-OOBE user and offline installers
.\tui.bat --iso "C:\ISO\Win11.iso" --profile base --edition "Windows 11 Pro" --username Kien --offline

:: 3. Build compact ESD dev ISO
.\tui.bat --iso "C:\ISO\Win11.iso" --profile dev --username Dev --offline --esd
```

---

## 8. Verification and Logs

- **Automated VM Testing** (VMware Workstation or Hyper-V Gen 2):

```powershell
.\scripts\Test-VM.ps1 -IsoPath ".\output\Base11_26H2_base.iso" -SimulateLegacyHardware -Start
```

- **Host Build Log:** `logs\build_YYYYMMDD_HHMMSS.log`.
- **Guest Provisioning Logs:**
  - `C:\Base11\setup-complete.log`: Power Plan, Scheduled Tasks, Plugins (including `remove-edge`), Offline Installers, and exit codes.
  - `C:\Base11\install.log`: Online `winget` installation log (present only when `winget_packages` is non-empty).
- **Safety Invariants:** Do not disable Windows Defender, Windows Firewall, SmartScreen, Windows Update (`wuauserv`, `UsoSvc`, `BITS`, `DoSvc`), Microsoft Store, `winget`, or remove Edge WebView2 Runtime.
