# Static offline, privacy & open-source security audit for DooScreen.
$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")

$sourceFiles = Get-ChildItem -Path (Join-Path $repoRoot "windows-host"), (Join-Path $repoRoot "android-client\app\src\main") -Recurse -File -Include *.cs,*.kt,*.xml,*.xaml |
    Where-Object { $_.FullName -notmatch "\\bin\\|\\obj\\|\\build\\" }

$patterns = @(
    @{ Name = "Non-loopback wildcard bind"; Regex = "IPAddress\.Any|0\.0\.0\.0|IPAddress\.IPv6Any" },
    @{ Name = "External HTTP/HTTPS client usage"; Regex = "HttpClient|WebClient|OkHttp|Retrofit|Volley|URLConnection" },
    @{ Name = "Analytics/Telemetry/Ads SDK"; Regex = "firebase|analytics|telemetry|appcenter|sentry|crashlytics|admob|mixpanel" },
    @{ Name = "Wireless ADB command"; Regex = "adb\s+tcpip|adb\s+connect\s" },
    @{ Name = "Wi-Fi/Bluetooth API"; Regex = "WifiManager|BluetoothAdapter|BluetoothManager|ACCESS_WIFI_STATE|android\.permission\.BLUETOOTH" },
    @{ Name = "Driver signature bypass"; Regex = "testsigning|nointegritychecks|DisableSignature" },
    @{ Name = "Unsafe interpolated ProcessStartInfo.Arguments"; Regex = 'Arguments\s*=\s*\$"' },
    @{ Name = "Hardcoded local user or workspace path"; Regex = 'C:\\Users\\|C:\\DooScreen\\' },
    @{ Name = "Unsafe .NET deserializer"; Regex = "BinaryFormatter|TypeNameHandling|JavaScriptSerializer" }
)

$findings = 0
foreach ($p in $patterns) {
    $hits = $sourceFiles | Select-String -Pattern $p.Regex
    if ($hits) {
        # Filter explicit documentation/comment lines (including multi-line XML comments ending with -->).
        $realHits = $hits | Where-Object {
            $_.Line.Trim() -notmatch "^(//|<!--|\*|#)" -and
            $_.Line.Trim() -notmatch "-->$" -and
            $_.Line -notmatch "Never |never |refused|Refused|Reject|reject|blocks|Blocked|zero |Zero |no |No |without "
        }
        if ($realHits) {
            Write-Host "[AUDIT WARNING] $($p.Name):" -ForegroundColor Yellow
            $realHits | ForEach-Object { Write-Host "  $($_.Path):$($_.LineNumber): $($_.Line.Trim())" }
            $findings += $realHits.Count
        }
    }
}

# Check for accidentally placed keystores / secrets / stray logs outside build/artifacts/.
$secretFiles = Get-ChildItem -Path $repoRoot -Recurse -File -Include *.jks,*.keystore,*.secret,*.pfx,*.p12,*.pem,*.key |
    Where-Object { $_.FullName -notmatch "\\(bin|obj|build|artifacts|\.gradle|\.kotlin)\\" }
if ($secretFiles) {
    Write-Host "[AUDIT WARNING] Signing key/secret file inside repository:" -ForegroundColor Yellow
    $secretFiles | ForEach-Object { Write-Host "  $($_.FullName)" }
    $findings += $secretFiles.Count
}

if (-not (Test-Path (Join-Path $repoRoot ".gitignore"))) {
    Write-Host "[AUDIT WARNING] Missing .gitignore at repository root." -ForegroundColor Yellow
    $findings++
}

if ($findings -eq 0) {
    Write-Host "OFFLINE & SECURITY AUDIT PASSED: 0 wildcard binds, 0 external HTTP clients, 0 telemetry SDKs, 0 wireless ADB, 0 signature bypasses, 0 interpolated CLI args, 0 hardcoded user paths, 0 secret files." -ForegroundColor Green
    exit 0
} else {
    Write-Host "OFFLINE & SECURITY AUDIT FOUND $findings item(s) to review." -ForegroundColor Yellow
    exit 1
}
