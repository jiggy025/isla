# Real Multi-AI Subscription Limits Widget Design (v2)

**Date:** 2026-11-29  
**Project:** Isla (`src/Isla`, `src/Isla.Hook`)  
**Scope:** Replace local token/turn budget estimates with real **5-hour & Weekly subscription `%` and exact reset times** sourced strictly from official, documented local channels: Claude Code `statusLine`, Antigravity CLI `statusLine`, and Codex local session `rate_limits`.

---

## 1. Data Flow & Official Sources

1. **Claude Code (`~/.claude/settings.json` → official `statusLine`):**
   - Configured safely via `StatusLineMerger` (with `.bak` backup) as `"<Isla.Hook.exe>" --statusline --agent claude`.
   - Parses official `stdin` JSON `rate_limits.five_hour` (`used_percentage`, `resets_at`) and `rate_limits.seven_day` (`used_percentage`, `resets_at`) plus `model.display_name`.
   - Persists the snapshot into `%APPDATA%\Isla\ai-limits-cache.json`, sends a lightweight `"hook_event_name":"RateLimitsUpdated"` frame over the `isla` named pipe for instant UI update, prints a concise TUI line (e.g. `5h 45% · 7d 14%`), and always exits `0`.

2. **Antigravity CLI (`~/.gemini/antigravity-cli/settings.json` → official `statusLine`):**
   - Configured safely via `StatusLineMerger` (with `.bak` backup) as `"<Isla.Hook.exe>" --statusline --agent antigravity` (`enabled: true`).
   - Parses official `stdin` JSON `quota` (supporting `remaining_fraction` / `used_percentage`, `reset_time` ISO-8601 / `reset_in_seconds` / `resets_at` Unix epoch across 5h/short-term and weekly/long-term buckets or top-level `rate_limits`), updates `%APPDATA%\Isla\ai-limits-cache.json`, pings the `isla` pipe, prints a concise TUI line, and always exits `0`.

3. **Codex (`~/.codex/sessions/**/*.jsonl`):**
   - Reads official `rate_limits.primary` (`5h`, `used_percent`, `resets_at`) and `rate_limits.secondary` (`7d`, `used_percent`, `resets_at`) + `plan_type` automatically with zero setup.

4. **Automatic Window Expiration:**
   - Every cached or log-read window carries an exact `ResetsAt` UTC timestamp. Whenever `now >= ResetsAt`, Isla automatically resets displayed usage to `0%` used (`100% left`) with `"Ready"` / `"Starts with your first message"` instead of showing stale percentages from an expired window.

---

## 2. UI & Settings Design

- **Expanded View (`AiLimitsExpandedView.xaml`, `400×200`):**
  - Compact header (`Updated HH:mm` + Refresh button) over scrollable provider cards (`Antigravity`, `Claude`, `Codex`).
  - Each card mirrors the native usage popovers:
    - Provider title + subtle plan/model badge (or quiet `"Connect in Settings"` / `"Waiting for CLI session"` note when no live snapshot has arrived yet).
    - Two stacked full-width rows: **5h limit** and **Weekly limit**, each showing label, exact reset text (`Resets in 3h 18m`, `Resets Tue 4:00 AM`, or `Ready`), bold percentage (`64% left` or `36%`), and a crisp 4 px rounded progress bar color-coded by severity (green/foreground → amber at ≥ 80% used → red at 100% used).
- **Peek View (`AiLimitsPeekView.xaml`, `340×64`):**
  - Quiet once-per-window peek when any live provider crosses **80%** used (amber) or **100%** used (red), suppressing startup peeks.
- **Settings (`AppSettings.AiLimits`, `SettingsViewModel`, `SettingsWindow.xaml` → Widgets tab):**
  - `LimitPeeksEnabled` (`bool`, default `true`)
  - `ShowRemainingPercent` (`bool`, default `true` — `"64% left"` vs `"36%"` used)
  - One-click toggles to connect/disconnect **Claude Code statusLine** (`~/.claude/settings.json`) and **Antigravity CLI statusLine** (`~/.gemini/antigravity-cli/settings.json`) safely with `.bak` backups.
