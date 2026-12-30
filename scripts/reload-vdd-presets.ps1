# Reloads C:\VirtualDisplayDriver\vdd_settings.xml using Microsoft-signed devcon.exe (requires UAC approval).
$ErrorActionPreference = "Stop"
$devcon = Get-ChildItem "$env:LOCALAPPDATA\DooScreenTools\vdd-inspect" -Recurse -Filter "devcon.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
if (-not $devcon) {
    throw "devcon.exe not found under $env:LOCALAPPDATA\DooScreenTools\vdd-inspect. Reboot Windows to reload driver modes."
}
Write-Host "Requesting Administrator approval (UAC) to reload Virtual Display Driver presets..."
Start-Process -FilePath $devcon -ArgumentList 'restart Root\MttVDD' -Verb RunAs -Wait
Write-Host "Driver reload complete."
