<#
.SYNOPSIS
    Generates default branding assets for base11 using pure .NET System.Drawing.
.DESCRIPTION
    Creates assets/wallpaper.jpg (1920x1080) and assets/oemlogo.bmp (120x120 24-bit BMP)
    only if they do not already exist, unless -Force is specified.
#>
[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path (Split-Path -Path $PSScriptRoot -Parent) "assets"),
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Drawing -ErrorAction Stop

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

function New-DefaultWallpaper {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$Width = 1920,
        [int]$Height = 1080
    )

    $bmp = [System.Drawing.Bitmap]::new($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bmp)

    try {
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit

        $rect = [System.Drawing.Rectangle]::new(0, 0, $Width, $Height)
        $colorTopLeft = [System.Drawing.Color]::FromArgb(13, 17, 23)       # #0D1117
        $colorBottomRight = [System.Drawing.Color]::FromArgb(22, 27, 34)   # #161B22
        $gradBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($rect, $colorTopLeft, $colorBottomRight, 45.0)
        try {
            $graphics.FillRectangle($gradBrush, $rect)
        } finally {
            $gradBrush.Dispose()
        }

        # Subtle dot grid
        $dotBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(28, 139, 148, 158))
        try {
            $spacing = 48
            for ($y = $spacing; $y -lt $Height; $y += $spacing) {
                for ($x = $spacing; $x -lt $Width; $x += $spacing) {
                    $graphics.FillEllipse($dotBrush, $x - 1, $y - 1, 2, 2)
                }
            }
        } finally {
            $dotBrush.Dispose()
        }

        # Minimalist accent rule + title
        $accentPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(110, 56, 139, 253), 2)
        $fontTitle = [System.Drawing.Font]::new("Segoe UI", 28, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $fontSub = [System.Drawing.Font]::new("Consolas", 14, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $titleBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(220, 230, 237, 243))
        $subBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(145, 139, 148, 158))
        $format = [System.Drawing.StringFormat]::new()
        $format.Alignment = [System.Drawing.StringAlignment]::Center
        $format.LineAlignment = [System.Drawing.StringAlignment]::Center

        try {
            $centerX = [float]($Width / 2)
            $centerY = [float]($Height / 2)
            $graphics.DrawLine($accentPen, $centerX - 64, $centerY - 28, $centerX + 64, $centerY - 28)
            $graphics.DrawString("BASE11 // 26H2", $fontTitle, $titleBrush, $centerX, $centerY + 2, $format)
            $graphics.DrawString("OFFLINE DEV & TECH WORKSTATION IMAGE", $fontSub, $subBrush, $centerX, $centerY + 34, $format)
        } finally {
            $accentPen.Dispose()
            $fontTitle.Dispose()
            $fontSub.Dispose()
            $titleBrush.Dispose()
            $subBrush.Dispose()
            $format.Dispose()
        }

        $jpegCodec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() |
            Where-Object { $_.MimeType -eq "image/jpeg" } |
            Select-Object -First 1
        $encoderParams = [System.Drawing.Imaging.EncoderParameters]::new(1)
        $encoderParams.Param[0] = [System.Drawing.Imaging.EncoderParameter]::new([System.Drawing.Imaging.Encoder]::Quality, [long]88)
        try {
            $bmp.Save($Path, $jpegCodec, $encoderParams)
        } finally {
            $encoderParams.Dispose()
        }
    } finally {
        $graphics.Dispose()
        $bmp.Dispose()
    }
}

function New-DefaultOemLogo {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$Size = 120
    )

    $bmp = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bmp)

    try {
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit

        $bgColor = [System.Drawing.Color]::FromArgb(13, 17, 23) # #0D1117
        $graphics.Clear($bgColor)

        $borderPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(56, 139, 253), 3)
        $font = [System.Drawing.Font]::new("Segoe UI", 42, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $textBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(240, 246, 252))
        $format = [System.Drawing.StringFormat]::new()
        $format.Alignment = [System.Drawing.StringAlignment]::Center
        $format.LineAlignment = [System.Drawing.StringAlignment]::Center

        try {
            $graphics.DrawRectangle($borderPen, 3, 3, $Size - 7, $Size - 7)
            $graphics.DrawString("B11", $font, $textBrush, [float]($Size / 2), [float]($Size / 2 + 1), $format)
        } finally {
            $borderPen.Dispose()
            $font.Dispose()
            $textBrush.Dispose()
            $format.Dispose()
        }

        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Bmp)
    } finally {
        $graphics.Dispose()
        $bmp.Dispose()
    }
}

$wallpaperPath = Join-Path $OutputDir "wallpaper.jpg"
$oemLogoPath = Join-Path $OutputDir "oemlogo.bmp"

if ($Force -or -not (Test-Path -LiteralPath $wallpaperPath -PathType Leaf)) {
    New-DefaultWallpaper -Path $wallpaperPath
    Write-Output "[Assets] Generated $wallpaperPath"
} else {
    Write-Output "[Assets] Keeping existing $wallpaperPath"
}

if ($Force -or -not (Test-Path -LiteralPath $oemLogoPath -PathType Leaf)) {
    New-DefaultOemLogo -Path $oemLogoPath
    Write-Output "[Assets] Generated $oemLogoPath"
} else {
    Write-Output "[Assets] Keeping existing $oemLogoPath"
}
