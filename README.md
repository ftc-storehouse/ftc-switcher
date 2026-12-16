# FTC Switcher

<p align="center">
  <b>专为 Windows 打造的 OpenAI Codex &amp; Google Antigravity（反重力）多账号一键切换、额度故障转移与隔离多开桌面伴侣</b><br/>
  简体中文 · <a href="README.en.md">English</a>
</p>

<p align="center">
  <img src="docs/preview.png" alt="FTC Switcher 主面板预览" width="760" />
</p>

<p align="center">
  <img src="docs/preview-add-account.png" alt="添加反重力账号弹窗预览" width="520" />
</p>

---

**FTC Switcher**（由 `codex-mode-switcher` 全面升级）是一个基于 `.NET 10` 原生 WinForms 编写的**零第三方 NuGet 依赖**桌面伴侣工具，同时支持：

- **OpenAI Codex 桌面端**：在 **多个 ChatGPT 官方订阅账号** 与 **多个自定义 API 网关** 之间无损一键切换（自动隔离网关额度、解除跨账号会话锁、无损清洗加密推理块、5h 额度归零自动故障转移）。
- **Google Antigravity（反重力 2.0 &amp; Antigravity IDE）**：与 Codex 完全一致的 **144Hz 窗口标题栏悬浮胶囊**、多账号凭证保险箱、**无感热切号**（不关主窗口，原地重启后台 `language_server` 挂载新凭据）、实时 5h / 周额度探测与 **0% 自动切换到最高剩余额度账号**。
- **三模式「添加账号」弹窗**：支持 **Google OAuth 2.0 浏览器授权**、**Token / JSON 批量粘贴导入**（支持 `[{"email":"xxx","refresh_token":"1//..."}]`、嵌套导出 JSON 或纯 `1//...` 批量提取去重）以及 **本机一键扫描 / `.vscdb` / `.json` 文件导入**。
- **应用多开（真多账号隔离 + 原版插件/Skills/MCP 完整同步）**：一键为不同反重力账号、不同 Codex 账号/网关或任意 Windows 应用创建独立隔离窗口（Antigravity 2.0 通过独立 `USERPROFILE`/`APPDATA`/`--user-data-dir` 与文件令牌隔离彻底实现多窗口多账号并发且不影响原窗口），并通过 **NTFS 目录联接**零拷贝共享原版 `plugins`、`skills`、`.agents`、`projects` 与 MCP/规则配置，删除实例前先安全卸载联接点绝不误删原版文件。
- **全新「账号管理」中心 &amp; 200+ FPS 高性能重构**：统一圆形配额状态环总览卡片、Cockpit 风格三模式「添加账号」弹窗（支持待授权卡片、实时 `login_hint`、内置图形化 OAuth 客户端配置）、三层长效令牌保活机制，并完成核心架构精简 55% 与脏矩形局部重绘提速。
- **反重力 → Gemini 额度接力（反重力耗尽无缝续跑）**：当反重力账号额度归零且无备用账号可切时，自动提取反重力最近会话记录（`transcript.jsonl`）与项目 Git 变更并脱敏写入 `HANDOFF.md`，支持通过 **Gemini CLI**（独立免费/个人 OAuth 额度继续改代码跑命令）、**Gemini 网页版 + 内置零依赖本地 HTTP MCP 桥 (`127.0.0.1:8787/mcp`)**（可配合 `cloudflared` 隧道让 Gemini 网页端直接读写本地目录）或 **Gemini API** 接力继续执行，并支持一键**交回反重力**。
- **手机远程控制（Web PWA + 原生 Android App `FTC Remote`）**：内置零依赖 HTTP/1.1 Keep-Alive + Chunked SSE 远程控制后端（局域网 + Cloudflare Quick/Named Tunnel 双通道，扫码 6 位 PIN 配对），支持手机远程切号、查看 5h/周额度、管理多开与接力，以及托管执行 **极速直连 API / Codex CLI / Gemini CLI / Claude Code / DeepSeek Harness**（支持 Git Worktree 隔离、实时流式日志、Diff 查看与飞书/Bark/ntfy/钉钉卡片推送）；同步提供原生 Kotlin + Jetpack Compose 安卓客户端源码（`android/`）。
- **零界面沉浸式「截图翻译 + 桌面自由贴图」（v2.6）**：
  - 默认静默开启，不新增任何多余按钮或设置项，后台稳态内存依然保持 **&lt; 10 MB**。
  - **`Shift + Win + X` 全局多屏截图**：冻结全虚拟桌面框选区域，双击 / `Enter` 一键「**翻译并贴图**」或「**仅贴图到桌面**」，支持同时定多张置顶贴图并跨屏自由拖拽摆放、滚轮缩放（`35%–300%`）与 `Ctrl`+滚轮调透明度（`25%–100%`）。
  - **零依赖原生 WinRT OCR + 原位沉浸式译文覆盖**：直连 Windows 原生 OCR COM 接口（毫秒级行/词定位、小字自动 2× 超分、中文空格清洗）+ 多通道免 Key 翻译（Google / 有道直连 / Clients5 / MyMemory 自动回退），自动采样截图深/浅底色进行原位覆盖，悬停浮条/右键菜单支持一键切换原图↔译图、展开双语对照文本、中⇄英重译与复制。
  - **`·` 键一键全局开关**：按键盘左上角 `·`（`VK_OEM_3`）即时开启或关闭该功能（自动隐藏/恢复已有贴图，不影响 `Shift+~` 与 `Ctrl+`` `）。
- **游戏级「捏脸与外观样式工坊」、全局桌面悬浮球 &amp; 全软件动效统一（v2.5.1）**：
  - **双栏实时捏脸工坊（170+ 矢量素材 + 16 项精细微调 + `FTC1:` 样子码）**：自由拼搭脸型、前/后发、睁眼/独眼状态、眼型、眉型、嘴型/咬物、疤痕/印记、头饰、眼镜/眼罩、耳饰、服饰、背饰/武器与外环风格（内置索隆三刀流、奶油麻薯猫、樱花软糖兔、白发眼罩术师、草帽冒险家、竹筒鬼杀少女、赛博霓虹极客、焦糖蜂蜜熊 8 套预设及 4 款经典萌宠），支持导出带 CRC 校验的 `FTC1:...` 样子码（可选附带当前主题配色），他人复制粘贴即可一键还原。
  - **悬浮球桌面全局常驻 &amp; 精简右键菜单**：可爱悬浮球不限窗口，可在桌面及任意软件上常驻显示并独立记忆多屏坐标，右键仅保留高频核心选项；账号切换下拉菜单在 `5h` 后同步显示周额度（`5h 86% · 周 G61%/C100%`）。
  - **全软件画质与动效统一**：全部二级弹窗（添加账号、多开、账号管理、接力台、手机远控、Token 统计）与弹出菜单统一为高 DPI 无闪烁圆角渲染（支持全窗口拖动与即时主题热切换），内置共享 60 FPS 零待机 CPU 弹簧/阻尼微动效引擎（自然眨眼、弹性滑块、按压波纹、环进度扫动）。
  - **超低内存瘦身（稳态 &lt; 10 MB）**：通过 `.NET 10` `ConserveMemory=9`、去除 `RegexOptions.Compiled` 动态编译、延迟初始化子系统、按需扫描并即时释放 Token 缓存、复用悬浮球离屏画布与零卡顿空闲工作集回收，后台稳态任务管理器内存从 ~40 MB 降至 **~1–4 MB**，同时保持 **300+ FPS** 渲染流畅度。

> [!NOTE]
> 本项目为非官方开源工具，仅在本地管理 `~/.codex`、`~/.gemini`、Windows 凭据库、`%APPDATA%\Antigravity` 及 `%LOCALAPPDATA%\FtcSwitcher`（首次运行自动无损迁移旧版 `%LOCALAPPDATA%\CodexModeSwitcher` 数据），不包含任何遥测或数据上传逻辑。

---

## 核心特性

### 1. 反重力（Antigravity 2.0 &amp; IDE）多账号一键切换
- **全链路多端凭据原子同步**：
  - 写入 Windows 凭据管理器 `gemini:antigravity`（Antigravity 2.0 原生桌面端与 `agy` CLI 首要凭据源）；
  - 同步写入 `~/.gemini/jetski-standalone-oauth-token`、`~/.gemini/antigravity/antigravity-oauth-token` 与 `~/.gemini/oauth_creds.json`；
  - 自动对齐 Electron `app_storage.json` 协议确认标志，**消除切号后反复弹出 Terms of Service 确认页**；
  - 针对 Antigravity IDE / Classic，通过系统内置 `winsqlite3.dll` 与零依赖 Protobuf 编解码器原子更新 `state.vscdb`（`antigravityUnifiedStateSync.oauthToken`、`userStatus`、`cloudcode.userState`、`enterprisePreferences`），并自动备份 `.ftc.bak`。
- **无感热切号（默认开启）**：优先仅重启后台 `language_server` 子进程并在杀进程后二次断言凭据，**保持反重力主窗口与未保存会话不关闭**；若热切不可用则自动降级为干净重启。
- **实时额度监测 &amp; 0% 自动切号**：调用 `loadCodeAssist`、`retrieveUserQuotaSummary` 与 `fetchAvailableModels` 实时识别套餐档位（`ULTRA` / `PRO` / `PLUS` / `FREE`）及 5h / 周剩余百分比（兼容 proto3 省略零值字段）；额度耗尽或受限时自动切换到剩余额度最高的备用账号。
- **三模式「添加账号」弹窗**：
  - **OAuth 授权**：内置随机本地端口回调服务（无需管理员权限），支持个人账号 / 企业 GCP (Vertex AI) 切换及手动粘贴回调 URL / `code` 兜底；
  - **Token / JSON**：支持粘贴 `[{"email":"xxx","refresh_token":"1//..."}]`、单对象、Antigravity Tools 导出 JSON 或直接粘贴多条 `1//...` Refresh Token，自动正则提取、去重并逐条拉取用户信息与实时额度；支持折叠 `▶ 示例` 与拖放文件；
  - **导入**：一键从 **Cockpit Tools**（`~/.cockpit_tools` 自动 AES-256-GCM 解密导入全部反重力与 Codex 账号）、扫描本机 Windows 凭据库 / `~/.gemini` / `state.vscdb` / `~/.antigravity_tools/accounts/`，或手动选择 `.vscdb` / `.json` 文件导入。

### 2. OpenAI Codex 桌面端模式与多账号切换（100% 完整保留）
- **零网关额度泄露**：切回官方账号时自动退出后台 `cc-switch`，并将 `[model_providers.*]` 与代理专用根配置物理剥离暂存到独立保险箱。
- **无损续聊旧对话**：自动解除 `state_*.sqlite` 账号归属锁，并并行剥离跨账号加密推理块（`reasoning.encrypted_content` / `compacted.replacement_history`），同步对齐 `thread_history_*.sqlite` 分页偏移。
- **5h 额度实时监听与自动故障转移**：双通道监测 5h / 周额度，归零时按「剩余最高 ChatGPT 账号 → 可用自定义 API 网关」自动切换。

### 3. 应用多开（真多账号隔离 + 原版扩展同步）
- 在主面板切到 **「应用多开」** 标签或从系统托盘打开 **「应用多开管理器」**：
  - **多开反重力**：每个实例独享 `--user-data-dir`、`USERPROFILE`、`APPDATA`、`GEMINI_HOME`、独立文件令牌与 `state.vscdb`，一键多开自动跳过主账号与已运行多开账号、绝不干扰原窗口登录态；同时通过 NTFS 目录联接实时共享原版全部插件、`skills`、`.agents`、`projects` 并同步 `config.json`/`mcp_config.json`/`GEMINI.md`/`hooks.json`；
  - **多开 Codex**：每个实例独享 `--user-data-dir` 与 `CODEX_HOME`，可同时运行「ChatGPT 账号窗口 + 自定义 API 网关窗口」或多账号并行窗口，并自动共享原版 `skills`/`plugins`/`rules`/`mcp-servers`/`AGENTS.md` 与 `config.toml` 中的 MCP 服务；
  - **自定义应用多开**：支持选择任意 Windows `.exe` 应用按独立数据目录多开，并支持置顶窗口、单实例停止、打开隔离目录与防误删一键清理。

### 4. 反重力 → Gemini 额度接力（耗尽续跑）
借鉴开源社区接力方案（`dual-desktop-relay`、`gemini-web-local-mcp`、`ai-relay-studio`、`Agent-Handoff-for-Antigravity`），彻底打通反重力额度与 Gemini 独立额度：
- **自动会话提取与敏感信息脱敏**：读取 `~/.gemini/antigravity/brain/*/transcript.jsonl` 提取最近目标与进度，结合工作区 `git status / diff --stat` 生成结构化 `HANDOFF.md`（自动将 API Key / PAT / Refresh Token / 私钥替换为 `[REDACTED_SECRET]`）。
- **三通道接力继续执行任务**：
  1. **Gemini CLI 接力**：一键在项目目录启动 `gemini --approval-mode auto_edit -i`（或后台无头模式 `-p`），直接使用 Gemini CLI 的独立免费/个人 OAuth 额度继续改代码与跑测试；
  2. **Gemini 网页版接力 + 本地 HTTP MCP 桥**：零外部依赖原生 C# 实现 Streamable-HTTP MCP 服务（`127.0.0.1:8787/mcp`，严格沙箱限制在已挂载工作目录内，支持读写/替换/搜索/执行命令），可一键拉起 `cloudflared` 公网 HTTPS 隧道接入 Gemini 网页版「自定义应用 / MCP」；
  3. **Gemini API 直连 + 交回反重力（Takeback）**：支持用 `GEMINI_API_KEY` 直接接力推演并写入回执，等反重力 5h 额度恢复后一键复制收工回执贴回反重力无缝续接。

### 5. 双窗口 144Hz 悬浮胶囊与 Windows 11 原生清晰排版
- 使用 Win32 `SetWinEventHook` + `WS_EX_NOACTIVATE` 事件驱动：
  - 前台为 **Codex** 窗口时，标题栏自动贴合显示 `● ChatGPT · 5h 68% ▾`（或 `● API · company-gw ▾`）；
  - 前台为 **Antigravity** 窗口时，标题栏自动贴合显示 `● 反重力 · 5h 86% ▾`；
  - 两个应用的胶囊拖拽位置独立记忆，点击胶囊直接打开对应应用标签页。

---

## 命令行用法（CLI）

```powershell
# --- Codex 命令 ---
FtcSwitcher.exe --status
FtcSwitcher.exe --toggle --restart-desktop
FtcSwitcher.exe --switch chatgpt --restart-desktop
FtcSwitcher.exe --switch company-gw --restart-desktop
FtcSwitcher.exe --check-quota-failover --restart-desktop
FtcSwitcher.exe --repair-sessions --restart-desktop
FtcSwitcher.exe --import-auth "C:\path\to\auth.json"

# --- 反重力 (Antigravity) 命令 ---
FtcSwitcher.exe --ag-status
FtcSwitcher.exe --ag-import-token "C:\path\to\accounts.json"
FtcSwitcher.exe --ag-import-token "[{\"email\":\"user@gmail.com\",\"refresh_token\":\"1//...\"}]"
FtcSwitcher.exe --ag-import-local
FtcSwitcher.exe --import-cockpit
FtcSwitcher.exe --ag-import-cockpit
FtcSwitcher.exe --codex-import-cockpit
FtcSwitcher.exe --ag-switch user@gmail.com --hot-switch
FtcSwitcher.exe --ag-switch-next --hot-switch
FtcSwitcher.exe --ag-check-quota-failover --hot-switch

# --- 应用多开命令 ---
FtcSwitcher.exe --multi-list
FtcSwitcher.exe --multi-launch <instance-id>
FtcSwitcher.exe --multi-stop <instance-id>

# --- 反重力 → Gemini 额度接力命令 ---
FtcSwitcher.exe --gemini-relay-pack "C:\path\to\project"
FtcSwitcher.exe --gemini-relay-cli "C:\path\to\project" --approval-mode auto_edit
FtcSwitcher.exe --gemini-mcp-serve "C:\path\to\project" --port 8787
```

---

## 从源码构建与测试

环境要求：Windows 10 / 11 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（零外部 NuGet 依赖，支持完全离线编译）。

```powershell
# 1. 编译解决方案
dotnet build FtcSwitcher.sln -c Release

# 2. 运行全部 57 项隔离沙箱单元与集成测试（不会触碰本机真实凭据库或 ~/.codex）
dotnet run --project tests\FtcSwitcher.Tests -c Release --no-build

# 3. 发布单文件 EXE，安装到 %LOCALAPPDATA%\Programs\FtcSwitcher 并自动创建/更新桌面快捷方式
powershell -ExecutionPolicy Bypass -File scripts\Publish-Local.ps1

# 4. （可选）编译原生 Android 客户端 APK（需 JDK 17 + Android SDK 35 + Gradle）
powershell -ExecutionPolicy Bypass -File android\build-apk.ps1
```

## 数据存储目录说明

- 主数据目录：`%LOCALAPPDATA%\FtcSwitcher\`（首次启动自动迁移旧版 `CodexModeSwitcher` 数据）
  - `settings.json`：界面偏好、Codex/反重力独立胶囊位置及分模式记忆模型
  - `oauth-clients.json`：（可选）本地 Google OAuth 客户端配置，用于启用反重力「浏览器 OAuth 授权」与主动在线令牌刷新
  - `vault\accounts\*.json`：已保存的 Codex ChatGPT 多账号凭证
  - `vault\gateway-stash.json`：Codex 官方账号模式下暂存的 `[model_providers.*]` 配置段
  - `vault\antigravity\accounts\*.json`：已保存的反重力多账号凭证与额度缓存
  - `instances\`：应用多开注册表（`instances.json`）及各实例独立隔离目录

### 可选：配置本地 OAuth 客户端（源码零硬编码密钥）

为了保持开源仓库干净、不在源码中硬编码任何 OAuth 客户端密钥，Token / JSON 批量导入、本机凭据扫描导入、反重力切号（由客户端自动刷新 `refresh_token`）、Codex 切换与应用多开均**开箱即用**。如需使用「OAuth 授权」页签或主动在线刷新令牌，可创建 `%LOCALAPPDATA%\FtcSwitcher\oauth-clients.json`（或设置环境变量 `FTC_AG_OAUTH_CLIENT_ID` / `FTC_AG_OAUTH_CLIENT_SECRET`）：

```json
{
  "standardClientId": "<your-google-oauth-client-id>",
  "standardClientSecret": "<your-google-oauth-client-secret>",
  "gcpClientId": "<optional-gcp-client-id>",
  "gcpClientSecret": "<optional-gcp-client-secret>"
}
```

## License

本项目基于 [MIT License](LICENSE) 开源。
