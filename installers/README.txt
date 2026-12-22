Place optional offline Windows installers (.exe or .msi) in this directory.

How it works:
- Run build.ps1 with -BundleOfflineApps to automatically download official vendor
  installers defined in profiles/base.json (7-Zip, VC++ Redist x64, Firefox x64)
  into this folder and stage them into the ISO at $OEM$\$1\Base11\installers\.
- You can also drop your own .msi or silent .exe installers here.
- During first logon, C:\Base11\post-install.ps1 installs everything in this
  folder offline before checking internet or winget, and skips duplicate winget
  installs for apps already installed offline.

Binary files (*.exe, *.msi, *.msix*) in this folder are ignored by Git.
