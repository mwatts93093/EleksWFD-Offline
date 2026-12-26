# Disable social integrations in the original vendor configuration.
# No admin privileges are required if you own the original folder.
[CmdletBinding()]
param([string] $VendorPath = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'EleksWFD_Tools_v3_1_EN_1104'))
$ErrorActionPreference='Stop'
$vendor=(Resolve-Path -LiteralPath $VendorPath).Path
$ini=Join-Path $vendor 'Config.ini'
if(-not (Test-Path -LiteralPath (Join-Path $vendor 'EleksWFD_EN.exe') -PathType Leaf)) {
    throw "Not the expected EleksWFD package: $vendor"
}
if(Get-Process -Name EleksWFD_EN -ErrorAction SilentlyContinue) {
    throw 'Exit the original EleksWFD application completely, including its tray icon, before changing the settings.'
}
if(-not (Test-Path -LiteralPath $ini -PathType Leaf)) { throw "Config.ini not found in $vendor" }
$content=[IO.File]::ReadAllText($ini)
$settings=[ordered]@{bilibili_uid='0'; douyin_uid='0'; bilibili_check='false'; douyin_check='false'; CPU_check='true'}
foreach($key in $settings.Keys) {
    $pattern='(?im)^[ \t]*'+[regex]::Escape($key)+'[ \t]*=[^\r\n]*'
    if($content -notmatch $pattern) { throw "Missing expected setting $key; no changes made." }
    $content=[regex]::Replace($content,$pattern,("$key="+$settings[$key]))
}
$backup="$ini.before-no-social-$((Get-Date).ToString('yyyyMMdd-HHmmss-fff')).bak"
Copy-Item -LiteralPath $ini -Destination $backup
[IO.File]::WriteAllText($ini,$content,(New-Object Text.UTF8Encoding($false)))
$check=[IO.File]::ReadAllText($ini)
foreach($key in $settings.Keys) {
    if($check -notmatch ('(?im)^'+[regex]::Escape($key)+'='+[regex]::Escape($settings[$key])+'\r?$')) {
        throw "Verification failed for $key. Restore from $backup if needed."
    }
}
Write-Host "Social IDs cleared and social polling disabled. Backup: $backup"
Write-Host 'For network-level enforcement, also run Protect-Vendor.ps1 as Administrator.'
