# Builds the Windows installer dist\LPS-Basic-<version>-windows-setup.exe with Inno Setup 6.
# Run windows\build.ps1 first (it makes dist\LPS-Basic.exe).
#   .\build-installer.ps1                 Inno Setup found in its usual folders (or set ISCC to ISCC.exe)
#   .\build-installer.ps1 -Iscc <path>
#   .\build-installer.ps1 -OutputDir <folder> -Define NoAppMutex   (test build: installs while the program runs)
# Inno Setup: https://jrsoftware.org/isinfo.php  (winget install JRSoftware.InnoSetup)
param([string]$Iscc = $env:ISCC, [string]$OutputDir = "", [string[]]$Define = @())
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$repo = (Resolve-Path "$root\..").Path
$dist = "$root\dist"
if (!$OutputDir) { $OutputDir = $dist }

if (!$Iscc) {
    foreach ($c in @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                     "$env:ProgramFiles\Inno Setup 6\ISCC.exe")) {
        if (Test-Path $c) { $Iscc = $c; break }
    }
}
if (!$Iscc -or !(Test-Path $Iscc)) { throw 'Inno Setup 6 (ISCC.exe) not found: install it or pass -Iscc <path>.' }
foreach ($f in @('LPS-Basic.exe', 'setup-network.ps1', 'WINDOWS-USER-GUIDE.md')) {
    if (!(Test-Path "$dist\$f")) { throw "$dist\$f is missing: run build.ps1 first." }
}

$m = Select-String -Path "$root\src\Config.cs" -Pattern 'Version = "([0-9]+\.[0-9]+\.[0-9]+)"' | Select-Object -First 1
if (!$m) { throw 'Version not found in src\Config.cs' }
$version = $m.Matches[0].Groups[1].Value

# Wizard images from the logo (bitmaps, one per screen scaling: Inno Setup picks the best fitting size)
Add-Type -AssemblyName System.Drawing
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) 'lps-basic-installer'
New-Item -ItemType Directory -Force $tmp | Out-Null
$logo = New-Object System.Drawing.Bitmap "$repo\assets\LPS logo quadro 256.png"
$back = $logo.GetPixel(2, 2)                     # the logo's own background colour: no visible square around it
if ($back.A -lt 255) { $back = [System.Drawing.Color]::White }
function New-WizardImage([int]$w, [int]$h, [int]$size, [string]$path) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear($back)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.DrawImage($logo, [int](($w - $size) / 2), [int](($h - $size) / 2), $size, $size)
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Bmp)
    $bmp.Dispose()
}
$small = @(); $large = @()
foreach ($s in @(100, 125, 150, 175, 200)) {
    $p = "$tmp\small-$s.bmp"; New-WizardImage ([int](55 * $s / 100)) ([int](55 * $s / 100)) ([int](51 * $s / 100)) $p; $small += $p
    $p = "$tmp\large-$s.bmp"; New-WizardImage ([int](164 * $s / 100)) ([int](314 * $s / 100)) ([int](140 * $s / 100)) $p; $large += $p
}
$logo.Dispose()

$extra = @($Define | ForEach-Object { "/D$_" })
& $Iscc /Qp "/DAppVersion=$version" "/DDist=$dist" "/DRepo=$repo" "/DOutputDir=$OutputDir" @extra `
    "/DSmallImage=$($small -join ',')" "/DLargeImage=$($large -join ',')" "$root\installer\lps-basic.iss"
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
Remove-Item -Recurse -Force $tmp
Write-Host "Built $OutputDir\LPS-Basic-$version-windows-setup.exe"
