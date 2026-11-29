# Step 2: Non-Developer UX Polish Design

**Date:** 2026-11-29  
**Goal:** Make Isla immediately friendly for everyday non-technical Windows users while eliminating terminal steps for AI Limits setup and giving public open-source users explicit control over background CLI probes.

## 1. First-Run Welcome Setup (`OnboardingWindow`)
- `AppSettings.OnboardingCompleted` (`bool`, default `false` on fresh install).
- **Upgrade-safe:** Existing `settings.json` files without `"OnboardingCompleted"` automatically normalize to `OnboardingCompleted = true` so current users are not interrupted.
- Single-screen frameless dark welcome card (`~460×520`) opened on first launch (and re-openable from Settings → General):
  1. **Look & Shape:** `Notch` vs `Floating` pills + `ThemeColors.Presets` circular swatches updating the live island immediately.
  2. **Usage Profile:** **Everyday** (hides `AI Sessions` and `AI Limits` so non-devs never see CLI prompts) vs **AI Power Tools** (pre-selected automatically only if `claude`, `agy`, or `~/.codex/sessions` is already present on the PC).
  3. **Start with Windows** toggle + **Get Started** button.

## 2. Zero-Terminal Guided Actions on AI Limits
- Replace dead-end status text when `!HasData` with a crisp clickable action pill on each card:
  - CLI not installed → **`Install`** (opens official docs/download page in browser)
  - CLI installed, `statusLine` off → **`Enable`** (connects `statusLine` with `.bak` backup + runs silent probe in 1 click)
  - Claude CLI installed & enabled, signed out → **`Sign in`** (runs `claude auth login` browser OAuth flow in 1 click, then probes `/usage` automatically)

## 3. Explicit Background Refresh Toggle
- `AppSettings.AiLimits.BackgroundProbeEnabled` (`bool`, default `true`), surfaced in **Settings → Widgets → AI LIMITS** as **"Auto-refresh in background"**.
- When OFF, Isla never spawns `agy.exe` or `claude.exe` on startup, timer, or expand — only reading passive cache/log files unless the user clicks Refresh (`↻`).
