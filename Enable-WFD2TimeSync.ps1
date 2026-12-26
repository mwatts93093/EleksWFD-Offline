# Upgrade the existing WFD2 service in place after the manual clock-set test.
# Does not change firewall rules, network settings, service identity or startup type.
[CmdletBinding()]
param(
    [ValidateScript({$_ -eq 0 -or ($_ -ge 60 -and $_ -le 1440)})]
    [int]$ClockSyncMinutes=360
)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    throw 'Run this script from Windows PowerShell as Administrator.'
}
$name='EleksWFD2Offline'
$source=Join-Path $PSScriptRoot 'EleksWFD2Offline.exe'
$exe=Join-Path $env:ProgramFiles 'EleksWFD2Offline\EleksWFD2Offline.exe'
$log=Join-Path $env:ProgramData 'EleksWFD2Offline\monitor.log'
$runtime=Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
if(-not $runtime){throw 'Existing WFD2 service not found. Use Install-WFD2Service.ps1 instead.'}
if($runtime.State -ne 'Running' -or $runtime.StartMode -ne 'Auto' -or $runtime.StartName -notmatch '^(NT AUTHORITY\\)?LocalService$'){
    throw 'Expected an already running Automatic WFD2 service under LocalService. No changes made.'
}
if(-not (Test-Path -LiteralPath $source -PathType Leaf) -or -not (Test-Path -LiteralPath $exe -PathType Leaf)){
    throw 'Expected built and installed WFD2 executables not found. No changes made.'
}
# Only modify a command line created by our installer; preserve all existing
# IP, GPU, backend and sampling interval arguments exactly.
$oldPath=[string]$runtime.PathName
$pattern='^'+[regex]::Escape('"'+$exe+'"')+' --service --ip (?:\d{1,3}\.){3}\d{1,3} --gpu "[A-Za-z0-9 ._()+-]{1,96}"(?: --gpu-backend (?:auto|adl|pdh))? --interval \d+(?: --clock-sync-minutes \d+)?$'
if($oldPath -notmatch $pattern){throw 'Service command line differs from the expected installer configuration. No changes made.'}
$newPath=$oldPath -replace ' --clock-sync-minutes \d+$',''
if($ClockSyncMinutes -gt 0){$newPath+=' --clock-sync-minutes '+$ClockSyncMinutes}

# Refuse to upgrade if the existing firewall boundary is not active.
if(Get-NetFirewallProfile -PolicyStore ActiveStore | Where-Object {[string]$_.Enabled -ne 'True'}){
    throw 'Windows Firewall is disabled on at least one profile. No changes made.'
}
foreach($suffix in 'BlockOtherIPs','BlockIPv6','BlockUDP','BlockOtherTCPPorts','AllowClock','BlockInbound'){
    $rule=Get-NetFirewallRule -Name "$name-$suffix" -PolicyStore ActiveStore
    $expected=if($suffix -eq 'AllowClock'){'Allow'}else{'Block'}
    $program=($rule | Get-NetFirewallApplicationFilter).Program
    if([string]$rule.Enabled -ne 'True' -or [string]$rule.Action -ne $expected -or $program -ne $exe){
        throw "Existing firewall rule $suffix is not in the expected state. No changes made."
    }
}
& $source --self-test
if($LASTEXITCODE){throw 'New executable self-test failed. No changes made.'}

function Set-ServiceCommand([string]$Command) {
    $svc=Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
    $result=Invoke-CimMethod -InputObject $svc -MethodName Change -Arguments @{PathName=$Command}
    if($result.ReturnValue -ne 0){throw "Windows service configuration failed (code $($result.ReturnValue))."}
}
function Stop-Monitor {
    $svc=Get-Service -Name $name
    if($svc.Status -ne 'Stopped'){
        Stop-Service -Name $name
        $svc.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(25))
    }
}
function Archive-Log([string]$Marker){
    if(Test-Path -LiteralPath $log){
        Move-Item -LiteralPath $log -Destination "$log.$Marker-$((Get-Date).ToString('yyyyMMdd-HHmmss-fff'))"
    }
}
function Wait-Monitor([bool]$ExpectTime) {
    for($i=0;$i -lt 40;$i++){
        Start-Sleep -Seconds 1
        if((Get-Service $name).Status -ne 'Running'){break}
        if(Test-Path -LiteralPath $log){
            $svc=Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
            $lines=Get-Content -LiteralPath $log -Tail 80
            $ready=$svc.ProcessId -gt 0 -and [bool]($lines -match ('SERVICE_READY pid='+$svc.ProcessId+' \| CPU '))
            $timeReady=-not $ExpectTime -or [bool]($lines -match 'Sent local time via EM_API 35')
            if($ready -and $timeReady){return}
        }
    }
    throw 'Service did not report a new live telemetry frame and (if requested) a time-sync send.'
}

$backup="$exe.before-time-sync-$((Get-Date).ToString('yyyyMMdd-HHmmss-fff')).bak"
Copy-Item -LiteralPath $exe -Destination $backup
$oldHash=(Get-FileHash -LiteralPath $exe).Hash
if((Get-FileHash -LiteralPath $backup).Hash -ne $oldHash){throw 'Backup hash mismatch; service untouched.'}
Write-Host "Backed up the previous installed executable: $backup"
try {
    Stop-Monitor
    Archive-Log 'before-time-sync'
    Copy-Item -LiteralPath $source -Destination $exe -Force
    if((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $source).Hash){throw 'New executable hash mismatch.'}
    Set-ServiceCommand $newPath
    Start-Service -Name $name
    Wait-Monitor ($ClockSyncMinutes -gt 0)
}catch{
    $failure=$_.Exception.Message
    Write-Warning "Update failed: $failure. Restoring previous executable and service arguments."
    try{
        Stop-Monitor
        Archive-Log 'failed-time-sync'
        Copy-Item -LiteralPath $backup -Destination $exe -Force
        if((Get-FileHash -LiteralPath $exe).Hash -ne $oldHash){throw 'Restored executable hash mismatch.'}
        Set-ServiceCommand $oldPath
        Start-Service -Name $name
        Wait-Monitor ($oldPath -match ' --clock-sync-minutes [1-9]\d*$')
    }catch{
        throw "Update failed and rollback could not be verified: $($_.Exception.Message). Backup: $backup. Firewall rules were not changed."
    }
    throw "Update failed; previous monitor restored and sending live telemetry. Original error: $failure"
}
Get-Service -Name $name | Format-Table Name,Status,StartType
Get-Content -LiteralPath $log -Tail 10
if($ClockSyncMinutes -gt 0){
    Write-Host "SUCCESS: periodic offline time sync enabled every $ClockSyncMinutes minutes. Confirm the physical display."
}else{
    Write-Host 'SUCCESS: periodic time writes disabled; live telemetry restored. The clock NTP setting itself was not changed.'
}
Write-Host 'Existing firewall rules, service identity, startup type and hardware settings were retained.'
