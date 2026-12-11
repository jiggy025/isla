<div align="center">

# Isla

**A native, liquid Dynamic Island for Windows 10 & 11.**

Drag files into your notch to stash them, watch live album-art music visualizers, control per-app volume, and track real AI subscription limits — all in a zero-bloat native WPF app.

[![License: MIT](https://img.shields.io/badge/License-MIT-white.svg?style=flat-square)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?style=flat-square)](https://github.com/jiggy025/isla/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10%20Native%20WPF-512BD4?style=flat-square)](https://github.com/jiggy025/isla)

[![Isla: live music bars, then approving Claude right from the island](docs/demo.gif)](docs/isla-launch.mp4)

*[Watch the 42-second launch film](docs/isla-launch.mp4)*

### [Download Isla for Windows (`Isla-win-Setup.exe`)](https://github.com/jiggy025/isla/releases/latest)
*No admin prompt · No separate .NET install · Automatic background updates · 100% Open Source*

</div>

---

## Why Isla?

Most Windows notch clones feel heavy, laggy, or require Electron + manual config files. **Isla** is written in native C# / WPF (.NET 10) for instant startup, near-zero idle CPU, and fluid 60+ fps physics:

- **File Drop Shelf:** Drag files or folders straight up into the notch from anywhere, switch to email, Discord, Slack, or your browser, and drag one file — or **Drag all** — straight back out.
- **Liquid Notch ↔ Floating Physics:** Pull the notch smoothly off the top edge with rubber-band stretch and a gooey metaball bridge, move it freely across monitors, or dock it magnetically back to the top.
- **Live Music Beat Visualizer:** Real-time WASAPI loopback FFT equalizer bars inside the collapsed Now Playing pill, automatically tinted to your album artwork.
- **10-Second First-Run Setup:** Non-developers pick their theme, shape (`Notch` or `Floating`), and **Everyday** vs. **AI Power Tools** profile with one click — no terminal or JSON editing required.
- **11 Built-in Widgets:** General (clock, battery, watched apps & live badges), Now Playing, Focus Timer, Notes, Clipboard History (with encrypted pins), Per-App Volume Mixer, **File Drop Shelf**, Quick Launcher, Notification Inbox, AI Sessions, and AI Limits.
- **Open-Core Module Host:** Community plugins and optional commercial packs load cleanly from `modules/` with full crash isolation — see [docs/modules.md](docs/modules.md).

---

## Download & Install (No Developer Tools Needed)

1. Download **`Isla-win-Setup.exe`** from the latest [GitHub Release](https://github.com/jiggy025/isla/releases/latest) (or install from the Microsoft Store once listed).
2. Double-click `Isla-win-Setup.exe` — installs to `%LOCALAPPDATA%\Isla` with no UAC admin prompt and no `.NET` prerequisite.
3. Choose your theme and layout in the **Welcome to Isla** card, and you're ready to go.

Standalone installs check silently for updates from GitHub Releases (with a 1-click **Restart to update** button in **Settings → General**). Microsoft Store builds update through the Store.

---

## AI Limits — Transparency & Privacy

Isla **never** scrapes OAuth tokens, browser cookies, keychains, or undocumented internal RPC endpoints. Every AI provider uses only official, documented local CLI features and files, and background refreshes can be toggled off anytime in **Settings → Widgets → AI LIMITS**:

| Provider | How Isla Reads Real 5h & Weekly Limits | Network / Token Cost |
| :--- | :--- | :--- |
| **Antigravity (`agy`)** | Configures `statusLine` in `~/.gemini/antigravity-cli/settings.json` (`.bak` saved first) pointing to `Isla.Hook.exe --statusline --agent antigravity`, and runs `agy.exe models` silently (`CreateNoWindow = true`, zero terminal flash) to refresh quota into `%APPDATA%\Isla\ai-limits-cache.json`. | `$0.00` / 0 prompts |
| **Claude Code (`claude`)** | Configures `statusLine` in `~/.claude/settings.json` (`.bak` saved first) pointing to `Isla.Hook.exe --statusline --agent claude`, checks `claude.exe auth status`, and when signed in reads Claude's built-in `/usage` slash command via Windows headless ConPTY inside an isolated empty folder (`%APPDATA%\Isla\claude-probe`). | `$0.00` / 0 tokens |
| **Codex** | Read-only scan of `~/.codex/sessions/**/*.jsonl` for official `rate_limits` records. | `$0.00` / local disk only |

- **Zero-terminal setup:** Missing CLIs or sign-in states show clickable **Install / Enable / Sign in** action pills right inside the card.
- **Clean opt-out:** Disabling a toggle removes Isla's `statusLine` entry (keeping `.bak` backups and preserving custom non-Isla hooks) and stays off across restarts.

---

## Building & Packaging from Source

Requires the **.NET 10 SDK** on Windows 10 (19041+) or Windows 11.

```powershell
# Run full Release test suite
dotnet test Isla.slnx -c Release

# Build self-contained Isla-win-Setup.exe + Portable.zip (+ optional Store MSIX)
.\scripts\pack-release.ps1 -Version 1.0.0 -IncludeStoreMsix
```

To bundle external or private modules into a release build without modifying the open-source core:

```powershell
.\scripts\pack-release.ps1 -Version 1.0.0 -ModulesDir "..\isla-pro\dist\modules" -IncludeStoreMsix
```

Outputs are written to `releases/` (`Isla-win-Setup.exe`, `Isla-win-Portable.zip`, Velopack update feeds, and `Isla-1.0.0-store.msix`).

---

## Docs, Roadmap & License

- **Landing Page (GitHub Pages ready):** [docs/index.html](docs/index.html)
- **Open-Core Module SDK:** [docs/modules.md](docs/modules.md)
- **Product Roadmap & Tier Plan:** [docs/product-roadmap.md](docs/product-roadmap.md)
- **Public Launch Playbook:** [docs/launch-playbook.md](docs/launch-playbook.md)
- **License:** [MIT License](LICENSE)
