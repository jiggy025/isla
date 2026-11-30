# Isla Product Roadmap & Open-Core Architecture

**Date:** 2026-11-29  
**Core License:** MIT ([LICENSE](../LICENSE))  
**Distribution:** Self-contained `Isla-Setup.exe` (Velopack + GitHub Releases auto-updates) + Microsoft Store (MSIX with Microsoft code signing)  
**Monetization:** Open-Core Hybrid — Free Open-Source Core + One-Time **Isla Pro** (local power features) + Optional Monthly/Yearly **Isla Pro+** (cloud/OAuth/AI features)

---

## 1. Open-Core Architecture Boundary

Isla already decouples widgets via `IWidget` (`src/Isla/Widgets/IWidget.cs`) and view lookup by convention (`"{ViewModelTypeName}.{Collapsed|Peek|Expanded}"` in `WidgetTemplates.xaml`).

### Public Open-Source Core (`jiggy025/isla`, MIT)
- Compiles and runs standalone with zero proprietary dependencies (`git clone` → `dotnet build` works cleanly).
- Exposes a clean, documented module host contract:
  - `IIslaModule` (`ModuleId`, `CreateWidgets(IslaModuleContext)`, `CreateTemplates()`, optional Settings panel descriptor, `Dispose()`).
  - `ModuleLoader` scans an optional `modules/` folder beside `Isla.exe` and safely isolates load errors.
  - Dynamic widget IDs supported in `SettingsService.NormalizeWidgets` and `SettingsViewModel` (so both `Isla.Pro` and third-party community plugins reorder and toggle just like built-in widgets).

### Private Pro Companion (`Isla.Pro`, closed-source private repo)
- Ships as `modules/Isla.Pro.dll` bundled inside official signed `Isla-Setup.exe` and Microsoft Store releases.
- Uses an offline-capable signed license token (Ed25519 JWT via Polar / LemonSqueezy / Paddle) for **Isla Pro** and authenticated cloud API sessions for **Isla Pro+**.
- Activating a license key inside Settings unlocks Pro modules instantly without reinstalling.

---

## 2. Feature Tier Split

| Tier | Pricing | Features |
| :--- | :--- | :--- |
| **Free (Open Source, MIT)** | \$0 forever | Liquid Notch ↔ Floating island physics, Collapsed Music Beat Visualizer, General (clock, battery, watched apps & live AI session badges), Focus Timer, Notes, Clipboard History (with encrypted pins), Per-App Volume Mixer, Quick Launcher, Notification Inbox, AI Sessions, basic AI Limits (Antigravity, Claude, Codex) |
| **Isla Pro (Local)** | One-time (~\$19–\$25) | **File Drop Shelf** (drag files into the notch to stash, compress, or convert), **Per-App Profiles** (auto layout/visibility rules for Gaming, Coding, Meetings), **Theme & Visualizer Packs** (acrylic/mica glass, dynamic album-art ambient glow, waveform/spectrum/ring visualizers), **AI Burn-Rate ETA** (projected cap-hit time) |
| **Isla Pro+ (Cloud)** | Monthly/Yearly (~\$4–\$5/mo, includes Pro) | **Live Calendar & Meetings in Pill** (hosted Google Calendar / Outlook OAuth: *"Standup in 3m · Join"*), **Encrypted Multi-PC Sync** (Notes, Pinned Clipboard, Launcher, Themes, Layout), **Instant Share Links** from File Drop Shelf, **Quick-Ask AI in Notch** (hotkey mini-chat & screen-snippet Q&A) |

---

## 3. Sequential Milestones

### Step 1 — Roadmap, License & Open-Core Spec *(Completed)*
- Add MIT `LICENSE` and `docs/product-roadmap.md`.

### Step 2 — Non-Developer UX Polish *(Completed)*
- **First-Run Welcome Card (`OnboardingCompleted` in `AppSettings`):**
  - 15-second guided setup on initial launch: pick **Theme & Island Shape** (Notch vs. Floating), choose **Usage Profile** (*Everyday* vs. *AI Power Tools*), and toggle **Start with Windows**.
  - Hide developer-focused widgets (`AI Sessions`, `AI Limits`) by default for Everyday users unless they opt in or already have `claude` / `agy` / Codex installed locally.
- **Zero-Terminal Guided Actions on AI Cards:**
  - Replace plain-text CLI hints (`Install Claude Code CLI`, `Install agy CLI`, `Sign in: claude auth login`) with clickable **Set up / Sign in** action buttons right inside the card and Settings so users never have to open PowerShell manually.
- **Explicit Background Refresh Control:**
  - Add an explicit **"Auto-refresh AI limits in background"** toggle in Settings → Widgets → AI LIMITS for full transparency in public builds.

### Step 3 — Independent `.exe` Installer & Microsoft Store Packaging *(Completed)*
- Self-contained `win-x64` publish script + GitHub Actions release pipeline.
- **Velopack** packaging → single-click `Isla-win-Setup.exe` (bundles .NET 10 runtime, installs to `%LOCALAPPDATA%\Isla` with no UAC prompt, silent GitHub Releases auto-updates, clean uninstaller).
- **Microsoft Store** MSIX packaging & visual assets (automatic Microsoft code signing = zero Windows SmartScreen warnings + built-in Store updates).

### Step 4 — Open-Core Extension Host (`IIslaModule`) *(Completed)*
- Implement `IIslaModule`, `IslaModuleContext`, `ModuleLoader`, and dynamic widget registration in `SettingsService` & `SettingsViewModel` with full unit test coverage.
- Document plugin authoring in `docs/modules.md` so community developers can also build free widgets.

### Step 5 — Flagship File Drop Shelf & Public Launch Kit *(Completed)*
- Built the flagship **File Drop Shelf** widget (`WidgetIds.Shelf`, `ShelfExpandedView`, `FileShelfStore`) with drag-in from Explorer, smart `IFileDropTarget.CanAccept` routing (files → Shelf, URLs → Launcher), real Windows shell icons, and native OLE drag-out (per-tile or **Drag all**).
- Upgraded `README.md`, added GitHub Pages landing page (`docs/index.html`), and created `docs/launch-playbook.md` for the `v1.0.0` release.
