Custom Branding Assets for base11
===================================

Replace the files in this directory to customize your Windows 11 26H2 image:

- wallpaper.png   Recommended: 1920x1080 or 3840x2160 lossless PNG
                  (avoids JPEG banding/artifacts on dark gradients).
                  Copied to C:\Windows\Web\Wallpaper\Base11\wallpaper.<ext>
                  (built-in system images such as img0.jpg are never modified).
                  JPEGImportQuality=100 is also configured to prevent Windows
                  from re-compressing wallpapers.

- lockscreen.png  Dedicated 1920x1080 lossless PNG lock screen image
                  (dark upper-center for Windows 11 clock readability).
                  Copied to C:\Windows\Web\Wallpaper\Base11\lockscreen.<ext>.

- oemlogo.bmp     Required format: 120x120 24-bit BMP (uncompressed/lossless).
                  Copied to C:\Windows\System32\oemlogo.bmp and shown in
                  Settings > System > About.

To regenerate the default minimalist assets:
  .\src\Generate-DefaultAssets.ps1 -Force
