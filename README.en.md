<div align="center">

# ⚡ FTC Switcher v3.5.0

**All-in-One Windows Companion for AI Coding Workflows**  
OpenAI Codex &amp; Google Antigravity Hot-Switching · Naked-Eye 3D/4D Apex Divine Halo Companion (300Hz+ / &lt;10 MB Idle RAM) · 6-Sector Frosted Radial Wheel · Universal Context Beam Handoff · OCR AI Quick-Diagnose · AI Coding Battle Cards · Style Studio Community Plaza

[![Version](https://img.shields.io/badge/Version-3.5.0-6366f1?style=flat-square)](https://github.com/ftc-storehouse/ftc-switcher/releases)
[![.NET 10](https://img.shields.io/badge/.NET-10.0--windows-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Zero Dependencies](https://img.shields.io/badge/NuGet%20Deps-0%20Zero--Dependency-10b981?style=flat-square)](#architecture--performance)
[![Idle Memory](https://img.shields.io/badge/Idle%20RAM-%3C%2010%20MB-06b6d4?style=flat-square)](#architecture--performance)
[![License](https://img.shields.io/badge/License-MIT-f59e0b?style=flat-square)](LICENSE)

[简体中文](README.md) · English

<br/>

<img src="docs/preview-main.png" alt="FTC Switcher v3.0 Multi-Theme Main Panel & Floating Orbs" width="860" />

</div>

---

## v3.5.0 · Project AETHER & Cloud/Remote Evolution

[Download the portable Windows x64 build](https://github.com/ftc-storehouse/ftc-switcher/releases/download/v3.5.0/FtcSwitcher-v3.5.0-win-x64.zip) · [Architecture & Validation Summary (Chinese)](docs/superpowers/plans/aether/reports/aether-wave5-summary.md)

Extract the entire ZIP and run `FtcSwitcher.exe` (keeps the existing native default renderer intact so baseline smoothness and `< 10 MB` main-process idle RAM are preserved), keeping the `models` folder beside the executable. The portable build includes the .NET 10 desktop runtime. Run `Preview.cmd` for the standalone Dawn preview. Highlights include the isolated `--stream-host` AV1/HEVC/WGC streaming process (resolving the v3.4.0 post-stream RAM > 10 MB issue), Argon2id 2SKD + WebDAV/S3/R2 + FastCDC/BLAKE3 CAS + CRDT cloud sync, Android SR-2/SR-3 client updates, pure-Rust `ftc-iroh-sidecar`, and opt-in Project AETHER Control Center / Forge Workshop (experimental WebView2 `StageHost` motion polish remains opt-in and does not replace the default renderer).

## v3.4.0 · Dawn

[Download the portable Windows x64 build](https://github.com/ftc-storehouse/ftc-switcher/releases/download/v3.4.0/FtcSwitcher-v3.4.0-win-x64.zip) · [Animation plan and validation notes (Chinese)](docs/superpowers/plans/2026-12-18-dawn-performance.md)

Extract the entire ZIP and run `FtcSwitcher.exe`. Keep the `models` folder beside the executable. The portable build includes the .NET desktop runtime. For a standalone preview, run `Preview.cmd`. Press Q for the three-hit combo, R for the ultimate, Space to pause, and Esc to exit.

## 🖼️ Screenshots

| ☁️ Cloud Sync & Personal Memory Center | 📊 Account Overview (4-Bucket Quotas) |
| :---: | :---: |
| <img src="docs/preview-cloud-sync.png" alt="Cloud Sync & Personal Memory Center" width="430" /> | <img src="docs/preview-accounts.png" alt="Account Overview 4-Bucket Quotas" width="430" /> |

<div align="center">

<img src="docs/preview-avatar-studio.png" alt="734-Part Cartoon & Naked-Eye 3D Halo Style Studio" width="760" />

*Style Studio: Cartoon Avatar / Naked-Eye 3D Halo Anime Portraits (56 built-in + web search) / Community Looks Plaza / UI Theme*

<br/>

| 🎯 6-Sector Radial Wheel &amp; Living AI Companion | 🏆 AI Coding Battle Card Generator |
| :---: | :---: |
| <img src="docs/preview-radial-companion.png" alt="6-Sector Frosted Radial Wheel and Living Companion Bubbles" width="430" /> | <img src="docs/preview-battle-card.png" alt="AI Coding Battle Card with GitHub Activity Heatmap" width="430" /> |

<br/>

<img src="docs/preview-community-plaza.png" alt="Style Studio Community Looks Plaza" width="760" />

*Community Looks Plaza: 24 curated one-click complete desktop setups with zero-backend GitHub JSON sync*

<br/>

<img src="docs/preview-clothesline.png" alt="Desktop Clothesline Collapsed and Expanded Preview" width="760" />

*Desktop Clothesline: horizontally draggable top-edge drawer for screenshots & pinned clips*

</div>

---

## 🌟 Highlights of v3.0

Built on pure native `.NET 10` WinForms + Win32 ABI with **zero third-party NuGet dependencies** and **< 10 MB idle RAM**, FTC Switcher v3.0 unifies every part of a multi-agent Windows development workflow:

- **☁️ Google Drive Cloud Sync & Personal Memory Center**:
  - Dedicated Google sync account (`drive.file` least-privilege scope, isolated from Antigravity/Codex work accounts) with **6-way parallel transfers, batch folder pre-indexing, MD5 instant reuse, periodic checkpointing, and per-file fault isolation**.
  - Synchronizes **Skills** (deterministic ZIPs with automatic heavy/binary/oversized filtering), **surgical MCP fragments** (Codex TOML, Antigravity JSON, Claude Code, DeepSeek Harness YAML, Cursor, Trae, OpenCode, WorkBuddy & custom agents), **native memories**, **unified "About Me" personal memory** (entry-level 3-way merge + optional Notion bidirectional mirror + non-destructive cross-agent injection), and **all saved Codex & Antigravity accounts** (volatile runtime quota stripped for hash stability).
  - Optional **PBKDF2-SHA256 + AES-256-GCM end-to-end encryption** protects synced account tokens and MCP secrets, while pre-overwrite local snapshots allow one-click rollback.
- **🔄 5h + Weekly Quota Auto-Failover (Claude Weekly Excluded)**:
  - Monitors both **5-hour** and **7-day weekly** quota windows for Codex and Antigravity and switches automatically when either hits `0%`.
  - On Antigravity, **explicitly excludes Claude weekly quota** from auto-failover and health checks so an exhausted Claude weekly bucket never triggers false switches away from healthy Gemini accounts, while still displaying all 4 buckets (`Gemini 5h/Weekly`, `Claude 5h/Weekly`) in full detail.
- **🐋 Orca-Style Mobile Remote Console (Web PWA + Native Android)**:
  - Zero-dependency HTTP/1.1 Keep-Alive + Chunked SSE server with LAN + Cloudflare Quick/Named Tunnel and QR / 6-digit PIN pairing.
  - Inspired by **Orca Mobile Companion**: global slide-over **Agent Fleet Drawer**, tri-view session workspace (**Rich Markdown Chat** with copyable code cards, **Raw Monospace Terminal Stream**, and **Interactive File-by-File Git Diff Review** with line-level inline annotations batched straight back to the coding agent), one-tap mobile `git commit`, live `AutoEdit / Plan / YOLO` & model switching, and one-tap Google Cloud Sync.
- **🎨 734-Part Cartoon & 56-Character 3D Anime Portrait Studio**:
  - Split into three studio tabs (**Cartoon Avatar / 3D Anime Portraits / UI Theme**): **734 vector cartoon parts** across 15 layers with upgraded anime bust framing and **24 curated presets**, plus **56 built-in official anime portraits** rendered with a zero-dependency real-time **3D engine** (Crystal Sphere 3D, Figure Pop-Out 3D, Hologram 3D, Studio Relief 3D), interactive mouse 3D tilt on both the studio and desktop floating orb, dual-engine Bangumi + AniList online character search, local image import, and backwards-compatible `FTC1:` Look Codes.
- **🚀 Elevated Zero-Delay Startup & Flash-Window Elimination**:
  - Task Scheduler `ONLOGON` 0-second delay + `HighestAvailable` elevation + `Priority=1` + 5-second startup CPU boost ensures instant startup and full hotkey/overlay reliability even over elevated admin terminals.
  - Eliminates `agy.exe` background updater terminal flashes via `AGY_CLI_DISABLE_AUTO_UPDATE=true`, `WindowStyle.Hidden`, and Win32 `Job Object` lifecycle containment.
- **🪟 True Isolated Multi-Instance, Gemini Quota Relay & Immersive OCR Translator**:
  - Launch parallel isolated Antigravity/Codex/custom app windows with zero-copy NTFS junction sharing of host plugins/skills/MCP.
  - Auto-redacted `HANDOFF.md` + local HTTP MCP server (`127.0.0.1:8787/mcp`) for Gemini CLI / Web / API quota relay.
  - `Shift + Win + X` multi-monitor snipping with native WinRT OCR, keyless multi-provider translation, in-place overlay pinning, `·` one-key global toggle, and a desktop Clothesline drawer.

---

## ⚙️ Architecture & Performance

- **Zero External NuGet Packages**: Native `winsqlite3.dll`, Protobuf, WinRT OCR COM, DPAPI, AES-256-GCM, HTTP/1.1 + SSE, QR encoder, procedural vector renderer, and Google Drive / Notion REST clients all written in zero-dependency C#.
- **Ultra-Low Footprint**: `< 10 MB` steady background working set with `200–360+ FPS` partial-paint WinForms rendering.
- **Privacy First**: Zero hardcoded OAuth client secrets; zero telemetry; all local credentials encrypted with Windows DPAPI.

---

## 💻 CLI Reference

```powershell
# Codex
FtcSwitcher.exe --status
FtcSwitcher.exe --toggle --restart-desktop
FtcSwitcher.exe --switch chatgpt --restart-desktop
FtcSwitcher.exe --check-quota-failover --restart-desktop

# Antigravity
FtcSwitcher.exe --ag-status
FtcSwitcher.exe --ag-import-token "C:\path\to\accounts.json"
FtcSwitcher.exe --import-cockpit
FtcSwitcher.exe --ag-switch user@gmail.com --hot-switch
FtcSwitcher.exe --ag-check-quota-failover --hot-switch

# Cloud Sync, Personal Memory & Elevated Startup
FtcSwitcher.exe --cloud-status
FtcSwitcher.exe --cloud-sync
FtcSwitcher.exe --memory-add --category Preferences --title Language --content "Simplified Chinese"
FtcSwitcher.exe --startup-status

# Multi-Instance & Gemini Relay
FtcSwitcher.exe --multi-list
FtcSwitcher.exe --gemini-relay-pack "C:\path\to\project"
FtcSwitcher.exe --gemini-mcp-serve "C:\path\to\project" --port 8787
```

---

## 🛠 Build & Test

Requires Windows 10/11 and [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```powershell
dotnet build FtcSwitcher.sln -c Release
dotnet run --project tests\FtcSwitcher.Tests -c Release --no-build
powershell -ExecutionPolicy Bypass -File scripts\Publish-Local.ps1
```

## License

Released under the [MIT License](LICENSE).
