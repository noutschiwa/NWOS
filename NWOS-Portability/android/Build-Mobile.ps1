param(
    [string]$Gradle = "gradle"
)

$ErrorActionPreference = "Stop"
$androidRoot = $PSScriptRoot
$portabilityRoot = Split-Path -Parent $androidRoot
$repositoryRoot = Split-Path -Parent $portabilityRoot
$apkSource = Join-Path $androidRoot "app\build\outputs\apk\debug\app-debug.apk"
$apkDestination = Join-Path $repositoryRoot "setup.apk"

if (-not $env:ANDROID_HOME -and -not $env:ANDROID_SDK_ROOT) {
    throw "Set ANDROID_HOME or ANDROID_SDK_ROOT to an installed Android SDK."
}

$wrapper = Join-Path $androidRoot "gradlew.bat"
if (Test-Path -LiteralPath $wrapper) {
    & $wrapper -p $androidRoot --no-daemon assembleDebug
} else {
    & $Gradle -p $androidRoot --no-daemon assembleDebug
}
if ($LASTEXITCODE -ne 0) {
    throw "Building the NWOS Android app failed."
}
if (-not (Test-Path -LiteralPath $apkSource)) {
    throw "Gradle completed but did not produce the expected APK: $apkSource"
}

Copy-Item -LiteralPath $apkSource -Destination $apkDestination -Force
Write-Output "Created installable Android debug APK: $apkDestination"
