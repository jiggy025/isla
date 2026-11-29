# Draggable Island (Notch ↔ Floating) Design

**Date:** 2026-11-29  
**Project:** Isla (`src/Isla`)  
**Scope:** Free-floating drag across monitors, live magnetic top-edge docking ("eaten by the top"), edge-safe expansion clamping, and persisted monitor-relative placement.

---

## 1. Goal & User Experience

By default Isla sits docked as a top-center `Notch` (flat top corners, flush at `y = 0`). Users can now physically drag it:

1. **Pop off the Notch → Floating:** Grab the collapsed or peeking Notch (or the empty expanded header strip) and pull down (`>= 10 DIPs`) or sideways (`>= 14 DIPs`). The pill immediately detaches from the top edge, rounds all four corners (`IslandShape.Floating`), and glides smoothly under the cursor anywhere on screen — including across monitors with different DPI scales.
2. **Hide Up preserved:** When docked as a `Notch` (`Collapsed` or `Peek`), dragging straight upward (`dy <= -14 DIPs` before detaching) continues to hide Isla into the 6 px top bump (`HideUp`).
3. **Magnetic Top-Edge Dock ("eaten by the top"):** Dragging a floating pill into the top `<= 24 DIPs` dock zone of **any** monitor magnetically snaps it to top-center of that monitor and flattens its top corners back into `Notch` live before release. Pulling back down past `>= 44 DIPs` (20 DIP hysteresis band) pops it back into `Floating`. Releasing while snapped commits the docked `Notch` on that monitor.
4. **Edge-Safe Expansion:** Parking a floating pill near a side or bottom edge works right up to the monitor edge. Clicking to `Expand` (`400×200`) or `Peek` (`340×64`) temporarily shifts the window just enough to keep the full card inside that monitor's bounds (8 DIP margin), then returns smoothly to the saved floating spot when it collapses.
5. **Persistence:** The dragged shape (`Notch` vs `Floating`), monitor, and monitor-relative floating coordinates persist in `settings.json` with safe clamping if a monitor disconnects or resolution shrinks.

---

## 2. Architecture & Pure Math Units

All drag rules, magnetic docking hysteresis, multi-monitor lookup, and edge-safe window positioning live in pure static classes (no HWND or mouse required) so every rule is deterministically unit-tested.

### 2.1 `IslandPlacement` & `IslandLayout` (`src/Isla/Island/IslandLayout.cs`)
Add pure placement helpers alongside the existing `Compute` and `WindowPosition(Rect)` methods (preserving backwards compatibility with existing callers/tests):

- **`FloatingAnchor` representation:** A `Point` `(CenterXDip, TopDip)` relative to the owning monitor's top-left `BoundsDip.TopLeft`, representing the **collapsed pill's** horizontal center and top edge.
  - When `null`, defaults to `(monitorBoundsDip.Width / 2.0, FloatingGap)` — reducing identically to the existing top-center floating layout.
- **`Point ClampFloatingAnchor(Rect monitorBoundsDip, Point anchorDip, IslandState state = IslandState.Collapsed)`:**
  - Uses `PillLayout pill = Compute(IslandShape.Floating, state)`.
  - For `Collapsed`, clamps `CenterXDip` to `[pill.Width / 2.0, monitorBoundsDip.Width - pill.Width / 2.0]` and `TopDip` to `[0, Math.Max(0, monitorBoundsDip.Height - pill.Height)]`.
  - For `Expanded` / `Peek`, clamps with `EdgeMargin = 8` DIPs on all sides so the full card stays inside the monitor (`CenterXDip ∈ [pill.Width / 2.0 + 8, width - pill.Width / 2.0 - 8]`, `TopDip ∈ [8, height - pill.Height - 8]`).
- **`Point WindowPosition(Rect monitorBoundsDip, IslandShape shape, IslandState state, Point? floatingAnchorDip)`:**
  - If `shape == IslandShape.Notch` or `state == IslandState.Hidden`: returns existing top-center `WindowPosition(monitorBoundsDip)`.
  - Otherwise (`Floating` and `Collapsed` / `Peek` / `Expanded`):
    1. Computes `PillLayout pill = Compute(IslandShape.Floating, state)`.
    2. Computes clamped anchor `Point anchor = floatingAnchorDip is { } p ? ClampFloatingAnchor(monitorBoundsDip, p) : new Point(monitorBoundsDip.Width / 2.0, FloatingGap)`.
    3. Computes desired visible pill top-left in monitor-local DIPs:
       - `pillLocalX = anchor.X - pill.Width / 2.0`
       - `pillLocalY = anchor.Y`
    4. For `Expanded` and `Peek`, clamps the visible pill rect inside the monitor with an `8 DIP` safety margin (`EdgeMargin = 8`):
       - `pillLocalX = Math.Clamp(pillLocalX, EdgeMargin, Math.Max(EdgeMargin, monitorBoundsDip.Width - pill.Width - EdgeMargin))`
       - `pillLocalY = Math.Clamp(pillLocalY, EdgeMargin, Math.Max(EdgeMargin, monitorBoundsDip.Height - pill.Height - EdgeMargin))`
    5. Converts visible pill top-left back to the `440×240` window top-left in global DIPs:
       - `windowLocalX = pillLocalX - (WindowWidth - pill.Width) / 2.0`
       - `windowLocalY = pillLocalY - pill.Top`
       - Returns `new Point(monitorBoundsDip.X + windowLocalX, monitorBoundsDip.Y + windowLocalY)`.
- **`Int32Point WindowPositionPx(MonitorInfo monitor, IslandShape shape, IslandState state, Point? floatingAnchorDip)`** (or `(int X, int Y)` tuple helper):
  - Computes local DIP offsets relative to `monitor.BoundsDip.TopLeft` and adds directly to `monitor.BoundsPx.X` / `monitor.BoundsPx.Y` scaled by `monitor.DpiScale`:
    ```csharp
    var dip = WindowPosition(monitor.BoundsDip, shape, state, floatingAnchorDip);
    var localX = dip.X - monitor.BoundsDip.X;
    var localY = dip.Y - monitor.BoundsDip.Y;
    return (
        monitor.BoundsPx.X + (int)Math.Round(localX * monitor.DpiScale),
        monitor.BoundsPx.Y + (int)Math.Round(localY * monitor.DpiScale));
    ```
  - Guarantees exact pixel placement on multi-monitor setups with mixed DPI scales and negative monitor origins.

### 2.2 `IslandGestures` & `IslandDragRules` (`src/Isla/Island/IslandGestures.cs`)
Keep existing `IslandGestures.Classify(IslandState, double, double, bool)` unchanged for backwards compatibility, and add `IslandDragRules` (pure static methods):

- **Constants:**
  - `DetachDownDistance = 10.0` (DIPs pulled down to pop a `Notch` into `Floating`)
  - `DetachSideDistance = 14.0` (DIPs pulled sideways to pop a `Notch` into `Floating`)
  - `DockSnapEnterDip = 24.0` (pill top `<= 24 DIPs` from monitor top snaps magnetically into `Notch`)
  - `DockSnapExitDip = 44.0` (pill top `>= 44 DIPs` from monitor top detaches back into `Floating` — 20 DIP hysteresis band)
- **`enum DragStartAction { None, Click, HideUp, RevealDown, BeginFreeDrag }`**
- **`DragStartAction ClassifyDragStart(IslandState state, IslandShape shape, double dxDip, double dyDip, bool released)`:**
  - `Hidden`: `dyDip >= RevealDistance` → `RevealDown`; `released && |dx| < ClickSlop && |dy| < ClickSlop` → `Click`; else `None`.
  - `Notch` (`Collapsed` or `Peek`):
    - If `dyDip <= -HideDistance && Math.Abs(dxDip) < DetachSideDistance` → `HideUp`.
    - If `dyDip >= DetachDownDistance || Math.Abs(dxDip) >= DetachSideDistance` → `BeginFreeDrag`.
    - If `released && Math.Abs(dxDip) < ClickSlop && Math.Abs(dyDip) < ClickSlop` → `Click`.
    - Else `None`.
  - `Notch` (`Expanded`, when dragging from `ExpandedHeader`):
    - If `dyDip >= DetachDownDistance || Math.Abs(dxDip) >= DetachSideDistance` → `BeginFreeDrag` (never `HideUp` while expanded).
    - Else `None`.
  - `Floating` (`Collapsed`, `Peek`, or `Expanded` via `ExpandedHeader`):
    - If `Math.Abs(dxDip) >= ClickSlop || Math.Abs(dyDip) >= ClickSlop` → `BeginFreeDrag` (in any direction, including upward).
    - If `released && state != IslandState.Expanded` → `Click`.
    - Else `None`.
- **`bool ShouldSnapToNotch(double pillTopLocalDip, bool currentlySnapped)`:**
  - Returns `currentlySnapped ? pillTopLocalDip < DockSnapExitDip : pillTopLocalDip <= DockSnapEnterDip`.
- **`MonitorInfo FindMonitorAtPoint(IReadOnlyList<MonitorInfo> monitors, int cursorX, int cursorY, MonitorInfo fallback)`:**
  - Returns the monitor whose `BoundsPx` contains `(cursorX, cursorY)`.
  - If the cursor lies outside all monitor rects (e.g., dead corner between misaligned monitors), returns the monitor with the smallest squared Euclidean distance from `(cursorX, cursorY)` to the monitor's clamped `BoundsPx`, or `fallback` if `monitors` is empty.

---

## 3. Window, Settings & App Integration

### 3.1 Win32 Cursor Interop (`src/Isla/Interop/NativeMethods.cs`)
Add physical cursor position lookup:
```csharp
[StructLayout(LayoutKind.Sequential)]
public struct POINT
{
    public int X, Y;
}

[DllImport("user32.dll")]
public static extern bool GetCursorPos(out POINT lpPoint);
```

### 3.2 Settings Persistence (`AppSettings`, `SettingsService`, `SettingsViewModel`)
- **`AppSettings.cs`:**
  - Add `public double? FloatingCenterXDip { get; set; }`
  - Add `public double? FloatingTopDip { get; set; }`
- **`SettingsService.Normalize`:**
  - Any `FloatingCenterXDip` or `FloatingTopDip` that is `NaN`, infinite, or `< 0` is normalized to `null`.
  - If only one of the pair is non-null, normalize both to `null` (anchor is always a complete pair or absent).
- **`SettingsViewModel.cs`:**
  - When user changes `Shape` to `IslandShape.Notch` or changes `SelectedMonitor`, clear `settings.FloatingCenterXDip = null; settings.FloatingTopDip = null;` before calling `apply(settings)`.
  - Add `public void SyncFromSettings()` that refreshes `SelectedMonitor` and raises `PropertyChanged` for `Shape` and `SelectedMonitor` without re-invoking `apply`, so an open Settings window updates live when the user drags the island.

### 3.3 `IslandWindow` (`src/Isla/Island/IslandWindow.xaml` & `.xaml.cs`)
- **`IslandWindow.xaml`:**
  - Add `x:Name="ExpandedHeader"` and `Background="Transparent"` to the top `DockPanel` inside `ExpandedContent` (`Margin="0,0,0,10"`) so dragging empty header space works reliably while `SettingsButton` (which handles its own click) still functions normally.
- **`IslandWindow.xaml.cs`:**
  - Add event: `public event EventHandler<IslandPlacementCommitEventArgs>? PlacementCommitted;` where `IslandPlacementCommitEventArgs(IslandShape Shape, MonitorInfo Monitor, Point? FloatingAnchorDip)`.
  - Track `private Point? floatingAnchor;` and `private bool isFreeDragging;`, plus pre-drag snapshot (`preDragShape`, `preDragMonitor`, `preDragAnchor`) and cached drag state (`dragStartCursorPx`, `grabOffsetFromPillCenterXPx`, `grabOffsetFromPillTopPx`, `dragMonitors`, `isSnappedToNotch`).
  - Update `PlaceOn(MonitorInfo target, Point? floatingAnchorDip = null)` to store `monitor` and `floatingAnchor` and move the window via `IslandLayout.WindowPositionPx(target, shape, vm.State, floatingAnchor)`.
  - Update `ApplyState(IslandState state, bool animate)`: after updating content and animating the pill, if `monitor is not null && hwnd != IntPtr.Zero && !isFreeDragging`, re-position the window using `IslandLayout.WindowPositionPx(monitor, shape, state, floatingAnchor)` so edge-clamping engages on `Expanded`/`Peek` and restores cleanly on `Collapsed`/`Hidden`.
  - **Drag lifecycle (`OnPressed` / `OnDragMoved` / `OnReleased`):**
    - `OnPressed` attaches to `Pill`, `HiddenHitArea`, and `ExpandedHeader` (on `Pill`, returns early when `vm.State == IslandState.Expanded`; on `ExpandedHeader`, starts drag only when `vm.State == IslandState.Expanded` and click did not originate on a `ButtonBase`).
    - Records initial physical cursor `GetCursorPos(out var startPx)`, current window rect `GetWindowRect(hwnd, out var winRect)`, and the grab offset from the active pill's top-center in DIPs (`grabOffsetFromPillCenterXDip`, `grabOffsetFromPillTopDip`) so even if DPI scales change across monitors, the pill stays anchored under the cursor!
    - On `OnDragMoved`:
      1. Before `isFreeDragging`: converts `(cursorPx - startPx)` to DIPs using current monitor's `DpiScale` and calls `IslandDragRules.ClassifyDragStart(...)`.
         - `HideUp` → end drag, execute `vm.HideForNowCommand`.
         - `RevealDown` → end drag, `RestoreFromHidden()`.
         - `BeginFreeDrag` → enter `isFreeDragging = true`, cache `MonitorService.GetMonitors()`, set `isSnappedToNotch = false`, and morph pill corners immediately to `IslandShape.Floating` via an internal `ApplyShapeVisual(IslandShape.Floating)` helper (updates `Pill` layout/corners with `animate: false` without resetting `peekTimer`, auto-hide, or focus styles).
      2. While `isFreeDragging`:
         - Finds `targetMonitor = IslandDragRules.FindMonitorAtPoint(dragMonitors, cursorPx.X, cursorPx.Y, monitor)`.
         - Computes prospective monitor-local pill anchor:
           - `pillCenterXDip = (cursorPx.X - targetMonitor.BoundsPx.X) / targetMonitor.DpiScale - grabOffsetFromPillCenterXDip`
           - `pillTopDip = (cursorPx.Y - targetMonitor.BoundsPx.Y) / targetMonitor.DpiScale - grabOffsetFromPillTopDip`
         - Evaluates `nextSnapped = IslandDragRules.ShouldSnapToNotch(pillTopDip, isSnappedToNotch)`.
         - If `nextSnapped`:
           - Updates visual shape via `ApplyShapeVisual(IslandShape.Notch)` if not already snapped, sets `monitor = targetMonitor`, `floatingAnchor = null`, and snaps window via `SetWindowPos` to `IslandLayout.WindowPositionPx(targetMonitor, IslandShape.Notch, vm.State, null)`.
         - Else:
           - Updates visual shape via `ApplyShapeVisual(IslandShape.Floating)` if previously snapped, clamps anchor with `IslandLayout.ClampFloatingAnchor(targetMonitor.BoundsDip, new Point(pillCenterXDip, pillTopDip), vm.State)`, updates `monitor = targetMonitor`, `floatingAnchor = clamped`, and moves window via `SetWindowPos` to `IslandLayout.WindowPositionPx(targetMonitor, IslandShape.Floating, vm.State, clamped)`.
    - On `OnReleased`:
      - If `isFreeDragging`: ends drag, commits final `(shape, monitor, floatingAnchor)` by raising `PlacementCommitted`, and re-runs `SyncAutoHideTimer()`.
      - Else: runs `ClassifyDragStart(..., released: true)` → if `Click`, runs `OnPillClick()`.
    - On `LostMouseCapture` or `Key.Escape` while `isFreeDragging`: cancels drag and restores `(preDragShape, preDragMonitor, preDragAnchor)` cleanly without raising `PlacementCommitted`.
  - **Guards:**
    - `OnDpiChanged`: skips invoking `PlacementInvalidated` while `isFreeDragging` is true.
    - `OnHideAgainTick`: returns immediately while `isFreeDragging` is true.

### 3.4 `App.xaml.cs` Integration
- Tracks `private SettingsViewModel? settingsViewModel;` alongside `settingsWindow` (cleared on `settingsWindow.Closed`).
- Subscribes `window.PlacementCommitted += OnPlacementCommitted`:
  - Updates `currentMonitor = args.Monitor`.
  - Updates `settings.Shape = args.Shape`.
  - Updates `settings.MonitorDeviceName = args.Monitor.IsPrimary && settings.MonitorDeviceName is null ? null : args.Monitor.DeviceName`.
  - Updates `settings.FloatingCenterXDip = args.FloatingAnchorDip?.X;` and `settings.FloatingTopDip = args.FloatingAnchorDip?.Y;`.
  - Saves `settingsService.Save(settings)`.
  - Calls `settingsViewModel?.SyncFromSettings()`.
- Updates `Replace()` to pass `savedAnchor = settings.FloatingCenterXDip is { } fx && settings.FloatingTopDip is { } fy ? new Point(fx, fy) : (Point?)null` into `window?.PlaceOn(currentMonitor, savedAnchor)`.

---

## 4. Error Handling & Edge Cases

| Scenario | Behavior |
|---|---|
| Drag interrupted by Alt+Tab, Win key, UAC, or `Esc` | `LostMouseCapture` / `OnKeyDown` reverts shape, monitor, and window position to pre-drag state; `settings.json` untouched. |
| Saved monitor disconnected before restart | `MonitorPicker.Pick` falls back to primary monitor; `IslandLayout.ClampFloatingAnchor` clamps saved DIP coordinates inside the fallback monitor. |
| Mixed-DPI drag (e.g. 150% primary → 100% secondary) | Uses physical screen pixels (`GetCursorPos` + `MonitorInfo.BoundsPx` + `DpiScale`) and suppresses `OnDpiChanged` bounce during drag. |
| Click `SettingsButton` inside `ExpandedHeader` | `ExpandedHeader` ignores clicks whose visual ancestry hits a `ButtonBase`, so clicking Settings never starts a drag. |
| Auto-hide timer fires mid-drag | `OnHideAgainTick` returns early while `isFreeDragging` is true; timer re-arms cleanly on release. |
| Hand-edited invalid `FloatingCenterXDip` / `FloatingTopDip` (`-50`, `NaN`, or only one set) | `SettingsService.Normalize` resets both to `null` (default top-center). |

---

## 5. Testing Plan

- **`tests/Isla.Tests/IslandLayoutTests.cs`:**
  - Default floating anchor (`null`) matches existing top-center `WindowPosition`.
  - Custom floating anchor positions collapsed pill at exact `(CenterX, Top)`.
  - Expanding and peeking near left, right, and bottom monitor edges clamps visible card inside monitor with 8 DIP margin.
  - `Hidden` state always positions top-center even when `Shape == Floating` with custom anchor.
  - `ClampFloatingAnchor` clamps out-of-bounds / negative / oversized coords cleanly inside monitor bounds.
  - `WindowPositionPx` computes exact physical pixels on mixed-DPI and negative-origin secondary monitors.
- **`tests/Isla.Tests/IslandGesturesTests.cs`:**
  - `ClassifyDragStart`: Notch straight-up → `HideUp`; Notch down/sideways → `BeginFreeDrag`; Notch `< 4` release → `Click`; Floating any direction `>= 4` → `BeginFreeDrag` (not `HideUp`); Expanded header never triggers `HideUp` or `Click`.
  - `ShouldSnapToNotch`: enters snap at `<= 24`, stays snapped inside `(24, 44)` hysteresis band, detaches at `>= 44`.
  - `FindMonitorAtPoint`: matches containing monitor; falls back to nearest monitor in dead corner; returns fallback when list empty.
- **`tests/Isla.Tests/SettingsServiceTests.cs`:**
  - Round-trips `FloatingCenterXDip` and `FloatingTopDip`; normalizes negative/partial/invalid values to `null`.
- **`tests/Isla.Tests/SettingsViewModelTests.cs`:**
  - Switching `Shape` to `Notch` or changing `SelectedMonitor` clears saved floating anchor; `SyncFromSettings()` reflects updated shape & monitor without re-invoking `apply`.
