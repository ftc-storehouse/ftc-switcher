$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$androidBase = "$env:LOCALAPPDATA\Android"

# 1. Resolve JDK 17+ (LocalAppData -> Android Studio JBR -> IntelliJ JBR -> JAVA_HOME)
$jdkCandidates = @(
    "$androidBase\jdk-17",
    "D:\Android\Android studio\jbr",
    "D:\IntelliJ IDEA 2025.3.3\jbr",
    $env:JAVA_HOME
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
$resolvedJdk = $jdkCandidates | Where-Object { Test-Path (Join-Path $_ "bin\javac.exe") } | Select-Object -First 1
if (-not $resolvedJdk) { throw "Missing JDK 17+ (checked LocalAppData\Android\jdk-17 and Android Studio JBR)" }
$env:JAVA_HOME = $resolvedJdk
# Sanitize PATH (strip stray quotes from legacy JDK entries that break Gradle Test Executor JVM args) & clear legacy CLASSPATH
$cleanPathEntries = ($env:PATH -split ';' | ForEach-Object { $_.Trim().Trim('"') } | Where-Object { $_ -ne '' })
$env:PATH = (Join-Path $resolvedJdk "bin") + ";" + ($cleanPathEntries -join ';')
$env:CLASSPATH = ""

# 2. Resolve Android SDK (LocalAppData -> D:\Android\Android SDK -> ANDROID_HOME)
$sdkCandidates = @(
    "$androidBase\Sdk",
    "D:\Android\Android SDK",
    $env:ANDROID_HOME,
    $env:ANDROID_SDK_ROOT
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
$resolvedSdk = $sdkCandidates | Where-Object { Test-Path (Join-Path $_ "platforms") } | Select-Object -First 1
if (-not $resolvedSdk) { throw "Missing Android SDK (checked LocalAppData\Android\Sdk and D:\Android\Android SDK)" }
$env:ANDROID_HOME = $resolvedSdk
$env:ANDROID_SDK_ROOT = $resolvedSdk

# 3. Resolve or bootstrap Gradle 8.11.1
$gradleBat = "$androidBase\gradle-8.11.1\bin\gradle.bat"
if (-not (Test-Path $gradleBat)) {
    New-Item -ItemType Directory -Force -Path $androidBase | Out-Null
    $zipPath = Join-Path $androidBase "gradle-8.11.1-bin.zip"
    if (-not (Test-Path $zipPath)) {
        Write-Host "Downloading Gradle 8.11.1 (Tencent mirror -> official fallback)..."
        try {
            Invoke-WebRequest -Uri "https://mirrors.cloud.tencent.com/gradle/gradle-8.11.1-bin.zip" -OutFile $zipPath -TimeoutSec 120 -UseBasicParsing
        } catch {
            Invoke-WebRequest -Uri "https://services.gradle.org/distributions/gradle-8.11.1-bin.zip" -OutFile $zipPath -TimeoutSec 180 -UseBasicParsing
        }
    }
    Write-Host "Extracting Gradle 8.11.1..."
    Expand-Archive -Path $zipPath -DestinationPath $androidBase -Force
}
if (-not (Test-Path $gradleBat)) { throw "Missing Gradle at $gradleBat" }

# 4. Ensure persistent Release signing keystore & local.properties (gitignored)
$ksDir = Join-Path $env:LOCALAPPDATA "FtcSwitcher"
New-Item -ItemType Directory -Force -Path $ksDir | Out-Null
$ksPath = Join-Path $ksDir "ftc-remote-release.jks"
$ksPass = "FtcRemoteRelease2026!"
$ksAlias = "ftcremote"
if (-not (Test-Path $ksPath)) {
    $keytool = Join-Path $env:JAVA_HOME "bin\keytool.exe"
    Write-Host "Generating persistent Release signing keystore: $ksPath"
    & $keytool -genkeypair -v -keystore $ksPath -storetype PKCS12 -keyalg RSA -keysize 2048 -validity 10000 `
        -alias $ksAlias -storepass $ksPass -keypass $ksPass `
        -dname "CN=FTC Switcher Remote, OU=Mobile, O=ftc-storehouse, L=CN, ST=CN, C=CN"
    if ($LASTEXITCODE -ne 0) { throw "keytool failed to generate release keystore" }
}

$localPropsPath = Join-Path $scriptDir "local.properties"
$escapedSdk = $resolvedSdk.Replace('\', '\\')
$escapedKs = $ksPath.Replace('\', '\\')
@(
    "sdk.dir=$escapedSdk"
    "release.storeFile=$escapedKs"
    "release.storePassword=$ksPass"
    "release.keyAlias=$ksAlias"
    "release.keyPassword=$ksPass"
) | Set-Content -Path $localPropsPath -Encoding UTF8

Write-Host "Using JAVA_HOME=$env:JAVA_HOME"
Write-Host "Using ANDROID_HOME=$env:ANDROID_HOME"

Push-Location $scriptDir
try {
    & $gradleBat testDebugUnitTest assembleRelease --no-daemon --stacktrace
    if ($LASTEXITCODE -ne 0) { throw "Gradle build failed with exit code $LASTEXITCODE" }

    $apkSrc = Join-Path $scriptDir "app\build\outputs\apk\release\app-release.apk"
    if (-not (Test-Path $apkSrc)) { throw "Release APK not found at $apkSrc" }

    $outDir = Join-Path $scriptDir "release"
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $apkDest = Join-Path $outDir "FtcRemote-v3.4.apk"
    Copy-Item -Path $apkSrc -Destination $apkDest -Force

    # Verify APK signature with latest installed apksigner
    $apksigner = Get-ChildItem (Join-Path $env:ANDROID_HOME "build-tools") -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName "apksigner.bat" } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    if ($apksigner) {
        Write-Host "Verifying signature with $apksigner ..."
        & $apksigner verify --verbose $apkDest
        if ($LASTEXITCODE -ne 0) { throw "APK signature verification failed!" }
    }

    $sizeMb = [math]::Round((Get-Item $apkDest).Length / 1MB, 2)
    Write-Host "`nSUCCESS: $apkDest ($sizeMb MB)"
} finally {
    Pop-Location
}
