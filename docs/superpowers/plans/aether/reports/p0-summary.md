# P0 五天执行总签收报告（`p0-summary`）

> **执行分支**：`feat/p0-foundation`（基线 `main · 155e649`）｜**执行日期**：2026-12-18｜**开发与签收顺序**：阶段一家用 `RTX 5070 Ti` 已实测；阶段二公司 `GT 730` 标记为 `待回公司补测`（家用结果不替代公司签收）

---

## 1　串流退出内存 5 轮复测与诊断（Task 8）

### 1.1　测试口径与环境

- 命令：`FtcSwitcher.Tests.exe --bench-stream-ram`（独立隔离进程，家用机 `RTX 5070 Ti 16GB` 驱动 `616.56`，主屏 `2560×1440 @ 240 Hz`）。
- 流程：每轮启动 `MobileScreenStreamService`（`desktop`、`30 fps`、`maxWidth=960`、`2000 kbps`）持续 `5 秒` 后调用 `Stop()`（注：生产代码 `Stop()` 内部本身会执行一次 `GC.Collect` + `ProcessMemoryTrimmer.TrimIdleMemory(force: true)`），随后在退出后 `t+1s`、`t+10s`、`t+30s` 采样自然回落值，再执行一次显式 `GC.Collect` + `TrimIdleMemory(force: true)` 并记录 `d3d11.dll` / `dxgi.dll` / `mfplat.dll` 驻留状态。
- 启动基线（串流前）：`WS = 24.62 MiB`｜`PrivWS = 5.08 MiB`｜`PrivCommit = 8.69 MiB`｜`Handles = 206`｜`d3d11=False, dxgi=False, mfplat=False`。
- 历史对照基线：旧记录 `10.87 MiB`（旧基线 `11.50 MiB`），目标 `< 10.0 MiB`。

### 1.2　5 轮实测数据（单位：MiB；`H` 为句柄数）

| Round | Frames | Capture / Encoder | t+1s WS / PrivWS / Commit / H | t+10s WS / PrivWS / Commit / H | t+30s WS / PrivWS / Commit / H | Trimmed WS / PrivWS | Resident DLLs |
|---:|---:|---|---|---|---|---|---|
| 1 | 144 | DXGI Desktop Duplication (GPU) / NVIDIA H.264 Encoder MFT | 9.66 / 2.41 / 19.20 / 411 | 11.66 / 2.92 / 18.22 / 408 | 12.45 / 3.86 / 18.34 / 408 | 1.68 / 1.12 | d3d11=True, dxgi=True, mfplat=True |
| 2 | 145 | DXGI Desktop Duplication (GPU) / NVIDIA H.264 Encoder MFT | 2.00 / 1.50 / 85.64 / 418 | 4.57 / 2.43 / 16.77 / 415 | 5.34 / 2.86 / 16.63 / 412 | 5.40 / 1.66 | d3d11=True, dxgi=True, mfplat=True |
| 3 | 145 | DXGI Desktop Duplication (GPU) / NVIDIA H.264 Encoder MFT | 2.23 / 1.55 / 18.64 / 421 | 4.86 / 2.85 / 18.57 / 418 | 6.67 / 3.15 / 18.52 / 416 | 1.46 / 1.30 | d3d11=True, dxgi=True, mfplat=True |
| 4 | 145 | DXGI Desktop Duplication (GPU) / NVIDIA H.264 Encoder MFT | 4.29 / 1.86 / 86.14 / 427 | 7.67 / 2.42 / 19.00 / 427 | 8.34 / 2.62 / 17.77 / 423 | 1.50 / 1.46 | d3d11=True, dxgi=True, mfplat=True |
| 5 | 144 | DXGI Desktop Duplication (GPU) / NVIDIA H.264 Encoder MFT | 2.16 / 1.85 / 86.02 / 431 | 4.52 / 2.53 / 18.75 / 428 | 4.69 / 2.66 / 18.80 / 426 | 1.50 / 1.33 | d3d11=True, dxgi=True, mfplat=True |

- 脚本自动判定：`VERDICT: PASS_UNDER_10MIB (maxTrimWS=5.40 MiB, deltaTrimWS=-0.18 MiB)`。
- **公司机（`GT 730`）结果**：`待回公司补测`。

### 1.3　结论与诊断备注（不盲改串流内核）

1. **工作集已由 `b9f330d` 达标**：5 轮修剪后 `WorkingSet` 最高 `5.40 MiB`（`1.46–5.40 MiB`），末轮较首轮 `-0.18 MiB`，无逐轮内存上升；`PrivWS` 稳定在 `1.12–1.66 MiB`（自然回落 `t+30s` `PrivWS` 为 `2.62–3.86 MiB`），`PrivCommit` 在 `t+30s` 稳定于 `16.63–18.80 MiB`（第 2/4/5 轮 `t+1s` 曾瞬时出现 `~86 MiB` 提交量，系 NVENC / Media Foundation 异步释放，均在 `t+10s` 前回落至 `< 19 MiB`）。
2. **自然回落单点与原生 DLL 驻留**：第 1 轮 `t+30s` 未二次修剪 `WS` 为 `12.45 MiB`（`PrivWS` `3.86 MiB`，二次修剪后 `1.68 MiB`）；且一旦启用串流，`d3d11.dll`、`dxgi.dll`、`mfplat.dll` 会在整个进程生命周期内保持加载，属于历史原生 DLL 驻留特性。
3. **句柄缓慢爬升提示（低优先级跟进）**：`t+30s` 句柄数 5 轮呈单调小幅上升（`408 → 412 → 416 → 423 → 426`，合计 `+18`，均值约 `+4.5/轮`，基线串流前 `206`），未触发内存增长但疑似来自 Media Foundation / `MFStartup`/`DXGI` 内部句柄缓存或线程事件未完全释放。按 P0 原则不在本阶段大改串流内核，建议在 Phase 1 将串流迁入独立 `--stream-host` 子进程隔离时彻底根除原生 DLL 驻留与句柄累积。

---

## 2　内置 `.vrm` 骨骼权重审计（Task 9 Step 2，对照 `MaxGpuBones = 128`）

由只读脚本 `scripts/Generate-P0AssetInventory.ps1` 解析全部 3 个内置 `.vrm` 的 glTF `skins` 及 `JOINTS_0` + `WEIGHTS_0`（三款模型均无 `JOINTS_1`），对照 `Anime3DShaders.cs:42`（`gBones[128]`）与 `GlbVrmModelLoader.cs:642-680`（128 槽优先级调色板：Humanoid → SpringBone 非末端 → 其余蒙皮关节，溢出折叠至最近已分配祖先）：

| 模型文件 | 蒙皮数 | 单蒙皮最大关节数 | 跨蒙皮唯一受权重关节数（`weight > 0`） | 分蒙皮受权重关节数（`skin 0 / 1 / 2`） | `skin` 原始索引 `≥ 128` 且 `weight > 0` 关节数 | 最大受权重原始索引 |
|---|---:|---:|---:|---|---:|---:|
| `assets/models/Sendagaya_Shibu.vrm` | 3 | `129` | **`96`**（`≤ 128`） | `5 / 62 / 31` | `0` | `127` |
| `assets/models/Sendagaya_Shino.vrm` | 3 | `148` | **`114`**（`≤ 128`） | `5 / 62 / 49` | `12`（均在 `skin 1`） | `146` |
| `assets/models/Vita.vrm` | 3 | `155` | **`111`**（`≤ 128`） | `5 / 72 / 36` | `16`（均在 `skin 1`） | `153` |

- **原始索引 `≥ 128` 且 `weight > 0` 的关节明细**：
  - `Sendagaya_Shibu.vrm`：无。
  - `Sendagaya_Shino.vrm`（12 个）：`J_Sec_L_SkirtFront`、`J_Sec_L_SkirtSide`、`J_Bip_L_LowerLeg`、`J_Bip_L_Foot`、`J_Bip_L_ToeBase`、`J_Bip_R_UpperLeg`、`J_Sec_R_SkirtBack`、`J_Sec_R_SkirtFront`、`J_Sec_R_SkirtSide`、`J_Bip_R_LowerLeg`、`J_Bip_R_Foot`、`J_Bip_R_ToeBase`。
  - `Vita.vrm`（16 个）：`J_Bip_L_UpperLeg`、`J_Sec_L_SkirtBack1`、`J_Sec_L_SkirtBack2`、`J_Sec_L_SkirtFront1`、`J_Sec_L_SkirtFront2`、`J_Bip_L_LowerLeg`、`J_Bip_L_Foot`、`J_Bip_L_ToeBase`、`J_Bip_R_UpperLeg`、`J_Sec_R_SkirtBack1`、`J_Sec_R_SkirtBack2`、`J_Sec_R_SkirtFront1`、`J_Sec_R_SkirtFront2`、`J_Bip_R_LowerLeg`、`J_Bip_R_Foot`、`J_Bip_R_ToeBase`。
- **工程结论**：
  1. 三款模型**实际受顶点权重影响的唯一关节数分别为 `96`、`114`、`111`，全部不超过 `128`**。
  2. 现有 A 组 `GlbVrmModelLoader` 在 Priority 1/2 已优先保护了 Humanoid 腿脚与 SpringBone 非末端关节，但在 Priority 3 中会将全部未受权重的蒙皮关节一并填入调色板。若 A 组作为长期主力或常驻兜底，Phase 1 只需**将 Priority 3 改为仅分配 `weight > 0` 的关节**（按权重紧缩，无需立刻改动 Shader `gBones[128]`）即可无损覆盖三款内置模型全部受权重关节；若后续引入 `weight > 0` 超过 128 的复杂自由模型，再扩容 `gBones[256]` 或做网格分批。
  3. C 组（WebView2 + `three-vrm`）使用纹理/骨骼矩阵支持 >128 骨，无此硬上限。

---

## 3　资产许可清单与《一羽破晓》基准审片帧（Task 9 Step 1 & 3）

### 3.1　资产许可与 8 段动作清单

- 完整清单见 [asset-license-inventory.md](asset-license-inventory.md)（只读生成，未删改任何本地资产，共 **65 条** 含 `SHA-256` 与字节数，合计约 `29.45 MiB`）：
  - `src/FtcSwitcher/Assets/AnimePortraits/*.jpg`：`56` 张 → 默认标注 `待核 / 仅本地（不进公开包）`。
  - `assets/models/*.vrm`：`3` 个（`Sendagaya_Shibu.vrm`、`Sendagaya_Shino.vrm`、`Vita.vrm`）→ `CC0（待附官方来源链接）`。
  - `src/FtcSwitcher/Assets/DawnArt/*.png`：`6` 张 → `待核来源`。
  - 附表已固化**首发 8 段基础动作清单**（待机、坐下、起身、走停、转身、举牌、挥手、拔刀，目标格式 `VRMA`，均 `待采`）。

### 3.2　《一羽破晓》基线审片帧（本地 `artifacts/p0-baseline/`，不入 Git）

- 执行命令：`powershell -ExecutionPolicy Bypass -File scripts\Render-PerformanceProofs.ps1 -Output artifacts\p0-baseline` → 退出码 `0`（Release 构建 0 警告 0 错误）。
- 关键输出：`DComp preview, seek, pause, speed, replay, hide OK`；`Hidden 1280x720 to 1920x1080, WARP=False, 120 presents in 0.07s`；`dawn: 12 frames`；`combo: 10 frames`。
- 产物统计：共 `140` 个文件（`137` `.png` + `1` `.gif` + `2` `.wav`）。
- 人工目检抽查：`motions.png`（24 格姿势表）、`dawn_q-hit.png`、`dawn_r-hit.png`、`dawn-007.png`、`dawn-011.png` 均已逐张打开核验，**无黑屏、无异常裁切、收势晨云与命中斩击对比清晰**。

---

## 4　全套 Release 构建与测试最终门禁（Task 9 Step 4）

- 构建命令：`dotnet build FtcSwitcher.sln -c Release -v:q`（`.NET 10.0.405`）→ **0 错误、0 警告**（主工程与测试工程 `PackageReference` 均为 **0**）。
- 全量测试命令：`tests\FtcSwitcher.Tests\bin\Release\net10.0-windows\FtcSwitcher.Tests.exe`（共 92 项注册用例）：
  - **通过（`[PASS]`）**：`90` 项
  - **失败（`[FAIL]`）**：`1` 项
  - **跳过（`[SKIP]`）**：`1` 项（`内置 EmbeddedAuth 种子释放校验`，当前公开构建未包含 `EmbeddedAuth.json`）
  - **未执行（家用机）**：`0` 项
  - *注：测试器末尾打印 `结果：91 通过，1 失败`（因 `TestProgram` 内部将 `[SKIP]` 计入 `_passed`）；此处按 `03 §1` 严格分列。*
- **唯一失败项说明（历史已知项，非本次 P0 回归）**：
  - 用例：`手机远控 v3.4 实测：全双工 WS 双向鉴权、ConPTY 真终端、审批传图、DXGI/MF 硬件串流与退流 <10MB 内存`
  - 原因：`退出实景串流后 PC 端待机工作集必须守住 < 10 MB 红线，实测 10.95 MB`（`MobileRemoteV34Tests.cs:325`）。
  - 对照与处理：与 `03 §1` 记录的历史单点失败（`10.87 MiB` / 旧基线 `11.50 MiB`）一致。该用例在连续跑完 55+ 个前置测试的同一进程内，且仅在 `stream_stop` 后 `750 ms` 立刻采样；而独立隔离进程的 5 轮复测（见上文 §1）在 `t+30s` 修剪后全部为 `1.46–5.40 MiB`（`PrivWS 1.12–1.66 MiB`）。按 `03 §1` 与 `07 Task 8` 约定保留原阈值不盲改，归因为“历史原生 DLL 驻留 + 异步释放窗口短”，转 Phase 1 `--stream-host` 子进程隔离。
- **关键子门禁摘要**：
  - `P0 地基门禁`：`PASS`（含去跨进程注入、降权自启、DXGI 分离、多会话事件归并器、防伴侣自激审批过滤、舞台契约与本地校准隔离、`PhaseUpgradeTests` 阶段 2 状态机回归）。
  - `真 3D 升级 2`（`--verify-true3d-isolation`）：`PASS`（`MainProcNoD3D11=OK | SnapPx=296 | IdleRAM=5.03MB (<10MB)`）。
  - `真 3D 升级 1`：`PASS`（`VRM-CC0:3 | 34K-GPU:0.030ms (33750 FPS)`）。
  - `V4 升级 1/2/3` & `V3.4 修复回归`：全部 `PASS`（`56/56 Skills=OK | SafeVFX=4/4 | MaxSkirtStep=0.77° | MenuGap=0px`）。
- **公司机（`GT 730`）全套测试**：`待回公司补测`。

---

## 5　P0 总签收矩阵与 Review Focus 核验

| 检查项 | 状态（家用 `RTX 5070 Ti`） | 状态（公司 `GT 730`） | 证据 / 备注 |
|---|---|---|---|
| Task 0：分支与硬件/构建基线 | 通过 | 待回公司补测 | `feat/p0-foundation` 基于 `155e649`；0 错 0 警 |
| Task 1–2：WebView2 探针与 B 组核查 | 通过（选项 1） | 待回公司补测 | `p0-day1-render-gate.md`；`isSwiftShader=false`、`199.87 MiB`、残留 `0` 进程；`EffekseerForCpp1.80.8` 无免编译 DLL |
| Task 3：去 `explorer.exe` 内存注入 | 通过 | 待回公司补测 | `DesktopScreenGrabber.cs` 改用只读 COM `IFolderView::GetItemPosition`；`src/FtcSwitcher/` 零 `VirtualAllocEx`/`WriteProcessMemory`（注：`DesktopWin32.cs` 另有既有只读命令行 `ReadProcessMemory`，不属注入与 Task 3 范围） |
| Task 4：默认普通自启 + 子进程降权 | 通过 | 待回公司补测 | `preferElevatedTask = false`；托盘跟随 `AlwaysRunAsAdministrator`；`TryStartDeElevated` 接入 `Gpu3DClientBridge` 且拒绝静默继承高权限 |
| Task 5：DXGI 渲染与抓屏分离 | 通过 | 待回公司补测 | `DxgiAdapterSelector` 覆盖渲染选卡、虚拟唯一屏与抓屏输出匹配；主进程 `--verify-true3d-isolation` 零 `d3d11.dll` |
| Task 6：多会话可信事件归并器 | 通过 | 待回公司补测 | `CompanionEventAggregator`（预留 ACP/OTLP 字段）、`GetPendingExternalApprovals` 过滤 `companion` 自激、移除 `isAwaitingApproval: false` 与静默误报完成 |
| Task 7：`IStageBackend` 与本地校准 | 通过 | 待回公司补测 | `StageContracts.cs`、`LocalStageCalibration.cs`；`stage-calibration.json` 已加入 `CloudSyncFilter.DefaultExcludedFileNames` |
| Task 8：串流退出内存 5 轮复测 | 通过（附句柄提示） | 待回公司补测 | 5 轮修剪后 `WS 1.46–5.40 MiB`；记录句柄 `408→426` 爬升与 DLL 驻留，待 Phase 1 `--stream-host` 隔离 |
| Task 9：资产清单、骨骼审计、基准帧、全量测试 | 通过（含 1 历史已知失败） | 待回公司补测 | 65 条资产 `SHA-256` + 8 段动作；3 款 VRM 实权骨 `96/114/111 ≤ 128`；140 份审片产物；测试 `90/1/1/0` |
| 全局红线：主/测试工程 0 NuGet & 零隐私泄露 | 通过 | — | 仅 `tools/stage-probe/StageProbe.csproj` 引用 `Microsoft.Web.WebView2`；新增文档/脚本已 grep 确认零本地绝对路径与密钥 |

> **下一步与停机说明**：P0 五天（Task 0–9）家用机阶段已全部完成，所有改动保留在独立分支 `feat/p0-foundation`（未合并 `main`、未推送远端、未启动 Phase 1）。等待用户评审确认后，再决定是否推送/合并，以及回公司后在 `GT 730`（驱动 `456.71`）+ `99 Hz` + `OrayIddDriver`/`GameViewer` 上补跑 `StageProbe` 与复测签收。
