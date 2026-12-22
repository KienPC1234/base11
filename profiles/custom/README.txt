Place your personal or shared custom profile JSON files in this directory.

Built-in profiles live in the parent folder (profiles/base.json, dev.json, tech.json).
Custom profiles here can inherit from any built-in profile via "extends": "dev" (or "base"/"tech"),
add apps/tweaks, or remove inherited items using "exclude_winget_packages" and "exclude_appx".

Usage:
  .\build.ps1 -IsoPath "C:\ISO\Win11.iso" -ProfilePath ".\profiles\custom\example.json" -BundleOfflineApps
  Or run .\build.ps1 and choose "CUSTOM..." in the interactive TUI.
