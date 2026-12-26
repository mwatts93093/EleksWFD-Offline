# Stops and removes only the WFD2 service and its own monitor firewall rules.
# Intentionally preserves the installed files/logs and stock vendor block rules.
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run as Administrator.'}
$name='EleksWFD2Offline'
if(Get-Service -Name $name -ErrorAction SilentlyContinue){
    Stop-Service -Name $name
    & sc.exe delete $name
    if($LASTEXITCODE){throw 'Service removal failed; keeping firewall rules.'}
}
foreach($suffix in 'BlockOtherIPs','BlockIPv6','BlockUDP','BlockOtherTCPPorts','AllowClock','BlockInbound'){
    Get-NetFirewallRule -Name "$name-$suffix" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}
Write-Host 'WFD2 service removed. Installed files and logs preserved. Vendor network blocks remain.'
