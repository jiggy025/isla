# Now Playing: Media Without Details Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Media that sends no details (e.g. a Facebook video in Edge) shows "Facebook / Microsoft Edge" with Edge's icon, not "(1) Facebook · MSEdge" with a music note.

**Architecture:** The view model cleans the title and builds the source line (pure, unit-tested). App name and icon come from an injected lookup (`Func<string, MediaAppInfo?>`), whose Windows implementation asks the shell for `shell:AppsFolder\<id>` (or the running `.exe`), cached per id. Views show album art, else the app icon, else the music note.

**Tech Stack:** C#/.NET 10 WPF, CommunityToolkit.Mvvm, xUnit, shell COM interop (`SHCreateItemFromParsingName`, `IShellItemImageFactory`).

**Spec:** `docs/superpowers/specs/2026-12-01-now-playing-browser-media-design.md`

## Global Constraints
- Isla stays offline: no network calls.
- Album art always wins over the app icon; beat-bar accent colour comes from album art only.
- Hand-written `SetProperty` properties (no source generators); every views' resources must pass the existing XAML hygiene tests.

## Review Focus
1. Counter-only changes ("(1) Facebook" → "(2) Facebook") must not trigger a new-track peek.
2. A title that is only a counter ("(3)") must not become empty: fall back to the app name.
3. Unknown/uninstalled app ids (`Spotify.exe` not running, uninstalled Store app) → no crash, trimmed name, music note.
4. Switching from a no-art browser video to a track with art must show the art (and back to the icon).
5. The lookup runs once per app id (cached), not on every media update.

---

### Task 1: Clean titles and the source line

**Files:** Create `src/Isla/Widgets/NowPlaying/MediaTitles.cs`. Modify `NowPlayingWidgetViewModel.cs`, `NowPlayingExpandedView.xaml`. Test: `tests/Isla.Tests/MediaTitlesTests.cs`, `NowPlayingWidgetViewModelTests.cs`.

**Interfaces — Produces:** `MediaTitles.Clean(string title) -> string`; `NowPlayingWidgetViewModel.SourceLineText` (`"{artist}  ·  {app}"`, or just `"{app}"` with no artist).

- [ ] **Step 1: Tests**
  - `MediaTitlesTests` (Theory): `"(1) Facebook"→"Facebook"`, `"(12+) Facebook"→"Facebook"`, `"Song (Live)"→"Song (Live)"`, `"(1)"→""`, `""→""`.
  - `Title_drops_unread_counter_and_falls_back_to_app_when_only_a_counter`.
  - `Counter_change_is_not_a_new_track` (`"(1) Facebook"` → `"(2) Facebook"`: no `PeekRequested`).
  - `Source_line_has_no_separator_without_artist` (`""`/`"MSEdge"` → `"MSEdge"`; `"Artist"`/`"Spotify"` → `"Artist  ·  Spotify"`).
- [ ] **Step 2: Run** `dotnet test --filter "MediaTitlesTests|NowPlayingWidgetViewModelTests"` → FAIL.
- [ ] **Step 3: Implement.** `Clean` strips a leading `^\(\d+\+?\)\s*` and trims. `Apply` uses the cleaned title for `TitleText` and `CollapsedText`; `OnSourceChanged` compares cleaned titles. Expanded view's artist/app `TextBlock` binds `SourceLineText`.
- [ ] **Step 4: Run** `dotnet test` → green. **Step 5: Commit** `fix(now-playing): drop unread counters and the stray separator`.

### Task 2: App name and icon from Windows

**Files:** Create `src/Isla/Widgets/NowPlaying/MediaAppInfo.cs` (record + `ShellMediaAppLookup`). Modify `MediaSnapshot.cs` (add `string AppId = ""` as the last parameter), `WindowsMediaSource.cs` (fill `AppId`), `NowPlayingWidgetViewModel.cs`, the three NowPlaying views, `App.xaml.cs`. Test: `NowPlayingWidgetViewModelTests.cs`.

**Interfaces — Produces:**
- `public sealed record MediaAppInfo(string? DisplayName, ImageSource? Icon);`
- `public static class ShellMediaAppLookup { public static MediaAppInfo? Lookup(string appId); }`: tries `shell:AppsFolder\{appId}`, then (id ends in `.exe`) the main-module path of a running process with that name; returns display name (`SIGDN_NORMALDISPLAY`) and a 96 px frozen icon via `IShellItemImageFactory.GetImage`; null when neither resolves; never throws.
- VM ctor gains optional `Func<string, MediaAppInfo?>? appInfoFor` (default `_ => null`), cached in a `Dictionary<string, MediaAppInfo?>` per AppId.
- VM properties: `AppIcon` (`ImageSource?`), `ShowAppIcon` (`Art is null && AppIcon is not null`), `ShowPlaceholder` (`Art is null && AppIcon is null`). `AppName` = lookup name, else `s.AppName`.

- [ ] **Step 1: Tests**
  - `App_name_and_icon_come_from_lookup` (fake returns `"Microsoft Edge"` + image for `"MSEdge"`): `AppName`, `ShowAppIcon` true, `ShowPlaceholder` false.
  - `Album_art_wins_over_app_icon` and back (art → no art shows the icon again).
  - `Unknown_app_keeps_trimmed_name_and_placeholder` (lookup returns null).
  - `Lookup_runs_once_per_app` (counter in the fake; several snapshots from the same app → 1 call).
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement** as in Interfaces. Views: Art `Image` (UniformToFill) unchanged; add an app-icon `Image` (Stretch Uniform, ~55% of the box) visible on `ShowAppIcon`; music-note glyph visible on `ShowPlaceholder`. App passes `ShellMediaAppLookup.Lookup`.
- [ ] **Step 4: Run** `dotnet test` → green; Release build 0 warnings. **Step 5: Commit** `feat(now-playing): show the app's own name and icon when media has no artwork`.

### Task 3: Install and check on Jiggy's PC
- [ ] Pack 1.0.5, install, play a Facebook video in Edge: expanded shows "Facebook", "Microsoft Edge", Edge icon, no "·"; collapsed pill and peek show the icon; a Spotify/YouTube track still shows its art and artist.
- [ ] Final review (fresh reviewer on the most capable model), then merge on Jiggy's OK.
