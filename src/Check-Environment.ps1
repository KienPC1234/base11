[CmdletBinding()]
param()

function Set-Base11ConsoleFont {
    [CmdletBinding()]
    param(
        [string[]]$PreferredFonts = @("JetBrains Mono", "JetBrainsMono Nerd Font", "Cascadia Mono"),
        [int16]$FontSize = 16,
        [string]$BundledFontPath = (Join-Path (Split-Path -Path $PSScriptRoot -Parent) "assets\fonts\JetBrainsMono-Regular.ttf")
    )

    # Windows Terminal ignores SetCurrentConsoleFontEx (ConPTY); only apply in classic conhost
    if (-not [string]::IsNullOrWhiteSpace($env:WT_SESSION)) {
        return $false
    }
    try {
        if ([Console]::IsOutputRedirected) { return $false }
    } catch {
        return $false
    }

    try {
        if (-not ("Base11Native.ConsoleFont" -as [type])) {
            Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace Base11Native {
    public static class ConsoleFont {
        private const int STD_OUTPUT_HANDLE = -11;
        private const int TMPF_TRUETYPE = 4;
        private const uint WM_FONTCHANGE = 0x001D;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        public struct COORD {
            public short X;
            public short Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct CONSOLE_FONT_INFO_EX {
            public uint cbSize;
            public uint nFont;
            public COORD dwFontSize;
            public int FontFamily;
            public int FontWeight;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string FaceName;
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int AddFontResourceW(string lpszFilename);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetCurrentConsoleFontEx(IntPtr hConsoleOutput, bool bMaximumWindow, ref CONSOLE_FONT_INFO_EX lpConsoleCurrentFontEx);

        public static bool LoadSessionFont(string ttfPath) {
            int added = AddFontResourceW(ttfPath);
            if (added > 0) {
                UIntPtr res;
                SendMessageTimeout(HWND_BROADCAST, WM_FONTCHANGE, UIntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 500, out res);
                return true;
            }
            return false;
        }

        public static bool Apply(string faceName, short size) {
            IntPtr hOut = GetStdHandle(STD_OUTPUT_HANDLE);
            if (hOut == IntPtr.Zero || hOut == new IntPtr(-1)) return false;
            var info = new CONSOLE_FONT_INFO_EX();
            info.cbSize = (uint)Marshal.SizeOf(typeof(CONSOLE_FONT_INFO_EX));
            info.FontFamily = TMPF_TRUETYPE;
            info.FontWeight = 400;
            info.dwFontSize = new COORD { X = 0, Y = size };
            info.FaceName = faceName;
            return SetCurrentConsoleFontEx(hOut, false, ref info);
        }
    }
}
"@ -ErrorAction Stop
        }
    } catch {
        return $false
    }

    $chosenFont = $null
    try {
        Add-Type -AssemblyName System.Drawing -ErrorAction Stop
        $families = ([System.Drawing.Text.InstalledFontCollection]::new()).Families.Name
        foreach ($candidate in $PreferredFonts) {
            if ($families -contains $candidate) {
                $chosenFont = $candidate
                break
            }
        }
    } catch {
        $chosenFont = $null
    }

    # If not installed system-wide, load bundled JetBrainsMono-Regular.ttf for this console session only
    if ($chosenFont -ne "JetBrains Mono" -and -not [string]::IsNullOrWhiteSpace($BundledFontPath) -and (Test-Path -LiteralPath $BundledFontPath -PathType Leaf)) {
        try {
            if ([Base11Native.ConsoleFont]::LoadSessionFont($BundledFontPath)) {
                $chosenFont = "JetBrains Mono"
            }
        } catch {}
    }

    if ([string]::IsNullOrWhiteSpace($chosenFont)) {
        return $false
    }

    try {
        return [Base11Native.ConsoleFont]::Apply($chosenFont, $FontSize)
    } catch {
        return $false
    }
}

function Write-Base11Logo {
    [CmdletBinding()]
    param(
        [string]$Version = "0.8.0",
        [string]$Subtitle = "Windows 11 26H2 Offline Builder",
        [switch]$Compact
    )

    $esc = [char]27
    $rst = "$esc[0m"
    $dim = "$esc[2m"
    $gFull  = [string][char]0x2588
    $gShade = [string][char]0x2591
    $gTL    = [string][char]0x2554; $gTR = [string][char]0x2557
    $gBL    = [string][char]0x255A; $gBR = [string][char]0x255D
    $gDH    = [string][char]0x2550; $gDV = [string][char]0x2551

    # Pure-ASCII template (# = full block 0x2588, . = light shade 0x2591)
    $rawArt = @(
        " ###########    #########    #########  ##########    ####  #### ",
        "..###.....###  ###.....###  ###.....###..###.....#   ..### ..### ",
        " .###    .### .###    .### .###    ...  .###  # .     .###  .### ",
        " .##########  .########### ..#########  .######       .###  .### ",
        " .###.....### .###.....###  ........### .###..#       .###  .### ",
        " .###    .### .###    .###  ###    .### .### .   #    .###  .### ",
        " ###########  #####   #####..#########  ##########    ##### #####",
        "...........  .....   .....  .........  ..........    ..... ..... "
    )

    # Cyan -> Sky -> Cobalt -> Indigo gradient (ANSI 24-bit foreground)
    $fgColors = @(
        "$esc[38;2;56;189;248m",
        "$esc[38;2;59;177;246m",
        "$esc[38;2;72;165;248m",
        "$esc[38;2;96;165;250m",
        "$esc[38;2;109;148;250m",
        "$esc[38;2;122;134;248m",
        "$esc[38;2;129;140;248m",
        "$esc[38;2;71;85;105m"
    )
    $shadeCol = "$esc[38;2;51;65;85m"
    $borderCol = "$esc[38;2;56;189;248m"

    $innerW = 70
    $bar = $gDH * $innerW

    Write-Host ""
    Write-Host "  ${borderCol}$gTL$bar$gTR${rst}"
    if (-not $Compact) {
        Write-Host ("  ${borderCol}$gDV${rst}" + (" " * $innerW) + "${borderCol}$gDV${rst}")
        for ($i = 0; $i -lt $rawArt.Count; $i++) {
            $raw = $rawArt[$i]
            $padRight = [math]::Max(0, $innerW - 2 - $raw.Length)
            $col = $fgColors[$i]
            $rendered = ($raw -replace '#', ($col + $gFull)) -replace '\.', ($shadeCol + $gShade)
            Write-Host ("  ${borderCol}$gDV${rst}  " + $rendered + $rst + (" " * $padRight) + "${borderCol}$gDV${rst}")
        }
        Write-Host ("  ${borderCol}$gDV${rst}" + (" " * $innerW) + "${borderCol}$gDV${rst}")
    }
    $subLeft = "  $Subtitle"
    $subRight = "v$Version  "
    $subPad = " " * [math]::Max(1, ($innerW - $subLeft.Length - $subRight.Length))
    Write-Host ("  ${borderCol}$gDV${rst}${esc}[97m${subLeft}${rst}${subPad}${dim}${subRight}${rst}${borderCol}$gDV${rst}")
    Write-Host "  ${borderCol}$gBL$bar$gBR${rst}"
}

function Write-BuildProgress {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][ValidateRange(1, 4)][int]$Stage,
        [Parameter(Mandatory = $true)][ValidateRange(0, 100)][int]$Percent,
        [Parameter(Mandatory = $true)][string]$Message
    )

    Write-Output ("[STAGE {0}/4][{1}%] {2}" -f $Stage, $Percent, $Message)
}

function Invoke-DismClean {
    <#
    .SYNOPSIS
        Runs dism.exe offline while collapsing its [=== 12.0% ] progress spam into a single-line in-place bar.
    .DESCRIPTION
        Reads DISM stdout asynchronously, filters out raw progress frames so logs stay clean,
        and renders a compact pure-ASCII Unicode progress bar on a single console line when interactive.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [string]$Label = "DISM operation"
    )

    # Safety guard: reject online servicing unconditionally
    $forbiddenFlag = '/' + 'Online'
    foreach ($arg in $Arguments) {
        if ($arg -ieq $forbiddenFlag) {
            throw "Safety violation: online DISM servicing is strictly forbidden in base11."
        }
    }

    $gFull  = [string][char]0x2588
    $gEmpty = [string][char]0x2591
    $gDone  = [string][char]0x2713
    $spinFrames = @(
        [string][char]0x280B, [string][char]0x2819, [string][char]0x2839, [string][char]0x2838,
        [string][char]0x283C, [string][char]0x2834, [string][char]0x2826, [string][char]0x2827,
        [string][char]0x2807, [string][char]0x280F
    )
    $barWidth = 24
    $isInteractive = $false
    try {
        $isInteractive = (-not [Console]::IsOutputRedirected) -and ($null -ne $Host.UI.RawUI)
    } catch {
        $isInteractive = $false
    }

    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = "dism.exe"
    $psi.Arguments = (($Arguments | ForEach-Object {
                if ($_ -match '\s' -and -not ($_ -match '^".*"$')) { "`"$_`"" } else { $_ }
            }) -join " ")
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi

    $progressRegex = '^\s*\[=*\s*(\d+(?:\.\d+)?)%\s*=*\]\s*$'
    $noiseRegex = '^(Deployment Image Servicing and Management tool|Version:\s*\d|Image Version:\s*\d|\s*$)'
    $currentPct = 0
    $lastEmittedPct = -10
    $spinIdx = 0
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $errorLines = [System.Collections.Generic.List[string]]::new()

    try {
        [void]$proc.Start()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        $reader = $proc.StandardOutput
        $buf = [System.Text.StringBuilder]::new()
        $charBuf = [char[]]::new(256)
        $readTask = $reader.ReadAsync($charBuf, 0, $charBuf.Length)

        while ($true) {
            if ($readTask.Wait(120)) {
                $count = $readTask.Result
                if ($count -le 0) { break }
                for ($i = 0; $i -lt $count; $i++) {
                    $ch = $charBuf[$i]
                    if ($ch -eq "`r" -or $ch -eq "`n") {
                        if ($buf.Length -gt 0) {
                            $line = $buf.ToString()
                            [void]$buf.Clear()

                            if ($line -match $progressRegex) {
                                $pct = [int][math]::Floor([double]$Matches[1])
                                if ($pct -gt $currentPct) { $currentPct = $pct }
                                if (-not $isInteractive -and ($currentPct -ge ($lastEmittedPct + 2) -or $currentPct -eq 100)) {
                                    $lastEmittedPct = $currentPct
                                    Write-Host ("[DISM_PCT][{0}][{1}]" -f $currentPct, $Label)
                                }
                            } elseif ($line -notmatch $noiseRegex) {
                                if ($line -match '(?i)error|failed|warning') {
                                    $errorLines.Add($line.Trim())
                                }
                            }
                        }
                    } else {
                        [void]$buf.Append($ch)
                    }
                }
                $readTask = $reader.ReadAsync($charBuf, 0, $charBuf.Length)
            }

            if ($isInteractive) {
                $frame = $spinFrames[$spinIdx % $spinFrames.Count]
                $spinIdx++
                $filled = [int][math]::Floor(($currentPct / 100.0) * $barWidth)
                $bar = ($gFull * $filled) + ($gEmpty * ($barWidth - $filled))
                $elapsed = $sw.Elapsed.ToString("mm\:ss")
                [Console]::Write(("`r  {0} [{1}] {2,3}%  {3,-28} ({4})  " -f $frame, $bar, $currentPct, $Label, $elapsed))
            }
        }

        $proc.WaitForExit()
        $sw.Stop()
        $stderrText = $stderrTask.GetAwaiter().GetResult()
        $elapsed = $sw.Elapsed.ToString("mm\:ss")

        if ($isInteractive) {
            $finalPct = if ($proc.ExitCode -eq 0) { 100 } else { $currentPct }
            $filled = [int][math]::Floor(($finalPct / 100.0) * $barWidth)
            $bar = ($gFull * $filled) + ($gEmpty * ($barWidth - $filled))
            $badge = if ($proc.ExitCode -eq 0) { $gDone } else { "!" }
            [Console]::WriteLine(("`r  {0} [{1}] {2,3}%  {3,-28} ({4})  " -f $badge, $bar, $finalPct, $Label, $elapsed))
        } elseif ($proc.ExitCode -eq 0 -and $lastEmittedPct -lt 100) {
            Write-Host ("[DISM_PCT][100][{0}]" -f $Label)
        }

        foreach ($errLine in $errorLines) {
            Write-Host "  [DISM] $errLine" -ForegroundColor Yellow
        }
        if (-not [string]::IsNullOrWhiteSpace($stderrText)) {
            Write-Host "  [DISM stderr] $($stderrText.Trim())" -ForegroundColor Yellow
        }

        return $proc.ExitCode
    } finally {
        $proc.Dispose()
    }
}

function Write-InlineProgressBar {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][int]$Percent,
        [Parameter(Mandatory = $true)][string]$Label,
        [string]$Extra = "",
        [int]$SpinIndex = 0,
        [switch]$Done,
        [switch]$Failed,
        [int]$BarWidth = 24
    )

    $gFull  = [string][char]0x2588
    $gEmpty = [string][char]0x2591
    $gDone  = [string][char]0x2713
    $spinFrames = @(
        [string][char]0x280B, [string][char]0x2819, [string][char]0x2839, [string][char]0x2838,
        [string][char]0x283C, [string][char]0x2834, [string][char]0x2826, [string][char]0x2827,
        [string][char]0x2807, [string][char]0x280F
    )
    $clamped = [math]::Max(0, [math]::Min(100, $Percent))
    $filled = [int][math]::Floor(($clamped / 100.0) * $BarWidth)
    $bar = ($gFull * $filled) + ($gEmpty * ($BarWidth - $filled))
    $icon = if ($Failed) { "!" } elseif ($Done) { $gDone } else { $spinFrames[$SpinIndex % $spinFrames.Count] }
    $suffix = if ([string]::IsNullOrWhiteSpace($Extra)) { $Label } else { "$Label ($Extra)" }
    $text = ("`r  {0} [{1}] {2,3}%  {3,-40}" -f $icon, $bar, $clamped, $suffix)
    if ($Done -or $Failed) {
        [Console]::WriteLine($text)
    } else {
        [Console]::Write($text)
    }
}

function Invoke-RobocopyWithProgress {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$SourceDir,
        [Parameter(Mandatory = $true)][string]$DestDir,
        [string]$Label = "Extracting ISO"
    )

    $isInteractive = $false
    try { $isInteractive = (-not [Console]::IsOutputRedirected) -and ($null -ne $Host.UI.RawUI) } catch {}

    $totalBytes = 0L
    try {
        $sum = (Get-ChildItem -LiteralPath $SourceDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
        if ($null -ne $sum) { $totalBytes = [int64]$sum }
    } catch {}
    $totalGB = if ($totalBytes -gt 0) { [math]::Round(($totalBytes / 1GB), 2) } else { 0 }

    # Avoid Win32 trailing backslash escaping the closing quote (e.g. "D:\" -> "D:\.")
    $safeSrc = if ($SourceDir -match '^[A-Za-z]:\\?$') {
        $SourceDir.TrimEnd('\') + '\.'
    } else {
        $SourceDir.TrimEnd('\')
    }
    $safeDst = if ($DestDir -match '^[A-Za-z]:\\?$') {
        $DestDir.TrimEnd('\') + '\.'
    } else {
        $DestDir.TrimEnd('\')
    }

    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = "robocopy.exe"
    $psi.Arguments = "`"$safeSrc`" `"$safeDst`" /E /NFL /NDL /NJH /NJS /NP /R:2 /W:2"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $spinIdx = 0
    $lastEmitted = -10

    try {
        [void]$proc.Start()
        $stdoutDrain = $proc.StandardOutput.ReadToEndAsync()
        $stderrDrain = $proc.StandardError.ReadToEndAsync()

        while (-not $proc.WaitForExit(200)) {
            $copiedBytes = 0L
            if ($totalBytes -gt 0 -and (Test-Path -LiteralPath $DestDir)) {
                try {
                    $cSum = (Get-ChildItem -LiteralPath $DestDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
                    if ($null -ne $cSum) { $copiedBytes = [int64]$cSum }
                } catch {}
            }
            $pct = if ($totalBytes -gt 0) { [int][math]::Min(99, [math]::Floor(($copiedBytes / [double]$totalBytes) * 100)) } else { 0 }
            $copiedGB = [math]::Round(($copiedBytes / 1GB), 2)
            $elapsed = $sw.Elapsed.ToString("mm\:ss")

            if ($isInteractive) {
                $extra = if ($totalBytes -gt 0) { "$copiedGB/$totalGB GB, $elapsed" } else { $elapsed }
                Write-InlineProgressBar -Percent $pct -Label $Label -Extra $extra -SpinIndex $spinIdx
                $spinIdx++
            } elseif ($pct -ge ($lastEmitted + 4)) {
                $lastEmitted = $pct
                Write-Host ("[DISM_PCT][{0}][{1}]" -f $pct, $Label)
            }
        }

        [void]$stdoutDrain.GetAwaiter().GetResult()
        [void]$stderrDrain.GetAwaiter().GetResult()
        $sw.Stop()
        $elapsed = $sw.Elapsed.ToString("mm\:ss")

        if ($isInteractive) {
            $extra = if ($totalBytes -gt 0) { "$totalGB/$totalGB GB, $elapsed" } else { $elapsed }
            Write-InlineProgressBar -Percent 100 -Label $Label -Extra $extra -Done:($proc.ExitCode -lt 8) -Failed:($proc.ExitCode -ge 8)
        } elseif ($proc.ExitCode -lt 8) {
            Write-Host ("[DISM_PCT][100][{0}]" -f $Label)
        }

        return $proc.ExitCode
    } finally {
        $proc.Dispose()
    }
}

function Invoke-OscdimgWithProgress {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$OscdimgPath,
        [Parameter(Mandatory = $true)][string]$ArgumentLine,
        [string]$Label = "Building ISO"
    )

    $isInteractive = $false
    try { $isInteractive = (-not [Console]::IsOutputRedirected) -and ($null -ne $Host.UI.RawUI) } catch {}

    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $OscdimgPath
    $psi.Arguments = $ArgumentLine
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $currentPct = 0
    $lastEmitted = -10
    $spinIdx = 0

    try {
        [void]$proc.Start()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        $reader = $proc.StandardOutput
        $buf = [System.Text.StringBuilder]::new()
        $charBuf = [char[]]::new(256)
        $readTask = $reader.ReadAsync($charBuf, 0, $charBuf.Length)

        while ($true) {
            if ($readTask.Wait(120)) {
                $count = $readTask.Result
                if ($count -le 0) { break }
                for ($i = 0; $i -lt $count; $i++) {
                    $ch = $charBuf[$i]
                    if ($ch -eq "`r" -or $ch -eq "`n") {
                        if ($buf.Length -gt 0) {
                            $line = $buf.ToString()
                            [void]$buf.Clear()
                            if ($line -match '(\d+)%\s*complete') {
                                $pct = [int]$Matches[1]
                                if ($pct -gt $currentPct) { $currentPct = $pct }
                                if (-not $isInteractive -and ($currentPct -ge ($lastEmitted + 2) -or $currentPct -eq 100)) {
                                    $lastEmitted = $currentPct
                                    Write-Host ("[DISM_PCT][{0}][{1}]" -f $currentPct, $Label)
                                }
                            }
                        }
                    } else {
                        [void]$buf.Append($ch)
                    }
                }
                $readTask = $reader.ReadAsync($charBuf, 0, $charBuf.Length)
            }

            if ($isInteractive) {
                Write-InlineProgressBar -Percent $currentPct -Label $Label -Extra ($sw.Elapsed.ToString("mm\:ss")) -SpinIndex $spinIdx
                $spinIdx++
            }
        }

        $proc.WaitForExit()
        $sw.Stop()
        $stderrText = $stderrTask.GetAwaiter().GetResult()

        if ($isInteractive) {
            $finalPct = if ($proc.ExitCode -eq 0) { 100 } else { $currentPct }
            Write-InlineProgressBar -Percent $finalPct -Label $Label -Extra ($sw.Elapsed.ToString("mm\:ss")) -Done:($proc.ExitCode -eq 0) -Failed:($proc.ExitCode -ne 0)
        } elseif ($proc.ExitCode -eq 0 -and $lastEmitted -lt 100) {
            Write-Host ("[DISM_PCT][100][{0}]" -f $Label)
        }

        if (-not [string]::IsNullOrWhiteSpace($stderrText)) {
            Write-Host "  [oscdimg] $($stderrText.Trim())" -ForegroundColor Yellow
        }

        return $proc.ExitCode
    } finally {
        $proc.Dispose()
    }
}

function Get-FileSha256WithProgress {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string]$Label = "Computing SHA-256"
    )

    $isInteractive = $false
    try { $isInteractive = (-not [Console]::IsOutputRedirected) -and ($null -ne $Host.UI.RawUI) } catch {}

    $stream = [System.IO.File]::OpenRead($FilePath)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $buffer = [byte[]]::new(8MB)
    $total = $stream.Length
    $readTotal = 0L
    $spinIdx = 0
    $lastEmitted = -10
    $sw = [System.Diagnostics.Stopwatch]::StartNew()

    try {
        while (($bytesRead = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            [void]$sha.TransformBlock($buffer, 0, $bytesRead, $null, 0)
            $readTotal += $bytesRead
            $pct = if ($total -gt 0) { [int][math]::Floor(($readTotal / [double]$total) * 100) } else { 100 }
            if ($isInteractive) {
                Write-InlineProgressBar -Percent $pct -Label $Label -Extra ($sw.Elapsed.ToString("mm\:ss")) -SpinIndex $spinIdx
                $spinIdx++
            } elseif ($pct -ge ($lastEmitted + 5)) {
                $lastEmitted = $pct
                Write-Host ("[DISM_PCT][{0}][{1}]" -f $pct, $Label)
            }
        }
        [void]$sha.TransformFinalBlock($buffer, 0, 0)
        $sw.Stop()
        if ($isInteractive) {
            Write-InlineProgressBar -Percent 100 -Label $Label -Extra ($sw.Elapsed.ToString("mm\:ss")) -Done
        } elseif ($lastEmitted -lt 100) {
            Write-Host ("[DISM_PCT][100][{0}]" -f $Label)
        }
        return ([System.BitConverter]::ToString($sha.Hash).Replace("-", ""))
    } finally {
        $sha.Dispose()
        $stream.Dispose()
    }
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Find-OscdimgPath {
    [CmdletBinding()]
    param(
        [string[]]$CandidatePaths = @(
            (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe"),
            (Join-Path $env:ProgramFiles "Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe")
        )
    )

    foreach ($path in $CandidatePaths) {
        if (-not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path -PathType Leaf)) {
            return $path
        }
    }

    $fromPath = Get-Command "oscdimg.exe" -ErrorAction SilentlyContinue
    if ($null -ne $fromPath) {
        return $fromPath.Source
    }

    return $null
}

function Get-VolumeFreeSpaceGB {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$TargetPath
    )

    $resolvedRoot = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($TargetPath))
    if ([string]::IsNullOrWhiteSpace($resolvedRoot)) {
        throw "Unable to determine drive root for path: $TargetPath"
    }

    $driveLetter = $resolvedRoot.TrimEnd("\", ":")
    $psDrive = Get-PSDrive -Name $driveLetter -PSProvider FileSystem -ErrorAction Stop
    return [math]::Round(($psDrive.Free / 1GB), 2)
}

function Test-BuildEnvironment {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Context,
        [int]$MinFreeSpaceGB = 25,
        [switch]$AllowMissingPrerequisites
    )

    $issues = [System.Collections.Generic.List[string]]::new()

    Write-BuildProgress -Stage 1 -Percent 2 -Message "Checking administrator privileges..."
    $isAdmin = Test-IsAdministrator
    if (-not $isAdmin) {
        $msg = "Administrator privileges are required to mount ISOs, service WIM images with DISM, and load offline registry hives."
        $issues.Add($msg)
        Write-Warning $msg
    } else {
        Write-Host "[OK] Running with Administrator privileges."
    }

    Write-BuildProgress -Stage 1 -Percent 6 -Message "Checking free disk space for WorkDir..."
    $freeSpaceGB = $null
    try {
        $freeSpaceGB = Get-VolumeFreeSpaceGB -TargetPath $Context.WorkDir
        if ($freeSpaceGB -lt $MinFreeSpaceGB) {
            $msg = "Insufficient disk space on volume for '$($Context.WorkDir)': ${freeSpaceGB} GB free (minimum ${MinFreeSpaceGB} GB required)."
            $issues.Add($msg)
            Write-Warning $msg
        } else {
            Write-Host "[OK] Disk space check passed: ${freeSpaceGB} GB free (minimum ${MinFreeSpaceGB} GB)."
        }
    } catch {
        $msg = "Failed to inspect free disk space for '$($Context.WorkDir)': $($_.Exception.Message)"
        $issues.Add($msg)
        Write-Warning $msg
    }

    Write-BuildProgress -Stage 1 -Percent 10 -Message "Checking source ISO and Windows ADK oscdimg.exe..."
    $isoExists = Test-Path -LiteralPath $Context.IsoPath -PathType Leaf
    if (-not $isoExists) {
        $msg = "Source ISO file not found: $($Context.IsoPath)"
        $issues.Add($msg)
        Write-Warning $msg
    } elseif ([System.IO.Path]::GetExtension($Context.IsoPath) -ine ".iso") {
        $msg = "Source file does not have a .iso extension: $($Context.IsoPath)"
        $issues.Add($msg)
        Write-Warning $msg
    } else {
        $isoSizeGB = [math]::Round(((Get-Item -LiteralPath $Context.IsoPath).Length / 1GB), 2)
        Write-Host "[OK] Source ISO found: $($Context.IsoPath) (${isoSizeGB} GB)."
    }

    $oscdimgPath = Find-OscdimgPath
    if ([string]::IsNullOrWhiteSpace($oscdimgPath)) {
        $msg = @"
oscdimg.exe was not found in standard Windows ADK Deployment Tools paths.
Install Windows ADK using winget and select 'Deployment Tools':
  winget install --id Microsoft.WindowsADK --exact
"@
        $issues.Add($msg)
        Write-Warning $msg
    } else {
        $Context.OscdimgPath = $oscdimgPath
        Write-Host "[OK] Found oscdimg.exe: $oscdimgPath"
    }

    $result = [pscustomobject]@{
        Passed      = ($issues.Count -eq 0)
        IsAdmin     = $isAdmin
        FreeSpaceGB = $freeSpaceGB
        IsoExists   = $isoExists
        OscdimgPath = $oscdimgPath
        Issues      = $issues.ToArray()
    }

    if (-not $result.Passed -and -not $AllowMissingPrerequisites) {
        throw "Environment check failed with $($issues.Count) issue(s). Resolve the reported prerequisites and retry."
    }

    Write-BuildProgress -Stage 1 -Percent 15 -Message "Environment check completed."
    return $result
}
