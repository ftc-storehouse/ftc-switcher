param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$RuntimeIdentifier = "win-x64",
    [switch]$SelfContained,
    [switch]$FrameworkDependent,
    [switch]$NoInstall,
    [switch]$NoDesktopShortcut,
    [switch]$Offline,
    [string]$DotnetPath = "dotnet"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "src\FtcSwitcher\FtcSwitcher.csproj"
$outDir = Join-Path $repoRoot ("artifacts\" + $RuntimeIdentifier)
$installDir = Join-Path $env:LOCALAPPDATA "Programs\FtcSwitcher"

if (Test-Path -LiteralPath $outDir) {
    Remove-Item -LiteralPath $outDir -Recurse -Force
}

$useSelfContained = $SelfContained.IsPresent
if (-not $useSelfContained -and -not $FrameworkDependent.IsPresent) {
    # Check whether the machine's global dotnet installation has .NET 10 Desktop Runtime.
    $hasGlobalNet10Desktop = $false
    $sysDotnet = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
    if (Test-Path -LiteralPath $sysDotnet) {
        try {
            $runtimes = & $sysDotnet --list-runtimes 2>$null
            if ($runtimes -match "Microsoft\.WindowsDesktop\.App\s+10\.") {
                $hasGlobalNet10Desktop = $true
            }
        } catch {}
    }

    if (-not $hasGlobalNet10Desktop) {
        Write-Host "未检测到系统全局 .NET 10 Desktop Runtime，自动启用独立单文件发布 (-SelfContained) 以确保双击可直接运行。"
        $useSelfContained = $true
    }
}

$sc = if ($useSelfContained) { "true" } else { "false" }
$localNuget = Join-Path $env:USERPROFILE ".nuget\packages"
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
if ($DotnetPath -ne "dotnet" -and (Test-Path -LiteralPath $DotnetPath)) {
    $env:DOTNET_ROOT = Split-Path -Parent (Resolve-Path -LiteralPath $DotnetPath).Path
}

$publishArgs = @(
    "publish", $project,
    "-c", "Release",
    "-r", $RuntimeIdentifier,
    "--self-contained", $sc,
    "-o", $outDir,
    "-m:1", "-nr:false",
    "-p:UseSharedCompilation=false",
    "-p:NuGetAudit=false",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=$sc",
    "-p:EnableCompressionInSingleFile=$sc",
    "-p:DebugType=None",
    "-p:DebugSymbols=false"
)
if ($Offline) {
    $publishArgs += @("--source", $localNuget)
}

& $DotnetPath @publishArgs
if ($LASTEXITCODE -ne 0) { throw "发布构建失败。" }

$exe = Join-Path $outDir "FtcSwitcher.exe"
$size = (Get-Item -LiteralPath $exe).Length
Write-Host "已生成：$exe ($size bytes)"

if ($NoInstall) { return }

# Stop any running instance and wait for Windows to release the single-file handle.
Get-Process -Name "FtcSwitcher", "CodexModeSwitcher" -ErrorAction SilentlyContinue | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch {}
}
Wait-Process -Name "FtcSwitcher", "CodexModeSwitcher" -Timeout 5 -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

New-Item -ItemType Directory -Path $installDir -Force | Out-Null
$destExe = Join-Path $installDir "FtcSwitcher.exe"
for ($attempt = 1; $attempt -le 5; $attempt++) {
    try {
        Copy-Item -LiteralPath $exe -Destination $destExe -Force
        break
    } catch {
        if ($attempt -eq 5) { throw }
        Start-Sleep -Milliseconds 400
    }
}
Write-Host "已安装：$destExe"

$srcModels = Join-Path $outDir "models"
if (Test-Path -LiteralPath $srcModels) {
    $destModels = Join-Path $installDir "models"
    New-Item -ItemType Directory -Path $destModels -Force | Out-Null
    Copy-Item -Path (Join-Path $srcModels "*") -Destination $destModels -Recurse -Force
    $modelCount = (Get-ChildItem -LiteralPath $destModels -File -ErrorAction SilentlyContinue).Count
    Write-Host "已同步内置 3D 模型：$destModels ($modelCount 个文件)"
}

if (-not $NoDesktopShortcut) {
    try {
        $desktopDir = [Environment]::GetFolderPath("Desktop")
        if (-not [string]::IsNullOrWhiteSpace($desktopDir) -and (Test-Path -LiteralPath $desktopDir)) {
            $lnkPath = Join-Path $desktopDir "FTC Switcher.lnk"
            $wsh = New-Object -ComObject WScript.Shell
            $scLink = $wsh.CreateShortcut($lnkPath)
            $scLink.TargetPath = $destExe
            $scLink.WorkingDirectory = $installDir
            $scLink.IconLocation = "$destExe,0"
            $scLink.Description = "FTC Switcher · Codex & 反重力多账号一键切换与多开"
            $scLink.Save()
            [System.Runtime.InteropServices.Marshal]::ReleaseComObject($scLink) | Out-Null
            [System.Runtime.InteropServices.Marshal]::ReleaseComObject($wsh) | Out-Null
            Write-Host "已更新桌面快捷方式：$lnkPath"
        }
    } catch {
        Write-Warning "创建桌面快捷方式失败：$($_.Exception.Message)"
    }
}

# Refresh Windows Shell icon cache & legacy Toast notification icon cache so the new bright icon shows immediately
try {
    $brandPng = Join-Path $repoRoot "src\FtcSwitcher\Assets\FtcSwitcher.png"
    $appDataDir = Join-Path $env:LOCALAPPDATA "FtcSwitcher"
    if (Test-Path -LiteralPath $brandPng) {
        New-Item -ItemType Directory -Path $appDataDir -Force | Out-Null
        $iconDst = Join-Path $appDataDir "app-icon-v32.png"
        Copy-Item -LiteralPath $brandPng -Destination $iconDst -Force
        $aumidRoot = "HKCU:\Software\Classes\AppUserModelId"
        New-Item -Path "$aumidRoot\FtcSwitcher.Desktop" -Force | Out-Null
        Set-ItemProperty -Path "$aumidRoot\FtcSwitcher.Desktop" -Name "DisplayName" -Value "FTC Switcher"
        Set-ItemProperty -Path "$aumidRoot\FtcSwitcher.Desktop" -Name "IconUri" -Value $iconDst
        Get-ChildItem $aumidRoot -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like "NotifyIconGeneratedAumid_*" } | ForEach-Object {
            $prop = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            if ($prop.DisplayName -eq "FtcSwitcher" -or $prop.DisplayName -eq "FTC Switcher") {
                Set-ItemProperty -Path $_.PSPath -Name "DisplayName" -Value "FTC Switcher"
                Set-ItemProperty -Path $_.PSPath -Name "IconUri" -Value $iconDst
                if ($prop.IconUri -and (Test-Path -LiteralPath $prop.IconUri) -and $prop.IconUri -like "*NotifyIconGeneratedAumid_*") {
                    try { Copy-Item -LiteralPath $iconDst -Destination $prop.IconUri -Force } catch {}
                }
            }
        }
    }
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class FtcShellNotify { [DllImport("shell32.dll")] public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2); }' -ErrorAction SilentlyContinue
    [FtcShellNotify]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
} catch {}
