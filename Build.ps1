$ErrorActionPreference='Stop'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework C# compiler not found.' }
$source=Join-Path $PSScriptRoot 'EleksWFDOffline.cs'
$exe=Join-Path $PSScriptRoot 'EleksWFDOffline.exe'
& $compiler /nologo /target:exe /platform:x64 /optimize+ /reference:System.ServiceProcess.dll "/out:$exe" $source
if ($LASTEXITCODE) { throw 'Monitor build failed.' }
& $exe --self-test
if ($LASTEXITCODE) { throw 'Monitor self-test failed.' }
$weatherSource=Join-Path $PSScriptRoot 'EleksWFDWeather.cs'
$weatherExe=Join-Path $PSScriptRoot 'EleksWFDWeather.exe'
& $compiler /nologo /target:exe /platform:x64 /optimize+ /reference:System.Web.Extensions.dll "/out:$weatherExe" $weatherSource
if ($LASTEXITCODE) { throw 'Weather build failed.' }
& $weatherExe --self-test
if ($LASTEXITCODE) { throw 'Weather self-test failed.' }

# Separate WFD2 executable: same local metric sampler, explicit LAN WebSocket.
$wfd2Source=Join-Path $PSScriptRoot 'EleksWFD2Offline.cs'
$wfd2Exe=Join-Path $PSScriptRoot 'EleksWFD2Offline.exe'
& $compiler /nologo /target:exe /platform:x64 /optimize+ /main:Wfd2Program /reference:System.ServiceProcess.dll /reference:System.Web.Extensions.dll "/out:$wfd2Exe" $source $wfd2Source
if ($LASTEXITCODE) { throw 'WFD2 monitor build failed.' }
& $wfd2Exe --self-test
if ($LASTEXITCODE) { throw 'WFD2 monitor self-test failed.' }

# Matrix weather writer: separate local-only tool, no NWS or vendor requests.
$matrixSource=Join-Path $PSScriptRoot 'EleksWFD2Matrix.cs'
$matrixExe=Join-Path $PSScriptRoot 'EleksWFD2Matrix.exe'
& $compiler /nologo /target:exe /platform:x64 /optimize+ /reference:System.Web.Extensions.dll "/out:$matrixExe" $matrixSource
if ($LASTEXITCODE) { throw 'WFD2 matrix build failed.' }
& $matrixExe --self-test
if ($LASTEXITCODE) { throw 'WFD2 matrix self-test failed.' }
