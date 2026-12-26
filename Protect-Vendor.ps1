# Run in an elevated Windows PowerShell session. This script does not launch any vendor binary.
[CmdletBinding()]
param(
    [string] $VendorPath = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'EleksWFD_Tools_v3_1_EN_1104')
)
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Open Windows PowerShell as Administrator and run this script again.'
}
$vendor = (Resolve-Path -LiteralPath $VendorPath).Path
if (-not (Test-Path -LiteralPath (Join-Path $vendor 'EleksWFD_EN.exe') -PathType Leaf)) {
    throw "Not the expected EleksWFD folder: $vendor"
}
$files = @('EleksWFD_EN.exe','nvtools\nvtools.exe','esptool\esptool.exe','CH341SER.EXE')
foreach ($relative in $files) {
    $program = Join-Path $vendor $relative
    if (-not (Test-Path -LiteralPath $program -PathType Leaf)) { Write-Warning "Not found: $program"; continue }
    # Stable, unique rule names per executable location.
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($program.ToLowerInvariant()))).Replace('-','').Substring(0,16) }
    finally { $sha.Dispose() }
    foreach ($direction in @('Outbound','Inbound')) {
        $name = "EleksWFDOffline-Vendor-$hash-$direction"
        $existing = Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
        if ($existing) {
            $existing | Remove-NetFirewallRule
        }
        New-NetFirewallRule -Name $name -DisplayName "EleksWFD offline: block $relative ($direction)" -Group 'EleksWFD Offline' -Direction $direction -Action Block -Program $program -Profile Any -Enabled True | Out-Null
        $rule = Get-NetFirewallRule -Name $name
        $filter = $rule | Get-NetFirewallApplicationFilter
        if ($rule.Enabled -ne 'True' -or $rule.Action -ne 'Block' -or $filter.Program -ne $program) {
            throw "Firewall rule verification failed for $program ($direction)."
        }
        Write-Host "Blocked $direction : $program"
    }
}
$disabled = @(Get-NetFirewallProfile | Where-Object { -not $_.Enabled })
if ($disabled.Count) {
    Write-Warning ("Firewall profiles disabled: " + ($disabled.Name -join ', ') + ". Rules only enforce protection on enabled profiles. Enable the appropriate profiles before running vendor software.")
}
# If the GUI is open, firewall rules remain in place but settings cleanup must wait.
if (Get-Process -Name EleksWFD_EN -ErrorAction SilentlyContinue) {
    Write-Warning 'The vendor GUI is running. Network rules are in place; exit the tray application completely, then run Disable-Social.ps1.'
    return
}
& (Join-Path $PSScriptRoot 'Disable-Social.ps1') -VendorPath $vendor
Write-Host 'Vendor network block installed and checked. Do not use the updater, social, or weather functions.'
