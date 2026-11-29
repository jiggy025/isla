# Isla

A lightweight, native WPF Dynamic Island for Windows 10/11 (.NET 10).

> **Open-Source Public Release:** Isla is built to be shared publicly and published open-source on GitHub. Everything runs locally on your machine with transparent, auditable system integrations.

## Highlights
- **Collapsed Music Beat Visualizer:** Real-time WASAPI loopback FFT equalizer bars in the collapsed Now Playing pill, automatically tinted from album artwork.
- **Draggable Liquid Island (Notch ↔ Floating):** Drag the island freely across monitors with smooth spring/squash-and-stretch physics, gooey notch detachment, magnetic top-edge docking, and smart idle auto-hide (skips auto-hiding while floating).
- **Real Multi-AI Subscription Limits (`AI Limits`):** Live **5-hour** and **Weekly** usage meters (`% left` or `% used`), exact reset countdowns, and quiet once-per-window 80% / 100% peeks for **Antigravity**, **Claude**, and **Codex**.
- **Built-in Widgets:** General (clock, battery, watched apps & live AI session badges), Now Playing, Focus Timer, Notes, Clipboard History (with encrypted pins), Per-App Volume Mixer, Quick Launcher, Notification Inbox, AI Sessions, and AI Limits.

---

## AI Limits — Transparency & Privacy

Isla **never** reads OAuth tokens, browser cookies, keychains, or undocumented internal RPC endpoints. Every provider uses only official, documented local CLI features and files:

| Provider | How Isla Reads Real 5h & Weekly Limits | Network / Token Cost |
| :--- | :--- | :--- |
| **Antigravity (`agy`)** | Configures `statusLine` in `~/.gemini/antigravity-cli/settings.json` (`.bak` backup saved first) pointing to `Isla.Hook.exe --statusline --agent antigravity`, and runs `agy.exe models` silently (`CreateNoWindow = true`, no terminal window flash) to refresh quota into `%APPDATA%\Isla\ai-limits-cache.json`. | `$0.00` / 0 prompts |
| **Claude Code (`claude`)** | Configures `statusLine` in `~/.claude/settings.json` (`.bak` backup saved first) pointing to `Isla.Hook.exe --statusline --agent claude`, runs `claude.exe auth status` (`CreateNoWindow = true`), and when signed in queries Claude's built-in `/usage` slash command via Windows headless ConPTY inside an isolated empty folder (`%APPDATA%\Isla\claude-probe`, never touching your project folders). | `$0.00` / 0 tokens |
| **Codex** | Read-only scan of `~/.codex/sessions/**/*.jsonl` for official `rate_limits` records. | `$0.00` / local disk only |

### Process & Toggle Controls
- **No console window flashes:** All background CLI checks run hidden (`CreateNoWindow = true` or Windows headless ConPTY).
- **CLI auto-detection:** Toggles in **Settings → Widgets → AI LIMITS** are automatically disabled with an install hint (`Install Claude Code CLI` / `Install agy CLI`) when the corresponding CLI is not installed.
- **Full user control:** Turning a toggle off in **Settings → Widgets → AI LIMITS** cleanly removes Isla's `statusLine` entry (keeping a `.bak` backup, leaving any non-Isla custom `statusLine` untouched) and remembers your opt-out so startup will not re-enable it.
- **Background polling cadence:** Silent probes run on startup, when toggling a provider on, on manual Refresh (`↻`), and at most once every 2 minutes while active.

---

## Building & Testing

Requires the **.NET 10 SDK** on Windows 10 (19041+) / Windows 11.

```powershell
# Build Release
dotnet build Isla.slnx -c Release

# Run full unit & hygiene test suite
dotnet test Isla.slnx -c Release
```

The built app and companion hook executable are output side-by-side in:
`src/Isla/bin/Release/net10.0-windows10.0.19041.0/` (`Isla.exe` and `Isla.Hook.exe`).

## Roadmap & License
- See [docs/product-roadmap.md](docs/product-roadmap.md) for the open-core roadmap and release milestones.
- Licensed under the [MIT License](LICENSE).
