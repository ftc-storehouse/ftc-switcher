<#
.SYNOPSIS
    Offline KTX2 (BasisU/UASTC; normal maps always UASTC preserving Alpha) + Meshopt asset
    optimization pipeline for VRM models (T-12).

.DESCRIPTION
    Detects local `gltf-transform` (+ `toktx`) and/or `gltfpack`, converts copies of `*.vrm`
    from `-InputDir` into derived `*.ktx2-meshopt.vrm` files under `-OutputDir`, verifies that
    original `assets/models/*.vrm` SHA-256 digests are completely unchanged, checks whether
    VRM/VRMC_vrm extensions are preserved in each derived GLB header, and writes a Markdown
    (and optional JSON) size comparison report.
#>
param(
    [string]$InputDir = 'assets\models',
    [string]$OutputDir = 'artifacts\models-optimized',
    [string]$ReportPath = '',
    [string]$JsonReportPath = '',
    [ValidateSet('auto', 'gltf-transform', 'gltfpack')]
    [string]$Tool = 'auto',
    [ValidateSet('etc1s', 'uastc')]
    [string]$ColorMode = 'etc1s',
    [ValidateRange(0, 4)]
    [int]$UastcLevel = 2,
    [switch]$DryRun,
    [switch]$AllowMissingTools
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

function Resolve-FullNormalizedPath([string]$rawPath) {
    if ([System.IO.Path]::IsPathRooted($rawPath)) {
        return [System.IO.Path]::GetFullPath($rawPath).TrimEnd('\', '/')
    }
    return [System.IO.Path]::GetFullPath((Join-Path $repoRoot $rawPath)).TrimEnd('\', '/')
}

function Test-PathsOverlap([string]$a, [string]$b) {
    $na = $a.ToLowerInvariant()
    $nb = $b.ToLowerInvariant()
    if ($na -eq $nb) { return $true }
    if ($na.StartsWith($nb + '\')) { return $true }
    if ($nb.StartsWith($na + '\')) { return $true }
    return $false
}

function Get-ToolInfo([string]$name, [string]$versionArg = '--version') {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $cmd) {
        return [PSCustomObject]@{ Name = $name; Found = $false; Path = ''; Version = '' }
    }
    $ver = ''
    try {
        $out = & $cmd.Source $versionArg 2>&1 | Select-Object -First 1
        if ($null -ne $out) { $ver = "$out".Trim() }
    } catch {
        $ver = 'unknown'
    }
    return [PSCustomObject]@{ Name = $name; Found = $true; Path = $cmd.Source; Version = $ver }
}

function Get-GlbExtensionsUsed([string]$filePath) {
    if (-not (Test-Path -LiteralPath $filePath)) { return @() }
    $fs = [System.IO.File]::OpenRead($filePath)
    try {
        $br = New-Object System.IO.BinaryReader($fs)
        if ($fs.Length -lt 20) { return @() }
        $magic = $br.ReadUInt32()
        if ($magic -ne 0x46546C67) { return @() } # 'glTF'
        [void]$br.ReadUInt32() # version
        [void]$br.ReadUInt32() # length
        $chunkLen = $br.ReadUInt32()
        $chunkType = $br.ReadUInt32()
        if ($chunkType -ne 0x4E4F534A -or $chunkLen -le 0) { return @() } # 'JSON'
        $bytes = $br.ReadBytes([int]$chunkLen)
        $json = [System.Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
        if ($null -ne $json.extensionsUsed) {
            return @($json.extensionsUsed)
        }
        return @()
    } catch {
        return @()
    } finally {
        $fs.Dispose()
    }
}

function Format-MiB([long]$bytes) {
    return ('{0:F2} MiB' -f ($bytes / 1MB))
}

function Write-Utf8NoBom([string]$path, [string]$content) {
    $dir = Split-Path -Parent $path
    if (-not [string]::IsNullOrWhiteSpace($dir)) {
        [void][System.IO.Directory]::CreateDirectory($dir)
    }
    $enc = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($path, $content, $enc)
}

$fullInputDir = Resolve-FullNormalizedPath $InputDir
$fullOutputDir = Resolve-FullNormalizedPath $OutputDir
$protectedModelsDir = Resolve-FullNormalizedPath 'assets\models'

if (-not (Test-Path -LiteralPath $fullInputDir -PathType Container)) {
    throw "输入目录不存在：$fullInputDir"
}

# Hard safety guard: never allow overwriting assets/models/*.vrm or the input directory.
if ((Test-PathsOverlap $fullOutputDir $fullInputDir) -or (Test-PathsOverlap $fullOutputDir $protectedModelsDir)) {
    throw "安全拦截：输出目录 ($fullOutputDir) 不得与输入目录 ($fullInputDir) 或受保护原件目录 ($protectedModelsDir) 重叠。"
}

if ([string]::IsNullOrWhiteSpace($ReportPath)) {
    $fullReportPath = Join-Path $fullOutputDir 'vrm-optimization-report.md'
} else {
    $fullReportPath = Resolve-FullNormalizedPath $ReportPath
    if ((Test-PathsOverlap $fullReportPath $fullInputDir) -or (Test-PathsOverlap $fullReportPath $protectedModelsDir)) {
        throw "安全拦截：报告路径 ($fullReportPath) 不得写入受保护原件目录。"
    }
}

# Detect optimization tools
$gltfTransform = Get-ToolInfo 'gltf-transform' '--version'
$toktx = Get-ToolInfo 'toktx' '--version'
$gltfpack = Get-ToolInfo 'gltfpack' '-v'
$node = Get-ToolInfo 'node' '--version'

$selectedTool = 'none'
if ($Tool -eq 'gltf-transform') {
    if ($gltfTransform.Found -and $toktx.Found) { $selectedTool = 'gltf-transform' }
} elseif ($Tool -eq 'gltfpack') {
    if ($gltfpack.Found) { $selectedTool = 'gltfpack' }
} else {
    if ($gltfTransform.Found -and $toktx.Found) {
        $selectedTool = 'gltf-transform'
    } elseif ($gltfpack.Found) {
        $selectedTool = 'gltfpack'
    }
}

$vrmFiles = Get-ChildItem -LiteralPath $fullInputDir -Filter '*.vrm' -File | Sort-Object Name
if ($vrmFiles.Count -eq 0) {
    throw "在 $fullInputDir 中未找到任何 .vrm 文件。"
}

# Snapshot original SHA-256 and size before any operation
$originals = @()
foreach ($f in $vrmFiles) {
    $hash = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $exts = Get-GlbExtensionsUsed $f.FullName
    $hasVrmExt = ($exts -contains 'VRM') -or ($exts -contains 'VRMC_vrm')
    $originals += [PSCustomObject]@{
        Name      = $f.Name
        Stem      = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
        FullPath  = $f.FullName
        Bytes     = [long]$f.Length
        Sha256    = $hash
        HasVrmExt = $hasVrmExt
    }
}

[void][System.IO.Directory]::CreateDirectory($fullOutputDir)
$tmpDir = Join-Path $fullOutputDir '_tmp'

$results = @()
$overallStatus = 'OK'

if ($selectedTool -eq 'none') {
    $overallStatus = 'MISSING_TOOLS'
    foreach ($orig in $originals) {
        $derivedName = "$($orig.Stem).ktx2-meshopt.vrm"
        $results += [PSCustomObject]@{
            Model            = $orig.Name
            OriginalBytes    = $orig.Bytes
            OriginalSha256   = $orig.Sha256
            DerivedFile      = $derivedName
            DerivedBytes     = $null
            SavedBytes       = $null
            RatioPercent     = $null
            VrmExtPreserved  = 'N/A'
            OriginalIntact   = $true
            ToolUsed         = 'none'
            Status           = 'SKIPPED_MISSING_TOOLS'
            PlannedCommand   = "gltf-transform uastc (normal) + $ColorMode (color) + meshopt"
        }
    }
} elseif ($DryRun) {
    $overallStatus = 'DRY_RUN'
    foreach ($orig in $originals) {
        $derivedName = "$($orig.Stem).ktx2-meshopt.vrm"
        $derivedPath = Join-Path $fullOutputDir $derivedName
        $cmdDesc = if ($selectedTool -eq 'gltf-transform') {
            "gltf-transform uastc <in.glb> <s1.glb> --slots ""{normalTexture}"" --level $UastcLevel --zstd 18 && " +
            "gltf-transform $ColorMode <s1.glb> <s2.glb> --slots ""{baseColorTexture,emissiveTexture,metallicRoughnessTexture,occlusionTexture}"" && " +
            "gltf-transform meshopt <s2.glb> ""$derivedPath"" --level medium"
        } else {
            $texFlag = if ($ColorMode -eq 'uastc') { '-tu' } else { '-tc' }
            "gltfpack -i <in.glb> -o ""$derivedPath"" -cc -kn -km -ke $texFlag"
        }
        $results += [PSCustomObject]@{
            Model            = $orig.Name
            OriginalBytes    = $orig.Bytes
            OriginalSha256   = $orig.Sha256
            DerivedFile      = $derivedName
            DerivedBytes     = $null
            SavedBytes       = $null
            RatioPercent     = $null
            VrmExtPreserved  = 'N/A'
            OriginalIntact   = $true
            ToolUsed         = $selectedTool
            Status           = 'DRY_RUN'
            PlannedCommand   = $cmdDesc
        }
    }
} else {
    [void][System.IO.Directory]::CreateDirectory($tmpDir)
    try {
        foreach ($orig in $originals) {
            $derivedName = "$($orig.Stem).ktx2-meshopt.vrm"
            $derivedPath = Join-Path $fullOutputDir $derivedName
            $workIn = Join-Path $tmpDir "$($orig.Stem).in.glb"
            $workOut = Join-Path $tmpDir "$($orig.Stem).out.glb"
            Copy-Item -LiteralPath $orig.FullName -Destination $workIn -Force

            $status = 'OK'
            $cmdDesc = ''
            try {
                if ($selectedTool -eq 'gltf-transform') {
                    $s1 = Join-Path $tmpDir "$($orig.Stem).s1.glb"
                    $s2 = Join-Path $tmpDir "$($orig.Stem).s2.glb"
                    if ($ColorMode -eq 'uastc') {
                        # All textures encoded as UASTC (preserves Alpha & normal precision)
                        $cmdDesc = "gltf-transform uastc --slots * --level $UastcLevel --zstd 18 + meshopt --level medium"
                        & $gltfTransform.Path uastc $workIn $s2 --slots '*' --level $UastcLevel --zstd 18
                        if ($LASTEXITCODE -ne 0) { throw "gltf-transform uastc 失败 (exit=$LASTEXITCODE)" }
                    } else {
                        # Normal maps ALWAYS UASTC (preserving Alpha/precision); color slots ETC1S
                        $cmdDesc = "gltf-transform uastc (normal) + etc1s (color) + meshopt"
                        & $gltfTransform.Path uastc $workIn $s1 --slots '{normalTexture}' --level $UastcLevel --zstd 18
                        if ($LASTEXITCODE -ne 0) { throw "gltf-transform uastc(normal) 失败 (exit=$LASTEXITCODE)" }
                        & $gltfTransform.Path etc1s $s1 $s2 --slots '{baseColorTexture,emissiveTexture,metallicRoughnessTexture,occlusionTexture}'
                        if ($LASTEXITCODE -ne 0) { throw "gltf-transform etc1s(color) 失败 (exit=$LASTEXITCODE)" }
                    }
                    & $gltfTransform.Path meshopt $s2 $workOut --level medium
                    if ($LASTEXITCODE -ne 0) { throw "gltf-transform meshopt 失败 (exit=$LASTEXITCODE)" }
                } else {
                    # gltfpack: -cc enables EXT_meshopt_compression; -kn/-km/-ke preserve names/materials/extras;
                    # -tc encodes normal maps as UASTC & color as ETC1S; -tu encodes all textures as UASTC (alpha preserved).
                    $texFlag = if ($ColorMode -eq 'uastc') { '-tu' } else { '-tc' }
                    $cmdDesc = "gltfpack -cc -kn -km -ke $texFlag"
                    & $gltfpack.Path -i $workIn -o $workOut -cc -kn -km -ke $texFlag
                    if ($LASTEXITCODE -ne 0) { throw "gltfpack 失败 (exit=$LASTEXITCODE)" }
                }

                Move-Item -LiteralPath $workOut -Destination $derivedPath -Force
                $derivedBytes = (Get-Item -LiteralPath $derivedPath).Length
                $saved = $orig.Bytes - $derivedBytes
                $ratio = if ($orig.Bytes -gt 0) { [Math]::Round(($derivedBytes / $orig.Bytes) * 100.0, 2) } else { 100.0 }
                $outExts = Get-GlbExtensionsUsed $derivedPath
                $outHasVrm = ($outExts -contains 'VRM') -or ($outExts -contains 'VRMC_vrm')
                $vrmPreserved = if ($orig.HasVrmExt) { if ($outHasVrm) { 'YES' } else { 'WARN_STRIPPED' } } else { 'N/A' }
                if ($vrmPreserved -eq 'WARN_STRIPPED') { $status = 'OK_CHECK_VRM_EXT' }
            } catch {
                $status = "FAILED: $($_.Exception.Message)"
                $derivedBytes = $null
                $saved = $null
                $ratio = $null
                $vrmPreserved = 'N/A'
                $overallStatus = 'PARTIAL_OR_FAILED'
            }

            $postHash = (Get-FileHash -LiteralPath $orig.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            $intact = ($postHash -eq $orig.Sha256)
            if (-not $intact) {
                throw "严重错误：原件 $($orig.Name) 的 SHA-256 发生变化！"
            }

            $results += [PSCustomObject]@{
                Model            = $orig.Name
                OriginalBytes    = $orig.Bytes
                OriginalSha256   = $orig.Sha256
                DerivedFile      = $derivedName
                DerivedBytes     = $derivedBytes
                SavedBytes       = $saved
                RatioPercent     = $ratio
                VrmExtPreserved  = $vrmPreserved
                OriginalIntact   = $intact
                ToolUsed         = $selectedTool
                Status           = $status
                PlannedCommand   = $cmdDesc
            }
        }
    } finally {
        if (Test-Path -LiteralPath $tmpDir) {
            Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# Build Markdown comparison report
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('# VRM 离线资产压缩报告（KTX2 + Meshopt · T-12）')
[void]$sb.AppendLine()
[void]$sb.AppendLine("> **状态**：``$overallStatus`` ｜ **选用工具**：``$selectedTool`` ｜ **色彩纹理模式**：``$ColorMode``（法线图强制 ``UASTC`` 保 Alpha/精度） ｜ **Meshopt**：启用 ｜ **回退**：原始未压缩 ``.vrm``")
[void]$sb.AppendLine("> **原件保护**：仅读取源目录并输出派生件，绝不覆盖 ``assets/models/*.vrm``。")
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 1　工具链检测')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 工具 | 状态 | 版本 | 说明 |')
[void]$sb.AppendLine('|---|---|---|---|')
foreach ($t in @(
    @{ Info = $gltfTransform; Note = '需要配合 toktx 进行 KTX2 压缩' },
    @{ Info = $toktx;         Note = 'KTX-Software BasisU/UASTC 编码器' },
    @{ Info = $gltfpack;      Note = 'meshoptimizer 单文件离线工具' },
    @{ Info = $node;          Note = 'gltf-transform 运行时' }
)) {
    $st = if ($t.Info.Found) { '已安装' } else { '缺失' }
    $ver = if ([string]::IsNullOrWhiteSpace($t.Info.Version)) { '—' } else { $t.Info.Version }
    [void]$sb.AppendLine("| ``$($t.Info.Name)`` | $st | $ver | $($t.Note) |")
}
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 2　体积对比明细')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 模型原件 | 原件大小 | 原件 SHA-256 (前12位) | 派生文件 | 派生大小 | 节省字节 | 占原件比例 | VRM 扩展保留 | 原件未改动 | 状态 |')
[void]$sb.AppendLine('|---|---:|---|---|---:|---:|---:|---|---|---|')

[long]$sumOrig = 0
[long]$sumDerived = 0
$hasAllDerived = $true

foreach ($r in $results) {
    $sumOrig += $r.OriginalBytes
    $origStr = "$($r.OriginalBytes) ($(Format-MiB $r.OriginalBytes))"
    if ($null -ne $r.DerivedBytes) {
        $sumDerived += $r.DerivedBytes
        $derStr = "$($r.DerivedBytes) ($(Format-MiB $r.DerivedBytes))"
        $savStr = "$($r.SavedBytes)"
        $ratStr = "$($r.RatioPercent)%"
    } else {
        $hasAllDerived = $false
        $derStr = '—'
        $savStr = '—'
        $ratStr = '—'
    }
    $shaShort = $r.OriginalSha256.Substring(0, 12)
    $intactStr = if ($r.OriginalIntact) { 'YES' } else { 'NO' }
    [void]$sb.AppendLine("| ``$($r.Model)`` | $origStr | ``$shaShort`` | ``$($r.DerivedFile)`` | $derStr | $savStr | $ratStr | $($r.VrmExtPreserved) | $intactStr | ``$($r.Status)`` |")
}

if ($hasAllDerived -and $sumOrig -gt 0) {
    $totSaved = $sumOrig - $sumDerived
    $totRatio = [Math]::Round(($sumDerived / $sumOrig) * 100.0, 2)
    [void]$sb.AppendLine("| **合计** | **$sumOrig ($(Format-MiB $sumOrig))** | — | — | **$sumDerived ($(Format-MiB $sumDerived))** | **$totSaved** | **$totRatio%** | — | **YES** | — |")
} else {
    [void]$sb.AppendLine("| **合计** | **$sumOrig ($(Format-MiB $sumOrig))** | — | — | — | — | — | — | **YES** | — |")
}

if ($selectedTool -eq 'none') {
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('## 3　安装离线工具指引')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('任选其一安装后重跑本脚本：')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('1. **`gltf-transform` + `KTX-Software`（推荐，便于精细控制法线 UASTC 槽位）**：')
    [void]$sb.AppendLine('   - `npm install -g @gltf-transform/cli`')
    [void]$sb.AppendLine('   - 安装 Khronos `KTX-Software` 并将 `toktx` 加入 `PATH`。')
    [void]$sb.AppendLine('2. **`gltfpack`（单文件，内置 Meshopt + BasisU）**：')
    [void]$sb.AppendLine('   - `npm install -g gltfpack` 或下载 `meshoptimizer` Release 中的 `gltfpack.exe` 加入 `PATH`。')
}

Write-Utf8NoBom $fullReportPath $sb.ToString()

if (-not [string]::IsNullOrWhiteSpace($JsonReportPath)) {
    $fullJsonPath = Resolve-FullNormalizedPath $JsonReportPath
    if ((Test-PathsOverlap $fullJsonPath $fullInputDir) -or (Test-PathsOverlap $fullJsonPath $protectedModelsDir)) {
        throw "安全拦截：JSON 报告路径 ($fullJsonPath) 不得写入受保护原件目录。"
    }
    $payload = [PSCustomObject]@{
        status       = $overallStatus
        selectedTool = $selectedTool
        colorMode    = $ColorMode
        uastcLevel   = $UastcLevel
        tools        = @($gltfTransform, $toktx, $gltfpack, $node) | Select-Object Name, Found, Version
        totalOriginalBytes = $sumOrig
        totalDerivedBytes  = if ($hasAllDerived) { $sumDerived } else { $null }
        items        = $results
    }
    Write-Utf8NoBom $fullJsonPath ($payload | ConvertTo-Json -Depth 6)
}

Write-Output "VRM_OPTIMIZE_STATUS=$overallStatus TOOL=$selectedTool MODELS=$($results.Count) REPORT=$fullReportPath"

if ($selectedTool -eq 'none' -and -not $AllowMissingTools -and -not $DryRun) {
    exit 2
}
if ($overallStatus -eq 'PARTIAL_OR_FAILED') {
    exit 1
}
exit 0
