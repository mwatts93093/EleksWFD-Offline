# Run elevated; removes the Windows service and weather scheduled task registrations.
# Vendor network rules and settings stay hardened.
$ErrorActionPreference = 'Stop'
$task='EleksWFDWeather'
if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $task -Confirm:$false
}
$name='EleksWFDOffline'
if (Get-Service -Name $name -ErrorAction SilentlyContinue) {
    Stop-Service -Name $name -ErrorAction SilentlyContinue
    & sc.exe delete $name
    if ($LASTEXITCODE) { throw 'Service deletion failed.' }
}
Write-Host 'Service and weather task unregistered. Files/logs remain for troubleshooting. Vendor firewall rules remain in place.'
