<#
.SYNOPSIS
    Read-only Project AETHER release readiness verification script.
.DESCRIPTION
    Performs static read-only gate checks against the repository without modifying any file
    or deleting any local assets:
      1. Zero PackageReference in src/FtcSwitcher/FtcSwitcher.csproj
      2. Zero PackageReference in tests/FtcSwitcher.Tests/FtcSwitcher.Tests.csproj
      3. Zero VirtualAllocEx / WriteProcessMemory under src/FtcSwitcher/
      4. Valid asset-license-inventory.md (65 numbered SHA-256 rows, no local absolute paths)
      5. CloudSyncFilter.cs excludes stage-calibration.json
      6. EditionFeatureMatrix.cs defines STORE_EDITION / PUBLIC_DISTRIBUTION boundaries
.PARAMETER RepoRoot
    Optional repository root path. Defaults to the parent directory of this script.
.PARAMETER ReportPath
    Optional output path (.json for JSON, otherwise Markdown). When omitted, nothing is written to disk.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = '',
    [string]$ReportPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
} catch {
    # Ignore when stdout is not attached to a console handle.
}

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $resolvedRoot = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
} else {
    $resolvedRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$checks = New-Object System.Collections.Generic.List[object]

function Add-CheckResult {
    param(
        [string]$Id,
        [string]$Name,
        [bool]$Passed,
        [string]$Detail
    )
    $status = 'FAIL'
    if ($Passed) { $status = 'PASS' }
    $checks.Add([PSCustomObject]@{
        id     = $Id
        name   = $Name
        passed = $Passed
        status = $status
        detail = $Detail
    })
}

function Read-Utf8Text {
    param([string]$RelativePath)
    $full = Join-Path $resolvedRoot ($RelativePath -replace '/', '\')
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        return $null
    }
    return [System.IO.File]::ReadAllText($full, [System.Text.Encoding]::UTF8)
}

function Get-RelativeUnixPath {
    param([string]$FullPath)
    $rel = $FullPath.Substring($resolvedRoot.Length).TrimStart('\', '/')
    return ($rel -replace '\\', '/')
}

# 1 & 2. Zero external NuGet PackageReference in main & test csproj
function Test-ZeroPackageReference {
    param(
        [string]$Id,
        [string]$Label,
        [string]$RelativeCsproj
    )
    $text = Read-Utf8Text -RelativePath $RelativeCsproj
    if ($null -eq $text) {
        Add-CheckResult -Id $Id -Name $Label -Passed $false -Detail "未找到文件：$RelativeCsproj"
        return
    }
    try {
        [xml]$xml = $text
        $nodes = $xml.SelectNodes("//*[local-name()='PackageReference']")
        $count = 0
        if ($null -ne $nodes) { $count = $nodes.Count }
        if ($count -eq 0) {
            Add-CheckResult -Id $Id -Name $Label -Passed $true -Detail "$RelativeCsproj 包含 0 个 PackageReference"
        } else {
            $names = @()
            foreach ($n in $nodes) {
                $inc = $n.GetAttribute('Include')
                if (-not [string]::IsNullOrWhiteSpace($inc)) { $names += $inc }
            }
            Add-CheckResult -Id $Id -Name $Label -Passed $false -Detail "$RelativeCsproj 包含 $count 个 PackageReference：$($names -join ', ')"
        }
    } catch {
        Add-CheckResult -Id $Id -Name $Label -Passed $false -Detail "解析 XML 失败（$RelativeCsproj）：$($_.Exception.Message)"
    }
}

Test-ZeroPackageReference -Id 'nuget-zero-main' -Label '主工程零 NuGet 依赖' -RelativeCsproj 'src/FtcSwitcher/FtcSwitcher.csproj'
Test-ZeroPackageReference -Id 'nuget-zero-tests' -Label '测试工程零 NuGet 依赖' -RelativeCsproj 'tests/FtcSwitcher.Tests/FtcSwitcher.Tests.csproj'

# 3. Zero VirtualAllocEx / WriteProcessMemory under src/FtcSwitcher/ (excluding bin/ and obj/)
$srcDir = Join-Path $resolvedRoot 'src\FtcSwitcher'
if (-not (Test-Path -LiteralPath $srcDir -PathType Container)) {
    Add-CheckResult -Id 'no-cross-process-injection' -Name '跨进程注入零回归' -Passed $false -Detail '未找到目录：src/FtcSwitcher'
} else {
    $csFiles = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter '*.cs' | Where-Object {
        $rel = Get-RelativeUnixPath -FullPath $_.FullName
        ($rel -notmatch '(^|/)(bin|obj)/')
    })
    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($f in $csFiles) {
        $content = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
        if ($content -match '\b(VirtualAllocEx|WriteProcessMemory)\b') {
            $hits.Add((Get-RelativeUnixPath -FullPath $f.FullName))
        }
    }
    if ($hits.Count -eq 0) {
        Add-CheckResult -Id 'no-cross-process-injection' -Name '跨进程注入零回归' -Passed $true -Detail "已扫描 $($csFiles.Count) 个 C# 源文件，零 VirtualAllocEx / WriteProcessMemory 命中"
    } else {
        Add-CheckResult -Id 'no-cross-process-injection' -Name '跨进程注入零回归' -Passed $false -Detail "检测到禁用 API 命中：$($hits -join ', ')"
    }
}

# 4. Validate asset-license-inventory.md (read-only)
$invRel = 'docs/superpowers/plans/aether/reports/asset-license-inventory.md'
$invText = Read-Utf8Text -RelativePath $invRel
if ([string]::IsNullOrWhiteSpace($invText)) {
    Add-CheckResult -Id 'asset-license-inventory' -Name '资产许可清单完整性' -Passed $false -Detail "未找到或为空：$invRel"
} else {
    $rowMatches = [regex]::Matches($invText, '(?m)^\|\s*\d+\s*\|\s*`([^`]+)`\s*\|\s*\d+\s*\|\s*`([0-9a-fA-F]{64})`\s*\|[^|]+\|[^|]+\|')
    $rowCount = $rowMatches.Count
    $portraitCount = 0
    $vrmCount = 0
    $dawnCount = 0
    foreach ($m in $rowMatches) {
        $p = $m.Groups[1].Value
        if ($p -like 'src/FtcSwitcher/Assets/AnimePortraits/*.jpg') { $portraitCount++ }
        elseif ($p -like 'assets/models/*.vrm') { $vrmCount++ }
        elseif ($p -like 'src/FtcSwitcher/Assets/DawnArt/*.png') { $dawnCount++ }
    }
    $hasAbsPath = $invText -match '(?i)(?:[A-Z]:\\Users\\|/(?:Users|home)/)'
    if ($rowCount -ge 65 -and $portraitCount -eq 56 -and $vrmCount -eq 3 -and $dawnCount -eq 6 -and (-not $hasAbsPath)) {
        Add-CheckResult -Id 'asset-license-inventory' -Name '资产许可清单完整性' -Passed $true -Detail "$invRel 校验通过：共 $rowCount 条 SHA-256 记录（VRM $vrmCount / 原画 $dawnCount / 肖像 $portraitCount），无本机绝对路径"
    } else {
        Add-CheckResult -Id 'asset-license-inventory' -Name '资产许可清单完整性' -Passed $false -Detail "$invRel 校验异常：总计 $rowCount（VRM $vrmCount / 原画 $dawnCount / 肖像 $portraitCount），含绝对路径=$hasAbsPath"
    }
}

# 5. Validate CloudSyncFilter.cs excludes stage-calibration.json
$syncRel = 'src/FtcSwitcher/CloudSyncFilter.cs'
$syncText = Read-Utf8Text -RelativePath $syncRel
if ($null -eq $syncText) {
    Add-CheckResult -Id 'cloud-sync-calibration-exclusion' -Name '云同步排除本机校准文件' -Passed $false -Detail "未找到文件：$syncRel"
} else {
    $hasExclusion = ($syncText -match 'DefaultExcludedFileNames') -and ($syncText -match 'stage-calibration\.json')
    if ($hasExclusion) {
        Add-CheckResult -Id 'cloud-sync-calibration-exclusion' -Name '云同步排除本机校准文件' -Passed $true -Detail "$syncRel 已在 DefaultExcludedFileNames 中排除 stage-calibration.json"
    } else {
        Add-CheckResult -Id 'cloud-sync-calibration-exclusion' -Name '云同步排除本机校准文件' -Passed $false -Detail "$syncRel 缺少 stage-calibration.json 默认排除声明"
    }
}

# 6. Validate EditionFeatureMatrix.cs STORE_EDITION / PUBLIC_DISTRIBUTION boundaries
$matrixRel = 'src/FtcSwitcher/Release/EditionFeatureMatrix.cs'
$matrixText = Read-Utf8Text -RelativePath $matrixRel
if ($null -eq $matrixText) {
    Add-CheckResult -Id 'edition-feature-matrix-boundaries' -Name '商店版编译期裁剪边界' -Passed $false -Detail "未找到文件：$matrixRel"
} else {
    $requiredTokens = @(
        '#if STORE_EDITION',
        'PUBLIC_DISTRIBUTION',
        'AccountSwitching',
        'CredentialVault',
        'MobileRemoteControl',
        'CredentialCloudSync',
        'EmbeddedUnverifiedPortraits',
        'GetStripFilePatternsForStoreEdition'
    )
    $missing = @()
    foreach ($tok in $requiredTokens) {
        if ($matrixText.IndexOf($tok, [System.StringComparison]::Ordinal) -lt 0) {
            $missing += $tok
        }
    }
    if ($missing.Count -eq 0) {
        Add-CheckResult -Id 'edition-feature-matrix-boundaries' -Name '商店版编译期裁剪边界' -Passed $true -Detail "$matrixRel 已声明 STORE_EDITION / PUBLIC_DISTRIBUTION 及 5 个高敏受限模块与剥离清单"
    } else {
        Add-CheckResult -Id 'edition-feature-matrix-boundaries' -Name '商店版编译期裁剪边界' -Passed $false -Detail "$matrixRel 缺少必需符号：$($missing -join ', ')"
    }
}

$passedCount = @($checks | Where-Object { $_.passed }).Count
$failedCount = @($checks | Where-Object { -not $_.passed }).Count
$allPassed = ($failedCount -eq 0)
$timestampUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)

$summaryObj = [PSCustomObject]@{
    schema        = 'aether-release-readiness/v1'
    generatedUtc  = $timestampUtc
    readOnly      = $true
    allPassed     = $allPassed
    counts        = [PSCustomObject]@{
        passed = $passedCount
        failed = $failedCount
        skipped = 0
        notRun = 0
        total  = $checks.Count
    }
    checks        = $checks.ToArray()
}

if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
    $outFull = $ReportPath
    if (-not [System.IO.Path]::IsPathRooted($outFull)) {
        $outFull = Join-Path $resolvedRoot $ReportPath
    }
    $outDir = Split-Path -Parent $outFull
    if (-not [string]::IsNullOrWhiteSpace($outDir) -and (-not (Test-Path -LiteralPath $outDir))) {
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    }

    if ($outFull.EndsWith('.json', [System.StringComparison]::OrdinalIgnoreCase)) {
        $json = $summaryObj | ConvertTo-Json -Depth 6
        [System.IO.File]::WriteAllText($outFull, $json, $utf8NoBom)
    } else {
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.AppendLine('# Project AETHER Release Readiness Report')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine("- Generated (UTC): ``$timestampUtc``")
        [void]$sb.AppendLine("- Mode: Read-only static gate check")
        [void]$sb.AppendLine("- Counts: **$passedCount** passed / **$failedCount** failed / **0** skipped / **0** not run (total **$($checks.Count)**)")
        $overallLabel = 'FAIL'
        if ($allPassed) { $overallLabel = 'PASS' }
        [void]$sb.AppendLine("- Overall: **$overallLabel**")
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('| ID | Check | Status | Detail |')
        [void]$sb.AppendLine('|---|---|---|---|')
        foreach ($c in $checks) {
            $safeDetail = ($c.detail -replace '\|', '\|' -replace '[\r\n]+', ' ')
            [void]$sb.AppendLine("| ``$($c.id)`` | $($c.name) | **$($c.status)** | $safeDetail |")
        }
        [System.IO.File]::WriteAllText($outFull, $sb.ToString(), $utf8NoBom)
    }
}

Write-Host '=== Project AETHER Release Readiness Check (Read-Only) ==='
foreach ($c in $checks) {
    Write-Host ("[{0}] {1} ({2}) - {3}" -f $c.status, $c.id, $c.name, $c.detail)
}
Write-Host ("Summary: {0} passed / {1} failed / 0 skipped / 0 not run (total {2})" -f $passedCount, $failedCount, $checks.Count)

if ($allPassed) {
    exit 0
} else {
    exit 1
}
