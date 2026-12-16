# FTC Switcher

<p align="center">
  <b>Unified Windows Desktop Companion for OpenAI Codex &amp; Google Antigravity Multi-Account Switching, Quota Failover, and Isolated Multi-Instance Launching</b><br/>
  <a href="README.md">简体中文</a> · English
</p>

<p align="center">
  <img src="docs/preview.png" alt="FTC Switcher Main Panel Preview" width="760" />
</p>

<p align="center">
  <img src="docs/preview-add-account.png" alt="Add Antigravity Account Dialog Preview" width="520" />
</p>

---

**FTC Switcher** (evolved from `codex-mode-switcher`) is a zero-dependency `.NET 10` WinForms desktop companion for Windows that unifies:

- **OpenAI Codex Desktop**: Lossless one-click switching between **multiple ChatGPT subscription accounts** and **custom API gateways** (`[model_providers.*]`), with physical gateway isolation, cross-account thread unlocking, encrypted reasoning sanitization, and 5-hour quota auto-failover.
- **Google Antigravity (Antigravity 2.0 &amp; Antigravity IDE)**: Identical **144Hz title-bar floating capsule**, multi-account OAuth vault, **zero-downtime hot-switching** (restarting only the background `language_server` child process while keeping the main window open), live 5h/weekly quota probing, and automatic failover to the highest-remaining-quota account.
- **3-Mode Add Account Modal**:
  - **OAuth 授权**: Local loopback OAuth 2.0 browser flow (Standard &amp; Enterprise GCP / Vertex AI) with manual callback URL / code fallback.
  - **Token / JSON**: Batch paste &amp; deduplication for `[{"email":"xxx","refresh_token":"1//..."}]`, single/nested export JSON, or raw `1//...` refresh tokens, with collapsible examples and drag-and-drop file loading.
  - **导入 (Import)**: One-click import from **Cockpit Tools** (`~/.cockpit_tools` with native AES-256-GCM decryption for both Antigravity &amp; Codex accounts), local scan of Windows Credential Manager (`gemini:antigravity`), `~/.gemini` token files, `state.vscdb`, and `~/.antigravity_tools/accounts/`, or custom `.vscdb` / `.json` file import.
- **Account Manager &amp; v2.0 High-FPS Refactor**: Clean circular quota-ring overview cards, Cockpit-style 3-tab Add Account modal (pending OAuth cards, live `login_hint`, built-in OAuth client config dialog), 3-layer perpetual token renewal, and a ~55% leaner architecture delivering 200+ FPS partial-paint UI rendering.
- **App Multi-Instance (True Multi-Account Isolation + Full Plugin/Skill/MCP Sync)**: Launch side-by-side windows signed into different Antigravity or Codex accounts without touching or restarting the main client (`USERPROFILE`/`APPDATA`/`--user-data-dir` + file-based token isolation), while zero-copy NTFS directory junctions &amp; safe config sync mirror all host plugins, skills (`.agents` &amp; `.gemini/config/skills`), rules, hooks, projects, and MCP servers — with safe junction unlinking on instance deletion.
- **Antigravity → Gemini Quota Relay**: When all Antigravity accounts hit 0% quota, automatically extract the latest Antigravity conversation transcript + Git status with automatic secret redaction into `HANDOFF.md`, and hand off task execution to **Gemini CLI** (independent OAuth/free quota), **Gemini Web + built-in zero-dependency local HTTP MCP server** (`127.0.0.1:8787/mcp` + optional Cloudflare Tunnel), or **Gemini API**, plus one-click **Takeback** back to Antigravity.
- **Mobile Remote Control (Web PWA + Native Android App `FTC Remote`)**: Built-in zero-dependency HTTP/1.1 Keep-Alive + Chunked SSE server with LAN + Cloudflare Quick/Named Tunnel failover, QR + 6-digit PIN pairing, Feishu/Bark/ntfy/DingTalk push notifications, remote account switching, quota &amp; multi-instance control, and managed CLI/API agent sessions (**Fast API / Codex / Gemini / Claude Code / DeepSeek Harness** with Git Worktree isolation &amp; live diffs). Native Kotlin + Jetpack Compose Android client source is included under `android/`.
- **Zero-Clutter Screenshot Translation &amp; Desktop Pinning (v2.6)**:
  - Enabled silently by default with zero added UI buttons or settings, preserving the **&lt; 10 MB** idle memory footprint.
  - **`Shift + Win + X` Multi-Monitor Snip**: Freeze the entire virtual desktop, drag to select, and double-click / press `Enter` to **Translate &amp; Pin** directly on the desktop (or pin raw image). Freely drag across monitors, scroll to zoom (`35%–300%`), and `Ctrl`+scroll to adjust opacity (`25%–100%`).
  - **Zero-NuGet Native WinRT OCR + In-Place Immersive Translation**: Direct Windows WinRT OCR COM ABI with per-line bounding boxes &amp; automatic 2× small-font upscaling paired with multi-provider keyless translation (Google / Youdao / Clients5 / MyMemory), automatically sampling dark/light screenshot colors for seamless in-place overlay plus hover toggle between Original / Translated / Bilingual Drawer.
  - **One-Key Global Toggle (`·` / `VK_OEM_3`)**: Tap the backtick/middot key to toggle the feature ON/OFF globally (automatically hiding/restoring active pins without interfering with `Shift+~` or `Ctrl+`` `).
- **Game-Style Character Creator ("捏脸工坊"), Global Desktop Orb, Unified Motion UI &amp; Ultra-Low Memory (v2.5.1)**:
  - **Dual-Pane Avatar &amp; Style Studio (170+ Vector Assets + 16 Fine-Tuning Sliders + `FTC1:` Look Codes)**: Mix and match face shapes, front/back hair, independent eye open/closed states, eyes, eyebrows, mouths/props, scars/marks, headgear, eyewear, earrings, outfits, back props/weapons, and progress ring styles (includes 8 built-in character presets such as 3-Sword Ronin Zoro, Mochi Cat, Sakura Bunny, Blindfolded Sorcerer, Straw Hat Captain, Bamboo Girl, Cyber Geek, Honey Bear, plus 4 classic minimal orbs), with CRC-verified `FTC1:...` Look Codes for instant one-click sharing &amp; importing.
  - **Always-Visible Desktop Orb &amp; Streamlined Menu**: True per-pixel alpha Floating Orb stays visible globally on the desktop and across all apps with saved multi-monitor coordinates and a compact right-click menu; account switcher menus show weekly quotas right next to `5h` (`5h 86% · 周 G61%/C100%`).
  - **Unified High-DPI Rendering &amp; Zero-Idle-CPU 60fps Motion Engine**: Every modal dialog and popup menu shares the unified Win11 rounded renderer, universal dragging, live theme hot-reload, and smooth spring/damp micro-animations (blinking, sliding pills, click ripples, ring sweeps).
  - **Ultra-Low Memory Footprint (&lt; 10 MB Idle)**: `.NET 10` `ConserveMemory=9`, zero `RegexOptions.Compiled` emit bloat, lazy mobile/MCP subsystems, on-demand Token cache release, reusable orb backbuffer, and stutter-free idle working-set trimming drop steady background Task Manager memory from ~40 MB to **~1–4 MB** while preserving **300+ FPS** UI rendering.

## CLI Usage

```powershell
# Codex
FtcSwitcher.exe --status
FtcSwitcher.exe --toggle --restart-desktop
FtcSwitcher.exe --switch chatgpt --restart-desktop
FtcSwitcher.exe --switch company-gw --restart-desktop
FtcSwitcher.exe --check-quota-failover --restart-desktop
FtcSwitcher.exe --repair-sessions --restart-desktop
FtcSwitcher.exe --import-auth "C:\path\to\auth.json"

# Antigravity
FtcSwitcher.exe --ag-status
FtcSwitcher.exe --ag-import-token "C:\path\to\accounts.json"
FtcSwitcher.exe --ag-import-local
FtcSwitcher.exe --import-cockpit
FtcSwitcher.exe --ag-import-cockpit
FtcSwitcher.exe --codex-import-cockpit
FtcSwitcher.exe --ag-switch user@gmail.com --hot-switch
FtcSwitcher.exe --ag-switch-next --hot-switch
FtcSwitcher.exe --ag-check-quota-failover --hot-switch

# Multi-Instance
FtcSwitcher.exe --multi-list
FtcSwitcher.exe --multi-launch <instance-id>
FtcSwitcher.exe --multi-stop <instance-id>

# Antigravity -> Gemini Quota Relay
FtcSwitcher.exe --gemini-relay-pack "C:\path\to\project"
FtcSwitcher.exe --gemini-relay-cli "C:\path\to\project" --approval-mode auto_edit
FtcSwitcher.exe --gemini-mcp-serve "C:\path\to\project" --port 8787
```

## Optional: Local Google OAuth Client Config

To keep this open-source repository completely free of hardcoded OAuth credentials, Token/JSON import, local credential/DB import, Antigravity switching, Codex switching, and Multi-Instance work out of the box. To enable in-app browser OAuth authorization and proactive token refresh, create `%LOCALAPPDATA%\FtcSwitcher\oauth-clients.json` (or set `FTC_AG_OAUTH_CLIENT_ID` / `FTC_AG_OAUTH_CLIENT_SECRET`):

```json
{
  "standardClientId": "<your-google-oauth-client-id>",
  "standardClientSecret": "<your-google-oauth-client-secret>"
}
```

## Build & Test

```powershell
dotnet build FtcSwitcher.sln -c Release
dotnet run --project tests\FtcSwitcher.Tests -c Release --no-build
powershell -ExecutionPolicy Bypass -File scripts\Publish-Local.ps1
# Optional: build native Android client APK (JDK 17 + Android SDK 35 + Gradle)
powershell -ExecutionPolicy Bypass -File android\build-apk.ps1
```

## License

Released under the [MIT License](LICENSE).
