param(
    [string]$OutFile = 'docs\superpowers\plans\aether\reports\asset-license-inventory.md',
    [string]$BoneAuditJson = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $repoRoot
try {
    function Get-RelativeUnixPath([string]$fullPath) {
        $rel = $fullPath.Substring($repoRoot.Length).TrimStart('\', '/')
        return ($rel -replace '\\', '/')
    }

    function Scan-Group([string]$relPattern, [string]$category, [string]$license, [string]$distributionDecision) {
        $files = Get-ChildItem -Path $relPattern -File -ErrorAction SilentlyContinue | Sort-Object Name
        $rows = @()
        foreach ($f in $files) {
            $hash = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            $rows += [PSCustomObject]@{
                Category = $category
                Path     = Get-RelativeUnixPath $f.FullName
                Name     = $f.Name
                Bytes    = $f.Length
                Sha256   = $hash
                License  = $license
                Decision = $distributionDecision
            }
        }
        return ,$rows
    }

    $portraits = Scan-Group 'src\FtcSwitcher\Assets\AnimePortraits\*.jpg' 'AnimePortraits' '待核' '仅本地（不进公开包）'
    $vrms      = Scan-Group 'assets\models\*.vrm' 'BuiltInVRM' 'CC0（待附官方来源链接）' '允许随包（需补官方来源链接）'
    $dawnArt   = Scan-Group 'src\FtcSwitcher\Assets\DawnArt\*.png' 'DawnArt' '待核来源' '待核后决定（暂不确认公开再分发）'

    $totalCount = $portraits.Count + $vrms.Count + $dawnArt.Count
    $totalBytes = (($portraits + $vrms + $dawnArt) | Measure-Object -Property Bytes -Sum).Sum
    $totalMb = [Math]::Round($totalBytes / 1MB, 2)

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('# P0 资产许可与随包决策清单（`asset-license-inventory`）')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('> **生成方式**：只读脚本 `scripts/Generate-P0AssetInventory.ps1` 自动扫描（未删改任何本地资产）｜**基线分支**：`feat/p0-foundation`｜**生成日期**：2026-12-18')
    [void]$sb.AppendLine('> **隐私与边界**：仅记录仓库相对路径、字节数与 `SHA-256`，不含任何本机绝对用户路径或凭据；缺少再分发依据的资产默认不纳入公开构建，但不删除用户本地收藏。')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('## 1　总览统计')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('| 资产分组 | 扫描路径 | 数量 | 合计大小 (Bytes) | 默认许可状态 | 公开包决策 |')
    [void]$sb.AppendLine('|---|---|---:|---:|---|---|')
    $pBytes = ($portraits | Measure-Object -Property Bytes -Sum).Sum
    $vBytes = ($vrms | Measure-Object -Property Bytes -Sum).Sum
    $dBytes = ($dawnArt | Measure-Object -Property Bytes -Sum).Sum
    [void]$sb.AppendLine("| 动漫肖像 | ``src/FtcSwitcher/Assets/AnimePortraits/*.jpg`` | $($portraits.Count) | $pBytes | 待核 | 仅本地（不进公开包） |")
    [void]$sb.AppendLine("| 内置 VRM 模型 | ``assets/models/*.vrm`` | $($vrms.Count) | $vBytes | CC0（待附官方来源链接） | 允许随包（需补来源链接） |")
    [void]$sb.AppendLine("| 《一羽破晓》原画 | ``src/FtcSwitcher/Assets/DawnArt/*.png`` | $($dawnArt.Count) | $dBytes | 待核来源 | 待核后决定 |")
    [void]$sb.AppendLine("| **合计** | — | **$totalCount** | **$totalBytes**（约 **$totalMb MiB**） | — | — |")
    [void]$sb.AppendLine()

    function Append-Table([string]$title, [array]$items) {
        [void]$sb.AppendLine("## $title")
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('| # | 相对路径 | 字节数 | SHA-256 | 许可标注 | 随包决策 |')
        [void]$sb.AppendLine('|---:|---|---:|---|---|---|')
        $i = 1
        foreach ($it in $items) {
            [void]$sb.AppendLine("| $i | ``$($it.Path)`` | $($it.Bytes) | ``$($it.Sha256)`` | $($it.License) | $($it.Decision) |")
            $i++
        }
        [void]$sb.AppendLine()
    }

    Append-Table '2　内置 VRM 模型（3 项）' $vrms
    Append-Table '3　《一羽破晓》原画资源（6 项）' $dawnArt
    Append-Table '4　动漫肖像资源（56 项）' $portraits

    [void]$sb.AppendLine('## 5　首发 8 段基础动作清单（附表）')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('| # | 动作 ID（建议） | 动作名称 | 目标格式 | 候选来源 | 许可要求 | 当前状态 | 备注 |')
    [void]$sb.AppendLine('|---:|---|---|---|---|---|---|---|')
    $motions = @(
        @('idle_base',     '待机', 'VRMA', 'Quaternius / 自录 / 待补', 'CC0 或自制原创', '待采', '含轻微呼吸与视线'),
        @('sit_down',      '坐下', 'VRMA', 'Quaternius / 自录 / 待补', 'CC0 或自制原创', '待采', '窗口顶沿坐姿过渡'),
        @('stand_up',      '起身', 'VRMA', 'Quaternius / 自录 / 待补', 'CC0 或自制原创', '待采', '含足部接触校验'),
        @('walk_stop',     '走停', 'VRMA', 'Quaternius / 自录 / 待补', 'CC0 或自制原创', '待采', '桌面边缘巡航与停步'),
        @('turn_around',   '转身', 'VRMA', 'Quaternius / 自录 / 待补', 'CC0 或自制原创', '待采', '左右朝向切换'),
        @('hold_sign',     '举牌', 'VRMA', '自录 / HY-Motion 1.0 / 待补', 'CC0 或自制原创', '待采', '审批等待核心反馈'),
        @('wave_hand',     '挥手', 'VRMA', 'Quaternius / 自录 / 待补', 'CC0 或自制原创', '待采', '唤醒与友好互动'),
        @('draw_blade',    '拔刀', 'VRMA', '自录 / HY-Motion 1.0 / 待补', 'CC0 或自制原创', '待采', '衔接《一羽破晓》2.92s 命中与 5.20s 收势')
    )
    $mIdx = 1
    foreach ($m in $motions) {
        [void]$sb.AppendLine("| $mIdx | ``$($m[0])`` | $($m[1]) | $($m[2]) | $($m[3]) | $($m[4]) | $($m[5]) | $($m[6]) |")
        $mIdx++
    }
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('> 注：严禁将 Mixamo / CC BY-NC 动捕资产直接纳入官方随包分发；P1 可在家用 `RTX 5070 Ti` 上以 `HY-Motion 1.0` 离线生成并导出 `.vrma`，或采用 CC0 / 自录动作经 Blender 清洗重定向后入库。')

    # VRM bone weight audit via Python (optional when -BoneAuditJson is specified)
    if (-not [string]::IsNullOrWhiteSpace($BoneAuditJson)) {
        $pyCode = @'
import json, struct, sys, os
import glob

def read_accessor_scalar_or_vec4(gltf, bin_data, acc_idx):
    acc = gltf['accessors'][acc_idx]
    bv = gltf['bufferViews'][acc['bufferView']]
    offset = bv.get('byteOffset', 0) + acc.get('byteOffset', 0)
    stride = bv.get('byteStride', 0)
    comp = acc['componentType']
    count = acc['count']
    atype = acc['type']
    ncomp = {'SCALAR':1, 'VEC2':2, 'VEC3':3, 'VEC4':4}[atype]
    fmt_map = {5120:('b',1), 5121:('B',1), 5122:('h',2), 5123:('H',2), 5125:('I',4), 5126:('f',4)}
    fch, fsz = fmt_map[comp]
    elem_sz = ncomp * fsz
    if stride == 0:
        stride = elem_sz
    out = []
    for i in range(count):
        base = offset + i * stride
        out.append(struct.unpack_from('<' + fch * ncomp, bin_data, base))
    return out

results = []
for path in sorted(glob.glob('assets/models/*.vrm')):
    with open(path, 'rb') as f:
        data = f.read()
    magic, ver, length = struct.unpack_from('<4sII', data, 0)
    jlen, jtype = struct.unpack_from('<II', data, 12)
    gltf = json.loads(data[20:20+jlen].decode('utf-8'))
    boff = 20 + jlen
    blen, btype = struct.unpack_from('<II', data, boff)
    bin_data = data[boff+8:boff+8+blen]
    nodes = gltf.get('nodes', [])
    skins = gltf.get('skins', [])
    meshes = gltf.get('meshes', [])
    skin_used = [set() for _ in skins]
    for node in nodes:
        if 'mesh' in node and 'skin' in node:
            si = node['skin']
            mesh = meshes[node['mesh']]
            for prim in mesh.get('primitives', []):
                attrs = prim.get('attributes', {})
                if 'JOINTS_0' in attrs and 'WEIGHTS_0' in attrs:
                    joints_data = read_accessor_scalar_or_vec4(gltf, bin_data, attrs['JOINTS_0'])
                    weights_data = read_accessor_scalar_or_vec4(gltf, bin_data, attrs['WEIGHTS_0'])
                    for jt, wt in zip(joints_data, weights_data):
                        for k in range(4):
                            if wt[k] > 0.0:
                                skin_used[si].add(int(jt[k]))
    max_skin_joints = max((len(s.get('joints', [])) for s in skins), default=0)
    skin_summaries = []
    for si, s in enumerate(skins):
        jlist = s.get('joints', [])
        used_idx = sorted(skin_used[si])
        over_128 = [nodes[jlist[idx]].get('name', f'node_{jlist[idx]}') for idx in used_idx if idx >= 128 and idx < len(jlist)]
        all_over_128 = [nodes[jlist[idx]].get('name', f'node_{jlist[idx]}') for idx in range(128, len(jlist))]
        skin_summaries.append({
            'skinIndex': si,
            'totalJoints': len(jlist),
            'weightedJointCount': len(used_idx),
            'maxWeightedJointIndex': max(used_idx) if used_idx else -1,
            'weightedJointsAtOrAbove128Count': len(over_128),
            'weightedJointsAtOrAbove128': over_128,
            'totalJointsAtOrAbove128': len(all_over_128)
        })
    results.append({
        'file': os.path.basename(path),
        'skinCount': len(skins),
        'maxSkinJoints': max_skin_joints,
        'skins': skin_summaries
    })

out_path = sys.argv[1]
os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
with open(out_path, 'w', encoding='utf-8') as f:
    json.dump(results, f, ensure_ascii=False, indent=2)
'@
        $tmpPy = Join-Path $env:TEMP ("p0-bone-audit-" + [Guid]::NewGuid().ToString('N').Substring(0, 8) + ".py")
        Set-Content -LiteralPath $tmpPy -Value $pyCode -Encoding UTF8
        try {
            $pyCmd = Get-Command python -ErrorAction SilentlyContinue
            if (-not $pyCmd) { throw 'Python is required for VRM bone weight audit.' }
            & $pyCmd.Source $tmpPy $BoneAuditJson
            if ($LASTEXITCODE -ne 0) { throw "Bone weight audit failed with exit code $LASTEXITCODE" }
        } finally {
            Remove-Item -LiteralPath $tmpPy -ErrorAction SilentlyContinue
        }
    }

    $outFull = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $repoRoot $OutFile }
    $outDir = Split-Path -Parent $outFull
    if (-not (Test-Path -LiteralPath $outDir)) {
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    }
    [System.IO.File]::WriteAllText($outFull, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Wrote $totalCount asset entries ($($portraits.Count) portraits + $($vrms.Count) VRM + $($dawnArt.Count) DawnArt) to $OutFile"
} finally {
    Pop-Location
}
