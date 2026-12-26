# WFD2 read-only local WebSocket probe. Does not transmit telemetry, call
# internet endpoints, or expose the Wi-Fi password/key returned by the clock.
[CmdletBinding()]
param([string]$ClockIP='')
$ErrorActionPreference='Stop'
$ip=$null
if(-not [Net.IPAddress]::TryParse($ClockIP,[ref]$ip) -or $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork){throw 'Use the clock private IPv4 address.'}
$b=$ip.GetAddressBytes()
if(-not ($b[0] -eq 10 -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168))){throw 'Only private IPv4 addresses are accepted.'}
$endpoint=[uri]('ws://'+$ip.ToString()+'/ws')
$ws=New-Object Net.WebSockets.ClientWebSocket
$deadline=New-Object Threading.CancellationTokenSource
$deadline.CancelAfter(12000)
try {
    # Use an explicit direct connection, never a proxy or external host.
    $ws.Options.Proxy=[Net.GlobalProxySelection]::GetEmptyWebProxy()
    $ws.Options.SetRequestHeader('Origin',('http://'+$ip.ToString()))
    Write-Host ('Opening '+$endpoint.AbsoluteUri)
    $ws.ConnectAsync($endpoint,$deadline.Token).GetAwaiter().GetResult()
    Write-Host 'PASS: local WebSocket connected'
    $request=[Text.Encoding]::UTF8.GetBytes('{"EM_API":20}')
    $seg=New-Object 'System.ArraySegment[byte]' -ArgumentList @(,$request)
    $ws.SendAsync($seg,[Net.WebSockets.WebSocketMessageType]::Text,$true,$deadline.Token).GetAwaiter().GetResult()
    $buffer=New-Object byte[] 8192
    $chunk=New-Object 'System.ArraySegment[byte]' -ArgumentList @(,$buffer)
    for($i=0;$i -lt 8;$i++){
        $stream=New-Object IO.MemoryStream
        try {
            do {
                $result=$ws.ReceiveAsync($chunk,$deadline.Token).GetAwaiter().GetResult()
                if($result.MessageType -eq [Net.WebSockets.WebSocketMessageType]::Close){throw 'Clock closed the connection before returning settings.'}
                if($stream.Length+$result.Count -gt 128KB){throw 'Response exceeded diagnostic safety limit.'}
                $stream.Write($buffer,0,$result.Count)
            }until($result.EndOfMessage)
            if($result.MessageType -ne [Net.WebSockets.WebSocketMessageType]::Text){continue}
            $message=[Text.Encoding]::UTF8.GetString($stream.ToArray()) | ConvertFrom-Json -ErrorAction Stop
            # No raw responses or credentials are printed or saved.
            if($message.EM_API -ne 21){continue}
            Write-Host 'PASS: clock returned its configuration (EM_API 21)'
            $v=[string]$message.EM_VERSION
            if($v -match '^v?\d{1,3}(?:\.\d{1,3}){1,4}$'){Write-Host ('Firmware: '+$v)}
            foreach($name in @('EM_WEATHER_EN','EM_LW_WEATHER_EN','EM_NTP_EN','EM_CONNECT','GRID_ONOFF')) {
                $val=[string]$message.$name
                if($val -match '^\d{1,6}$'){Write-Host ($name+': '+$val)}
            }
            Write-Host ('Wi-Fi password field present: '+[bool]($message.PSObject.Properties.Name -contains 'EM_PASS')+' (value withheld)')
            Write-Host ('Weather API-key field present: '+[bool]($message.PSObject.Properties.Name -contains 'EM_LW_WEATHER_APIKEY')+' (value withheld)')
            return
        } finally {$stream.Dispose()}
    }
    throw 'No recognized read-only settings response received.'
} finally {$ws.Dispose();$deadline.Dispose()}
