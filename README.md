<div align="center">

# ⚡ FTC Switcher v3.5.0

**面向 Windows 的全能 AI 编程工作台伴侣**  
OpenAI Codex &amp; Google Antigravity 多账号无感热切 · 裸眼 3D/4D 功德神环活体伴侣（300Hz+ / <10MB 内存）· 6 扇区毛玻璃轮盘 · 全平台 Context Beam 交接 · 截图即诊 AI 速解 · AI 编程战报卡片 · 样式工坊社区精选广场

[![Version](https://img.shields.io/badge/Version-3.5.0-6366f1?style=flat-square)](https://github.com/ftc-storehouse/ftc-switcher/releases)
[![.NET 10](https://img.shields.io/badge/.NET-10.0--windows-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Zero Dependencies](https://img.shields.io/badge/NuGet%20Deps-0%20Zero--Dependency-10b981?style=flat-square)](#核心架构与性能表现)
[![Idle Memory](https://img.shields.io/badge/Idle%20RAM-%3C%2010%20MB-06b6d4?style=flat-square)](#核心架构与性能表现)
[![License](https://img.shields.io/badge/License-MIT-f59e0b?style=flat-square)](LICENSE)

简体中文 · [English](README.en.md)

<br/>

<img src="docs/preview-main.png" alt="FTC Switcher v3.0 多主题主面板与悬浮球预览" width="860" />

</div>

---

## v3.5.0 · Project AETHER & 云同步/远控架构演进

[下载 Windows x64 便携包](https://github.com/ftc-storehouse/ftc-switcher/releases/download/v3.5.0/FtcSwitcher-v3.5.0-win-x64.zip) · [架构方案与家用机验收记录](docs/superpowers/plans/aether/reports/aether-wave5-summary.md)

完整解压后运行 `FtcSwitcher.exe`（默认继续保留原有原生渲染链，保障既有流畅体验与主进程 `< 10 MB` 待机红线），保留同级的 `models` 文件夹。便携包自带 .NET 10 桌面运行时。单独试看《一羽破晓》可双击 `Preview.cmd`；新引入的 Project AETHER 控制中心、创作工坊 (Forge)、独立 `--stream-host` AV1 串流、Argon2id + CAS/CRDT 云同步、Android SR-2/SR-3 协议与纯 Rust 独立 `ftc-iroh-sidecar` 侧车均已就位（实验性 WebView2 `StageHost` 舞台动作平滑度仍在持续打磨，默认不替代原生桌面渲染）。

## v3.4.0 · 一羽破晓

[下载 Windows x64 便携包](https://github.com/ftc-storehouse/ftc-switcher/releases/download/v3.4.0/FtcSwitcher-v3.4.0-win-x64.zip) · [演出设计与验收记录](docs/superpowers/plans/2026-12-18-dawn-performance.md)

完整解压后运行 `FtcSwitcher.exe`，保留同级的 `models` 文件夹。便携包自带 .NET 桌面运行时。单独试看片段可双击 `Preview.cmd`，按 Q 播放三连击，按 R 播放奥义，空格暂停，Esc 退出。

## 🖼️ 界面预览

| ☁️ 云同步与「关于我的记忆」中心 | 📊 账号总览（4 桶配额视图） |
| :---: | :---: |
| <img src="docs/preview-cloud-sync.png" alt="云同步与关于我的记忆中心" width="430" /> | <img src="docs/preview-accounts.png" alt="账号总览 4 桶配额视图" width="430" /> |

<div align="center">

<img src="docs/preview-avatar-studio.png" alt="734 部件卡通捏脸与裸眼 3D 功德神环样式工坊" width="760" />

*样式工坊：卡通捏脸 / 裸眼 3D 功德神环动漫真人（56 款官方原画 + 全网搜图）/ 社区精选广场 / 软件主题四板块*

<br/>

| 🎯 6 扇区毛玻璃轮盘 &amp; 活体 AI 伴侣气泡 | 🏆 AI 编程战报卡片（一键复制/保存 PNG） |
| :---: | :---: |
| <img src="docs/preview-radial-companion.png" alt="6 扇区毛玻璃轮盘与活体伴侣状态气泡" width="430" /> | <img src="docs/preview-battle-card.png" alt="AI 编程战报卡片与 GitHub 活跃热力图" width="430" /> |

<br/>

<img src="docs/preview-community-plaza.png" alt="样式工坊社区精选一键抄作业广场" width="760" />

*社区精选广场：内置 24 套高颜值整套皮肤（3D 功德神环 + 主题配色 + 圆角），支持一键抄作业与社区同步*

<br/>

<img src="docs/preview-clothesline.png" alt="桌面晾衣架收起与展开预览" width="760" />

*桌面晾衣架：顶部可左右拖动收纳截图（支持灵动岛收起态与拍立得展开态）*

</div>

---

## 🌟 为什么选择 FTC Switcher v3.0？

如果你同时在 Windows 上使用 **OpenAI Codex**、**Google Antigravity（反重力）**、**Claude Code**、**Gemini CLI**、**DeepSeek Harness**、**Cursor** 等多个 AI 编程工具，一定会遇到这些痛点：

- 额度用完手忙脚乱切号、关掉 IDE 丢上下文，甚至被 **Claude 周额度归零** 误判切号；
- 换电脑或重装系统后，几十个 **Skills**、各家 **MCP 配置**、**「关于我的个人记忆」** 以及 **已登录的工作账号** 全得从零配一遍；
- 出门在外想在手机上盯着本机跑着的 Coding Agent、逐行审代码 Diff、发一条批量修改意见，或者远程切号/云同步；
- 开机自启慢半拍、在管理员终端窗口上方悬浮球失效、后台 `agy.exe` 频繁弹出黑色终端闪窗；
- 工具越装越多内存暴涨，桌面悬浮球丑陋模糊、千篇一律。

**FTC Switcher v3.0** 用纯原生 `.NET 10` WinForms + Win32 ABI（**零第三方 NuGet 依赖**、单文件便携 EXE、**后台稳态内存 < 10 MB**）把以上全部痛点一次性彻底解决。

---

## ✨ v3.0 里程碑核心亮点

| 模块 | v3.0 核心能力 |
| :--- | :--- |
| **☁️ 谷歌云全资产同步 & 个人记忆中心** | 独立 Google 云账号（`drive.file` 最小权限）+ **6 路并发 + MD5 秒级去重复用 + 断点续传**；自动同步 **Skills / 外科手术级 MCP / 原生记忆 / 「关于我的记忆」 / 已登录的 Codex & 反重力账号**；可选 **AES-256-GCM 主密码端到端加密**与 **Notion 双向镜像**；新电脑登录主账号即一键还原全部配置与账号。 |
| **🔄 5h + 周额度双维度自动切号（防误切）** | 同时监测 **5 小时窗口** 与 **7 天周额度窗口**，归零自动切换到剩余最高备用账号；针对 Antigravity **精准排除 Claude 周额度**（仅检测 5h 与 Gemini 周额度，彻底杜绝因 Claude 周额度耗尽而误切健康 Gemini 账号），并在同等 5h 下优先按周额度择优。 |
| **🐋 Orca 风格手机远程控制台 (PWA + Android)** | 深度借鉴 **Orca Mobile Companion** 架构重构：全局 **侧滑 Agent 舰队抽屉** 秒切多工作区会话、**对话流（完整 Markdown + 一键复制代码块）/ 原始终端流 / 交互式逐行 Git Diff 审查**三视图，支持点选任意 Diff 代码行添加批注并 **一键批量发给 Agent 修改**、手机端直接 `git commit`、实时热切换 `AutoEdit / Plan / YOLO` 策略与一键触发谷歌云同步。 |
| **🎨 734 部件卡通捏脸 + 56 款 3D 动漫真人** | 样式工坊升级为**「卡通捏脸 / 3D 动漫真人 / 软件主题」三板块**：卡通端升级至 **734 部件**、半身构图与 24 款精修预设；新增**「3D 动漫真人」**板块，内置 **56 位**热门日漫与国漫官方原画，零依赖实时渲染 **水晶球 3D / 手办破框 3D / 全息幻影 3D / 景深浮雕 3D** 四种立体特效并支持鼠标 3D 旋转互动，支持 **Bangumi + AniList 全网搜图**与本地图片导入自动 3D 化。 |
| **🚀 管理员零延迟开机秒启 & 彻底根治闪窗** | 通过 Windows 任务计划程序注册 `ONLOGON` **0 秒延迟 · HighestAvailable 管理员权限 · Priority=1** 任务（电池模式同样生效），启动前 5 秒临时提权 `High` 进程优先级随后自动回落；底层注入 `AGY_CLI_DISABLE_AUTO_UPDATE=true` + `WindowStyle.Hidden` + Win32 `Job Object` 彻底消除 `agy.exe` 后台更新导致的黑框闪窗。 |
| **🪟 真隔离应用多开 & Gemini 接力台** | 反重力 / Codex / 任意 Windows 应用独立隔离多开（NTFS 联接零拷贝共享宿主插件/Skills/MCP）；反重力全号耗尽时自动脱敏提取上下文生成 `HANDOFF.md`，无缝接力给 Gemini CLI / 本地 MCP 桥 / Gemini API 并支持一键交回。 |
| **✂️ 零界面原位 OCR 截图翻译 & 桌面晾衣架** | `Shift + Win + X` 跨屏框选，原生 WinRT OCR 毫秒识别 + 免 Key 多通道翻译原位覆盖贴图，支持滚轮缩放与透明度调节；`·` 键一键全局开关，并内置可爱「桌面晾衣架」集中收纳与还原贴图。 |

---

## 🧩 核心功能详解

### 1. ☁️ 谷歌云同步中心与「关于我的记忆」
- **独立云同步主账号**：与 Antigravity / Codex 工作号完全解耦，切换工作账号绝不断开云同步。使用 Google Drive 最小非敏感权限 `drive.file`，只读写专属目录 `FTC-Switcher-Sync`。
- **全资产无损同步（开箱即用）**：
  - **已登录账号自动同步**：自动同步保险箱中的全部 **Codex (ChatGPT)** 与 **Antigravity (反重力)** 账号凭证、备注与标签；同步前剥离易变实时配额缓存，避免日常轮询配额造成重复上传；启用主密码后凭证自动经 **PBKDF2-SHA256 (200,000 轮) + AES-256-GCM** 端到端加密，新电脑登录主账号即可自动恢复所有工作号。
  - **跨 Agent 外科手术级 MCP 合并**：只提取和合并各家工具的 MCP 配置段落（Codex `config.toml` 的 `[mcp_servers.*]`、Antigravity `mcp_config.json`、Claude Code `mcp.json` / `.claude.json`、DeepSeek Harness `cordis.patch.yml`、Cursor、Trae、OpenCode、WorkBuddy 及任意自定义 Agent），绝不破坏本机网关或无关设置。
  - **Skills 极速同步与大文件免疫**：自动过滤 `node_modules`、`.venv`、`.git`、测试夹具、浏览器二进制与超过压缩上限的超大技能包；**6 路并发传输 + 目录批量预索引 + MD5 秒级复用 + 每 20 项断点保存 + 单文件故障隔离**，断网续传不重传。
  - **统一「关于我的个人记忆」**：条目级三路合并（带墓碑防删除复活），保存后自动非破坏式锚点注入 `GEMINI.md`、`AGENTS.md`、`CLAUDE.md`、`USER.md` 等全部 Agent 规则文件，并支持可选 **Notion 数据库双向镜像**（手机在 Notion 随时改，电脑开机自动拉回注入）。
  - **覆盖前自动快照**：每次被云端覆盖前自动备份本地文件，支持在历史记录页一键无损回滚。

### 2. ⚡ OpenAI Codex & Google Antigravity 多账号无感切换
- **Antigravity（反重力 2.0 & IDE）**：
  - 原子同步 Windows 凭据管理器（`gemini:antigravity`）、`~/.gemini` 多处回退令牌、`app_storage.json` 协议状态与 `state.vscdb`（原生 `winsqlite3.dll` + 零依赖 Protobuf 编解码器）；
  - **无感热切号**：优先原地重启后台 `language_server`，不关主窗口、不丢会话；
  - **精准周额度切号（忽略 Claude 周）**：实时读取 4 桶配额（`Gemini 5h / Gemini 周 / Claude 5h / Claude 周`）与套餐档位（`ULTRA / PRO / PLUS / FREE`），仅在 5h 或 **Gemini 周额度** 归零（或账号受限）时自动切到剩余最高备用号，彻底避免 Claude 周额度归零引发误切换。
- **OpenAI Codex 桌面端**：
  - 多个 ChatGPT 官方订阅号与多个自定义 API 网关之间物理隔离切换（切回官方号自动退出 `cc-switch` 并剥离网关配置防泄露），自动修复跨账号 SQLite 会话锁与加密推理块；
  - 5h 与周额度双检测归零自动故障转移（优先高剩余账号 → 同等 5h 按高周额度择优 → 无可用号自动切回健康网关）。
- **三模式添加账号**：支持 OAuth 浏览器授权、Token / JSON 批量粘贴去重，以及一键从 **Cockpit Tools**（自动 AES-256-GCM 解密）或本机凭据库扫描导入。

### 3. 🐋 Orca 风格手机远程控制台（Web PWA + 原生 Android）
内置零依赖 **HTTP/1.1 Keep-Alive + Chunked SSE** 远程服务，支持 **局域网 + Cloudflare Quick / Named Tunnel** 双通道与 **二维码 / 6 位 PIN** 一次性安全配对：
- **Orca 舰队侧滑抽屉**：在任意页面或会话详情内单手拉出全部并行 Agent 会话，实时显示运行脉冲灯、Git Worktree 分支与后台新完成红点，一键秒切会话；
- **三视图沉浸式工作台**：
  1. **💬 对话流**：零依赖 Markdown 渲染（标题、列表、加粗、行内代码、语法卡片代码块 + 一键复制），折叠式思考过程与工具调用卡片，首字耗时实时秒表；
  2. **⌨️ 终端流**：等宽原始事件流，支持自动滚底锁定与一键复制全部日志；
  3. **📝 Diff 审查（核心亮点）**：自动解析 `git diff` 为**按文件可折叠卡片**（显示 `+N / -M` 变更统计与真实行号），**轻点任意代码行即可添加逐行审查批注**，汇总在底部批注托盘后一键**「批量发给 Agent 修改」**；内置一键 `git add -A && git commit`；
- **多引擎极速托管**：支持 **⚡ 极速直连 API**（0ms 冷启动直连本地/中转网关 + 轻量工作区工具）以及 **Codex CLI / Gemini CLI / Claude Code / DeepSeek Harness**（Turbo 极速精简 + Git Worktree 隔离），支持会话中热切换 `AutoEdit / Plan / YOLO` 策略与模型；
- **切号额度 + 云同步直达**：手机端分栏展示 `5h / Gemini 周 / Claude 周` 进度条，支持远程切号、管理多开实例、触发一键谷歌云同步及飞书 / Bark / ntfy / 钉钉 / 企业微信推送通知；另附原生 Kotlin + Jetpack Compose 安卓客户端源码（`android/`）。

### 4. 🎨 734 部件卡通捏脸 & 56 款 3D 动漫真人悬浮球
- **卡通捏脸（15 大图层 · 734 款全矢量高清部件）**：涵盖脸型 (20)、眼型 (70)、睁闭眼/独眼态 (16)、眉型 (36)、嘴型与咬物 (60)、腮红 (30)、印记疤痕 (60)、前发 (70)、后发 (56)、头饰 (80)、眼镜眼罩 (40)、耳饰 (40)、服饰 (61)、背饰武器萌宠 (70)、外环特效 (25)；
- **3D 动漫真人（56 位官方原画 + 全网搜图 + 本地导入）**：覆盖咒术回战、鬼灭之刃、海贼王、火影忍者、葬送的芙莉莲、间谍过家家、进击的巨人、初音未来、哪吒之魔童降世/闹海、魔道祖师等，支持 4 种零依赖实时 3D 立体风格与桌面悬浮球鼠标 3D 视差倾斜；
- **24 套精选主题预设** + 实时关键词搜索 + 7 大审美标签筛选（热门动漫 / 国风仙侠 / 甜萌治愈 / 暗黑奇幻 / 赛博潮流 / 日常百搭）；
- **单画布虚拟化极速网格** + `FTC1:...` 带 CRC-16 校验样式码一键导入/分享；
- **全软件清晰字体与 100% 不透明默认渲染**：透明层统一采用 `AntiAliasGridFit` 矢量抗锯齿，彻底消除 ClearType 彩边和 1:1 预览裁切，支持 96/120/144+ DPI 跨多屏无缝缩放。

### 5. 🚀 管理员零延迟开机秒启、应用多开、接力台与截图翻译
- **极致启动优先级**：任务计划程序 `ONLOGON` 0 秒延迟 + `HighestAvailable` 管理员权限 + `Priority=1` + 启动期 5 秒 `High` 进程加速；同时解决在管理员窗口上方悬浮球/热键失效问题；
- **应用多开与 Gemini 接力**：支持多窗口并发运行不同账号，全号耗尽时脱敏打包 `HANDOFF.md` 并通过内置本地 HTTP MCP 桥（`127.0.0.1:8787/mcp`）或 Gemini CLI 接力续跑；
- **截图翻译与桌面晾衣架**：`Shift + Win + X` 跨屏截取、`·` 键全局开关、原生 WinRT OCR + 原位译文贴图 + 桌面晾衣架快捷挂存。

---

## ⚙️ 核心架构与性能表现

- **零第三方 NuGet 依赖**：全量功能（SQLite `winsqlite3.dll`、Protobuf、WinRT OCR COM、DPAPI、AES-256-GCM、PBKDF2、HTTP/1.1 + SSE 服务器、ISO 二维码编码、734 部件矢量 + 实时 3D 立体渲染、Google Drive / Notion API 客户端）均由纯原生 C# / .NET 10 实现。
- **超低后台占用**：启用 `System.GC.ConserveMemory=9`、子系统延迟加载与无卡顿空闲工作集裁剪，后台稳态内存 **< 10 MB**，UI 局部重绘 **200–360+ FPS**。
- **安全与隐私**：源码 **零硬编码任何 OAuth 密钥**；本地令牌一律经 Windows DPAPI 绑定当前用户加密；云端账号与 MCP 密钥支持主密码端到端加密；无任何遥测上报。

---

## 💻 命令行用法（CLI）

```powershell
# --- Codex 切换与额度 ---
FtcSwitcher.exe --status
FtcSwitcher.exe --toggle --restart-desktop
FtcSwitcher.exe --switch chatgpt --restart-desktop
FtcSwitcher.exe --switch company-gw --restart-desktop
FtcSwitcher.exe --check-quota-failover --restart-desktop
FtcSwitcher.exe --repair-sessions --restart-desktop
FtcSwitcher.exe --import-auth "C:\path\to\auth.json"

# --- Antigravity（反重力）切换与导入 ---
FtcSwitcher.exe --ag-status
FtcSwitcher.exe --ag-import-token "C:\path\to\accounts.json"
FtcSwitcher.exe --ag-import-local
FtcSwitcher.exe --import-cockpit
FtcSwitcher.exe --ag-switch user@gmail.com --hot-switch
FtcSwitcher.exe --ag-switch-next --hot-switch
FtcSwitcher.exe --ag-check-quota-failover --hot-switch

# --- 谷歌云同步、个人记忆与开机自启 ---
FtcSwitcher.exe --cloud-status
FtcSwitcher.exe --cloud-sync
FtcSwitcher.exe --memory-add --category 偏好 --title 语言 --content 简体中文
FtcSwitcher.exe --memory-list
FtcSwitcher.exe --startup-status

# --- 应用多开 & Gemini 额度接力 ---
FtcSwitcher.exe --multi-list
FtcSwitcher.exe --multi-launch <instance-id>
FtcSwitcher.exe --multi-stop <instance-id>
FtcSwitcher.exe --gemini-relay-pack "C:\path\to\project"
FtcSwitcher.exe --gemini-relay-cli "C:\path\to\project" --approval-mode auto_edit
FtcSwitcher.exe --gemini-mcp-serve "C:\path\to\project" --port 8787
```

---

## 🛠 从源码构建与运行测试

环境要求：Windows 10 / 11 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（零外部 NuGet 依赖，支持离线构建）。

```powershell
# 1. 编译解决方案
dotnet build FtcSwitcher.sln -c Release

# 2. 运行全部 70 项隔离沙箱单元与集成测试（绝不触碰真实凭据库或 ~/.codex）
dotnet run --project tests\FtcSwitcher.Tests -c Release --no-build

# 3. 发布 EXE 和配套模型并安装到 %LOCALAPPDATA%\Programs\FtcSwitcher（自动更新桌面快捷方式）
powershell -ExecutionPolicy Bypass -File scripts\Publish-Local.ps1

# 4. （可选）构建原生 Android 客户端 APK（需 JDK 17 + Android SDK 35 + Gradle）
powershell -ExecutionPolicy Bypass -File android\build-apk.ps1
```

---

## 📂 本地数据目录结构

所有配置与保险箱数据均集中存放于 `%LOCALAPPDATA%\FtcSwitcher\`（首次运行自动无损迁移旧版 `CodexModeSwitcher` 数据）：

- `settings.json`：界面主题、悬浮球/胶囊坐标、捏脸配方与分模式记忆模型
- `cloud-sync/`：Google 云同步凭据（DPAPI 加密）、`about-me.json`/`about-me.md` 个人记忆、同步基线、历史与覆盖前本地回滚快照
- `vault/accounts/*.json` & `vault/codex-meta.json`：已保存的 Codex ChatGPT 多账号凭证与备注标签
- `vault/antigravity/accounts/*.json`：已保存的反重力多账号凭证、标签与配额缓存
- `instances/`：应用多开实例注册表与各实例独立隔离目录
- `oauth-clients.json`：（可选）本地 Google OAuth 客户端配置

> [!NOTE]
> 本项目为非官方开源工具，仅在你明确登录自己的 Google Drive / Notion 账号后才会将你的个人配置、记忆与工作账号加密/私密同步至你自己的云空间，不存在任何第三方中转服务器或数据收集行为。

---

## 📄 License

本项目基于 [MIT License](LICENSE) 开源。
