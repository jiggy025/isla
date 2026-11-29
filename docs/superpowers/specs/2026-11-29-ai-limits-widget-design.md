# Multi-AI Daily & Weekly Limits Widget Design

**Date:** 2026-11-29  
**Project:** Isla (`src/Isla`)  
**Scope:** Standalone `AI Limits` widget (`WidgetIds.AiLimits = "ai-limits"`) tracking multiple AI providers via local log telemetry and persisted hook/manual turns, with once-per-window 80%/100% visual peeks and live Settings budget configuration.

---

## 1. Architecture & Data Models (`src/Isla/Widgets/AiLimits/`)

### 1.1 Core Models & Interfaces (`AiUsageModels.cs`)
- `enum UsageAlertLevel { Normal, Warning, Reached }` (`< 80%` → `Normal`, `80..99.99%` → `Warning`, `>= 100%` → `Reached`)
- `sealed record UsageWindow(string Label, double Percent, string SummaryText, string ResetText, string WindowKey)`
  - `AlertLevel`: computed from `Percent` (`>= 100` → `Reached`, `>= 80` → `Warning`, else `Normal`).
  - `FillFraction`: `Math.Clamp(Percent / 100.0, 0.0, 1.0)`.
- `sealed record AiProviderSnapshot(string ProviderId, string DisplayName, string SourceLabel, UsageWindow Primary, UsageWindow Secondary, bool HasData, bool SupportsManualIncrement = false)`
- `interface IAiUsageProvider`
  - `string ProviderId { get; }`
  - `IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now);`
- `AiUsageFormatting`: pure formatting helpers for tokens (`"420k"`, `"1.8M"`), reset countdowns (`"resets 2h 14m"`, `"resets 3d 4h"`, `"resets Mon"`), and local day/week boundaries (`LocalDayStart`, `LocalWeekStart` starting Monday 00:00 local time).

### 1.2 Built-In Providers
1. **`ClaudeCodeUsageProvider` (`src/Isla/Widgets/AiLimits/ClaudeCodeUsageProvider.cs`):**
   - Scans `~/.claude/projects/**/*.jsonl` (injectable root directory for unit tests) modified within the last 8 days.
   - Caches parsed per-file message token summaries keyed by `(FullPath, LastWriteTimeUtc, Length)` so unchanged files cost 0 ms on refresh.
   - Parses lines with `type == "assistant"`, `timestamp`, and `message.usage` (`input_tokens + output_tokens + cache_creation_input_tokens + cache_read_input_tokens`), deduplicating streaming chunks by `message.id` (taking the max token total per `message.id`, falling back to line timestamp when `message.id` is absent).
   - Aggregates **Today** (since local midnight) and **Week** (since Monday 00:00 local time) against `AiLimitsSettings.ClaudeDailyTokens` (default `5_000_000`) and `ClaudeWeeklyTokens` (default `25_000_000`).
   - Returns `HasData = true` whenever the Claude projects directory exists (even if 0 tokens used today/this week); handles corrupt/locked files silently without throwing.

2. **`CodexUsageProvider` (`src/Isla/Widgets/AiLimits/CodexUsageProvider.cs`):**
   - Scans recent `~/.codex/sessions/**/*.jsonl` (injectable root directory for unit tests), newest files first, caching the latest `rate_limits` record per file by `(FullPath, LastWriteTimeUtc, Length)`.
   - Parses `type == "event_msg"` lines with `payload.type == "token_count"` and `payload.rate_limits` (`primary` 5-hour window + `secondary` 7-day window: `used_percent`, `window_minutes`, `resets_at` Unix epoch seconds, optional `plan_type`).
   - Automatically zeroes `used_percent` to `0` if `now >= resetsAt` and formats live reset countdowns (`resets 2h 14m` / `resets 3d 5h` / `ready`).
   - `WindowKey` uses `resets_at` Unix timestamp so crossing 80%/100% peeks once per rolling reset window.

3. **`HookActivityUsageProvider` (`src/Isla/Widgets/AiLimits/HookActivityUsageProvider.cs`):**
   - Tracks turn-based daily & weekly usage for **Antigravity** (default `50 / day`, `250 / week`) plus any custom agents configured in `AiLimitsSettings.CustomAgents`.
   - Persists compact per-agent UTC timestamps in `%APPDATA%\Isla\ai-usage.json` (injectable path for tests, pruned to 10 days, resilient to corrupt/locked files).
   - `RecordHookEvent(ClaudeHookEvent evt)` increments the matching agent on `UserPromptSubmit` (and standalone `Stop` for a session with no recent `UserPromptSubmit`), ignoring `claude` / `codex` (which have dedicated log providers) unless explicitly added as custom.
   - `IncrementManual(string agentKey, DateTimeOffset now)` and `DecrementManual(string agentKey, DateTimeOffset now)` support manual `+1` / `-1` tracking when hooks are off.
   - Emits `SupportsManualIncrement = true` so the expanded card shows a subtle `+` button on turn-based rows.

---

## 2. Widget, Views & Peek Alerts

### 2.1 `AiLimitsWidgetViewModel` (`src/Isla/Widgets/AiLimits/AiLimitsWidgetViewModel.cs`)
- `Id => WidgetIds.AiLimits` (`"ai-limits"`), `Title => "AI Limits"`, `Priority => WidgetPriority.Never`, `IsActive => false` (never takes over collapsed pill), implements `IWidget` and `IPeekSource`.
- Exposes `ObservableCollection<AiProviderRowViewModel> Providers`, `AiLimitPeekInfo? LatestPeek`, `bool IsPeekingEnabled`, `RefreshCommand`, `IncrementAgentCommand`.
- `Refresh()` reads all providers (async via `RefreshAsync()` on background thread in `App`, or synchronous `Refresh()` in unit tests), updates `Providers` in-place, and evaluates alert thresholds:
  - Tracks seen alerts in a `HashSet<string>` keyed by `$"{providerId}:{windowLabel}:{windowKey}:{level}"`.
  - First refresh (`isInitialized == false`) seeds already-crossed thresholds without peeking so startup stays quiet.
  - Subsequent refreshes raise `PeekRequested` **once per window** when any provider window newly reaches `Warning` (`>= 80%`) or `Reached` (`>= 100%`) while `IsPeekingEnabled == true` (no chime).

### 2.2 Views & Templates
- **`AiLimitsExpandedView.xaml` (`400×200`):**
  - Compact top utility row (`Updated HH:mm` + quiet Refresh icon button) over a scrollable `ItemsControl` of provider cards.
  - Each card shows: AI display name + source pill (`tokens` / `5h · 7d` / `turns`) + optional subtle `+` button on turn-based rows, followed by a 2-column grid of sleek slim progress bars (**Daily / 5h** on left, **Weekly / 7d** on right) with crisp summary + reset text.
  - Bar fill color: `{DynamicResource IslaForeground}` (`Normal`), `#FFF59E0B` (`Warning >= 80%`), `#FFEF4444` (`Reached >= 100%`).
- **`AiLimitsPeekView.xaml` (`340×64`):**
  - Colored status dot (amber for 80% warning, red for 100% limit) + provider & window headline (`"Claude Code · Daily at 84%"` or `"Codex · 5h limit reached"`) + summary/reset subtitle.
- Registered in `WidgetTemplates.xaml` (`AiLimitsWidgetViewModel.Expanded` and `AiLimitsWidgetViewModel.Peek`).

---

## 3. Settings & App Integration

- **`AppSettings.cs`:**
  - Adds `WidgetIds.AiLimits = "ai-limits"` to `WidgetIds.DefaultOrder`.
  - Adds `AiLimitsSettings AiLimits { get; set; } = new();`:
    - `bool LimitPeeksEnabled = true`
    - `long ClaudeDailyTokens = 5_000_000`
    - `long ClaudeWeeklyTokens = 25_000_000`
    - `int AntigravityDailyTurns = 50`
    - `int AntigravityWeeklyTurns = 250`
    - `List<CustomAiLimitSetting> CustomAgents = []` (`Key`, `DisplayName`, `DailyTurns`, `WeeklyTurns`)
- **`SettingsService.cs`:** Normalizes & clamps `AiLimitsSettings` (safe positive bounds, non-null lists, deduped custom agents).
- **`SettingsViewModel.cs` & `SettingsWindow.xaml`:**
  - Adds `"AI Limits"` to `WidgetNames`.
  - Adds a compact **`AI LIMITS`** card inside the **Widgets** tab with:
    - Toggle: `Peek at 80% & 100% limits`
    - Claude Code daily / weekly limit (in `M` tokens, e.g. `5` / `25`)
    - Antigravity daily / weekly turn limit (e.g. `50` / `250`)
- **`App.xaml.cs`:**
  - Instantiates `ClaudeCodeUsageProvider`, `CodexUsageProvider`, `HookActivityUsageProvider`, and `AiLimitsWidgetViewModel`.
  - Subscribes `claudePipe.EventReceived` → `hookActivityProvider.RecordHookEvent(evt)` + `aiLimits.Refresh()`.
  - Triggers async startup refresh (`_ = aiLimits.RefreshAsync()`), a lightweight 60-second `DispatcherTimer` refresh, and immediate refresh when `island.SelectedWidget == aiLimits`.
  - Gates `aiLimits.IsPeekingEnabled` on widget enabled state AND `settings.AiLimits.LimitPeeksEnabled`.
