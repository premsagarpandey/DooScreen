# DooScreen Clean Uninstaller (Removes shortcuts, startup key, and optional settings)
param([switch]$RemoveSettings)
$ErrorActionPreference = "Stop"

Get-Process -Name 'DooScreen.Host' -ErrorAction SilentlyContinue | ForEach-Object {
    $null = $_.CloseMainWindow()
    if (-not $_.WaitForExit(3000)) { $_ | Stop-Process -Force }
}

foreach ($lnkPath in @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'DooScreen.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'DooScreen.lnk')
)) {
    if (Test-Path $lnkPath) {
        Remove-Item $lnkPath -Force
        Write-Host "Removed shortcut: $lnkPath"
    }
}

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
foreach ($valName in @('DooScreenHost', 'DooScreen')) {
    if (Get-ItemProperty -Path $runKey -Name $valName -ErrorAction SilentlyContinue) {
        Remove-ItemProperty -Path $runKey -Name $valName -Force
        Write-Host "Removed Windows startup entry ($valName)."
    }
}

if ($RemoveSettings) {
    $cfg = Join-Path $env:APPDATA 'DooScreen'
    $logs = Join-Path $env:LOCALAPPDATA 'DooScreen'
    if (Test-Path $cfg) { Remove-Item $cfg -Recurse -Force; Write-Host "Removed $cfg" }
    if (Test-Path $logs) { Remove-Item $logs -Recurse -Force; Write-Host "Removed $logs" }
}

Write-Host "DooScreen cleanly removed. (Virtual Display Driver is untouched unless you uninstall it separately.)"
