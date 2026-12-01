# Merge AI Sessions into General Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remove the AI Sessions page. Show working, needs-you and finished sessions in General's per-app tile lists, and keep the pill, peek and chime alerts working.

**Architecture:**
- `ClaudeCodeWidgetViewModel` stays as a **page-less widget**: no page or dot, but still allowed to own the collapsed pill and to peek.
- `IslandViewModel` gets an "alert-only" widget set next to the page list. Opening a page-less widget redirects to the General page and raises an event.
- App reacts to that event by telling General to open the right agent's tile list.
- Settings replace the page toggle with an `AiSessionAlerts` switch, migrated from the old page setting.

**Tech Stack:** C# / .NET 10 / WPF, CommunityToolkit.Mvvm, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-01-merge-ai-sessions-into-general-design.md`

## Global Constraints

- Branch `feat/ai-sessions-into-general` in `D:\Jiggy_Files\Isla`. Hand-written `SetProperty`, no MVVM source generators.
- `WidgetIds.Claude` (`"claude"`) stays as a constant: the widget's `Id`, the pipe agent and old settings files all use it. It is only removed from `WidgetIds.DefaultOrder`, the page list.
- Alerts must keep exactly today's behaviour: pill priority `WidgetPriority.ClaudeNeedsYou`, `PeekRequested`, chime via `ISoundPlayer.PlayChime` (only when alert sound is on).
- **Migration:** an existing `"claude"` widget entry with `Enabled: false` means `AiSessionAlerts = false`. Otherwise it's true.
- Working sessions never count toward a tile's red badge.
- Every new XAML is UTF-8. `XamlHygieneTests` must stay green.
- Commit after every task. Messages end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **Upgrading with the AI Sessions page switched off:** alerts stay off, and nothing peeks or chimes. Test → Task 1 (`Old_disabled_claude_page_migrates_to_alerts_off`).
2. **An agent that isn't one of your General apps:** a temporary tile appears while it has sessions, and doesn't use one of the 6 slots. Test → Task 4 (`Agent_not_in_general_apps_gets_temporary_tile`).
3. **Clicking the "needs you" pill while the General page is switched off:** the island opens on the first page and doesn't crash. Test → Task 2 (`Opening_pageless_widget_falls_back_to_first_page_without_general`).
4. **A tile with only working sessions:** clicking it opens the list, and the red badge stays hidden. Test → Task 4 (`Working_only_tile_opens_list_without_badge`).
5. **Alerts switched off:** the Claude widget never takes the pill and never peeks. Test → Task 2 (`Alert_only_widget_is_ignored_when_not_enabled`).

---

### Task 1: Settings: `AiSessionAlerts` and dropping the page

**Files:** Modify `src/Isla/Settings/AppSettings.cs`, `src/Isla/Settings/SettingsService.cs`. Test: `tests/Isla.Tests/SettingsServiceTests.cs`.

**Interfaces — Produces:**
- `AppSettings.AiSessionAlerts` (`bool?`, JSON-serialised). It is null only in old files. After `Load` it is always non-null.
- `WidgetIds.DefaultOrder` without `Claude`.

- [ ] **Step 1: Tests.**
  - `New_settings_have_ai_session_alerts_on_and_no_claude_page`: missing file → `AiSessionAlerts == true`, and `Widgets` has no `"claude"`.
  - `Old_disabled_claude_page_migrates_to_alerts_off`: `{"Widgets":[{"Id":"claude","Enabled":false}]}` → `false`, `"claude"` dropped.
  - `Old_enabled_claude_page_migrates_to_alerts_on`: `{"Widgets":[{"Id":"claude","Enabled":true}]}` → `true`.
  - `Explicit_alerts_value_wins_over_old_page_entry`: `{"AiSessionAlerts":false,"Widgets":[{"Id":"claude","Enabled":true}]}` → `false`.
- [ ] **Step 2: Run** `dotnet test --filter SettingsServiceTests` → the new tests FAIL.
- [ ] **Step 3: Implement.** In `Normalize`, before `NormalizeWidgets`: if `AiSessionAlerts` is null, set it from the input's `"claude"` entry (`Enabled`), or `true` if there's no entry. `NormalizeWidgets` then drops `"claude"` because it's no longer in `DefaultOrder`.
- [ ] **Step 4: Run** `dotnet test` → all green. Fix any existing tests that counted `DefaultOrder` (update the expected lists only).
- [ ] **Step 5: Commit** — `feat(settings): replace AI Sessions page toggle with AiSessionAlerts (migrated)`

---

### Task 2: Island: page-less, alert-only widgets

**Files:** Modify `src/Isla/Widgets/IWidget.cs`, `src/Isla/Island/IslandViewModel.cs`. Test: `tests/Isla.Tests/IslandViewModelTests.cs`.

**Interfaces — Produces:**
- `IWidget.HasPage` — `bool HasPage => true;` (a default interface member).
- `IslandViewModel.SetVisibleWidgets(IReadOnlyList<string> pageIds, IReadOnlyList<string>? alertOnlyIds = null)`:
  - Widgets with `HasPage == false` never enter `Widgets`, even if listed in `pageIds`.
  - Ids in `alertOnlyIds` are eligible for the pill and peeks.
- `IslandViewModel.PagelessTargetId` (`string`, default `WidgetIds.Clock`).
- `event EventHandler<IWidget>? PagelessWidgetOpened`, raised after expanding because of a page-less widget, with that widget as the argument.

- [ ] **Step 1: Tests** (`FakeWidget` gets an optional `hasPage` parameter).
  - `Pageless_widget_never_becomes_a_page`
  - `Alert_only_widget_takes_the_pill_by_priority`: a page-less priority-100 widget that's active and alert-only beats an active clock.
  - `Alert_only_widget_is_ignored_when_not_enabled`: not in `alertOnlyIds` → doesn't take the pill, and a peek is ignored.
  - `Alert_only_widget_can_peek`
  - `Opening_pageless_widget_selects_general_and_raises_event`: from the collapsed pill and from a peek → `SelectedWidget.Id == "clock"`, and the event fires once with that widget.
  - `Opening_pageless_widget_falls_back_to_first_page_without_general`
- [ ] **Step 2: Run** `dotnet test --filter IslandViewModelTests` → FAIL.
- [ ] **Step 3: Implement.**
  - Keep a private `HashSet<IWidget> alertOnly`. `RecomputeCollapsedWidget` and `Peek` consider `Widgets ∪ alertOnly`.
  - In `Expand`, when the source (`PeekWidget` or `CollapsedWidget`) has `HasPage == false`: select `PagelessTargetId`, or index 0 if it's missing. Then `SetState(Expanded)`, then raise `PagelessWidgetOpened`.
  - The existing single-argument call sites keep compiling thanks to the optional parameter.
- [ ] **Step 4: Run** `dotnet test` → green.
- [ ] **Step 5: Commit** — `feat(island): support page-less widgets that only drive the pill and peeks`

---

### Task 3: Claude widget becomes page-less

**Files:** Modify `src/Isla/Widgets/Claude/ClaudeCodeWidgetViewModel.cs`, `src/Isla/Island/WidgetTemplates.xaml`. Delete `src/Isla/Widgets/Claude/ClaudeExpandedView.xaml(.cs)`. Test: `tests/Isla.Tests/ClaudeCodeWidgetViewModelTests.cs`.

**Interfaces — Produces:**
- `ClaudeCodeWidgetViewModel.HasPage => false`.
- `string? FocusAgentKey`: the `AgentKey` of the most recently updated NeedsYou session, else of the most recently updated session, else null.

- [ ] **Step 1: Tests:** `Claude_widget_has_no_page`, `FocusAgentKey_prefers_newest_needs_you_session`, `FocusAgentKey_is_null_without_sessions`.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** Also remove the `ClaudeCodeWidgetViewModel.Expanded` template and the view files. Keep the Collapsed and Peek templates.
- [ ] **Step 4: Run** `dotnet test` (including `XamlHygieneTests` and the smoke tests) → green.
- [ ] **Step 5: Commit** — `refactor(claude): make the AI sessions widget page-less`

---

### Task 4: General lists working sessions, and adds temporary tiles

**Files:** Modify `src/Isla/Widgets/General/GeneralSpaceViewModel.cs`, `GeneralSpaceTileViewModel.cs`, `GeneralPeekItemViewModel.cs`. Test: `tests/Isla.Tests/GeneralSpaceViewModelTests.cs`.

**Interfaces — Produces:**
- `GeneralPeekItemViewModel.FromClaudeSession` handles `Working` → title `"{Project} · Working"`, `IsUrgent = false`.
- `GeneralSpaceTileViewModel`:
  - `BadgeCount` = needs-you sessions + unread finished sessions + notifications (no working sessions).
  - New `bool HasListItems` (any peek item).
  - New `bool IsTemporary`.
- `GeneralSpaceViewModel.OpenAgentList(string agentKey)`: sets `PeekingTile` to that agent's tile if it has list items, and returns `bool`.

- [ ] **Step 1: Tests** (reuse the file's existing fakes for the Claude widget, notifications and recent apps).
  - `Working_sessions_are_listed_after_needs_you`: order is needs you → working → finished.
  - `Working_only_tile_opens_list_without_badge`: `HasBadge` false, `HasListItems` true; `ClickTileCommand` sets `PeekingTile`.
  - `Agent_not_in_general_apps_gets_temporary_tile`: Claude isn't watched and has a working session → a tile with `IsTemporary`. It's not counted against `MaxTiles` (the Add tile is still present when 5 apps are watched), and it's not saved in `GeneralApps`.
  - `Temporary_tile_disappears_when_sessions_are_cleared`
  - `OpenAgentList_opens_that_agents_list`, and it returns false for an unknown agent.
  - `Peeking_tile_stays_open_while_only_working_sessions_remain` (replaces the `HasBadge` check after a rebuild).
- [ ] **Step 2: Run** `dotnet test --filter GeneralSpaceViewModelTests` → FAIL.
- [ ] **Step 3: Implement.**
  - `MergeAiSessions` adds working sessions to the list, and creates a temporary `TileDraft` for an unwatched agent with any listable session. It uses the agent's display name, and the icon from recent apps if there is one.
  - `ClickTile` uses `HasListItems`.
  - The rebuild keeps `PeekingTile` while `HasListItems`.
  - Sorting is unchanged: badge first, then working.
- [ ] **Step 4: Run** `dotnet test` → green.
- [ ] **Step 5: Commit** — `feat(general): list working AI sessions and show temporary tiles for unlisted agents`

---

### Task 5: Settings UI, onboarding and App wiring

**Files:** Modify `src/Isla/Settings/SettingsViewModel.cs`, `src/Isla/Settings/SettingsWindow.xaml`, `src/Isla/Onboarding/OnboardingViewModel.cs`, `src/Isla/App.xaml.cs`. Tests: `SettingsViewModelTests.cs`, `OnboardingViewModelTests.cs`.

**Interfaces:**
- Consumes: Tasks 1–4.
- Produces: `SettingsViewModel.AiSessionAlerts` (`bool`), which writes the setting and applies.

- [ ] **Step 1: Tests.**
  - `Ai_session_alerts_toggle_writes_setting_and_applies`
  - `Widget_list_has_no_ai_sessions_row`
  - Onboarding: `Everyday_profile_turns_ai_session_alerts_off`, `Ai_tools_profile_turns_ai_session_alerts_on`. These replace the `WidgetIds.Claude` widget assertions.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.**
  - **Settings window:** add a checkbox "Alert me when an AI session needs me (pill, peek and sound)" under the existing **AI LIMITS** group, retitled **AI**, bound to `AiSessionAlerts`.
  - **SettingsViewModel:** remove the `[WidgetIds.Claude] = "AI Sessions"` name entry.
  - **App.ApplySettings:** call `island.SetVisibleWidgets(pages, s.AiSessionAlerts == true ? [WidgetIds.Claude] : [])` and set `claude.IsAlertingEnabled = s.AiSessionAlerts == true`.
  - **App:** subscribe `island.PagelessWidgetOpened += (_, w) => { if (w == claude && claude.FocusAgentKey is { } k) general.OpenAgentList(k); }`.
- [ ] **Step 4: Run** `dotnet test` → green. Build Release → 0 warnings.
- [ ] **Step 5: Commit** — `feat: AI session alerts setting, onboarding and app wiring`

---

### Task 6: Install and check on Jiggy's PC

- [ ] **Step 1: Build and install.** `scripts/pack-release.ps1 -Version 1.0.2 -SkipTests`, run `releases\Isla-win-Setup.exe`, then confirm Isla runs and there's no `error.log`.
- [ ] **Step 2: Check by hand** (Jiggy):
  1. There's no AI Sessions page, and there are 10 dots.
  2. Start a Claude Code task: General's Claude tile shows a working dot, and clicking it lists "· Working".
  3. When Claude needs you: the pill shows "Claude needs you", it peeks and chimes, and clicking it opens General on Claude's list.
  4. With Claude not in General apps, a temporary tile appears while a session exists.
  5. Settings → AI: switch the alerts off, and no pill, peek or chime appears.
- [ ] **Step 3:** Fix anything found (TDD), commit each fix.
