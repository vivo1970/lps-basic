# Builds all Live Photo Show Basic icons from the logo assets\LPS logo quadro 256.png (letters on a plain background):
#   windows\app.ico                                        Windows program icon (16 ... 256 px)
#   app\src\main\res\drawable-nodpi\ic_launcher_fg.png     Android adaptive icon, letters on transparent (432 px)
#   app\src\main\res\drawable-nodpi\ic_launcher_mono.png   Android 13+ themed icon layer (white letters)
#   app\src\main\res\values\colors.xml                     Android icon background = logo background colour
#   app\src\main\res\mipmap-*dpi\ic_launcher*.png         Android 5 to 7 launcher icons (scripts\make-legacy-icons.ps1)
#   linux\lpsbasic\favicon.ico, linux\lpsbasic\icon-180.png  icon of the Raspberry Pi settings page in the browser
#   linux\lpsbasic\logo.png, app\src\main\res\drawable-nodpi\lps_logo.png  logo on the start screens (letters on
#                                                         transparent; Windows embeds the linux copy)
# Usage: powershell -ExecutionPolicy Bypass -File scripts\make-icons.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$srcPath = Join-Path $root 'assets\LPS logo quadro 256.png'
$src = New-Object System.Drawing.Bitmap $srcPath
$bg = $src.GetPixel(2, 2)
Write-Host ("Logo {0}x{1}, background #{2:X2}{3:X2}{4:X2}" -f $src.Width, $src.Height, $bg.R, $bg.G, $bg.B)

function Get-Resized($img, [int]$size) {
    $b = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.SmoothingMode = 'AntiAlias'
    $g.DrawImage($img, 0, 0, $size, $size)
    $g.Dispose()
    return $b
}

function Get-PngBytes($bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return , $ms.ToArray()
}

# ---- letters only: pixels that differ from the background, with soft (anti-aliased) edges
$w = $src.Width; $h = $src.Height
$letters = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$mono = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$minX = $w; $minY = $h; $maxX = 0; $maxY = 0
for ($y = 0; $y -lt $h; $y++) {
    for ($x = 0; $x -lt $w; $x++) {
        $c = $src.GetPixel($x, $y)
        $d = [Math]::Max([Math]::Abs($c.R - $bg.R), [Math]::Max([Math]::Abs($c.G - $bg.G), [Math]::Abs($c.B - $bg.B)))
        $a = [int][Math]::Min(255, [Math]::Max(0, ($d - 12) * 255 / 90))
        if ($a -gt 0) {
            $letters.SetPixel($x, $y, [System.Drawing.Color]::FromArgb($a, $c.R, $c.G, $c.B))
            $mono.SetPixel($x, $y, [System.Drawing.Color]::FromArgb($a, 255, 255, 255))
            if ($a -gt 128) {
                if ($x -lt $minX) { $minX = $x }; if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }; if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
}

# ---- Android adaptive icon layers: 108 dp canvas at 4x = 432 px; letters fitted into the 64 dp safe square, centred
function Save-Layer($img, [string]$path) {
    $canvas = 432; $box = 256
    $cw = $maxX - $minX + 1; $ch = $maxY - $minY + 1
    $scale = [Math]::Min($box / $cw, $box / $ch)
    $dw = $cw * $scale; $dh = $ch * $scale
    $b = New-Object System.Drawing.Bitmap $canvas, $canvas, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $dest = New-Object System.Drawing.RectangleF ((($canvas - $dw) / 2), (($canvas - $dh) / 2), $dw, $dh)
    $srcRect = New-Object System.Drawing.RectangleF $minX, $minY, $cw, $ch
    $g.DrawImage($img, $dest, $srcRect, [System.Drawing.GraphicsUnit]::Pixel)
    $g.Dispose()
    $b.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $b.Dispose()
}
$res = Join-Path $root 'app\src\main\res'
New-Item -ItemType Directory -Force "$res\drawable-nodpi" | Out-Null
Save-Layer $letters "$res\drawable-nodpi\ic_launcher_fg.png"
Save-Layer $mono "$res\drawable-nodpi\ic_launcher_mono.png"
$hex = '#{0:X2}{1:X2}{2:X2}' -f $bg.R, $bg.G, $bg.B
$colors = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<resources>`n    <!-- background of assets/LPS logo quadro 256.png (written by scripts/make-icons.ps1) -->`n    <color name=`"ic_launcher_background`">$hex</color>`n</resources>`n"
[System.IO.File]::WriteAllText("$res\values\colors.xml", $colors, (New-Object System.Text.UTF8Encoding $false))

# ---- .ico with PNG-compressed entries (Windows Vista and later; all browsers)
function Save-Ico([int[]]$sizes, [string]$path) {
    $images = @()
    foreach ($sz in $sizes) { $b = Get-Resized $src $sz; $images += , (Get-PngBytes $b); $b.Dispose() }
    $out = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $out
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]; $len = $images[$i].Length
        $dim = if ($sz -ge 256) { 0 } else { $sz }
        $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
        $offset += $len
    }
    foreach ($img in $images) { $bw.Write($img) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($path, $out.ToArray())
}
Save-Ico @(16, 20, 24, 32, 40, 48, 64, 128, 256) "$root\windows\app.ico"

# ---- settings page of the Raspberry Pi: browser tab icon, and the icon of a home-screen shortcut on phones
Save-Ico @(16, 32, 48) "$root\linux\lpsbasic\favicon.ico"
$b = Get-Resized $src 180
$b.Save("$root\linux\lpsbasic\icon-180.png", [System.Drawing.Imaging.ImageFormat]::Png)
$b.Dispose()

# ---- start screen logo: the letters only (the screen is black), cropped with a small border
$pad = 4
$cx = [Math]::Max(0, $minX - $pad); $cy = [Math]::Max(0, $minY - $pad)
$cw = [Math]::Min($w, $maxX + $pad + 1) - $cx; $ch = [Math]::Min($h, $maxY + $pad + 1) - $cy
$logo = $letters.Clone((New-Object System.Drawing.Rectangle $cx, $cy, $cw, $ch), $letters.PixelFormat)
$logo.Save("$root\linux\lpsbasic\logo.png", [System.Drawing.Imaging.ImageFormat]::Png)
$logo.Save("$res\drawable-nodpi\lps_logo.png", [System.Drawing.Imaging.ImageFormat]::Png)
$logo.Dispose()
$src.Dispose(); $letters.Dispose(); $mono.Dispose()
& (Join-Path $PSScriptRoot 'make-legacy-icons.ps1') -Res $res
Write-Host "Wrote windows\app.ico, Android icon layers, colors.xml, the icons of the settings page and the start screen logo"
