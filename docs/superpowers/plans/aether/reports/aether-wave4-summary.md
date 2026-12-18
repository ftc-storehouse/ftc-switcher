# Project AETHER & Cloud/Remote Evolution — Wave 4 家用机集成签收报告

> **集成分支**：`feat/aether-wave4`（基于 `feat/aether-wave3 · 157dad8` 演进；未合并 `main`、未推送远端）｜**日期**：2026-12-18｜**双机签收状态**：家用 `RTX 5070 Ti 16GB` 阶段已全绿通过；公司 `GT 730` 阶段严格标记为 **`待回公司补测`**（遵守 `03 §5`：单机证据不作双机达标声明）

---

## 1　Wave 4 六条并行支线合入清单（零冲突收口）

| 支线 | 特性分支 | 覆盖总方案条目 | 核心交付物 | 专项门禁结果 |
|---|---|---|---|---|
| **W4-1** | `feat/w4-remote-runtime-wire` | `08 SR-2/SR-3 (R-01/R-03/R-05)` | `MobileConPtyService` 接入 `VtScreenSnapshotEngine`（1 帧断线重连恢复）、`MobileRemoteServer` 接入三作用域 Ed25519 令牌/权限隔离/即时撤销、隐私屏状态查询与紧急恢复、Iroh 传输状态、内嵌 `MobileRemoteApp.html` 协议与紧凑 UI 升级（`11,626` chars `< 12,000`、0 CDN） | `--test-remote-wire` PASS |
| **W4-2** | `feat/w4-sync-crdt-runtime-wire` | `08 SR-2/S-05`、`00 §6` | `CloudSyncEngine` / `CloudSyncModels` 接入 FastCDC+BLAKE3 CAS 分块上传、2s 防抖本地变更监听与主密码轮换零重传、`PersonalMemoryService` 接入 CRDT 离线合并与 `WorkRuleGuard` Unified Diff 二次确认 | `--test-sync-crdt-wire` 7/7 PASS |
| **W4-3** | `feat/w4-forge-workshop-ui` | `02 §4/§6`、`06 P-03` | `Forge/ForgeTimelineControl.cs`（9 轨自绘时间轴 + 命中帧标记 + 播放头拖拽）、`Forge/ForgeWorkshopForm.cs`（6 工作区：模型/骨骼/动作/皮肤/技能/导出，STA 句柄与多轮 GDI 0 泄漏验证） | `--test-forge-ui` PASS |
| **W4-4** | `feat/w4-aether-settings-ui` | `00 §2/§3.3/§6`、`06 P-09/T-07` | `True3D/StageBackendRouter.cs`（统一画质档/软渲染锁/失败熔断/反作弊与会议强制 S3/Portal Hop ≥1s 防抖）、`Companion/AetherControlCenterForm.cs`（四模式/5 项画质操作/只读 Hook/三层记忆/规则 Diff UI，16 轮 0 GDI 泄漏） | `--test-aether-ui` 7/7 PASS |
| **W4-5** | `feat/p6-optional-t19-t20-t23` | `06 T-19/T-20/T-23` | `Extensions/BiTemporalMemoryGraph.cs`（双时态点查询 + BM25/余弦混合检索 + 睡眠巩固 + 不可复活墓碑）、`Extensions/ConstrainedJsonDecoderContract.cs`（GBNF 白名单 + 仅 `127.0.0.1` 默认关闭 + 毫秒级规则回退）、`Extensions/EcosystemLeversController.cs`（WorkerW/Spout2/VTS 8001 只读/WASM Fuel 沙箱，全项默认关闭） | `--test-p6-extensions` 11/11 PASS |
| **W4-6** | `feat/w4-stagehost-webgpu-25d` | `06 T-16/T-21/T-22` | `StageHost` 增加 `--shared-env-dir` 安全白名单共享 WebView2 环境（T-22）、前端新增 `relit25d.js`（2.5D 法线重打光与平铺回退，T-16）与 `rendererCaps.js`（WebGPU/WebGL2 硬件分级探测，T-21） | `--test-stage-ext` PASS |

---

## 2　主控托盘集成与全量门禁结果（家用 `RTX 5070 Ti 16GB` 实测）

1. **托盘懒加载与会议模式联动（`src/FtcSwitcher/SwitcherTrayContext.cs`）**：
   - 新增托盘菜单项 `✨ Project AETHER 控制中心…`、`🎬 创作工坊 (Forge)…` 与勾选式 `🤫 会议/演示模式（隐藏伴侣与停采）`。
   - 所有新窗体严格**按需懒加载**（默认冷启动 0 实例化、0 句柄、0 GPU 加载），并完整接入 `HasOpenSecondaryDialog()`、`SetMeetingMode()` 与 `Dispose(bool)` 释放链。
2. **应急页体积收敛与回归修复（`src/FtcSwitcher/Assets/MobileRemoteApp.html`）**：
   - 在保留全部 Wave 4 远控新协议（`pty_snapshot` ANSI 16/256/TrueColor、`FTV1` AV1/HEVC/H.264/JPEG 探测、`auth_scopes_list`/`vdisplay_status`/`vdisplay_emergency_restore`/`stream_transport_status` 及零 CDN）的前提下，将内嵌应急控制台压缩至 **`11,626` 字符**（严格 `< 12,000` 门禁，`11,949` 字节），彻底消除 `Orca 风格手机控制台` 回归超限问题。
3. **编译与 Store 裁剪门禁**：
   - `FtcSwitcher.sln` Release 全量编译：**0 警告、0 错误**；`src/FtcSwitcher.StageHost/web` 前端 `npm run build` 通过。
   - `-p:FtcEdition=Store` 裁剪干编：**0 警告、0 错误**，`FtcSwitcher.dll` 体积由 Full **`16042.5 KB`** 收敛至 Store **`6636.0 KB`**。
   - `src/FtcSwitcher/FtcSwitcher.csproj` 与 `tests/FtcSwitcher.Tests/FtcSwitcher.Tests.csproj` 均保持 **0 外部 NuGet**（`PackageReference = 0`）。
4. **最终实测结果（严格四分列口径）**：
   - **25 组全量专项门禁**（P0 + Wave 1–4 + 隔离验证）：**25 通过 / 0 失败 / 0 跳过 / 0 未执行**。
     - 实机 `--test-stage-ext`：`STAGE_EXT_SHARED_ENV_LIVE_OK`（`mode=shared` 与 `empty-fallback` 均走 `path=composition`，`preS3Procs=7`，`remainingAfterS3=0`）。
     - 实机 `--test-remote-wire`：`WS-RTT:0.19ms`、`FirstFrame:349ms`（`NVIDIA AV1 Encoder MFT codec=4`）、`PostStreamIdleRAM:5.12MB < 10MB`。
     - 实机 `--verify-true3d-isolation`：`MainProcNoD3D11=OK`、`SnapPx=296`、`IdleRAM=5.06MB < 10MB`。
     - 进程清理：`LINGERING_STAGE_HOST=0`。
   - **92 项历史与核心全量回归**：**91 通过 / 0 失败 / 1 跳过**（`内置 EmbeddedAuth 种子释放校验`，公开构建不含 `EmbeddedAuth.json`）**/ 0 未执行**（测试器汇总 `92 通过，0 失败`；实测退流内存 `6.58 MB < 10 MB`，主进程零 `d3d11.dll` 待机 `5.08 MB < 10 MB`）。
   - **只读发布门禁脚本 `scripts/Verify-ReleaseReadiness.ps1`**：**6 通过 / 0 失败 / 0 跳过 / 0 未执行**（扫描 **183 个 C# 源文件**，0 跨进程内存注入、0 NuGet、65 条资产 SHA-256 完整、`stage-calibration.json` 排除、商店版裁剪边界完整）。

---

## 3　待回公司（`GT 730`）补测与下一阶段可选演进

- **公司机补测清单（不可跳过）**：回公司后在 `GT 730 4 GiB`（驱动 `456.71`）+ `1920×1080 @ 99 Hz` + `OrayIddDriver`/`GameViewer` 环境复跑 `StageProbe`、25 组专项门禁与 92 项全量回归，重点核验 WebView2 是否命中 `SwiftShader`（触发 `StageBackendRouter` 软渲染锁定与降级保底）以及 99 Hz 整数分频观感。
- **可选后续波次（Wave 5，按需启动）**：
  1. **Android 旗舰客户端 SR-2/SR-3 协议同步**（`android/` 工程同步 `pty_snapshot`、`FTV1` AV1/HEVC 编解码识别、三作用域授权与隐私屏一键恢复 UI）。
  2. **Rust `Iroh` + `Zstd` 独立薄侧车原型**（置于 `tools/iroh-sidecar/`，不污染主工程 0 NuGet，与 `IrohSidecarContract` / `ICasChunkCompressor` 联调）。
