# Run elevated. Installs the separate NOAA fetcher (no serial port access).
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9]{4}$')][string] $Station = 'KSEA',
    [ValidatePattern('^[A-Za-z0-9]{4}$')][string] $Fallback = 'KBFI',
    [ValidateRange(10,60)][int] $IntervalMinutes = 15
)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Open Windows PowerShell as Administrator.'
}
$Station=$Station.ToUpperInvariant(); $Fallback=$Fallback.ToUpperInvariant()
$taskName='EleksWFDWeather'
$source=Join-Path $PSScriptRoot 'EleksWFDWeather.exe'
if(-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Missing compiled weather fetcher; run Build.ps1.' }
& $source --self-test
if($LASTEXITCODE) { throw 'Weather self-test failed.' }

$install=Join-Path $env:ProgramFiles 'EleksWFDOffline'
$cacheDir=Join-Path $env:ProgramData 'EleksWFDOffline\weather'
$cache=Join-Path $cacheDir 'current.txt'
New-Item -ItemType Directory -Path $install,$cacheDir -Force | Out-Null
& icacls.exe $cacheDir /grant '*S-1-5-19:(OI)(CI)M' | Out-Null
if($LASTEXITCODE){throw 'Could not set weather cache permissions.'}
$existing=Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if($existing) { Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue }
$exe=Join-Path $install 'EleksWFDWeather.exe'
Copy-Item -LiteralPath $source -Destination $exe -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'EleksWFDWeather.cs') -Destination (Join-Path $install 'EleksWFDWeather.cs') -Force

# No broad outbound firewall allow rule is added. The fetcher can reach only the fixed
# api.weather.gov HTTPS endpoint by design, and refuses redirects. Keep your network policy.
$name='EleksWFDOffline-Weather-Inbound'
Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -Name $name -DisplayName 'EleksWFD NOAA fetcher: block inbound' -Group 'EleksWFD Offline' -Direction Inbound -Action Block -Program $exe -Profile Any -Enabled True | Out-Null

$action=New-ScheduledTaskAction -Execute $exe -Argument "--fetch --station $Station --fallback $Fallback"
$boot=New-ScheduledTaskTrigger -AtStartup
$repeat=New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes(1)) -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
$principal=New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCAL SERVICE' -LogonType ServiceAccount -RunLevel Limited
$settings=New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger @($boot,$repeat) -Principal $principal -Settings $settings -Description 'Fetch NOAA station observations to a local weather cache; no device or vendor access.' -Force | Out-Null

# Trigger the actual unprivileged task once; if NOAA is unreachable, the monitor
# continues working and the task retries on its normal schedule.
$started=Get-Date
Start-ScheduledTask -TaskName $taskName
for($i=0;$i -lt 35;$i++) {
    Start-Sleep -Seconds 1
    $task=Get-ScheduledTask -TaskName $taskName
    $info=Get-ScheduledTaskInfo -TaskName $taskName
    if($info.LastRunTime -ge $started.AddSeconds(-2) -and $task.State -ne 'Running') { break }
}
$info=Get-ScheduledTaskInfo -TaskName $taskName
if($info.LastRunTime -ge $started.AddSeconds(-2) -and $info.LastTaskResult -eq 0 -and (Test-Path -LiteralPath $cache -PathType Leaf)) {
    Write-Host 'NOAA task successfully wrote the weather cache:'
    Get-Content -LiteralPath $cache
} else {
    Write-Warning "NOAA task installed but the live fetch was not confirmed (last result $($info.LastTaskResult)). It retries every $IntervalMinutes minutes. The clock monitor is unaffected."
}
Write-Host "Weather source: NOAA/NWS station $Station, fallback $Fallback. Refresh: $IntervalMinutes minutes."
