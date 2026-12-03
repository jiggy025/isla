# Isla smoke test (run after installing each build, ~10 min)

Before: note the size of `%APPDATA%\Isla\error.log` (it may not exist).

## Island
- [ ] Hover the top edge: the pill appears. Click: it expands. Esc: it collapses.
- [ ] Right-click the pill: Hide for now / Settings… / Quit Isla. Hide for now, then hover the edge: it comes back.
- [ ] With auto-hide at 1 s: wait until it tucks away, then change the volume or the song: a peek appears and tucks back.
- [ ] Rest the mouse on a peek for 5 s: it stays open, and closes ~1 s after you move away.
- [ ] Mouse wheel, clickable page dots (with page-name tooltips), and Left/Right arrow keys all switch pages and wrap around (while Left/Right still work normally inside Notes and sliders).

## Pages
- [ ] General: the clock is right; click a tile, open the full-area "+" picker (apps show real icons), add then remove an app.
- [ ] Now Playing: play something; check title, app name, icon/art, seek, play/pause; with 2 apps playing, use the switcher.
- [ ] Focus: start/pause/reset/skip (Skip while paused moves to the next phase paused, not running); a countdown preset applies straight away; change Focus length in Settings and the idle timer updates.
- [ ] Notes: type, wait 2 s, `%APPDATA%\Isla\notes.txt` is updated.
- [ ] Clipboard: copy text and an image; pin, unpin, copy back, delete; the "x ago" labels change after a minute.
- [ ] Volume: master slider, mute, per-app sliders; app names are readable ("Microsoft Edge") and "System sounds" shows a speaker icon.
- [ ] File Drop Shelf: drop files, open, show in folder, remove, clear.
- [ ] Launcher: add, launch, remove.
- [ ] Inbox: (per the current design) icons switch the list; open/dismiss works.
- [ ] AI Limits: Refresh shows "Refreshing…" and then "Updated <time>" in the same format as the clock; no terminal window flashes.

## Settings
- [ ] Every tab opens. Toggle a widget off and on; the island follows. "Hide this page" on the island also updates Settings.
- [ ] Drag the island to the other monitor: Settings → Display shows it; after a restart it's still there.
- [ ] Shape Notch/Floating (switching to Floating while tucked reveals the pill immediately), colour presets (Settings colours follow the island theme), and hex colour boxes (no duplicate `##`, invalid hex shows the error) apply live; put them back.
- [ ] Updates → Check: while the repo is private, "Couldn't check for updates right now" is expected. Once Isla is released publicly, it should say "up to date" or find the new version.

After: `error.log` has no new entries (or only expected ones). Put back every setting you changed.
