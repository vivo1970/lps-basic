# Live Photo Show Basic - one-time network preparation of the Windows PC (run as administrator).
#
#   powershell -ExecutionPolicy Bypass -File setup-network.ps1                      (firewall; lists adapters)
#   powershell -ExecutionPolicy Bypass -File setup-network.ps1 -Adapter "Ethernet 2" (also sets the fixed address)
#
# What it does:
#   1. Windows Firewall: allows incoming connections to LPS-Basic.exe (FTP, DHCP) on all network types.
#      The access point's network usually has no Internet and Windows treats it as "Public".
#   2. Only with -Adapter: gives that network adapter (the one connected to the access point) the fixed address
#      used in lps-basic.ini ([Network] server_address), default 192.168.50.1/24, without gateway.
#   3. Only with -StopIisFtp: stops the Windows (IIS) FTP service if it occupies port 21.
# Nothing else is changed. Run it again after moving LPS-Basic.exe to another folder.
param(
    [string]$Adapter = "",
    [string]$Address = "192.168.50.1",
    [int]$PrefixLength = 24,
    [string]$Exe = "",
    [switch]$StopIisFtp
)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Please run this script as administrator (right-click PowerShell > Run as administrator)." -ForegroundColor Yellow
    exit 1
}

if ($Exe -eq "") {
    foreach ($c in @("$PSScriptRoot\LPS-Basic.exe", "$PSScriptRoot\dist\LPS-Basic.exe")) { if (Test-Path $c) { $Exe = $c; break } }
}
if ($Exe -eq "" -or -not (Test-Path $Exe)) { throw "LPS-Basic.exe not found next to this script; use -Exe <path>." }
$Exe = (Resolve-Path $Exe).Path

# 1. firewall rule for the program
Write-Host "1. Firewall: allowing Live Photo Show Basic ($Exe)"
foreach ($old in @("Live Photo Show Basic", "LPS Basic")) {   # "LPS Basic" = rule name of earlier test builds
    Get-NetFirewallRule -DisplayName $old -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}
New-NetFirewallRule -DisplayName "Live Photo Show Basic" -Description "FTP and DHCP servers of Live Photo Show Basic" `
    -Direction Inbound -Program $Exe -Action Allow -Profile Any | Out-Null

# 2. fixed address on the access point adapter
if ($Adapter -ne "") {
    $nic = Get-NetAdapter -Name $Adapter -ErrorAction Stop
    Write-Host "2. Address: setting $Address/$PrefixLength on '$($nic.Name)' (no gateway, DHCP client off)"
    Set-NetIPInterface -InterfaceIndex $nic.ifIndex -AddressFamily IPv4 -Dhcp Disabled
    Get-NetIPAddress -InterfaceIndex $nic.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue
    Get-NetRoute -InterfaceIndex $nic.ifIndex -DestinationPrefix "0.0.0.0/0" -ErrorAction SilentlyContinue |
        Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue
    New-NetIPAddress -InterfaceIndex $nic.ifIndex -IPAddress $Address -PrefixLength $PrefixLength | Out-Null
} else {
    Write-Host "2. Address: not changed. Network adapters of this PC:"
    Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '127.*' } |
        Select-Object InterfaceAlias, IPAddress, PrefixLength, @{n='Origin'; e={ $_.PrefixOrigin }} | Format-Table -AutoSize | Out-Host
    Write-Host "   Only for the built-in DHCP (access point with its DHCP off), give the adapter connected to it a fixed address:"
    Write-Host "   setup-network.ps1 -Adapter `"Ethernet 2`" -Address $Address"
}

# 3. port 21
$ftp21 = Get-NetTCPConnection -LocalPort 21 -State Listen -ErrorAction SilentlyContinue
if ($ftp21) {
    $iis = Get-Service ftpsvc -ErrorAction SilentlyContinue
    if ($StopIisFtp -and $iis -and $iis.Status -eq 'Running') {
        Write-Host "3. Port 21: stopping the Windows (IIS) FTP service and setting it to manual start"
        Stop-Service ftpsvc
        Set-Service ftpsvc -StartupType Manual
    } else {
        Write-Host "3. Port 21 is used by another program (IIS FTP service: $(if ($iis) { $iis.Status } else { 'not installed' }))." -ForegroundColor Yellow
        Write-Host "   Either run this script with -StopIisFtp, or set another [FTP server] port in lps-basic.ini and in the camera."
    }
} else {
    Write-Host "3. Port 21 is free"
}
Write-Host "Done."
