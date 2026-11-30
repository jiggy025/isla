# Isla Public Launch Playbook (`v1.0.0`)

Use this checklist when publishing your first public GitHub Release and promoting Isla.

## 1. Cut the First GitHub Release (`v1.0.0`)

Tagging `v1.0.0` triggers `.github/workflows/release.yml`, which runs all Release unit tests, packs `Isla-win-Setup.exe`, `Isla-win-Portable.zip`, Velopack update feeds (`RELEASES`, `releases.win.json`, `*.nupkg`), and `Isla-1.0.0-store.msix`, and publishes them automatically:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

Enable **GitHub Pages** (`Repository Settings → Pages → Source: Deploy from a branch → main /docs`) to serve `docs/index.html` immediately as your landing page.

## 2. Record the 12-Second Viral Demo Loop

Capture at **60 fps** on a clean dark wallpaper (1280×720 or 1440×900 cropped to top-half of screen):

1. **0–3s:** Music playing with album-art colored equalizer bars bouncing in the collapsed notch.
2. **3–6s:** Drag two files from the desktop straight into the notch → it blooms smoothly into **File Drop Shelf** → drag **Drag all** back out into a browser/chat window.
3. **6–9s:** Grab the notch and pull it downward (showing the rubber-band metaball bridge) → detach into a floating pill → snap back magnetically to the top edge.
4. **9–12s:** Quick wheel-scroll across Per-App Volume, Focus Timer, and AI Limits.

Drop the loop at the top of `README.md` (`docs/demo.gif` or drag-and-drop MP4 directly into GitHub's README editor for instant inline autoplay).

## 3. Launch Copy Templates

### Reddit (`r/Windows11`, `r/desktops`, `r/sideproject`)
**Title:** *I built an open-source, native WPF Dynamic Island for Windows 11 with a File Drop Shelf, live music visualizer, and liquid drag physics*

**Body:**
- Built in native C# / .NET 10 WPF (no Electron) because I wanted instant startup and zero idle CPU.
- **File Drop Shelf:** Drag files into the notch from Explorer, switch windows, and drag one or all files straight out into Gmail/Discord/Slack.
- **Liquid Notch ↔ Floating:** Pull the notch off the top edge with rubber-band stretch, move it across monitors, or magnetically dock it back.
- **Everyday widgets:** Album-art beat visualizer, per-app volume mixer, encrypted clipboard pins, focus timer, quick notes, launcher, notification inbox, plus optional AI limit tracking for devs.
- **1-click installer:** `Isla-win-Setup.exe` (no admin UAC prompt, no .NET install needed, auto-updates) + 100% MIT open source.

### X / Twitter Short Thread
1. *Windows deserved a truly native Dynamic Island — so I built **Isla** in C#/.NET 10 (no Electron) and open-sourced it under MIT.* *(attach 12s looping video)*
2. *My favorite part: drag files into the notch from anywhere, switch apps, and drag them straight back out. Plus album-art music visualizers, per-app volume, and liquid multi-monitor physics.*
3. *1-click `.exe` installer (no terminal, no .NET setup) + extensible module SDK if you want to write your own widgets:* `https://github.com/jiggy025/isla`
