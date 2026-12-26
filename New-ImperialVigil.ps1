# Original 7x7 monochrome fan-inspired pixel art. No vendor or game assets.
param([string]$Output=(Join-Path $PSScriptRoot 'imperial-vigil.json'))
$ErrorActionPreference='Stop'
$marine=@('0011100','0111110','1111111','1101011','1111111','0110110','0011100')
$marineVisor=@('0011100','0111110','1111111','1111111','1111111','0110110','0011100')
$krieger=@('0011100','0111110','1111111','0101010','0011100','0101010','0001000')
$kriegerLens=@('0011100','0111110','1111111','0111110','0011100','0101010','0001000')
$skull=@('0111110','1100011','1010101','1100011','0111110','0101010','0101010')
$skullEyes=@('0111110','1100011','1111111','1100011','0111110','0101010','0101010')
$blank=@('0000000','0000000','0000000','0000000','0000000','0000000','0000000')
$frames=[Collections.Generic.List[string]]::new()
function Add-Frame([string[]]$Rows,[int]$Hold=1){
    if($Rows.Count -ne 7 -or @($Rows | Where-Object {$_ -notmatch '^[01]{7}$'}).Count){throw 'Frame must be seven rows of seven binary pixels.'}
    $hex=($Rows | ForEach-Object { [Convert]::ToInt32($_,2).ToString('X2') }) -join ''
    for($i=0;$i -lt $Hold;$i++){$frames.Add($hex)}
}
function Add-Wipe([string[]]$Rows,[bool]$Reveal){
    foreach($n in @(2,4,6)){
        $frame=@(for($y=0;$y -lt 7;$y++){if(($Reveal -and $y -lt $n) -or (-not $Reveal -and $y -ge $n)){$Rows[$y]}else{'0000000'}})
        Add-Frame $frame
    }
}
# Slow scanning reveal, brief lens pulse, hold, scan out, blackout.
foreach($pair in @(@($marine,$marineVisor),@($krieger,$kriegerLens),@($skull,$skullEyes))){
    $normal=[string[]]$pair[0];$pulse=[string[]]$pair[1]
    Add-Wipe $normal $true
    Add-Frame $normal 5
    Add-Frame $pulse 1
    Add-Frame $normal 4
    Add-Wipe $normal $false
    Add-Frame $blank 1
}
if($frames.Count -gt 150){throw 'Animation exceeds WFD2 capacity.'}
$data=[ordered]@{EM_API=36;GRID_FRAME=$frames.Count;GRID_SPEED=3;GRID_ONOFF=1}
for($i=1;$i -le 150;$i++){$data.Add("F$i",$(if($i -le $frames.Count){$frames[$i-1]}else{'00000000000000'}))}
# This generator intentionally refuses to overwrite an existing file.
$json=$data | ConvertTo-Json -Compress
$bytes=[Text.Encoding]::UTF8.GetBytes($json)
$stream=[IO.File]::Open($Output,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
try{$stream.Write($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
Write-Host "Imperial Vigil: $($frames.Count) frames, saved to $Output"
