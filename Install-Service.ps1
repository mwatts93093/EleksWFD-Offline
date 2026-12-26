# Run in an elevated Windows PowerShell session with the EleksWFD connected via USB.
[CmdletBinding()]
param(
    [string] $Port,
    [string] $Gpu = 'RX 9070 XT',
    [ValidateRange(1000,30000)][int] $Interval = 1500,
    [switch] $NoWeather,
    [ValidatePattern('^[A-Za-z0-9]{4}$')][string] $WeatherStation = 'KSEA',
    [ValidatePattern('^[A-Za-z0-9]{4}$')][string] $WeatherFallback = 'KBFI',
    [string] $VendorPath = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'EleksWFD_Tools_v3_1_EN_1104')
)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Open Windows PowerShell as Administrator and rerun this script.'
}
if ($Gpu -match '["\r\n]') { throw 'GPU selection must not contain quotes or newlines.' }
$serviceName='EleksWFDOffline'
$source = Join-Path $PSScriptRoot 'EleksWFDOffline.exe'
if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Missing EleksWFDOffline.exe. Build it first (see README).' }

# Harden the original package even if serial/service testing later fails.
& (Join-Path $PSScriptRoot 'Protect-Vendor.ps1') -VendorPath $VendorPath
if (Get-Process -Name EleksWFD_EN -ErrorAction SilentlyContinue) {
    throw 'Completely exit EleksWFD_EN, including the tray icon, and rerun. Only one app can own the COM port.'
}
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    throw "Service $serviceName already exists. Run Uninstall-Service.ps1 first to reinstall."
}

# Only auto-select a single present CH340/CH341 USB-serial bridge. A manually supplied port
# must likewise be present; if several CH340 devices share descriptors, verify the clock yourself.
$presentPorts = @(Get-PnpDevice -Class Ports -PresentOnly)
$ports = @($presentPorts | Where-Object {
    $_.InstanceId -match 'VID_1A86&PID_(7523|5523)' -and $_.FriendlyName -match '\(COM[1-9][0-9]*\)'
})
$available = @([IO.Ports.SerialPort]::GetPortNames())
if (-not $Port) {
    if ($ports.Count -ne 1) {
        Write-Host 'Present serial ports: ' ($available -join ', ')
        $ports | Format-Table FriendlyName,InstanceId -AutoSize
        throw 'Could not safely identify exactly one clock serial port. Verify its COM number in Device Manager, then use -Port COMn explicitly.'
    }
    $Port=[regex]::Match($ports[0].FriendlyName,'COM[1-9][0-9]*').Value
    Write-Host "Detected CH340 bridge: $Port. Verify that this is the clock before continuing."
    $answer=Read-Host 'Type YES to confirm the selected COM port'
    if ($answer -cne 'YES') { throw 'Cancelled before sending anything to the clock.' }
}
if ($Port -notmatch '^COM[1-9][0-9]*$' -or $available -notcontains $Port) {
    throw "Port '$Port' is not detected. Available: $($available -join ', ')"
}
$Port=$Port.ToUpperInvariant()
$selected = @($presentPorts | Where-Object { $_.FriendlyName -match ('\(' + [regex]::Escape($Port) + '\)') })
if ($selected | Where-Object { $_.InstanceId -match 'VID_303A&PID_1001' }) {
    throw 'This is an Espressif native USB Serial/JTAG interface, not the CH340 used by WFD1. The confirmed EleksWFD2 requires a different protocol. This legacy installer is intentionally disabled for it; no serial command or service installation attempted.'
}
$clockBridge = @($ports | Where-Object { $_.FriendlyName -match ('\(' + [regex]::Escape($Port) + '\)') })
if ($clockBridge.Count -eq 0) {
    Write-Warning "$Port does not match the CH340/CH341 bridge used by the documented original EleksWFD. It may be a different hardware revision or unrelated device. Confirm by unplugging the clock and checking that the port disappears, then reconnect it."
    $answer=Read-Host 'Type YES only if this COM port belongs to the clock and its original software works with this hardware revision'
    if ($answer -cne 'YES') { throw 'Cancelled before sending any serial commands.' }
}
Write-Host "Testing USB serial access on $Port without writing any data..."
& $source --serial-probe --port $Port
if ($LASTEXITCODE) { throw 'USB serial access probe failed; no display commands sent and no service was installed. See the failing stage above.' }
Write-Host 'Testing packet format and real GPU metrics...'
& $source --self-test
if ($LASTEXITCODE) { throw 'Monitor self-test failed.' }
& $source --probe --gpu $Gpu
if ($LASTEXITCODE) { throw 'GPU probe failed; no service was installed.' }
Write-Host "Testing one non-persistent system-bar packet on $Port..."
& $source --once --port $Port --gpu $Gpu
if ($LASTEXITCODE) { throw 'USB serial packet test failed; no service was installed. See the failing stage above.' }
$answer=Read-Host 'Did the clock CPU/GPU/RAM bars update? Type YES only if they did'
if ($answer -cne 'YES') { throw 'Cancelled before service installation. Report the test result.' }

$weatherEnabled=$false
if(-not $NoWeather) {
    Write-Host "Testing the stock scrolling-text command with a clearly labeled demo: 54F TEST"
    & $source --once --port $Port --gpu $Gpu --weather-demo
    if($LASTEXITCODE -eq 0) {
        $answer=Read-Host 'Did the display show the 54F TEST ticker AND the hardware bars? Type YES to enable NOAA weather'
        $weatherEnabled=($answer -ceq 'YES')
    }
    if(-not $weatherEnabled) { Write-Warning 'Weather ticker not confirmed. Installing the offline hardware monitor without weather.' }
}
# Program Files is not user-writable. Only the separate log directory gets LocalService write access.
$install = Join-Path $env:ProgramFiles 'EleksWFDOffline'
$logDir = Join-Path $env:ProgramData 'EleksWFDOffline'
New-Item -ItemType Directory -Path $install,$logDir -Force | Out-Null
$exe = Join-Path $install 'EleksWFDOffline.exe'
Copy-Item -LiteralPath $source -Destination $exe -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'EleksWFDOffline.cs') -Destination (Join-Path $install 'EleksWFDOffline.cs') -Force
# LocalService (S-1-5-19) can write the log directory, not the executable.
& icacls.exe $logDir /grant '*S-1-5-19:(OI)(CI)M' | Out-Null
if ($LASTEXITCODE) { throw 'Could not set the service log directory permissions.' }

foreach ($direction in @('Outbound','Inbound')) {
    $name="EleksWFDOffline-Service-$direction"
    Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -Name $name -DisplayName "EleksWFD offline: block service ($direction)" -Group 'EleksWFD Offline' -Direction $direction -Action Block -Program $exe -Profile Any -Enabled True | Out-Null
}
$binaryPath = '"' + $exe + '" --service --port ' + $Port + ' --gpu "' + $Gpu + '" --interval ' + $Interval
if ($weatherEnabled) { $binaryPath += ' --weather' }
# Create in Manual mode first. Only switch to automatic if runtime verification succeeds.
New-Service -Name $serviceName -DisplayName 'EleksWFD Offline Monitor' -BinaryPathName $binaryPath -Description 'Local USB-only CPU/GPU/RAM monitor for EleksWFD v3.1' -StartupType Manual | Out-Null
& sc.exe config $serviceName obj= 'NT AUTHORITY\LocalService'
if ($LASTEXITCODE) {
    & sc.exe delete $serviceName | Out-Null
    throw 'Could not configure the least-privilege service account; service not started.'
}

$log=Join-Path $logDir 'monitor.log'
# Preserve any existing log so the verification sees only this start.
if (Test-Path -LiteralPath $log) { Move-Item -LiteralPath $log -Destination "$log.before-$((Get-Date).ToString('yyyyMMdd-HHmmss'))" }
Start-Service -Name $serviceName
$ok=$false
for($i=0;$i -lt 20;$i++) {
    Start-Sleep -Seconds 1
    if (Test-Path -LiteralPath $log) {
        $ok = [bool](Select-String -LiteralPath $log -Pattern 'CPU [0-9.]+% \| GPU [0-9.]+% \| RAM [0-9.]+%' -Quiet)
        if ($ok) { break }
    }
    if ((Get-Service -Name $serviceName).Status -ne 'Running') { break }
}
if (-not $ok) {
    Stop-Service -Name $serviceName -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 15 }
    throw "Service did not produce a verified runtime frame. It was stopped and left Manual. Vendor network blocks remain. See $log."
}
Set-Service -Name $serviceName -StartupType Automatic
Get-Service -Name $serviceName | Format-Table Name,Status,StartType
Get-Content -LiteralPath $log -Tail 8
Write-Host "Installed. The service will start automatically at boot and retry when the clock is disconnected."

if ($weatherEnabled) {
    try {
        & (Join-Path $PSScriptRoot 'Install-Weather.ps1') -Station $WeatherStation -Fallback $WeatherFallback
    } catch {
        Write-Warning "Monitor installed successfully; weather task installation failed: $($_.Exception.Message). Run Install-Weather.ps1 after fixing the error."
    }
}
