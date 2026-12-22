# base11

Build a bootable Windows 11 26H2 x64 ISO from an official Microsoft ISO. Choose a profile to remove bundled apps, adjust Windows settings, and preinstall tools.

base11 services the mounted image offline. It never runs DISM with `/Online`.

## Quick start

You'll need Windows 10 or 11 x64 with .NET Framework 4.8, an official Windows 11 26H2 x64 ISO, and **25 GB of free space** on the drive containing `work\`.

```bat
git clone https://github.com/KienPC1234/base11.git
cd base11
.\tui.bat
```

Select your ISO, edition, and profile in the menu. Review the packages and plugins, then start the build. If `oscdimg.exe` is missing, the menu can install the Windows ADK via `winget`.

Find the bootable ISO (BIOS and UEFI) and its SHA-256 checksum in `output\`.

## Profiles

| Profile | Best for | What's included |
| --- | --- | --- |
| `base` | Everyday use | 7-Zip, Firefox, Windows Terminal, and Visual C++ Redistributable |
| `dev` | Development | Everything in `base` plus WSL, Developer Mode, PowerShell 7, Git, VS Code, Docker Desktop, and more |
| `tech` | Troubleshooting | Everything in `base` plus Telnet Client, Sysinternals, Wireshark, PuTTY, Rufus, and more |

All three profiles remove the Edge browser, the OneDrive setup stub, Recall, and selected consumer apps. They keep WebView2, Defender, Firewall, SmartScreen, Windows Update, Microsoft Store, and `winget`.

The `base` apps and PowerShell 7 install offline. The remaining apps in `dev` and `tech` require internet access at first sign-in. See the [profile files](profiles/) for the full lists.

## Command line

Preview the changes without mounting the image.

```bat
.\tui.bat --iso "C:\ISO\Win11_26H2.iso" --profile base --dry-run
```

Build Windows 11 Pro with the `base` profile and a local account named `Admin`.

```bat
.\tui.bat --iso "C:\ISO\Win11_26H2.iso" --profile base --edition "Windows 11 Pro" --username Admin --offline
```

Add `--esd` for a smaller ISO. See the [customization guide](docs/CUSTOMIZATION.md) ([Tiếng Việt](docs/CUSTOMIZATION.vi.md)) for all CLI options, custom profiles, plugins, drivers, and logs.

## License

[MIT](LICENSE). This repository contains source code and templates only. Supply your own Windows ISO.
