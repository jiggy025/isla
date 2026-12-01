# Handoff to Antigravity: Isla bug fixes (2026-12-01)

## Rule zero: read this first

- **Fix only what's listed below.** Don't redesign screens, rename things, add features, or "tidy up" code nearby. If the fix seems to need a UI change that isn't described here, stop and write a **Deviation** note at the bottom of this file instead of inventing one.
- **Copy the existing patterns.** Each fix below names the pattern already used in Isla. Use it.
- **One bug at a time:** write a failing test, fix the bug, run `dotnet test`, then make **one commit per bug** (the user wants every change as its own restore point).
- **Keep all tests passing.** There are 716 right now.
- **Never claim a fix works in the app unless you saw it.** "Tests pass" is not the same as "checked in the app". Say which one you did.

## Where things stand

- Repo: `D:\Jiggy_Files\Isla` (GitHub `jiggy025/isla`).
- Branch: `feat/now-playing-browser-media`, already pushed. Work on this branch.
- Stack: C# / .NET 10 WPF, MVVM (CommunityToolkit.Mvvm), xUnit tests in `tests/Isla.Tests`.
- Build and test with `dotnet test` from the repo root.
- The installed app is v1.0.8 (Velopack, `%LOCALAPPDATA%\Isla\current\Isla.exe`). **None of the fixes below are in it yet.**
- Full live-test report, with the steps used for every bug:
  `C:\Users\Jiggyy\AppData\Roaming\Claude\side-session-notes\local_8f2d1e89-dcab-4922-b90c-2e6fdb3e91e3\isla-live-test-report.md`

### Already fixed and pushed (unit-tested, not yet seen in the app)

| Commit | Fix | Main files |
|---|---|---|
| `c9f7927` | Peeks now show while the island is auto-hidden. The idle timer uses the new `AutoHideCommand`; "Hide for now" still means quiet. | `Island/IslandViewModel.cs`, `Island/IslandWindow.xaml.cs` |
| `f4fc660` | A peek stays open while the mouse is on it, then closes 1 s after the mouse leaves (`HoverPolicy.ShouldEndPeek`). | `Island/IslandGestures.cs`, `Island/IslandWindow.xaml.cs` |
| `3bd8aa3` | Clipboard "x ago" labels update (`AgeText`, plus `RefreshAges()` on a 30 s timer). | `Widgets/Clipboard/*`, `Widgets/TimeAgo.cs`, `App.xaml.cs` |
| `ac58613` | Inbox "x ago" labels update, same pattern. `TimeAgoConverter` was removed; don't bring it back. | `Widgets/Inbox/*`, `App.xaml.cs` |

## Still to do, in this order

Paths are relative to `src/Isla/`.

### 1. A countdown preset clicked while a countdown runs doesn't apply

- **Steps:** Focus page → Countdown → pick 5 → Start → while it runs, click "60".
- **Now:** "60" is highlighted, but the timer keeps counting down from 5:00. The 60 only takes effect on the next Start.
- **Cause:** `Widgets/Timer/FocusTimerViewModel.cs`, around line 83. The `CountdownMinutes` setter only calls `Reset()` when `Phase == TimerPhase.Idle`.
- **Expected:** the highlighted preset and the running time must never disagree. Pick the smallest fix:
  - (a) clicking a preset while running restarts the countdown at the new length, **or**
  - (b) the presets can't be clicked while the countdown is running.
  - Ask the user which one if you're unsure. Don't invent a third design.
- **Test:** in `tests/Isla.Tests`, next to the existing FocusTimer tests.

### 2. A new focus length doesn't show on an idle timer

- **Steps:** Settings → Timers → set Focus length to 1, then open the island's Focus page.
- **Now:** it still shows "25:00 Ready" until you press Reset.
- **Cause:** `FocusTimerViewModel` keeps the `settings.Timer` object but never hears that it changed. Compare how `CountdownMinutes` resets when idle ("show the new length straight away").
- **Expected:** when the Timer settings change and the phase is Idle, reset so the new length shows. Never touch a timer that is running or paused.
- **Where settings changes land:** `App.ApplySettings` in `App.xaml.cs`.

### 3. Settings window shows the Inbox switch ON after "Hide this page"

- **Steps:** turn Inbox on in Settings → Widgets. On the island's Inbox page, click "Hide this page" while the Settings window is still open.
- **Now:** `settings.json` correctly saves Inbox as off, but the Settings window still shows the switch ON.
- **Likely cause:** the `hideWidget` callback in `App.xaml.cs` (around line 170) sets `row.Enabled = false` and calls `ApplySettings`, but nothing refreshes the open Settings window's `WidgetRowViewModel`s. `SettingsViewModel.SyncFromSettings()` (`Settings/SettingsViewModel.cs`, around line 296) only refreshes Shape and Monitor.
- **Expected:** the switch shows OFF straight away. The pattern to copy is `OnPlacementCommitted`, which calls `settingsViewModel?.SyncFromSettings()` after changing settings from the island. Extend that sync to the widget rows.

### 4. Updates → Check always says "Couldn't check for updates right now"

- **Cause:** `Updates/AppUpdateService.cs` checks `https://github.com/jiggy025/isla` anonymously. That URL returns 404 (the repo is private, or has no releases yet). The exception is caught and never logged.
- **Expected:** only two small changes:
  - (a) write the exception to `error.log`, using the existing `ErrorLog` the way other services do;
  - (b) leave the message text as it is unless the user asks.
- **Don't** change the release source or make the repo public. That's the user's decision.

### 5. Small wording fixes (one commit is fine)

- **Volume mixer names:** `Widgets/Volume/CoreAudioMixer.cs` (around line 198) builds names from `ProcessName` ("Msedge", "Mozilla Thund…"). Use the exe's `FileVersionInfo.FileDescription` first ("Microsoft Edge"), falling back to the current name. Now Playing already shows "Microsoft Edge", so match it.
- **AI Limits time:** `Widgets/AiLimits/AiLimitsWidgetViewModel.cs` (around line 377) shows `Updated {now:HH:mm}` (24-hour) while the clock shows "2:45 PM". Use the same short-time format the clock widget uses.

## Not tested live, so don't assume they work

- **File Drop Shelf:** dragging files in, and dropping more when it's full (`MaxItems = 24`). The suspected bug is that extra drops are silently ignored with no message. Check this by hand before changing anything.
- **Inbox:** live notifications need the Microsoft Store (MSIX) build.

## When you're done

1. Run `dotnet test` and report the pass count.
2. List your commits (`git log --oneline`).
3. Say plainly what you checked in the running app, and what you only unit-tested.
4. Don't push or open a pull request unless the user asks.

## Deviations

*(Write here anything you couldn't do as described, and why.)*
