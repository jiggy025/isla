# Handoff 2 to Antigravity: monitor sync, polish, Inbox redesign, smoke test (2026-12-01)

## Rule zero: read this first

- **Copy, don't design.** Use Isla's existing styles (`Island/SharedStyles.xaml`, the `Settings/SettingsWindow.xaml` styles), spacing, fonts and colours. Anything you can't point to an existing example for is a design decision: **stop and ask the user**, don't guess.
- **Anti-AI-slop rules for every UI change** (the user cares about this a lot):
  - No gradients, glows, drop-shadow stacks, glassmorphism, emoji, sparkles or "✨ AI" decoration.
  - No new colours, fonts, corner radii or font sizes. Reuse what's there.
  - No filler text ("Seamlessly manage…", "Supercharge…"). Labels are short and plain, like the existing ones ("Hide this page", "Clear").
  - No placeholder or generic icons when the real app icon can be found. No made-up logos.
  - No extra cards, sections, badges, toggles or settings that this note doesn't ask for.
  - For every visual change, take a **before and after screenshot** and put both paths in your report. If "after" doesn't look like it belongs next to the rest of Isla, it's not done.
- **One task at a time:** write a failing test where the logic can be tested, fix it, run `dotnet test`, then make **one commit per task**.
- **Never claim something works in the app unless you saw it running.** Always say which things you only unit-tested.
- **Don't push or open a pull request unless the user asks.**
- If something can't be done as described, write it under **Deviations** at the bottom instead of improvising.

## Where things stand

- Repo: `D:\Jiggy_Files\Isla` (GitHub `jiggy025/isla`, **private**).
- Branch: `feat/now-playing-browser-media`. Work on this branch.
- Stack: C# / .NET 10 WPF, MVVM (CommunityToolkit.Mvvm), xUnit tests in `tests/Isla.Tests`.
- Build and test with `dotnet test` from the repo root. 729 tests pass right now.
- Handoff 1 (`docs/handoff-2026-12-01-antigravity.md`) is done: 5 fixes, commits `8a2a151`…`17e4131`.
- The user has checked the peek and "x ago" fixes and is happy with them, and says the File Drop Shelf looks fine. Don't touch those areas.

Do the tasks in this order. Task 1 is already decided (no work). Task 3 item 4 and Task 4 need the user's answers before any code.

---

## Task 1: updates — DECIDED, do nothing

**The user has decided: the repo stays private, and "Check for updates" is allowed to fail for now.** It will start working on its own once Isla is released publicly. **Don't touch any of the update code or release setup**:

- not `src/Isla/Updates/AppUpdateService.cs` (including `DefaultGitHubRepoUrl`);
- not `.github/workflows/release.yml` or `scripts/pack-release.ps1`;
- no tags, no GitHub Releases, no new repos;
- don't change the repo's visibility, and don't put any token in the app.

Background only, so you don't re-investigate it: the check gets a 404 because the repo is private and no release has ever been published. That's expected. A "Couldn't check for updates right now" message, and its entry in `error.log`, are **not bugs** to fix.

---

## Task 2: the Settings "Display" dropdown doesn't follow a drag to another monitor

**User's report:** they dragged the island onto their second monitor, but Settings still said "Primary monitor".

- The dropdown is at the bottom of **Settings → General**, under **DISPLAY** (`Settings/SettingsWindow.xaml`, around line 533). It's bound to `SelectedMonitor` in `Settings/SettingsViewModel.cs` (around lines 131–138 and 277–310).
- After a drag ends, `App.OnPlacementCommitted` (`App.xaml.cs`, around line 447) saves `MonitorDeviceName` and calls `settingsViewModel?.SyncFromSettings()`.
- **Things to check (reproduce first; don't guess):**
  1. `OnPlacementCommitted` keeps `MonitorDeviceName = null` when `e.Monitor.IsPrimary` is true. Find out whether `MonitorInfo.IsPrimary` is right on this PC. It has two identical "KA272 G0" monitors; Windows' primary is `\\.\DISPLAY2` (x = 0), and the second is `\\.\DISPLAY1` (x = 1920).
  2. During today's testing, the island was found on `DISPLAY1` while `settings.json` still had `MonitorDeviceName: null` (which should mean primary, `DISPLAY2`). Then at 14:32 it became `"\\.\DISPLAY1"` with no deliberate drag. Find out what placed it there, and what saved it.
  3. Check whether the dropdown updates if Settings is **already open** during the drag, and if it's opened **after** the drag.
- **Expected:** after a drag onto another monitor, the dropdown shows that display ("Display 1 (1920×1080)"), both when Settings is already open and when it's opened later. After a restart, the island comes back on that same monitor.
- Add unit tests for whatever the cause turns out to be. Then check it in the real app with both monitors.

---

## Task 3: polish (the user's priority for "feels great")

Each item is small and has an exact expected result. Follow the anti-slop rules above. Before and after screenshots are required for each item.

1. **Clickable page dots.** Clicking a dot in the expanded header jumps to that page. Use the same dots, same size and spacing. Only add a hover cursor and a tooltip with the page name ("Clipboard"). Make the click area a bit bigger than the dot, without making the dot bigger.
2. **Arrow keys switch pages** while the island is expanded and focused: Left = previous page, Right = next page, wrapping around like the mouse wheel does. Use the existing `NextWidgetCommand` and `PreviousWidgetCommand`. Today only Esc is handled (`IslandWindow.OnKeyDown`). **Don't steal arrow keys from text boxes or sliders** (Notes, hex boxes, volume sliders).
3. **Real icons instead of generic ones.**
   - Apps added through the General "+" picker (seen with Codex) should show the app's own icon. Read it the same way the other tiles do (`IconProvider`). Keep the generic icon only when none can be found.
   - In the volume mixer, the "System sounds" row has no icon. Use the Windows speaker glyph that Isla already uses for master volume, not a new icon.
4. **Settings window colours follow the island theme.** Today Settings is always dark, even when the island uses the Light preset. **First ask the user** whether Settings should match the island's colours or stay dark. Then do only what they choose, reusing the existing preset colours.
5. **Add app picker is cramped.** The General "+" list shows only about 4 small rows. Make it use the full height of the island's expanded area, with the same row style as the Launcher. Nothing else changes.
6. **Hex colour boxes.** Typing `#12` into the Background hex box shows `##12`, because a `#` prefix is drawn separately. Make the box behave predictably: either the `#` is part of the text, or typing `#` is ignored. Show the existing `ColorError` message for invalid values, instead of nothing.
7. **Skip on a paused Pomodoro.** Today, Skip while paused starts the next phase **running**. It should go to the next phase **paused** (Ready), because the user had paused. Add a test.
8. **Switching shape to Floating while tucked away.** Today the island stays tucked until you hover it. When the shape changes to Floating, show the floating pill right away.

---

## Task 4: Inbox redesign, "header + detail" with linked accounts

**Design first, no code yet.** Write `docs/inbox-accounts-design.md`, show it to the user, and only build after they approve it.

### What the user wants (in their words: "header + detail")

- **No more "requires the Store app" dead end.** Users link their own accounts by clicking icons, instead of relying on Windows notification access.
- **Header:** a single row of service icons along the top of the Inbox page, one icon per linked account:

  ```text
  [ icon 1 ] [ icon 2 ] [ icon 3 ] [ icon 4 ] [ + ]
  ───────────────────────────────────────────────
  (detail) the selected account's messages, newest first
  ```

- Clicking **icon 1** selects it (shown the same way other selections are shown in Isla) and the detail area below lists **that account's** inbox. Clicking **icon 2** switches the list, and so on.
- **`+`** links a new account. An icon for an account that isn't linked yet shows a "Connect" state that starts sign-in when clicked.
- A row opens that message in its app or website, and keeps the existing **Open / dismiss X / Clear** behaviour where it makes sense.

### The design doc must answer these, with options for the user to choose (don't decide for them)

1. **Which services at first?** For example Gmail, Outlook/Microsoft 365, Messenger, Discord. For each one, say whether an official API allows reading the inbox. For example: Gmail API, and Microsoft Graph for Outlook. Messenger has no public inbox API for personal accounts. If a service can't be read officially, say so plainly. **No scraping, no unofficial APIs.**
2. **How sign-in works:** OAuth in the user's browser with the **smallest read-only scope** (for example `gmail.readonly`). Isla never sees passwords.
3. **Where tokens are kept:** encrypted with Windows DPAPI per user, the same approach as `Widgets/Clipboard/EncryptedPinStore.cs`. Never in `settings.json`, never logged, never committed.
4. **How often it refreshes,** and what it does offline or when a token expires (show "Reconnect" on that icon).
5. **What happens to today's Windows-notification Inbox:** keep it as one more "icon" for Store builds, or remove it.
6. **Peeks:** should a new message peek the island (respecting Do Not Disturb, like today)?
7. Note that this needs **OAuth app registrations** (a Google Cloud project, an Azure app) that the user must create; list the exact steps.

Include a simple sketch of the layout using the existing Inbox page's sizes, and a list of the files you'd add or change. No mock-ups with new styles.

---

## Task 5: write the smoke-test checklist

Save this as `docs/smoke-test.md`. Keep it a checklist the user can run in **about 10 minutes** after installing each new build. These steps came from today's live test, which caught bugs that 700+ unit tests missed. You may reword items to fit the final UI, but **don't drop any**.

```markdown
# Isla smoke test (run after installing each build, ~10 min)

Before: note the size of %APPDATA%\Isla\error.log (it may not exist).

## Island
- [ ] Hover the top edge: the pill appears. Click: it expands. Esc: it collapses.
- [ ] Right-click the pill: Hide for now / Settings… / Quit. Hide for now, then hover the edge: it comes back.
- [ ] With auto-hide at 1 s: wait until it tucks away, then change the volume or the song: a peek appears and tucks back.
- [ ] Rest the mouse on a peek for 5 s: it stays open, and closes ~1 s after you move away.
- [ ] Mouse wheel, page dots and Left/Right keys all switch pages, and wrap around.

## Pages
- [ ] General: the clock is right; click a tile, open the "+" picker, add then remove an app.
- [ ] Now Playing: play something; check title, app name, icon/art, seek, play/pause; with 2 apps playing, use the switcher.
- [ ] Focus: start/pause/reset/skip; a countdown preset applies straight away; change Focus length in Settings and the idle timer updates.
- [ ] Notes: type, wait 2 s, %APPDATA%\Isla\notes.txt is updated.
- [ ] Clipboard: copy text and an image; pin, unpin, copy back, delete; the "x ago" labels change after a minute.
- [ ] Volume: master slider, mute, per-app sliders; app names are readable ("Microsoft Edge").
- [ ] File Drop Shelf: drop files, open, show in folder, remove, clear.
- [ ] Launcher: add, launch, remove.
- [ ] Inbox: (per the current design) icons switch the list; open/dismiss works.
- [ ] AI Limits: Refresh shows "Refreshing…" and then "Updated <time>" in the same format as the clock; no terminal window flashes.

## Settings
- [ ] Every tab opens. Toggle a widget off and on; the island follows. "Hide this page" on the island also updates Settings.
- [ ] Drag the island to the other monitor: Settings → Display shows it; after a restart it's still there.
- [ ] Shape Notch/Floating and a colour preset apply live; put them back.
- [ ] Updates → Check: while the repo is private, "Couldn't check for updates right now" is expected. Once Isla is released publicly, it should say "up to date" or find the new version.

After: error.log has no new entries (or only expected ones). Put back every setting you changed.
```

---

## Report back with

1. The `dotnet test` result (pass count).
2. `git log --oneline` of your new commits (one per task item).
3. Before and after screenshot paths for every UI change.
4. A clear split between what you checked in the running app and what you only unit-tested.
5. The user's answers to the questions in Task 3 item 4 and Task 4, quoted.

## Deviations

*(Write here anything you couldn't do as described, and why.)*
