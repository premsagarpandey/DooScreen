$ErrorActionPreference = "Continue"
$toolsDir = "$env:LOCALAPPDATA\DooScreenTools"
$sdkDir = "$env:LOCALAPPDATA\Android\Sdk"

Write-Host "=== DooScreen Environment Check ==="
Get-CimInstance Win32_OperatingSystem | Select-Object Caption, Version, BuildNumber, OSArchitecture | Format-List

$dotnet = if (Test-Path "$toolsDir\dotnet\dotnet.exe") { "$toolsDir\dotnet\dotnet.exe" } elseif (Get-Command dotnet -ErrorAction SilentlyContinue) { (Get-Command dotnet).Source } else { $null }
Write-Host "dotnet SDK : $(if ($dotnet) { & $dotnet --version } else { 'NOT FOUND' })"

$java = if (Test-Path "$toolsDir\jdk-17\bin\java.exe") { "$toolsDir\jdk-17\bin\java.exe" } elseif (Get-Command java -ErrorAction SilentlyContinue) { (Get-Command java).Source } else { $null }
Write-Host "Java       : $(if ($java) { (& $java -version 2>&1 | Select-Object -First 1) } else { 'NOT FOUND' })"

$adb = if (Test-Path "$sdkDir\platform-tools\adb.exe") { "$sdkDir\platform-tools\adb.exe" } elseif (Get-Command adb -ErrorAction SilentlyContinue) { (Get-Command adb).Source } else { $null }
Write-Host "ADB        : $(if ($adb) { (& $adb version | Select-Object -First 1) } else { 'NOT FOUND' })"

Write-Host "Android SDK: $(if (Test-Path "$sdkDir\platforms\android-35") { 'API 35 installed' } else { 'MISSING' })"
Write-Host "Gradle     : $(if (Test-Path "$toolsDir\gradle-8.9\bin\gradle.bat") { '8.9 installed' } else { 'NOT FOUND' })"

Write-Host "=== Display Adapters ==="
Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Select-Object Status, FriendlyName, InstanceId | Format-Table -AutoSize

if ($adb) {
    Write-Host "=== Connected ADB Devices ==="
    & $adb devices -l
}
