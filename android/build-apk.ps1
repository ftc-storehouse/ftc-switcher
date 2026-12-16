$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$androidBase = "$env:LOCALAPPDATA\Android"

$env:JAVA_HOME = "$androidBase\jdk-17"
$env:ANDROID_HOME = "$androidBase\Sdk"
$env:ANDROID_SDK_ROOT = "$androidBase\Sdk"
$gradleBat = "$androidBase\gradle-8.11.1\bin\gradle.bat"

if (-not (Test-Path "$env:JAVA_HOME\bin\javac.exe")) { throw "Missing JDK 17 at $env:JAVA_HOME" }
if (-not (Test-Path $gradleBat)) { throw "Missing Gradle at $gradleBat" }

Push-Location $scriptDir
try {
    & $gradleBat testDebugUnitTest assembleRelease --no-daemon --stacktrace
    if ($LASTEXITCODE -ne 0) { throw "Gradle build failed with exit code $LASTEXITCODE" }

    $apkSrc = Join-Path $scriptDir "app\build\outputs\apk\release\app-release.apk"
    if (-not (Test-Path $apkSrc)) { throw "Release APK not found at $apkSrc" }

    $outDir = Join-Path $scriptDir "release"
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $apkDest = Join-Path $outDir "FtcRemote-v2.5.1.apk"
    Copy-Item -Path $apkSrc -Destination $apkDest -Force

    # Verify APK signature with apksigner
    $apksigner = Join-Path $env:ANDROID_HOME "build-tools\35.0.0\apksigner.bat"
    if (Test-Path $apksigner) {
        & $apksigner verify --verbose $apkDest
        if ($LASTEXITCODE -ne 0) { throw "APK signature verification failed!" }
    }

    $sizeMb = [math]::Round((Get-Item $apkDest).Length / 1MB, 2)
    Write-Host "`nSUCCESS: $apkDest ($sizeMb MB)"
} finally {
    Pop-Location
}
