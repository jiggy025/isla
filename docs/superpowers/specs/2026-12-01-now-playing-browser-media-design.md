# Now Playing: sensible display for media without details (short design)

## Why
A Facebook video playing in Edge shows as "(1) Facebook · MSEdge" next to a generic music note.
Facebook sends Windows no title, artist or artwork, so Edge falls back to the tab title
(with Facebook's unread counter). Isla adds three faults of its own: the raw app id "MSEdge",
a stray "·" when there is no artist, and a music-note box even for a video.

## Goals
- Title without the unread counter: "(1) Facebook" → "Facebook" (also "(12+) …").
- Proper app names from Windows: "Microsoft Edge", "Google Chrome", "Media Player".
- No "·" separator when there is no artist.
- No artwork → show the playing app's own icon instead of the music note.
- Counter changes ("(1) Facebook" → "(2) Facebook") must not count as a new track (no extra peek).

## Non-goals / anti-goals
- No real video titles for sites that don't send them (they exist only inside the web page).
- No fetching site logos from the internet: Isla stays offline.
- No change for apps that already send proper details (Spotify, YouTube, …).

## Approaches considered
1. **App icon + clean text (picked).** Uses data already on the PC; works for every app.
2. Neutral "video" glyph instead of the app icon: tells you less (not *where* the sound is).
3. Website logo (favicon): needs the internet and the page URL, which Windows doesn't give.

## Decisions
- Name and icon come from the Windows Apps folder (`shell:AppsFolder\<app id>`): verified to return
  "Microsoft Edge" + icon for `MSEdge`, "Google Chrome" for `Chrome`, "Media Player" for ZuneMusic.
- Fallbacks: for an id ending in `.exe`, the icon of the running program with that name;
  otherwise today's trimmed name (`AppNames.FromAppId`) and the music note.
- Lookups are cached per app id (they touch the shell; the media source updates often).
- Album art, when an app sends it, always wins over the app icon; the beat-bar accent colour still
  comes from album art only.

## Left to the builder
Exact placement of the lookup class, the regex for the counter, and test names.
