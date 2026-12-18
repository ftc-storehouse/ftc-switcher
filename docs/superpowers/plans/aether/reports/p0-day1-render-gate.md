# P0 Day 1 渲染路线生死线实测报告（`p0-day1-render-gate`）

> **执行分支**：`feat/p0-foundation`（基线 `main · 155e649`）｜**执行日期**：2026-12-18｜**策略**：家用 `RTX 5070 Ti` 优先开发，回公司后补跑 `GT 730` 复测签收（家用结果不替代公司签收）

---

## 1　双机硬件与工具链快照（Task 0）

| 项目 | 家用机（已实采） | 公司机（待回公司补测） |
|---|---|---|
| CPU | `Intel(R) Core(TM) i5-14600K`（14 核 / 20 逻辑线程） | `i5-12400F`（已记录基线） |
| 物理内存 | `31.70 GiB`（34,039,926,784 B） | `15.84 GiB`（已记录基线） |
| 操作系统 | `Microsoft Windows 11 专业版`（`10.0.22621`） | Windows（待复测时记录版本号） |
| 独立显卡 / 驱动 | `NVIDIA GeForce RTX 5070 Ti`（`16303 MiB`，驱动 `616.56` / WDDM `32.0.16.1656`） | `NVIDIA GeForce GT 730`（`4 GiB`，驱动 `456.71`） |
| 核显 / 虚拟适配器 | `Intel(R) UHD Graphics 770`（`32.0.101.7082`）、`GameViewer Virtual Display Adapter`（`15.6.5.199`）、`Todesk Virtual Display Adapter`（`16.44.2.509`） | `OrayIddDriver`、`GameViewer`（待复测） |
| 显示器与 HDR | 主屏 `\\.\DISPLAY1` `2560×1440 @ 240 Hz`（96 DPI / 100%，SDR）；副屏 `\\.\DISPLAY2` `1600×2560 @ 240 Hz`（竖屏 150% DPI） | `1920×1080 @ 99 Hz`（待复测） |
| .NET SDK | `10.0.405`（基线 `FtcSwitcher.sln -c Release`：0 错误、0 警告） | 待回公司确认 |
| Node.js / npm | `v24.22.2` / `11.19.1` | 待回公司确认 |
| WebView2 Runtime | `159.0.4402.55` | `159.0.4402.55`（已记录基线） |
| 原生 C++ / 3D 工具链 | `cl` 未安装、`cmake` 未安装、`blender` 未安装（`python` 3.9/3.10/3.13 可用） | 无 MSVC / `cmake` |

---

## 2　C 组（WebView2 + three-vrm + EffekseerForWebGL）独立探针实测（Task 1）

### 2.1　探针构建与依赖锁定

- 独立探针工程：`tools/stage-probe/StageProbe.csproj`（仅此工程引用 `Microsoft.Web.WebView2` `1.0.4402.50`，主工程 `src/FtcSwitcher/FtcSwitcher.csproj` 与测试工程保持 **0 外部 NuGet**，未改动 `FtcSwitcher.sln`）。
- 前端依赖精确锁定（`tools/stage-probe/web/package.json`）：
  - `three`: `0.187.0`
  - `@pixiv/three-vrm`: `3.6.1`
  - `esbuild`: `0.28.2`
  - `EffekseerForWebGL`: `1.80.8`（官方 Release tag `1808`，MIT 许可，`effekseer.min.js` + `effekseer.wasm` + 示例 `Simple_Ring_Shape1.efk` 仅暂存于 gitignored 的 `tools/stage-probe/web/dist/effekseer/` 验证深度共享）
- 渲染与沙箱设置：
  - `WebGLRenderer({ alpha: true, antialias: false, premultipliedAlpha: true })`（单采样 Z-Buffer，禁 MSAA）。
  - 独立临时用户数据目录 `%TEMP%\ftc-stage-probe-udf`，`DefaultBackgroundColor = Color.Transparent`（`00FFFFFF`），首帧 `ready` 回执前窗体 `Opacity = 0`（无启动白闪）。
  - 只读虚拟主机 `https://probe.local` + 禁止外部导航 + 严格 CSP（实测发现 `three@0.187.0` 的 `GLTFLoader` 通过 `blob:` URL 解码内嵌 VRM PNG 贴图，因此 `connect-src` 需为 `'self' blob: https://probe.local`，仍完全拦截外部网络请求）。

### 2.2　双机实测对比表

| 指标 | 家用机 `RTX 5070 Ti`（实测） | 公司机 `GT 730`（456.71） |
|---|---|---|
| 测试命令 | `StageProbe.exe --vrm assets/models/Sendagaya_Shibu.vrm --bg transparent --seconds 15` | 待回公司补测 |
| `UNMASKED_RENDERER_WEBGL` | `ANGLE (NVIDIA, NVIDIA GeForce RTX 5070 Ti (0x00002C05) Direct3D11 vs_5_0 ps_5_0, D3D11)` | 待回公司补测 |
| `UNMASKED_VENDOR_WEBGL` | `Google Inc. (NVIDIA)` | 待回公司补测 |
| `isSwiftShader` | `false`（硬件 D3D11 ANGLE 加速） | 待回公司补测 |
| `vrmLoaded` / `effekseerLoaded` | `true` / `true` | 待回公司补测 |
| 首帧时间 `firstFrameMs`（冷启 + VRM 30 贴图 + Effekseer WASM） | `3496.57 ms` | 待回公司补测 |
| 15 秒平均帧率 `avgFps` | `238.74 FPS`（紧贴 240 Hz 刷新上限） | 待回公司补测 |
| 整组私有工作集 `totalPrivateWsMb`（`StageProbe` + 专属 `msedgewebview2.exe`） | `199.87 MiB`（共 `8` 进程；低于 `06 P-02` S1 目标 `220–260 MiB` 与 S0 `320 MiB`） | 待回公司补测 |
| 退出后残留 `msedgewebview2.exe` 进程数 | `0`（100% 干净回收） | 待回公司补测 |

### 2.3　视觉审片截图路径（本地 `artifacts/p0-day1/`，不入 Git）

- 桌面实景透明合成：`artifacts/p0-day1/probe-transparent.png` — 人物与半透明青色环在真实深/浅色窗口上完成逐像素预乘 Alpha 合成，无色键毛边与方框雾化。
- 纯白底对照：`artifacts/p0-day1/probe-white.png` — 人物轮廓清晰，半透明青色环带暗色内核在白底保持可读；**同时实证了原始纯白加法 Effekseer 粒子（`Simple_Ring_Shape1.efk`）在纯白底上明显变淡**，直接印证 `06 P-08 #3` 必须在 Phase 1 对加法粒子实施 Luminance-to-Alpha 预乘重映射 + 白底暗衬保护。
- 纯黑底对照：`artifacts/p0-day1/probe-black.png` — 人物、`Three.js` 深度环与 `EffekseerForWebGL` 粒子三者共享单采样 Z-Buffer，前后遮挡关系准确（能量环与 Effekseer 三角光效正确被人物躯干遮挡并穿过身前）；单采样在 100% DPI 斜边存在轻微锯齿，印证 `06 P-08 #3` 需配 FXAA 后处理。
