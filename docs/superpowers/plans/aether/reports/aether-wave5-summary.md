# Project AETHER & Cloud/Remote Evolution — Wave 5 家用机集成签收报告

> **集成分支**：`feat/aether-wave5`（基于 `feat/aether-wave4 · f14ddb0` 演进；未合并 `main`、未推送远端）｜**日期**：2026-12-18｜**双机签收状态**：家用 `RTX 5070 Ti 16GB` 阶段已全绿通过；公司 `GT 730` 阶段严格标记为 **`待回公司补测`**（遵守 `03 §5`：单机证据不作双机达标声明）

---

## 1　Wave 5 四条跨栈并行支线合入清单（零冲突收口）

| 支线 | 特性分支 | 覆盖总方案条目 | 核心交付物 | 专项门禁结果 |
|---|---|---|---|---|
| **W5-1** | `feat/w5-android-sr2-sr3` | `08 SR-2/SR-3 (R-01/R-02/R-03/R-05/S-05)` | Android 客户端同步 FTV1 4 编解码（`H.264`/`JPEG`/`HEVC`/`AV1` 硬件 `MediaCodec` 动态切换）、VT100 256色/TrueColor + `pty_snapshot` 单调 epoch 1 帧恢复 + `LocalEchoPredictor` 轻量 Mosh 回显（密码行自动禁用）、三作用域 Ed25519 授权与隐私屏不可忽略警示横幅/一键紧急恢复 UI、S-05 离线 `CrdtMemorySyncStore` | Gradle `testDebugUnitTest` **17/17 PASS** + `assembleDebug` PASS（`10.08 MB`） |
| **W5-2** | `feat/w5-rust-iroh-zstd-sidecar` | `08 SR-2 (R-01/S-03/§4)` | 独立纯 Rust 零外部 crate 薄侧车 `tools/iroh-sidecar/`（Release **`316,416` 字节**，Win32 `FILE_FLAG_OVERLAPPED` 命名管道客户端 + 真实 UDP `FTDG` 分片传输与热切换 + 纯 Rust RFC 8878 魔数 `ftc-zstd-lz` 压缩与 XXH64 校验）、C# `IrohSidecarLiveSession` 与 `SidecarCasCompressor`（主工程保持 0 NuGet） | Rust `cargo test` **12/12 PASS** + `--test-iroh-live` PASS（40 KiB 36 片 UDP 跨语言无损重组、热迁移、CAS 压缩率 **`4.40%`**、0 进程残留） |
| **W5-3** | `feat/w5-companion-runtime-orchestrator` | `00 §2/§5.2/§6`、`06 P-06/P-09/T-19/T-20/T-23` | `Companion/AetherCompanionRuntime.cs`：将 P4/P5/P6 全部模块（StageRouter/OTLP/Git/SMTC/ACP 只读/Agent Hooks/单窗观看/语音/三层+双时态记忆/GBNF 默认关闭/四大生态杠杆）编排为单一真相源中枢；纯工具冷启动零开销；会议模式与反作弊单点原子静默全链路；`BuildControlCenterServices()` 无缝直连 `AetherControlCenterForm` | `--test-companion-runtime` **8/8 PASS** |
| **W5-4** | `feat/w5-stage-vrm-pipeline-e2e` | `02 §2–6`、`06 P-03`、`03 §4` | `True3D/StagePerformanceDriver.cs`：打通 3 款真实内置 VRM 只读骨骼审计（`96/114/111` 全部 `overflow=0`、`drift=0.00cm`）+ 60fps 微秒时钟驱动（FSM + 重定向 + 五层混合 + 九轨时间轴）+ R 破晓 312 帧 / Q 三连击确定性摘要 + `Forge` 导出→验包→舞台热载闭环 + 50 轮随机取消压测 | `--test-stage-driver` **7/7 PASS**（50 轮取消瞬态角距 `8.04E-8 rad < 1e-4`、P95 **`0.108 ms < 50 ms`**） |

---

## 2　主控胶水与跨栈联合门禁结果（家用 `RTX 5070 Ti 16GB` 实测）

1. **托盘单一真相源懒加载接线（`src/FtcSwitcher/SwitcherTrayContext.cs`）**：
   - 新增按需懒加载字段 `_aetherRuntime`（冷启动为 `null`，保持 0 GPU、0 线程、`< 10 MiB` 红线）；首次打开 `AetherControlCenterForm` 时与托盘共享同一个 `MeetingModeController` 实例，开关会议模式原子同步至整个 AETHER 运行时，应用退出统一幂等 `Dispose()`。
2. **全栈构建与 Store 裁剪门禁**：
   - **Rust 侧车**：`cargo test` **12/12 PASS**；`cargo build --release` 0 警告 0 错误，生成 `ftc-iroh-sidecar.exe`（`316,416 B`，0 外部 crate，`target/` 已忽略未入库）。
   - **Android 客户端**：`testDebugUnitTest` **17/17 PASS**，`assembleDebug` **BUILD SUCCESSFUL**（`10.08 MB`，0 警告 0 错误，不入库 APK/keystore）。
   - **.NET 10 解决方案**：`FtcSwitcher.sln -c Release --no-incremental` **0 警告、0 错误**；`-p:FtcEdition=Store` 裁剪干编 **0 警告、0 错误**，`FtcSwitcher.dll` 体积由 Full **`16281.5 KB`** 降至 Store **`6874.5 KB`**。
   - **零 NuGet 红线**：`src/FtcSwitcher/FtcSwitcher.csproj` 与 `tests/FtcSwitcher.Tests/FtcSwitcher.Tests.csproj` 保持 **0 外部 NuGet**（`PackageReference = 0`）。
3. **最终实测结果（严格四分列口径）**：
   - **28 组全量 C# 专项门禁**（P0 + Wave 1–5 + 隔离验证）：**28 通过 / 0 失败 / 0 跳过 / 0 未执行**。
     - `--test-iroh-live`：双真进程降权启动（`DeElevated=true, JobAssigned=true`），40 KiB `FTV1` 关键帧经真实 UDP 36 分片跨语言重组 100% 字节一致，实网热切换 UDP 端口后 `MigrationCount=1` 继续无损送达，CAS 侧车压缩率 **`4.40%`**（256 KiB → 11,541 B），退出后 `ftc-iroh-sidecar` 残留 **`0`**。
     - `--test-stage-driver`：3 款内置 VRM 0 溢出、312 帧破晓摘要一致、Forge 导出热载与篡改拦截通过、50 轮取消 P95 **`0.108 ms`**（最大角距 `8.04E-8 rad`）。
     - `--test-stage-ext`：`shared` / `empty-fallback` 均走 DirectComposition 直通，`remainingAfterS3=0`。
     - `--test-remote-wire`：`WS-RTT:0.28ms`、`FirstFrame:334ms`（`NVIDIA AV1 Encoder MFT codec=4`）、`PostStreamIdleRAM:5.14MB < 10MB`。
     - `--verify-true3d-isolation`：`MainProcNoD3D11=OK`、`IdleRAM=5.13MB < 10MB`。
   - **92 项历史与核心全量回归**：**91 通过 / 0 失败 / 1 跳过**（`内置 EmbeddedAuth 种子释放校验`，公开构建不含 `EmbeddedAuth.json`）**/ 0 未执行**（测试器汇总 `92 通过，0 失败`；实测 AV1 退流内存 **`5.71 MB < 10 MB`**，主进程零 `d3d11.dll` 待机 **`5.05 MB < 10 MB`**）。
   - **只读发布门禁脚本 `scripts/Verify-ReleaseReadiness.ps1`**：**6 通过 / 0 失败 / 0 跳过 / 0 未执行**（扫描 **187 个 C# 源文件**，0 跨进程内存注入、0 NuGet、65 条资产 SHA-256 完整、`stage-calibration.json` 排除、商店版裁剪边界完整）。
   - **进程残留检查**：`FtcSwitcher.StageHost = 0`、`ftc-iroh-sidecar = 0`。

---

## 3　双机诚实签收与后续操作

- **公司机补测（不可跳过）**：待回到公司 `GT 730 4 GiB`（驱动 `456.71`）+ `1920×1080 @ 99 Hz` + `OrayIddDriver`/`GameViewer` 环境后复跑 `StageProbe`、28 组专项门禁、Rust 侧车与 92 项全量回归；未补测前不宣称双机达标。
- **合并与发布前待定**：截至 `feat/aether-wave5`（累计合入 P0 + Wave 1–5 共 **27 条特性分支**），已实现总方案 `00`/`02`/`03`/`06`/`07`/`08` 覆盖的全部核心与扩展能力及跨栈联调；分支仍保留在本地，等待明确审阅与合入 `main` / 推送指令。
