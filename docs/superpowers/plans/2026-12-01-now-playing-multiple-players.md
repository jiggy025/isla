# Now Playing: Several Players Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** With several media apps open, Isla shows the one that's playing and lets you switch between them.

**Architecture:** A pure, stateful `MediaSessionChooser` decides which app is shown from (sessions + playing state, Windows' current id, the user's pin). `WindowsMediaSource` feeds it from every session's play/pause events and follows its answer; `IMediaSource` gains `Players` and `Select`. The view model turns `Players` into a switcher row shown when there are 2+.

**Tech Stack:** C#/.NET 10 WPF, CommunityToolkit.Mvvm, xUnit, WinRT GSMTC.

**Spec:** `docs/superpowers/specs/2026-12-01-now-playing-multiple-players-design.md`

## Global Constraints
- Builds on branch `feat/now-playing-browser-media` (uses `ShellMediaAppLookup` / the VM's app-info cache).
- Hand-written `SetProperty`; no source generators. `Changed` always fires on the UI thread.
- Every WinRT call stays guarded as today (apps close mid-call).

## Review Focus
1. The chosen app closes while another is paused → show the paused one (not "nothing playing").
2. A pin on an app that then closes → automatic choice resumes; no stale pin when it reopens.
3. Rapid play/pause events from two apps → no flip-flopping between them while both play.
4. Switching apps resets title/art immediately (no art from the previous app shown with the new title).
5. With exactly one session, no switcher row appears.

---

### Task 1: The chooser

**Files:** Create `src/Isla/Widgets/NowPlaying/MediaSessionChooser.cs`. Test: `tests/Isla.Tests/MediaSessionChooserTests.cs`.

**Interfaces — Produces:**
- `public readonly record struct MediaSessionState(string AppId, bool IsPlaying);`
- `public sealed class MediaSessionChooser { string? Choose(IReadOnlyList<MediaSessionState> sessions, string? windowsCurrentId); void Pin(string appId); string? PinnedId { get; } }`
- Rules: drop the pin if its app is gone, or if a *different* app went paused→playing since the last `Choose` (state remembered between calls); pinned app wins if present; else Windows' current if playing → first playing → Windows' current (if present) → first → null. A newly appearing session that is already playing counts as "started playing".

- [ ] **Step 1: Tests**
  - `Windows_current_wins_while_playing`
  - `Playing_app_wins_over_paused_windows_current`
  - `Paused_current_is_kept_when_nothing_plays`
  - `Pin_wins_over_a_playing_app`
  - `Pin_is_dropped_when_another_app_starts_playing`
  - `Pin_is_dropped_when_its_app_closes`
  - `Both_playing_keeps_windows_current` (no flip-flop on repeated calls)
  - `No_sessions_is_null`
- [ ] **Step 2: Run** `dotnet test --filter MediaSessionChooserTests` → FAIL.
- [ ] **Step 3: Implement.** **Step 4: Run** → PASS. **Step 5: Commit** `feat(now-playing): choose the playing app when several have media`.

### Task 2: Source, view model and switcher

**Files:** Modify `MediaSnapshot.cs` (`IMediaSource`), `WindowsMediaSource.cs`, `NowPlayingWidgetViewModel.cs`, `NowPlayingExpandedView.xaml`. Create `src/Isla/Widgets/NowPlaying/MediaPlayerChoice.cs`. Test: `NowPlayingWidgetViewModelTests.cs` (extend `FakeMediaSource` with `Players` + `Select`).

**Interfaces:**
- Consumes: Task 1's `MediaSessionChooser`, `MediaSessionState`.
- Produces: `IMediaSource.Players` (`IReadOnlyList<MediaPlayerInfo>`), `void Select(string appId)`; `public sealed record MediaPlayerInfo(string AppId, string AppName, bool IsPlaying);`
- VM: `ObservableCollection<MediaPlayerChoice> Players`, `bool HasMultiplePlayers`, `IRelayCommand<MediaPlayerChoice> SelectPlayerCommand`. `MediaPlayerChoice` (ObservableObject): `AppId`, `Name` (looked-up name, else `AppName`), `Icon`, `IsSelected` (= `Current.AppId`), `IsPlaying`.

- [ ] **Step 1: Tests** (fake source)
  - `Switcher_hidden_with_one_player`
  - `Switcher_lists_players_with_names_icons_and_selection` (Edge via the lookup fake + Spotify)
  - `Selecting_a_player_calls_source_select`
  - `Players_update_in_place_when_play_state_changes` (same `MediaPlayerChoice` instances, `IsPlaying` flips)
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.**
  - `WindowsMediaSource`: subscribe `PlaybackInfoChanged` on every session (track them in a dictionary keyed by AppId, re-synced on `SessionsChanged`); on any change build `MediaSessionState`s, call `chooser.Choose(..., GetCurrentSession()?.SourceAppUserModelId)`, `AttachTo` the chosen session, refresh with `readArt: true` when the chosen app changed (and clear `cachedArt`), publish `Players`. `Select` pins then re-chooses.
  - VM rebuilds `Players` only when the set of AppIds changes, else updates items in place.
  - Expanded view: a centred row of 22 px icon buttons under the play controls, visible on `HasMultiplePlayers`; selected one on a subtle filled background; a 4 px dot for `IsPlaying`; tooltip `Name`.
- [ ] **Step 4: Run** `dotnet test` → green; Release build 0 warnings. **Step 5: Commit** `feat(now-playing): switch between media apps`.

### Task 3: Install and check on Jiggy's PC
- [ ] Pack the next version, install. Spotify + a Facebook video in Edge: start both → switcher shows both; pause Edge while Spotify plays → Isla shows Spotify; pick Edge → buttons control Edge until another app starts playing.
- [ ] Final review (fresh reviewer, most capable model), fixes per the executing-plans rules, then merge on Jiggy's OK.
