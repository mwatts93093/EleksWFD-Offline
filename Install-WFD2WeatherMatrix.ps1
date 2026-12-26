# Optional NOAA-to-matrix task. Run ONLY after the fixed physical demo works.
# Does not replace, restart, or change the existing hardware/time service.
[CmdletBinding()]
param(
    [string]$ClockIP='',
    [Parameter(Mandatory=$true)][string]$BackupFile,
    [ValidatePattern('^[A-Za-z0-9]{4}$')][string]$Station='KSEA',
    [ValidatePattern('^[A-Za-z0-9]{4}$')][string]$Fallback='KBFI',
    [ValidateRange(120,720)][int]$IntervalMinutes=120
)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run from Administrator Windows PowerShell.'}
$taskName='EleksWFD2WeatherMatrix'
$serviceName='EleksWFD2Offline'
$group='EleksWFD2 Weather Matrix'
$sourceMatrix=Join-Path $PSScriptRoot 'EleksWFD2Matrix.exe'
$sourceWeather=Join-Path $PSScriptRoot 'EleksWFDWeather.exe'
$backup=(Resolve-Path -LiteralPath $BackupFile).ProviderPath
if(Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue){throw 'Weather matrix task already exists. Uninstall it before reinstalling.'}
if((Get-Service -Name $serviceName).Status -ne 'Running'){throw 'Existing WFD2 monitor service must be running.'}
if(Get-NetFirewallProfile -PolicyStore ActiveStore | Where-Object {[string]$_.Enabled -ne 'True'}){throw 'Windows Firewall must be enabled on all profiles.'}
foreach($source in $sourceMatrix,$sourceWeather){
    if(-not(Test-Path -LiteralPath $source -PathType Leaf)){throw "Build missing: $source"}
    & $source --self-test
    if($LASTEXITCODE){throw "Self-test failed: $source"}
}
& $sourceMatrix --validate-backup --backup-file $backup
if($LASTEXITCODE){throw 'The original matrix animation backup is invalid. No task was installed.'}
$answer=Read-Host 'Did the fixed 54 F/cloud demonstration work physically, and may the matrix be replaced with NOAA weather? Type YES'
if($answer -cne 'YES'){throw 'Cancelled. The current monitor and matrix are unchanged.'}

$monitor=Join-Path $env:ProgramFiles 'EleksWFD2Offline\EleksWFD2Offline.exe'
$install=Join-Path $env:ProgramFiles 'EleksWFD2Offline\weather'
$cacheDir=Join-Path $env:ProgramData 'EleksWFD2Offline\weather'
New-Item -ItemType Directory -Path $install,$cacheDir -Force | Out-Null
& icacls.exe $cacheDir /grant '*S-1-5-19:(OI)(CI)M' | Out-Null
if($LASTEXITCODE){throw 'Could not grant cache directory access to LocalService.'}
$matrix=Join-Path $install 'EleksWFD2Matrix.exe'
$weather=Join-Path $install 'EleksWFDWeather.exe'
$preserved=Join-Path $install 'original-grid.json'
if(Test-Path -LiteralPath $preserved){
    if((Get-FileHash -LiteralPath $preserved).Hash -ne (Get-FileHash -LiteralPath $backup).Hash){throw 'An earlier original-grid backup exists in Program Files. Keep it; no overwrite was attempted.'}
}else{Copy-Item -LiteralPath $backup -Destination $preserved}
Copy-Item -LiteralPath $sourceMatrix -Destination $matrix -Force
Copy-Item -LiteralPath $sourceWeather -Destination $weather -Force
foreach($pair in @(@($sourceMatrix,$matrix),@($sourceWeather,$weather),@($backup,$preserved))){
    if((Get-FileHash -LiteralPath $pair[0]).Hash -ne (Get-FileHash -LiteralPath $pair[1]).Hash){throw 'File copy hash mismatch.'}
}

# Clone the existing, active monitor boundary onto the separate matrix
# executable. Do not remove or change the existing monitor or vendor rules.
$suffixes=@('BlockOtherIPs','BlockIPv6','BlockUDP','BlockOtherTCPPorts','AllowClock','BlockInbound')
$filters=@{}
foreach($suffix in $suffixes){
    $rule=Get-NetFirewallRule -Name "$serviceName-$suffix" -PolicyStore ActiveStore
    $action=if($suffix -eq 'AllowClock'){'Allow'}else{'Block'}
    $direction=if($suffix -eq 'BlockInbound'){'Inbound'}else{'Outbound'}
    $app=($rule | Get-NetFirewallApplicationFilter).Program
    if([string]$rule.Enabled -ne 'True' -or [string]$rule.Action -ne $action -or [string]$rule.Direction -ne $direction -or $app -ne $monitor){
        throw "Unexpected monitor firewall rule $suffix. No weather task was installed."
    }
    $address=@(($rule | Get-NetFirewallAddressFilter).RemoteAddress)
    $port=$rule | Get-NetFirewallPortFilter
    if($suffix -eq 'AllowClock' -and ($address.Count -ne 1 -or $address[0] -notin @($ClockIP,"$ClockIP/32") -or [string]$port.Protocol -notin @('TCP','6') -or [string]$port.RemotePort -ne '80')){
        throw 'Clock IP does not match the existing local-only monitor firewall boundary.'
    }
    $filters[$suffix]=@{Action=$action;Direction=$direction;Address=$address;Protocol=[string]$port.Protocol;Port=@($port.RemotePort)}
}
foreach($suffix in $suffixes){
    $f=$filters[$suffix]
    $ruleName="$taskName-$suffix"
    $extra=@{}
    if($f.Address.Count -gt 0 -and $f.Address -notcontains 'Any'){$extra.RemoteAddress=$f.Address}
    if($f.Protocol -notin @('Any','256')){$extra.Protocol=$f.Protocol}
    if($f.Port.Count -gt 0 -and $f.Port -notcontains 'Any'){$extra.RemotePort=$f.Port}
    Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -Name $ruleName -DisplayName $ruleName -Group $group -Program $matrix -Direction $f.Direction -Action $f.Action -Profile Any -Enabled True @extra | Out-Null
    $effective=Get-NetFirewallRule -PolicyStore ActiveStore -Name $ruleName
    if([string]$effective.Enabled -ne 'True' -or [string]$effective.Action -ne $f.Action -or [string]$effective.Direction -ne $f.Direction){throw "Matrix firewall rule failed: $ruleName"}
    Write-Host "Active matrix rule: $ruleName"
}
# The separate NOAA fetcher uses only its fixed HTTPS api.weather.gov host;
# no inbound listener and no broad outbound firewall exception.
$inbound="$taskName-NOAAInbound"
Get-NetFirewallRule -Name $inbound -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -Name $inbound -DisplayName 'NOAA fetcher: block incoming connections' -Group $group -Program $weather -Direction Inbound -Action Block -Profile Any -Enabled True | Out-Null

$state=Join-Path $cacheDir 'matrix-state.txt'
$cache=Join-Path $cacheDir 'current.txt'
foreach($file in $state,$cache){
    if(Test-Path -LiteralPath $file){Move-Item -LiteralPath $file -Destination "$file.before-task-$((Get-Date).ToString('yyyyMMdd-HHmmss-fff'))"}
}
# The first action fetches/validates NOAA; the second can send only a fresh
# cached observation or a clearly unavailable marker after prior updates.
$fetchAction=New-ScheduledTaskAction -Execute $weather -Argument "--fetch-wfd2 --station $Station --fallback $Fallback"
$matrixAction=New-ScheduledTaskAction -Execute $matrix -Argument ('--weather-if-changed --ip '+$ClockIP+' --backup-file "'+$preserved+'"')
$boot=New-ScheduledTaskTrigger -AtStartup
$repeat=New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes($IntervalMinutes)) -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
$principal=New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCAL SERVICE' -LogonType ServiceAccount -RunLevel Limited
$settings=New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
Register-ScheduledTask -TaskName $taskName -Action @($fetchAction,$matrixAction) -Trigger @($boot,$repeat) -Principal $principal -Settings $settings -Description 'Fetch NOAA observations and update WFD2 grid only if rounded weather changes; no vendor traffic.' | Out-Null
try{
    Start-ScheduledTask -TaskName $taskName
    $ok=$false
    for($i=0;$i -lt 65;$i++){
        Start-Sleep -Seconds 1
        if((Test-Path -LiteralPath $state) -and (Test-Path -LiteralPath $cache)){
            $status=Get-ScheduledTask -TaskName $taskName
            if($status.State -ne 'Running' -and (Get-ScheduledTaskInfo -TaskName $taskName).LastTaskResult -eq 0){
                $record=Get-Content -LiteralPath $state
                if($record.Count -eq 4 -and $record[1] -eq $ClockIP -and $record[3] -match '^-?\d{1,3}F [A-Z ]+$'){$ok=$true;break}
            }
        }
    }
    if(-not $ok){throw 'First scheduled run did not provide a verified cache and sent matrix update.'}
}catch{
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Disable-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue | Out-Null
    Get-ScheduledTaskInfo -TaskName $taskName | Format-List LastRunTime,LastTaskResult
    throw "Weather task left disabled for troubleshooting. Existing monitor and firewall remain unchanged. $($_.Exception.Message)"
}
Get-Content -LiteralPath $cache
Get-Content -LiteralPath $state
Write-Host "NOAA matrix task installed. Every $IntervalMinutes minutes, only changed rounded values trigger a write."
Write-Host "Original animation preserved: $preserved. Confirm the physical weather display, then leave the task running."
