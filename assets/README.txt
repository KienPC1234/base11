Custom Branding Assets for base11
===================================

Replace the files in this directory to customize your Windows 11 26H2 image:

- wallpaper.jpg   Recommended: 1920x1080 or 2560x1440 JPEG.
                  Copied to C:\Windows\Web\Wallpaper\Base11\wallpaper.jpg
                  (built-in system images such as img0.jpg are never modified).

- lockscreen.jpg  Optional separate lock screen JPEG.
                  If not supplied, profiles default to assets/wallpaper.jpg.

- oemlogo.bmp     Required format: 120x120 24-bit BMP.
                  Copied to C:\Windows\System32\oemlogo.bmp and shown in
                  Settings > System > About.

To regenerate the default minimalist assets:
  .\src\Generate-DefaultAssets.ps1 -Force
