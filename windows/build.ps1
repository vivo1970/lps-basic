# Builds Live Photo Show Basic for Windows with the C# compiler that ships with Windows (.NET Framework 4.x).
# No SDK or download needed.   Usage:  .\build.ps1          -> dist\LPS-Basic.exe and dist\LPS-Manager.exe
#                                      .\build.ps1 -Test    -> also builds and runs the automated checks
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$csc = "$fw\csc.exe"
if (!(Test-Path $csc)) { throw "csc.exe not found: $csc" }
$wpf = "$fw\WPF"
$refs = @(
    "$wpf\PresentationCore.dll", "$wpf\PresentationFramework.dll", "$wpf\WindowsBase.dll",
    "$fw\System.Xaml.dll", "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll", "$fw\System.Web.Extensions.dll"
) | ForEach-Object { "/r:$_" }
$src = @(Get-ChildItem "$root\src\*.cs" | ForEach-Object { $_.FullName })
# the settings page in the browser is the same as on the Raspberry Pi (one copy of the form and of the schema, in
# linux\lpsbasic)
$web = "$root\..\linux\lpsbasic"
$res = @("/resource:$root\lps-basic.default.ini,LpsBasic.default.ini",
         "/resource:$web\settings-form.html,LpsBasic.settings-form.html", "/resource:$web\settings-schema.json,LpsBasic.settings-schema.json",
         "/resource:$web\favicon.ico,LpsBasic.favicon.ico", "/resource:$web\icon-180.png,LpsBasic.icon-180.png",
         "/resource:$web\logo.png,LpsBasic.logo.png")
$dist = "$root\dist"
New-Item -ItemType Directory -Force $dist | Out-Null

& $csc /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 /warnaserror+ `
    "/out:$dist\LPS-Basic.exe" "/win32manifest:$root\app.manifest" "/win32icon:$root\app.ico" `
    @res @refs @src
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# No copy of the default ini: the program writes lps-basic.ini next to itself on first start
# (a second, similar file would invite editing the wrong one).
Copy-Item "$root\setup-network.ps1" "$dist\setup-network.ps1" -Force
Copy-Item "$root\..\docs\WINDOWS-USER-GUIDE.md" "$dist\WINDOWS-USER-GUIDE.md" -Force
Write-Host "Built $dist\LPS-Basic.exe"

# Live Photo Show Manager: its own small program (manager\Manager.cs) with the discovery and the requests to other
# devices of Live Photo Show Basic, and the same page as on Linux (linux\lpsbasic\manager.html)
$version = (Select-String -Path "$root\src\Config.cs" -Pattern 'Version = "([^"]+)"' | Select-Object -First 1).Matches[0].Groups[1].Value
$gen = Join-Path ([System.IO.Path]::GetTempPath()) 'lps-manager-version.cs'
[System.IO.File]::WriteAllText($gen, "namespace LpsBasic.Manager { public static class ManagerVersion { public const string Text = `"$version`"; } }")
$mgrSrc = @("$root\manager\Manager.cs", "$root\src\Discovery.cs", "$root\src\DeviceHttp.cs", "$root\src\Support.cs", $gen)
$mgrRes = @("/resource:$web\manager.html,LpsManager.manager.html", "/resource:$web\logo.png,LpsManager.logo.png",
            "/resource:$web\favicon.ico,LpsManager.favicon.ico")
$mgrRefs = @("$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll", "$fw\System.Web.Extensions.dll") | ForEach-Object { "/r:$_" }
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 /warnaserror+ /main:LpsBasic.Manager.ManagerProgram `
    "/out:$dist\LPS-Manager.exe" "/win32manifest:$root\app.manifest" "/win32icon:$root\app.ico" `
    @mgrRes @mgrRefs @mgrSrc
if ($LASTEXITCODE -ne 0) { throw 'Build of LPS-Manager.exe failed' }
Copy-Item "$root\..\docs\MANAGER-USER-GUIDE.md" "$dist\MANAGER-USER-GUIDE.md" -Force
Write-Host "Built $dist\LPS-Manager.exe"

if ($Test) {
    $tests = @(Get-ChildItem "$root\tests\*.cs" | ForEach-Object { $_.FullName })
    $out = Join-Path ([System.IO.Path]::GetTempPath()) 'lps-basic-tests'
    New-Item -ItemType Directory -Force $out | Out-Null
    & $csc /nologo /target:exe /optimize+ /main:LpsBasic.Tests.TestMain "/out:$out\LpsBasicTests.exe" `
        @res @mgrRes @refs @src "$root\manager\Manager.cs" $gen @tests
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
    & "$out\LpsBasicTests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}
