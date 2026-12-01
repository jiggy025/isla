# Merge the AI Sessions page into General

**Date:** 2026-12-01
**Status:** Draft, awaiting approval

## Why

The AI Sessions page and General's Claude tile show the **same sessions**
(`GeneralSpaceViewModel` reads `ClaudeCodeWidgetViewModel.Sessions` directly).
Jiggy found the overlap confusing ("I don't know what is their difference"), and
the AI Sessions page itself looks generic. Its only extras over the General tile
are showing *working* sessions and keeping history, while it lacks General's
**Open** (jump to the window). One page should own this.

## Goals

- **One place for AI sessions:** General's per-app tile (Claude, Antigravity…).
- General's tile list also shows **working** sessions, not only "needs you" and "finished".
- Every session row can **Open** its window.
- The **AI Sessions page is removed** from the page list (11 pages become 10).
- **Alerts keep working exactly as today:** the pill switching to "Claude needs you"
  (priority 100), the peek, and the chime.

## Non-goals

- No redesign of General's tile grid itself.
- No new agent logos or colours (a possible follow-up).
- No change to how hooks report sessions (`Isla.Hook`, `ClaudePipeServer`).

## Anti-goals (a failure even if it "works")

- Removing the page also silently removes the pill/peek/chime alerts.
- Someone who had switched the AI Sessions page **off** suddenly starts getting alerts.
- Clicking the "Claude needs you" pill opens nothing, or the wrong page.

## Key finding

`ClaudeCodeWidgetViewModel` is both a **page** and the **alert engine**
(`IPeekSource`, `IsActive` + `Priority = ClaudeNeedsYou`, `PlayChime`). Today the
island only lets *visible pages* drive the pill and peeks, and `App` ties
`IsAlertingEnabled` to the page being enabled. So the engine must keep running
without a page.

## Approaches

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Remove the page; fold working sessions + Open into General's tile; keep the engine as a page-less widget | One place, fewer pages, nothing to explain. General's list gets a little longer for heavy AI users. |
| B | Keep both: General = "needs you" badge only; AI Sessions = a rich live dashboard (agent identity, progress, completed count) | Distinct jobs, but much more to build and maintain; the page count stays at 11. |

Jiggy asked for a recommendation and went with **A**.

## Design

### 1. Page-less widgets (island)
- `IWidget` gains `bool HasPage => true` (a C# default interface member, so existing
  widgets don't change). `ClaudeCodeWidgetViewModel` returns `false`.
- `IslandViewModel`: page-less widgets **never appear in `Widgets`** (no dot, no page),
  but stay eligible for the **collapsed pill** and **peeks** while they're enabled.
- Clicking the pill or a peek owned by a page-less widget opens the **General**
  page (`WidgetIds.Clock`), and General opens that app's tile list.
  If General is switched off, it opens the first page.

### 2. General's tile list (General Space)
- The list for an AI app tile shows **working** sessions too, in this order:
  needs you → working → finished (unread).
- Row text: `"{Project} · Needs you"`, `"{Project} · Working"`, `"{Project} · Finished"`,
  with the session's detail line underneath when it isn't redundant.
- **Working rows don't count toward the red badge** (the badge still means
  "something for you to look at").
- **Temporary tiles** *(added during planning)*: General only builds tiles for the apps
  you picked (max 6), so an agent you never added would have nowhere to show its
  sessions. While an agent has any listed session, General shows a temporary tile for
  it. It's not saved to settings, it doesn't use one of the 6 slots, and it disappears
  once its list is empty.
- A tile opens its list whenever it has **any** listed session, including only working
  ones (today it only opens on a red badge).
- Each AI session row gets **Open**, which jumps to that session's window
  (`IRecentAppsTracker.FindBestClaudeHostWindow(projectName)`, already used by
  the tile's Open). The tile-level Open stays.

### 3. Settings and migration
- "AI Sessions" leaves the **Widgets** page list.
- A new setting, **"AI session alerts"** (pill + peek + chime), lives next to the AI
  options. `AppSettings.AiSessionAlerts` (bool).
- **Migration:** if an existing `settings.json` has the `claude` widget **disabled**,
  `AiSessionAlerts` starts **off**; otherwise **on**. The `claude` entry is then
  dropped from `Widgets` by `NormalizeWidgets`.
- `App` sets `claude.IsAlertingEnabled = settings.AiSessionAlerts` (instead of
  "page enabled").
- Onboarding: the *Everyday* profile turns `AiSessionAlerts` off (today it hides the
  `claude` page); *AI Power Tools* turns it on.

### 4. Removed
- `ClaudeExpandedView.xaml(.cs)` and its `ClaudeCodeWidgetViewModel.Expanded`
  template. The collapsed and peek views stay (the pill and peek still use them).

## Left to the builder
- The exact row layout and spacing in General's list (follow the existing rows).
- How the module host's dynamic widgets are affected (they keep `HasPage = true`).
- Test names and structure.
