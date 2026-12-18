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
