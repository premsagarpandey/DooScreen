param(
    [switch]$Release
)
$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$toolsDir = "$env:LOCALAPPDATA\DooScreenTools"
$sdkDir = "$env:LOCALAPPDATA\Android\Sdk"

if (Test-Path "$toolsDir\jdk-17") { $env:JAVA_HOME = "$toolsDir\jdk-17" }
if (Test-Path $sdkDir) {
    $env:ANDROID_HOME = $sdkDir
    $env:ANDROID_SDK_ROOT = $sdkDir
}
$gradleBat = if (Test-Path (Join-Path $repoRoot "android-client\gradlew.bat")) {
    Join-Path $repoRoot "android-client\gradlew.bat"
} elseif (Test-Path "$toolsDir\gradle-8.9\bin\gradle.bat") {
    "$toolsDir\gradle-8.9\bin\gradle.bat"
} else {
    "gradle"
}

$androidDir = Join-Path $repoRoot "android-client"
$localProps = Join-Path $androidDir "local.properties"
if (-not (Test-Path $localProps) -and (Test-Path $sdkDir)) {
    $escaped = $sdkDir -replace '\\', '\\' -replace ':', '\:'
    "sdk.dir=$escaped" | Set-Content -Path $localProps -Encoding ASCII
}

Write-Host "=== Running Android Unit Tests ==="
& $gradleBat -p $androidDir testDebugUnitTest --no-daemon
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$task = if ($Release) { "assembleRelease" } else { "assembleDebug" }
Write-Host "=== Building Android APK ($task) ==="
& $gradleBat -p $androidDir $task --no-daemon
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$apkSrc = if ($Release) {
    Join-Path $androidDir "app\build\outputs\apk\release\app-release.apk"
} else {
    Join-Path $androidDir "app\build\outputs\apk\debug\app-debug.apk"
}
$outDir = Join-Path $repoRoot "artifacts\android"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
if (Test-Path $apkSrc) {
    $apkName = if ($Release) { "DooScreen-release.apk" } else { "DooScreen-debug.apk" }
    $dest = Join-Path $outDir $apkName
    Copy-Item $apkSrc $dest -Force
    Write-Host "APK output: $dest"
}
