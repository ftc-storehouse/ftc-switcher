# Project AETHER & Cloud/Remote Evolution — Wave 1–3 家用机集成签收报告

> **集成分支**：`feat/aether-wave3`（基于 `feat/p0-foundation · c7a7b41` 经 `feat/aether-wave1`、`feat/aether-wave2` 演进；未合并 `main`、未推送远端）｜**日期**：2026-12-18｜**双机签收状态**：家用 `RTX 5070 Ti 16GB` 阶段已全绿通过；公司 `GT 730` 阶段严格标记为 **`待回公司补测`**（遵守 `03 §5`：单机证据不作双机达标声明）

---

## 1　三波并行开发汇总（17 条独立特性分支零冲突合入）

| 波次 | 特性分支 | 覆盖总方案条目 | 核心交付物 | 专项门禁结果 |
|---|---|---|---|---|
| **P0** | `feat/p0-foundation` | `07` Task 0–9 | 去跨进程注入、降权自启、DXGI 渲染/抓屏分离、多会话归并器、`IStageBackend` 与资产清单 | `--test-p0` PASS |
| **Wave 1** | `feat/p1-motion-timeline` | `02 §3–5`、`06 P-03/T-12` | `NineTrackTimeline`、`MotionFsmInertializer`、`SkillPackageValidator`、`scripts/Optimize-VrmAssets.ps1` | `--test-motion-timeline` PASS |
| **Wave 1** | `feat/p1-governor-signals` | `00 §3.2–3.3`、`06 P-09/T-01/T-13` | `StageQualityGovernor`、`AntiCheatVisibilityGuard`、`LocalOtlpEventReceiver`、`GitRepoActivityWatcher`、`SmtcMediaMonitor`（零 NuGet WinRT COM） | `--test-governor-signals` 8/8 PASS |
| **Wave 1** | `feat/sr0-cloud-sync` | `08 SR-0 (S-01/S-02/S-04)` | 纯 C# RFC 9106 `Argon2idKdf`、2SKD+DEK 信封加密、明文凭据拦截、`WebDavSyncProvider`、`S3CompatibleSyncProvider`（SigV4）、`If-Match` 412 冲突快照 | `--test-sync-sr0` 6/6 PASS |
| **Wave 1** | `feat/sr1-stream-host` | `08 SR-1 (R-02/R-04)` | 独立 `--stream-host` 子进程 + 降权 `StreamHostClientBridge`、静止 0 FPS、AV1/HEVC/H.264/JPEG 硬件 MFT 探测与零 NuGet `WgcWindowCapturer` | `--test-stream-sr1` PASS |
| **Wave 1** | `feat/p1-stage-host` | `00 §4.2–4.3`、`06 P-08/T-02/T-08` | 独立 `src/FtcSwitcher.StageHost/`（WebView2 `1.0.4402.50` + `three@0.187.0` + `three-vrm@3.6.1`）、`CoreWebView2CompositionController`、NPR+SDF+12fps、双 PBO 异步掩码、S3 整树回收 | `--test-stage-host` PASS |
| **Wave 2** | `feat/p2-stage-dawn-vfx` | `02 §1/§5`、`06 T-14` | `dawnPerformance.js`（5.20s 8 段分镜 / 2.92s 命中 / Q 三连击 / 5 档策略 / 减闪）、`smearShader.js` 涂抹帧、`hrtfAudio.js` Web Audio HRTF | `--test-stage-dawn` PASS |
| **Wave 2** | `feat/p1-vrm-retarget-audit` | `02 §2–3`、`p0-summary §2` | `GlbVrmModelLoader` Priority 3 实权骨紧缩（3 款内置 VRM `96/114/111` 全部 `overflow=0`）、`CharacterCapabilityInspector`、`MotionRetargetingService`（`≤2 cm` 漂移）、`FiveLayerPoseBlender` | `--test-retarget-audit` PASS |
| **Wave 2** | `feat/p2-rive-desktop-spatial` | `00 §5.1–5.2`、`06 P-04/P-09/T-07` | `Companion2DRuntimeContracts`（Rive/PNGTuber/Live2D 合规插件槽）、`DesktopSpatialPlanner`（Portal Hop ≥1s 防抖）、`CompanionProactiveBehaviorEngine`（含无键值 Bongo 节律） | `--test-spatial-2d` 9/9 PASS |
| **Wave 2** | `feat/p3-forge-three-track` | `02 §4/§6`、`06 P-03/T-15` | `Forge/ForgeProjectStore`（三轨编辑+Undo/Redo）、`Forge/ForgeSkillExporter`（脱敏反查）、`Forge/ComfyUiDagClient`（默认关闭无头 DAG） | `--test-forge-core` PASS |
| **Wave 2** | `feat/sr2-cas-sync-engine` | `08 SR-2 (S-03/S-04)` | 纯 C# 官方向量 `Sync/Blake3Hash`、`Sync/FastCdcChunker`（20 MiB 改 1B 增量 `0.316%–0.391% < 1%`）、`Sync/CasChunkStore`（去重/断点续传/加密/GC）、`Sync/LocalSyncChangeWatcher` | `--test-cas-sr2` 6/6 PASS |
| **Wave 2** | `feat/sr2-p2p-vt-remote` | `08 SR-2/3 (R-01/R-05/§6#4)` | `Remote/VtScreenSnapshotEngine`（TrueColor 1 帧恢复）、`Remote/MoshPredictionProtocol`、`Remote/RemoteAuthScopeRegistry`（三作用域 Ed25519 + 防复活撤销）、`Remote/IrohSidecarContract` | `--test-remote-sr2` PASS |
| **Wave 3** | `feat/p4-agent-acp-adapters` | `00 §5.2`、`06 P-06/T-01` | `Agents/AcpProtocolAdapter`（严格只读、不代批准）、`Agents/AgentHookNormalizers`（Codex/Claude/Antigravity）、`Agents/AgentSessionLocator` | `--test-agent-acp` 9/9 PASS |
| **Wave 3** | `feat/p4-watch-and-ai-draft` | `00 §2/§5.2`、`02 §4`、`06 P-09/T-08` | `Companion/CompanionModePolicy`（四模式 + 会议不连播积压）、`Companion/CompanionWindowWatchGuard`（WGC 单窗白名单/硬屏蔽敏感窗/零像素残留环境光）、`Companion/AiSkillDraftCompiler` | `--test-watch-draft` PASS |
| **Wave 3** | `feat/p5-voice-pipeline` | `00 §6`、`06 T-05/T-06/P-09` | `Voice/VoiceSessionController`（默认关闭、PTT 首选、四象限打断 P95 `≤300ms`、禁语音授权高危）、`Voice/VoiceProviderContracts`（双机分层、缺模型退文字）、`Voice/Audio2FaceVisemeMapper` | `--test-voice-p5` PASS |
| **Wave 3** | `feat/p5-memory-crdt-gov` | `00 §6`、`08 S-05` | `Memory/MemoryTierGovernanceStore`（三层隔离+墓碑优先+离线报告）、`Memory/WorkRuleGuard`（防注入+Unified Diff 二次确认+禁自动写回）、`Memory/CrdtMemoryDocument`（LWW-Map CRDT + Loro 互换 + Notion 单向只读镜像） | `--test-memory-crdt` 10/10 PASS |
| **Wave 3** | `feat/sr3-virtual-display` | `08 SR-3 (R-03/§6#2)` | `Remote/VirtualDisplayPlanner`（1:1 手机竖屏与窗口归还账本）、`Remote/PrivacyDisplaySessionController`（拒绝 31 种隐蔽隐私屏组合、不可关闭横幅与一键紧急恢复） | `--test-virtual-display` PASS |
| **Wave 3** | `feat/release-store-trim-bench` | `06 P-04#4/P-05`、`03 §3–5` | `Release/EditionFeatureMatrix`、`Release/AssetDistributionGate`、`Release/AetherAcceptanceBenchmark`（5+50 轮耐久基准）、`scripts/Verify-ReleaseReadiness.ps1` | `--test-release-gate` + 脚本 6/6 PASS |

---

## 2　关键集成胶水与构建门禁（家用 `RTX 5070 Ti 16GB` 实测）

1. **解决方案与单仓编译期裁剪**：
   - `FtcSwitcher.sln` 已纳入 `FtcSwitcher.StageHost`，全量 Release 无增量编译 **0 警告、0 错误**。
   - `src/FtcSwitcher/FtcSwitcher.csproj` 与 `tests/FtcSwitcher.Tests/FtcSwitcher.Tests.csproj` 均保持 **0 外部 NuGet**（`PackageReference = 0`）。
   - 支持 `-p:FtcEdition=Store` 与 `-p:PublicDistribution=true` 编译期裁剪：实测 Store 裁剪编译 **0 警告、0 错误**，`FtcSwitcher.dll` 自动剥离未核验肖像/原画与远控前端后体积由 `15559.5 KB` 降至 **`6158.0 KB`**，且本地磁盘资产原件零删改。
2. **主控低侵入接线**：
   - `MobileRemoteServer.cs` 切换至 `StreamHostClientBridge` 独立降权 `--stream-host` 子进程，彻底消除历史主进程退流工作集超标（`10.95 MB → 5.66–5.79 MB < 10 MB`），实机命中 `NVIDIA AV1 Encoder MFT (codec=4)` 与 `WGC GPU` 单窗。
   - `SwitcherTrayContext.cs` 接入 `StageQualityGovernor`、`AntiCheatVisibilityGuard`、`MeetingModeController` 与默认关闭的 `LocalOtlpEventReceiver`。
   - 修复既有测试 `QuotaGovernanceTests.cs` 中硬编码 `2026-12-18 12:00Z + 2h` 在真实时钟超过 `14:00Z` 后误报重置的问题，改为相对 `DateTime.UtcNow` 的动态未来时间。
3. **最终实测结果（严格四分列口径）**：
   - **19 组专项门禁**：**19 通过 / 0 失败 / 0 跳过 / 0 未执行**（含实机 `StageHost` DirectComposition 直通 `299.42 MiB < 320 MiB`、S3 后 `0` 残留、`--verify-true3d-isolation` 主进程 `5.06 MiB` 零 `d3d11.dll`）。
   - **92 项历史与核心全量回归**：**91 通过 / 0 失败 / 1 跳过**（`内置 EmbeddedAuth 种子释放校验`，公开构建不含 `EmbeddedAuth.json`）**/ 0 未执行**（测试器汇总 `92 通过，0 失败`）。
   - **只读发布门禁脚本 `scripts/Verify-ReleaseReadiness.ps1`**：**6 通过 / 0 失败 / 0 跳过 / 0 未执行**（扫描 176 个 C# 源文件零跨进程内存注入）。

---

## 3　待回公司（`GT 730`）补测项与后续建议

- **公司机补测清单（不可跳过）**：在公司 `GT 730 4 GiB`（驱动 `456.71`）+ `1920×1080 @ 99 Hz` + `OrayIddDriver`/`GameViewer` 环境下复跑 `StageProbe`、`--test-stage-host`、`--test-stage-dawn`、`--test-stream-sr1`、`--verify-true3d-isolation` 与 92 项全量测试，核验 WebView2 是否命中 `SwiftShader` 黑名单及 99 Hz 整数分频表现；若命中软渲染，按 `06 P-01` 自动退回 A 组/静态档并评估 `B2`（Godot 4 侧车）。
- **外部侧车/资产随包前置**：`Iroh` / `Zstd` / `MiniCPM-o` / `Audio2Face` / `ComfyUI` 侧车二进制与 3 款 CC0 VRM 官方来源链接、8 段真实 `.vrma` 动捕资产、56 张肖像授权剥离策略均已在代码层留好契约与门禁，后续按需装配即可启用，不阻塞当前主线。
