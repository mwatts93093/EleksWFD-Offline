# Requires elevated Windows PowerShell. For WFD2 over LAN, never the WFD1 USB installer.
[CmdletBinding()]
param(
    [string]$ClockIP='',
    [ValidatePattern('^[A-Za-z0-9 ._()+-]{1,96}$')][string]$Gpu='RX 9070 XT',
    [ValidateSet('auto','adl','pdh')][string]$GpuBackend='auto',
    [ValidateRange(1000,30000)][int]$Interval=1500,
    [ValidateScript({$_ -eq 0 -or ($_ -ge 60 -and $_ -le 1440)})][int]$ClockSyncMinutes=0,
    [string]$NexusPath=(Join-Path ([Environment]::GetFolderPath('Desktop')) 'EM NEXUS.exe'),
    [switch]$SelfTest
)
$ErrorActionPreference='Stop'

function ConvertTo-IPv4Number([string]$Address) {
    $b=([Net.IPAddress]::Parse($Address)).GetAddressBytes()
    if($b.Length -ne 4){throw 'IPv4 required.'}
    return ([uint64]$b[0]*16777216+[uint64]$b[1]*65536+[uint64]$b[2]*256+[uint64]$b[3])
}
function ConvertFrom-IPv4Number([uint64]$Number) {
    return ('{0}.{1}.{2}.{3}' -f (($Number -shr 24) -band 255),(($Number -shr 16) -band 255),(($Number -shr 8) -band 255),($Number -band 255))
}
function Get-BlockedIPv4([string]$Allowed) {
    $n=ConvertTo-IPv4Number $Allowed
    # Explicit inclusive ranges avoid Windows Firewall's rejection of some
    # otherwise valid zero-prefix CIDR notations. 0.0.0.0 is not a remote host.
    if($n -gt 1){'0.0.0.1-{0}' -f (ConvertFrom-IPv4Number ($n-1))}
    if($n -lt [uint64]4294967295){'{0}-255.255.255.255' -f (ConvertFrom-IPv4Number ($n+1))}
}
function Test-BlockedIPv4([string]$Allowed) {
    $n=ConvertTo-IPv4Number $Allowed
    $blocks=@(Get-BlockedIPv4 $Allowed)
    $ranges=@(foreach($block in $blocks) {
        $bits=$block -split '-'
        $start=ConvertTo-IPv4Number $bits[0]
        $end=ConvertTo-IPv4Number $bits[1]
        if($start -le $n -and $end -ge $n){throw 'Firewall exclusion overlaps allowed IP.'}
        if($end -lt $start){throw 'Invalid firewall range.'}
        [pscustomobject]@{Start=$start;End=$end}
    })
    $next=[uint64]1
    foreach($range in ($ranges | Sort-Object Start)) {
        if($next -eq $n){$next++}
        if($range.Start -ne $next){throw 'Firewall exclusion contains a gap or overlap.'}
        $next=$range.End+1
    }
    if($next -eq $n){$next++}
    if($next -ne [uint64]4294967296){throw 'Firewall exclusion does not cover all other IPv4 destinations.'}
}
if($SelfTest){
    foreach($testIP in @('0.0.0.1','10.0.0.1','172.16.0.1','192.168.1.50','255.255.255.255')){Test-BlockedIPv4 $testIP}
    Write-Host 'PASS: IPv4 firewall ranges cover all non-unspecified addresses except the selected target.'
    Write-Host "Clock exclusion example: $((Get-BlockedIPv4 '192.168.1.50') -join ', ')"
    return
}
$parsed=$null
if(-not [Net.IPAddress]::TryParse($ClockIP,[ref]$parsed) -or $parsed.AddressFamily -ne 'InterNetwork' -or $parsed.ToString() -cne $ClockIP){
    throw 'Use the verified literal IPv4 address of your WFD2.'
}
$b=$parsed.GetAddressBytes()
if(-not ($b[0] -eq 10 -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168))){throw 'Only RFC1918 LAN addresses are supported.'}
Test-BlockedIPv4 $ClockIP
$blocked=@(Get-BlockedIPv4 $ClockIP)
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    throw 'Open Windows PowerShell as Administrator and rerun.'
}
$serviceName='EleksWFD2Offline'
$group='EleksWFD2 Offline'
$source=Join-Path $PSScriptRoot 'EleksWFD2Offline.exe'
if(-not (Test-Path -LiteralPath $source -PathType Leaf)){throw 'Run Build.ps1 first.'}
if(Get-Service -Name $serviceName -ErrorAction SilentlyContinue){throw 'Service already exists. Run Uninstall-WFD2Service.ps1 before reinstalling.'}
if(Get-Process -Name 'EM NEXUS' -ErrorAction SilentlyContinue){throw 'Exit EM NEXUS completely before continuing. It is not needed.'}
if(Get-NetFirewallProfile -PolicyStore ActiveStore | Where-Object { [string]$_.Enabled -ne 'True' }){
    throw 'At least one Windows Firewall profile is disabled. Enable the firewall before installing; no service was created.'
}
& $source --self-test
if($LASTEXITCODE){throw 'WFD2 self-test failed.'}
Write-Host "Sending one live CPU/GPU/RAM reading to ws://$ClockIP/ws..."
& $source --once --ip $ClockIP --gpu $Gpu --gpu-backend $GpuBackend --interval $Interval
if($LASTEXITCODE){throw 'Live reading failed. No service installed.'}
if($ClockSyncMinutes -gt 0){
    Write-Host 'Testing the stock manual time-set command (requests device NTP off; does not change Windows time settings).'
    & $source --sync-clock --ip $ClockIP
    if($LASTEXITCODE){throw 'Clock time-set test failed; no service installed.'}
    $answer=Read-Host 'Does the clock now display the correct Windows local date and time? Type YES to enable periodic local time sync'
    if($answer -cne 'YES'){throw 'Cancelled before changing the service. Periodic clock sync was not installed.'}
}

$install=Join-Path $env:ProgramFiles 'EleksWFD2Offline'
$logDir=Join-Path $env:ProgramData 'EleksWFD2Offline'
New-Item -ItemType Directory -Path $install,$logDir -Force | Out-Null
$exe=Join-Path $install 'EleksWFD2Offline.exe'
Copy-Item -LiteralPath $source -Destination $exe -Force
if((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $source).Hash){throw 'Installed executable hash mismatch.'}
& icacls.exe $logDir /grant '*S-1-5-19:(OI)(CI)M' | Out-Null
if($LASTEXITCODE){throw 'Could not grant LocalService access to the log directory.'}

# Explicit blocks take precedence over allow rules, so do not use an overlapping
# blanket block. All other IPv4 destinations and all IPv6 destinations are denied.
function Set-ProgramRule([string]$Name,[string]$Program,[string]$Direction,[string]$Action,[hashtable]$Extra) {
    Write-Host "Installing firewall rule: $Name $($Extra.RemoteAddress -join ', ')"
    Get-NetFirewallRule -Name $Name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    try {
        New-NetFirewallRule -Name $Name -DisplayName $Name -Group $group -Program $Program -Direction $Direction -Action $Action -Profile Any -Enabled True @Extra | Out-Null
    }catch{
        throw "Firewall rule '$Name' failed (address: $($Extra.RemoteAddress -join ', ')): $($_.Exception.Message)"
    }
    $rule=Get-NetFirewallRule -PolicyStore ActiveStore -Name $Name
    if([string]$rule.Enabled -ne 'True' -or [string]$rule.Action -ne $Action -or [string]$rule.Direction -ne $Direction){
        throw "Effective firewall rule verification failed: $Name"
    }
    if($Extra.ContainsKey('RemoteAddress')){
        $effective=@(($rule | Get-NetFirewallAddressFilter).RemoteAddress)
        if(-not $effective.Count -or $effective -contains 'Any'){throw "Effective address filter was unexpectedly empty or Any: $Name"}
        Write-Host "  Active address filter: $($effective -join ', ')"
    }
}
if(Test-Path -LiteralPath $NexusPath -PathType Leaf){
    $vendorExe=(Resolve-Path -LiteralPath $NexusPath).ProviderPath
    Set-ProgramRule 'EleksWFD2Offline-BlockNexusOutbound' $vendorExe Outbound Block @{}
    Set-ProgramRule 'EleksWFD2Offline-BlockNexusInbound' $vendorExe Inbound Block @{}
    Write-Host "Blocked stock EM NEXUS in both directions: $vendorExe"
}else{Write-Warning 'Stock EM NEXUS executable was not found at the specified path. If you moved it, leave it closed and block its new path separately.'}
Set-ProgramRule 'EleksWFD2Offline-BlockOtherIPs' $exe Outbound Block @{RemoteAddress=$blocked}
# Windows Firewall rejects ::/0. Explicit IPv6 range excludes only the
# unspecified address, which cannot be a remote IPv6 destination.
try {
    Set-ProgramRule 'EleksWFD2Offline-BlockIPv6' $exe Outbound Block @{RemoteAddress='::1-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff'}
}catch{
    Write-Warning "$_ Retrying with two IPv6 half-space prefixes."
    Set-ProgramRule 'EleksWFD2Offline-BlockIPv6' $exe Outbound Block @{RemoteAddress=@('::/1','8000::/1')}
}
Set-ProgramRule 'EleksWFD2Offline-BlockUDP' $exe Outbound Block @{Protocol='UDP'}
Set-ProgramRule 'EleksWFD2Offline-BlockOtherTCPPorts' $exe Outbound Block @{Protocol='TCP';RemoteAddress=$ClockIP;RemotePort=@('1-79','81-65535')}
Set-ProgramRule 'EleksWFD2Offline-AllowClock' $exe Outbound Allow @{Protocol='TCP';RemoteAddress=$ClockIP;RemotePort=80}
Set-ProgramRule 'EleksWFD2Offline-BlockInbound' $exe Inbound Block @{}
Write-Host "Monitor firewall rules installed and present in ActiveStore; permitted endpoint: ${ClockIP}:80/TCP."

# Archive old logs so success is visible only for this installation attempt.
$log=Join-Path $logDir 'monitor.log'
if(Test-Path -LiteralPath $log){
    Move-Item -LiteralPath $log -Destination "$log.before-$((Get-Date).ToString('yyyyMMdd-HHmmss-fff'))"
}
$binaryPath='"'+$exe+'" --service --ip '+$ClockIP+' --gpu "'+$Gpu+'" --gpu-backend '+$GpuBackend+' --interval '+$Interval
if($ClockSyncMinutes -gt 0){$binaryPath+=' --clock-sync-minutes '+$ClockSyncMinutes}
New-Service -Name $serviceName -DisplayName 'EleksWFD2 Offline Monitor' -BinaryPathName $binaryPath -Description 'Local-only WFD2 CPU/GPU/RAM telemetry over LAN' -StartupType Manual | Out-Null
& sc.exe config $serviceName obj= 'NT AUTHORITY\LocalService' | Out-Host
if($LASTEXITCODE){& sc.exe delete $serviceName | Out-Null;throw 'Could not configure LocalService. Service not started.'}
try {
    Start-Service -Name $serviceName
    $ok=$false
    for($i=0;$i -lt 35;$i++){
        Start-Sleep -Seconds 1
        if((Get-Service -Name $serviceName).Status -ne 'Running'){break}
        if(Test-Path -LiteralPath $log){
            $runtime=Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
            if($runtime.ProcessId -gt 0 -and (Select-String -LiteralPath $log -Pattern ('SERVICE_READY pid='+$runtime.ProcessId+' \| CPU ') -Quiet)){
                $ok=$true;break
            }
        }
    }
    if(-not $ok){throw 'Service did not send a verified live frame under LocalService.'}
    Set-Service -Name $serviceName -StartupType Automatic
}catch{
    Stop-Service -Name $serviceName -ErrorAction SilentlyContinue
    Set-Service -Name $serviceName -StartupType Manual -ErrorAction SilentlyContinue
    if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Tail 15}
    throw "The service was left stopped and Manual; firewall rules remain. $($_.Exception.Message)"
}
Get-Service -Name $serviceName | Format-Table Name,Status,StartType
Get-Content -LiteralPath $log -Tail 8
Write-Host "Installed. It starts at boot, samples every $Interval ms and reconnects automatically. Log: $log"
if($ClockSyncMinutes -gt 0){Write-Host "Local time sync enabled: at startup, every $ClockSyncMinutes minutes and on timezone/DST changes (NTP disabled on the clock)."}
Write-Host 'No vendor companion, weather provider, social feature, discovery, or updater runs in this service.'
Write-Host 'Reserve the clock IP in UniFi and keep the clock itself blocked from internet access.'
