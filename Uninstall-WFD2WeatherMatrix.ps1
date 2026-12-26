# Remove only the optional scheduled WFD2 weather matrix task and its rules.
# Keeps the protected backup and weather data; never touches the monitor.
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run as Administrator.'}
$task='EleksWFD2WeatherMatrix'
if(Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue){
    Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $task -Confirm:$false
}
foreach($suffix in 'BlockOtherIPs','BlockIPv6','BlockUDP','BlockOtherTCPPorts','AllowClock','BlockInbound','NOAAInbound'){
    Get-NetFirewallRule -Name "$task-$suffix" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}
Write-Host 'Matrix weather task removed. Restore the original animation with EleksWFD2Matrix.exe --restore if desired.'
