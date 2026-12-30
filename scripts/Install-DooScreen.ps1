# DooScreen Per-User Portable Installer (No admin required for app shortcuts)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$hostExe = Join-Path $root "windows-host\DooScreen.Host.exe"
$ico = Join-Path $root "windows-host\Assets\DooScreen.ico"
if (-not (Test-Path $hostExe)) {
    throw "DooScreen.Host.exe not found in $root\windows-host"
}
if (-not (Test-Path $ico)) { $ico = $hostExe }

$ws = New-Object -ComObject WScript.Shell
$desktopLnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'DooScreen.lnk'
$startLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'DooScreen.lnk'

foreach ($lnkPath in @($desktopLnk, $startLnk)) {
    $sc = $ws.CreateShortcut($lnkPath)
    $sc.TargetPath = $hostExe
    $sc.WorkingDirectory = (Split-Path $hostExe)
    $sc.IconLocation = "$ico,0"
    $sc.Description = 'DooScreen - USB Extended Display for Android'
    $sc.Save()
    Write-Host "Shortcut created: $lnkPath"
}

Write-Host ""
Write-Host "DooScreen shortcuts are ready!"
Write-Host "Phone APK (optional manual install or use 'Install app' button inside DooScreen):"
Get-ChildItem (Join-Path $root "android") -Filter "*.apk" -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  $($_.FullName)" }
Write-Host ""
Write-Host "Note: For a genuine independent second monitor, also ensure a compatible Indirect Display Driver (MttVDD) is installed."
