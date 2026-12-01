# Now Playing: several players at once (short design)

## Why
Isla shows only the session Windows marks as "current". With Spotify and a Facebook video in
Edge both running you see one of them, the buttons control that one, and there is no way to
switch. Worse: pause the shown app while the other keeps playing and Windows often keeps the
paused one as current, so Isla shows a paused track and the pill leaves Now Playing although
music is playing.

## Goals
- **Playing first:** if Windows' pick is paused but another app is playing, show the playing one.
- **Switcher:** when two or more apps have media, the expanded view shows a small row of their
  icons (tooltip: app name); clicking one makes Isla show and control that app.
- A manual pick sticks until that app's media ends, or until a *different* app starts playing
  (paused → playing). Then automatic choice resumes.
- Pill, peek and buttons always follow the chosen app.

## Non-goals
- Controlling two apps at once, a mixed list of tracks, or per-app volume.
- Remembering the pick across Isla restarts.

## Approaches considered
1. **Pure chooser + switcher (picked).** A small stateful class with no Windows types decides the
   shown app from (sessions with their playing state, Windows' current id, the user's pin).
   The Windows adapter only feeds it and follows its answer. Every rule is unit-tested.
2. Put the rules inside `WindowsMediaSource`: untestable without real media apps.
3. Only "playing first", no switcher: fixes the paused case but still no way to choose.

## Decisions
- Automatic choice order: Windows' current if playing → first playing session (Windows' list order)
  → Windows' current → first session → none.
- The adapter listens to play/pause changes on **every** session (to notice another app starting),
  but reads title/art/timeline only for the chosen one.
- The switcher shows only with 2+ sessions, below the play controls; the chosen app is highlighted
  and apps that are playing get a small dot. Icons and names come from the existing app lookup.

## Left to the builder
Exact sizes and spacing of the switcher row, class and test names.
