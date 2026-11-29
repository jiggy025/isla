# Draggable Island (Notch ↔ Floating) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Isla freely draggable across monitors so pulling off a docked `Notch` pops it into `Floating` mode, pushing a floating pill near the top edge of any monitor magnetically snaps it back into centered `Notch`, edge-clamping keeps expanded/peek cards on screen, and placement persists across restarts.

**Architecture:** Keep all placement geometry (`IslandLayout`), drag classification, magnetic top-edge hysteresis, and multi-monitor cursor lookup (`IslandDragRules`) as pure static C# functions with zero HWND/mouse dependencies. Wire Win32 `GetCursorPos` + `SetWindowPos` physical-pixel drag tracking into `IslandWindow`, persist monitor-relative DIP coordinates in `AppSettings`/`SettingsService`, and sync live changes between `App.xaml.cs` and `SettingsViewModel`.

**Tech Stack:** C# / .NET 10 WPF (`net10.0-windows10.0.19041.0`), Win32 `user32.dll` (`GetCursorPos`, `SetWindowPos`, `GetWindowRect`), `CommunityToolkit.Mvvm` 8.4.0, xUnit 2.9.3.

**Design Spec:** `docs/superpowers/specs/2026-11-29-draggable-island-design.md`

---

## File Map

| Action | Path | Responsibility |
|---|---|---|
| Modify | `src/Isla/Island/IslandLayout.cs` | Adds `ClampFloatingAnchor`, state-aware `WindowPosition`, and mixed-DPI `WindowPositionPx`. |
| Modify | `src/Isla/Island/IslandGestures.cs` | Adds `DragStartAction` and `IslandDragRules` (`ClassifyDragStart`, `ShouldSnapToNotch`, `FindMonitorAtPoint`). |
| Modify | `src/Isla/Settings/AppSettings.cs` | Adds nullable `FloatingCenterXDip` and `FloatingTopDip`. |
| Modify | `src/Isla/Settings/SettingsService.cs` | Normalizes/validates `FloatingCenterXDip` & `FloatingTopDip` (pair integrity, non-negative finite). |
| Modify | `src/Isla/Settings/SettingsViewModel.cs` | Clears custom floating anchor on Settings `Notch`/monitor changes; adds `SyncFromSettings()`. |
| Modify | `src/Isla/Interop/NativeMethods.cs` | Adds `POINT` struct and `GetCursorPos`. |
| Modify | `src/Isla/Island/IslandWindow.xaml` | Adds `x:Name="ExpandedHeader"` transparent drag strip on the expanded header `DockPanel`. |
| Modify | `src/Isla/Island/IslandWindow.xaml.cs` | Implements physical-pixel free drag, live magnetic top-edge snap with hysteresis, cancel/revert on Esc/capture loss, edge-safe state repositioning, and `PlacementCommitted` event. |
| Modify | `src/Isla/App.xaml.cs` | Passes persisted floating anchor to `PlaceOn`, commits drag placement to `settings.json`, updates `currentMonitor`, and calls `settingsViewModel?.SyncFromSettings()`. |
| Modify | `tests/Isla.Tests/IslandLayoutTests.cs` | Unit tests for floating placement, edge clamping, hidden top-center override, and mixed-DPI `WindowPositionPx`. |
| Modify | `tests/Isla.Tests/IslandGesturesTests.cs` | Unit tests for `ClassifyDragStart`, magnetic hysteresis `ShouldSnapToNotch`, and `FindMonitorAtPoint`. |
| Modify | `tests/Isla.Tests/SettingsServiceTests.cs` | Unit tests for floating coordinate round-trip and invalid-value normalization. |
| Modify | `tests/Isla.Tests/SettingsViewModelTests.cs` | Unit tests for anchor reset on Settings shape/monitor change and `SyncFromSettings()`. |
| Modify | `tests/Isla.Tests/XamlHygieneTests.cs` | Verifies `IslandWindow.xaml` exposes `ExpandedHeader` drag target. |

---

### Task 1: `IslandLayout` Multi-Monitor Floating Placement & Edge Clamping

**Files:**
- Modify: `src/Isla/Island/IslandLayout.cs`
- Test: `tests/Isla.Tests/IslandLayoutTests.cs`

- [ ] **Step 1: Add failing unit tests to `tests/Isla.Tests/IslandLayoutTests.cs`**

Add `using Isla.Interop;` at the top and append these tests to `IslandLayoutTests`:

```csharp
    [Fact]
    public void Floating_with_null_anchor_matches_default_top_center()
    {
        var bounds = new Rect(0, 0, 1920, 1080);

        var pos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Collapsed, floatingAnchorDip: null);

        Assert.Equal(IslandLayout.WindowPosition(bounds), pos);
    }

    [Fact]
    public void Floating_custom_anchor_places_collapsed_pill_at_exact_center_and_top()
    {
        var bounds = new Rect(0, 0, 1920, 1080);
        var anchor = new Point(500, 300); // pill center X = 500, pill top Y = 300

        var pos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Collapsed, anchor);

        // Window is 440 wide (pill centered at +220), Floating pill top margin is 8.
        Assert.Equal(new Point(500 - 220, 300 - 8), pos);
    }

    [Fact]
    public void Floating_expanded_near_edges_clamps_visible_card_inside_monitor()
    {
        var bounds = new Rect(0, 0, 1920, 1080);

        // Parked near bottom-right corner when collapsed.
        var pos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Expanded, new Point(1820, 1040));

        // Expanded pill is 400x200 with 8 DIP margin -> pill left = 1920 - 400 - 8 = 1512, pill top = 1080 - 200 - 8 = 872.
        // Window left = pillLeft - (440 - 400)/2 = 1492; window top = pillTop - 8 = 864.
        Assert.Equal(new Point(1492, 864), pos);

        // Parked near top-left corner.
        var leftPos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Expanded, new Point(100, 4));
        // pillLeft = 8, pillTop = 8 -> window left = 8 - 20 = -12, window top = 8 - 8 = 0.
        Assert.Equal(new Point(-12, 0), leftPos);
    }

    [Fact]
    public void Hidden_and_notch_always_stay_top_center_even_with_floating_anchor()
    {
        var bounds = new Rect(0, 0, 1920, 1080);
        var anchor = new Point(400, 500);

        Assert.Equal(
            IslandLayout.WindowPosition(bounds),
            IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Hidden, anchor));
        Assert.Equal(
            IslandLayout.WindowPosition(bounds),
            IslandLayout.WindowPosition(bounds, IslandShape.Notch, IslandState.Collapsed, anchor));
    }

    [Fact]
    public void ClampFloatingAnchor_keeps_out_of_bounds_coordinates_on_screen()
    {
        var bounds = new Rect(0, 0, 1280, 720);

        Assert.Equal(new Point(100, 0), IslandLayout.ClampFloatingAnchor(bounds, new Point(-50, -20)));
        Assert.Equal(new Point(1180, 684), IslandLayout.ClampFloatingAnchor(bounds, new Point(3000, 2000)));
        Assert.Equal(new Point(208, 8), IslandLayout.ClampFloatingAnchor(bounds, new Point(10, 0), IslandState.Expanded));
        Assert.Equal(new Point(1072, 512), IslandLayout.ClampFloatingAnchor(bounds, new Point(1270, 710), IslandState.Expanded));
    }

    [Fact]
    public void WindowPositionPx_scales_monitor_local_dips_accurately_for_mixed_dpi_and_negative_origin()
    {
        // Secondary monitor to the left at 150% DPI (physical -1920..0, width 1920px = 1280 DIPs).
        var monitor = new MonitorInfo(@"\\.\DISPLAY2", new Int32Rect(-1920, 0, 1920, 1080), false, 1.5);

        var (x, y) = IslandLayout.WindowPositionPx(monitor, IslandShape.Notch, IslandState.Collapsed, null);

        // Local X = (1280 - 440) / 2 = 420 DIPs -> 420 * 1.5 = 630 px -> -1920 + 630 = -1290 px.
        Assert.Equal((-1290, 0), (x, y));
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter IslandLayoutTests`
Expected: Compile error (`ClampFloatingAnchor`, `WindowPositionPx`, and 4-arg `WindowPosition` do not exist).

- [ ] **Step 3: Implement placement helpers in `src/Isla/Island/IslandLayout.cs`**

Update `src/Isla/Island/IslandLayout.cs`:

```csharp
using System.Windows;
using Isla.Interop;

namespace Isla.Island;

/// <summary>Size, position from the window's top, and corner rounding of the pill.</summary>
public readonly record struct PillLayout(double Width, double Height, double Top, CornerRadius Radius);

/// <summary>
/// All the island's geometry as pure math (no WPF window needed), so it's unit-tested.
/// The window itself is a fixed 440x240 transparent box; only the pill inside it
/// changes size. Transparent pixels let clicks through to whatever is behind.
/// Sizes are WPF DIPs and are meant to be tuned by eye.
/// </summary>
public static class IslandLayout
{
    public const double WindowWidth = 440;
    public const double WindowHeight = 240;
    public const double FloatingGap = 8;
    public const double EdgeMargin = 8;
    private const double MaxRadius = 28;

    public static PillLayout Compute(IslandShape shape, IslandState state)
    {
        var (width, height) = state switch
        {
            IslandState.Expanded => (400d, 200d),
            IslandState.Peek => (340d, 64d),
            IslandState.Hidden => (80d, 6d),
            _ => (200d, 36d),
        };

        var r = Math.Min(height / 2, MaxRadius);

        // The hidden bump always hugs the top edge, even in Floating shape.
        if (shape == IslandShape.Floating && state != IslandState.Hidden)
        {
            return new PillLayout(width, height, FloatingGap, new CornerRadius(r));
        }

        // Notch: square top corners (attached to the screen edge), round bottom ones.
        return new PillLayout(width, height, 0, new CornerRadius(0, 0, r, r));
    }

    /// <summary>Top-left of the window so it's centered on the monitor's top edge.</summary>
    public static Point WindowPosition(Rect monitorBoundsDip) =>
        new(monitorBoundsDip.X + (monitorBoundsDip.Width - WindowWidth) / 2, monitorBoundsDip.Y);

    /// <summary>
    /// Clamps a monitor-local floating anchor (pill horizontal center X, pill top Y)
    /// so the visible pill stays completely inside <paramref name="monitorBoundsDip"/>.
    /// </summary>
    public static Point ClampFloatingAnchor(
        Rect monitorBoundsDip,
        Point anchorDip,
        IslandState state = IslandState.Collapsed)
    {
        var pill = Compute(IslandShape.Floating, state == IslandState.Hidden ? IslandState.Collapsed : state);
        var margin = state is IslandState.Expanded or IslandState.Peek ? EdgeMargin : 0.0;

        var minCenterX = pill.Width / 2.0 + margin;
        var maxCenterX = Math.Max(minCenterX, monitorBoundsDip.Width - pill.Width / 2.0 - margin);
        var minTop = margin;
        var maxTop = Math.Max(minTop, monitorBoundsDip.Height - pill.Height - margin);

        return new Point(
            Math.Clamp(anchorDip.X, minCenterX, maxCenterX),
            Math.Clamp(anchorDip.Y, minTop, maxTop));
    }

    /// <summary>
    /// Computes the 440x240 window top-left in global DIPs for any shape, state, and
    /// optional monitor-local floating anchor (pill center X, pill top Y).
    /// </summary>
    public static Point WindowPosition(
        Rect monitorBoundsDip,
        IslandShape shape,
        IslandState state,
        Point? floatingAnchorDip)
    {
        if (shape == IslandShape.Notch || state == IslandState.Hidden)
        {
            return WindowPosition(monitorBoundsDip);
        }

        var pill = Compute(IslandShape.Floating, state);
        var desired = floatingAnchorDip ?? new Point(monitorBoundsDip.Width / 2.0, FloatingGap);
        var clamped = ClampFloatingAnchor(monitorBoundsDip, desired, state);

        var pillLocalX = clamped.X - pill.Width / 2.0;
        var pillLocalY = clamped.Y;
        var windowLocalX = pillLocalX - (WindowWidth - pill.Width) / 2.0;
        var windowLocalY = pillLocalY - pill.Top;

        return new Point(monitorBoundsDip.X + windowLocalX, monitorBoundsDip.Y + windowLocalY);
    }

    /// <summary>
    /// Computes exact physical screen pixel coordinates for <c>SetWindowPos</c>,
    /// staying accurate on mixed-DPI multi-monitor layouts and negative origins.
    /// </summary>
    public static (int X, int Y) WindowPositionPx(
        MonitorInfo monitor,
        IslandShape shape,
        IslandState state,
        Point? floatingAnchorDip)
    {
        var dip = WindowPosition(monitor.BoundsDip, shape, state, floatingAnchorDip);
        var localX = dip.X - monitor.BoundsDip.X;
        var localY = dip.Y - monitor.BoundsDip.Y;
        return (
            monitor.BoundsPx.X + (int)Math.Round(localX * monitor.DpiScale),
            monitor.BoundsPx.Y + (int)Math.Round(localY * monitor.DpiScale));
    }
}
```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter IslandLayoutTests`
Expected: Passed (12/12 tests).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Island/IslandLayout.cs tests/Isla.Tests/IslandLayoutTests.cs
git commit -m "feat: add monitor-relative floating placement and edge clamping to IslandLayout"
```

---

### Task 2: `IslandDragRules` Detach, Magnetic Snap Hysteresis & Multi-Monitor Lookup

**Files:**
- Modify: `src/Isla/Island/IslandGestures.cs`
- Test: `tests/Isla.Tests/IslandGesturesTests.cs`

- [ ] **Step 1: Add failing unit tests to `tests/Isla.Tests/IslandGesturesTests.cs`**

Add `using System.Windows;` and `using Isla.Interop;` at the top and append these tests to `IslandGesturesTests`:

```csharp
    [Fact]
    public void Notch_drag_up_hides_while_down_or_sideways_detaches_to_free_drag()
    {
        Assert.Equal(
            DragStartAction.HideUp,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 0, dyDip: -14, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 0, dyDip: 10, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 14, dyDip: 0, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Peek, IslandShape.Notch, dxDip: -15, dyDip: 2, released: false));
        Assert.Equal(
            DragStartAction.Click,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Notch, dxDip: 2, dyDip: 2, released: true));
    }

    [Fact]
    public void Floating_drag_starts_free_drag_in_any_direction_and_never_hides_up()
    {
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Floating, dxDip: 0, dyDip: -20, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Floating, dxDip: 5, dyDip: 0, released: false));
        Assert.Equal(
            DragStartAction.Click,
            IslandDragRules.ClassifyDragStart(IslandState.Collapsed, IslandShape.Floating, dxDip: 1, dyDip: -1, released: true));
    }

    [Fact]
    public void Expanded_header_drag_detaches_or_moves_but_never_clicks_or_hides()
    {
        Assert.Equal(
            DragStartAction.None,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Notch, dxDip: 0, dyDip: -25, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Notch, dxDip: 0, dyDip: 12, released: false));
        Assert.Equal(
            DragStartAction.BeginFreeDrag,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Floating, dxDip: 0, dyDip: -6, released: false));
        Assert.Equal(
            DragStartAction.None,
            IslandDragRules.ClassifyDragStart(IslandState.Expanded, IslandShape.Floating, dxDip: 1, dyDip: 1, released: true));
    }

    [Fact]
    public void Magnetic_snap_uses_hysteresis_and_respects_canSnap_gate()
    {
        // Just detached from Notch (canSnap = false): stays floating even near top.
        Assert.False(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 10, currentlySnapped: false, canSnap: false));

        // Floating pill pushed near top edge enters snap at <= 24 DIPs.
        Assert.False(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 25, currentlySnapped: false, canSnap: true));
        Assert.True(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 24, currentlySnapped: false, canSnap: true));

        // While snapped, stays snapped inside hysteresis band (24..44) until pulled >= 44 DIPs.
        Assert.True(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 35, currentlySnapped: true, canSnap: true));
        Assert.False(IslandDragRules.ShouldSnapToNotch(pillTopLocalDip: 44, currentlySnapped: true, canSnap: true));
    }

    [Fact]
    public void FindMonitorAtPoint_matches_containing_or_nearest_monitor()
    {
        var primary = new MonitorInfo(@"\\.\DISPLAY1", new Int32Rect(0, 0, 1920, 1080), true, 1.0);
        var secondary = new MonitorInfo(@"\\.\DISPLAY2", new Int32Rect(1920, 0, 1280, 720), false, 1.0);

        Assert.Same(primary, IslandDragRules.FindMonitorAtPoint([primary, secondary], 500, 200, secondary));
        Assert.Same(secondary, IslandDragRules.FindMonitorAtPoint([primary, secondary], 2200, 100, primary));
        // Dead corner below secondary (x=2200, y=900) is closer to secondary (dy=180) than primary (dx=280).
        Assert.Same(secondary, IslandDragRules.FindMonitorAtPoint([primary, secondary], 2200, 900, primary));
        Assert.Same(primary, IslandDragRules.FindMonitorAtPoint([], 500, 200, primary));
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter IslandGesturesTests`
Expected: Compile error (`DragStartAction` and `IslandDragRules` not found).

- [ ] **Step 3: Implement `DragStartAction` and `IslandDragRules` in `src/Isla/Island/IslandGestures.cs`**

Add `using Isla.Interop;` at top of `src/Isla/Island/IslandGestures.cs` and append:

```csharp
public enum DragStartAction
{
    None,
    Click,
    HideUp,
    RevealDown,
    BeginFreeDrag,
}

/// <summary>
/// Pure drag-detach, magnetic top-edge docking, and multi-monitor lookup rules.
/// </summary>
public static class IslandDragRules
{
    public const double DetachDownDistance = 10;
    public const double DetachSideDistance = 14;
    public const double DockSnapEnterDip = 24;
    public const double DockSnapExitDip = 44;

    public static DragStartAction ClassifyDragStart(
        IslandState state,
        IslandShape shape,
        double dxDip,
        double dyDip,
        bool released)
    {
        if (state == IslandState.Hidden)
        {
            if (dyDip >= IslandGestures.RevealDistance)
            {
                return DragStartAction.RevealDown;
            }
            return released && Math.Abs(dxDip) < IslandGestures.ClickSlop && Math.Abs(dyDip) < IslandGestures.ClickSlop
                ? DragStartAction.Click
                : DragStartAction.None;
        }

        if (shape == IslandShape.Notch)
        {
            if (state is IslandState.Collapsed or IslandState.Peek
                && dyDip <= -IslandGestures.HideDistance
                && Math.Abs(dxDip) < DetachSideDistance)
            {
                return DragStartAction.HideUp;
            }

            if (dyDip >= DetachDownDistance || Math.Abs(dxDip) >= DetachSideDistance)
            {
                return DragStartAction.BeginFreeDrag;
            }

            return released
                && state != IslandState.Expanded
                && Math.Abs(dxDip) < IslandGestures.ClickSlop
                && Math.Abs(dyDip) < IslandGestures.ClickSlop
                ? DragStartAction.Click
                : DragStartAction.None;
        }

        // Floating: dragging past ClickSlop in any direction starts free drag.
        if (Math.Abs(dxDip) >= IslandGestures.ClickSlop || Math.Abs(dyDip) >= IslandGestures.ClickSlop)
        {
            return DragStartAction.BeginFreeDrag;
        }

        return released && state != IslandState.Expanded
            ? DragStartAction.Click
            : DragStartAction.None;
    }

    /// <summary>
    /// Hysteresis check for magnetic top-edge docking: enters at &lt;= 24 DIPs from the
    /// monitor's top edge and stays snapped until pulled down to &gt;= 44 DIPs.
    /// </summary>
    public static bool ShouldSnapToNotch(double pillTopLocalDip, bool currentlySnapped, bool canSnap)
    {
        if (!canSnap)
        {
            return false;
        }

        return currentlySnapped
            ? pillTopLocalDip < DockSnapExitDip
            : pillTopLocalDip <= DockSnapEnterDip;
    }

    public static MonitorInfo FindMonitorAtPoint(
        IReadOnlyList<MonitorInfo> monitors,
        int cursorX,
        int cursorY,
        MonitorInfo fallback)
    {
        if (monitors.Count == 0)
        {
            return fallback;
        }

        MonitorInfo? nearest = null;
        var bestDistSq = double.MaxValue;

        foreach (var m in monitors)
        {
            var r = m.BoundsPx;
            var right = r.X + r.Width;
            var bottom = r.Y + r.Height;

            if (cursorX >= r.X && cursorX < right && cursorY >= r.Y && cursorY < bottom)
            {
                return m;
            }

            var clampedX = Math.Clamp(cursorX, r.X, Math.Max(r.X, right - 1));
            var clampedY = Math.Clamp(cursorY, r.Y, Math.Max(r.Y, bottom - 1));
            var dx = (double)(cursorX - clampedX);
            var dy = (double)(cursorY - clampedY);
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = m;
            }
        }

        return nearest ?? fallback;
    }
}
```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter IslandGesturesTests`
Expected: Passed (all existing + 5 new tests).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Island/IslandGestures.cs tests/Isla.Tests/IslandGesturesTests.cs
git commit -m "feat: add IslandDragRules for detach, magnetic top snap, and monitor lookup"
```

---

### Task 3: Floating Anchor Persistence & Live Sync in `AppSettings`, `SettingsService`, `SettingsViewModel`

**Files:**
- Modify: `src/Isla/Settings/AppSettings.cs`
- Modify: `src/Isla/Settings/SettingsService.cs`
- Modify: `src/Isla/Settings/SettingsViewModel.cs`
- Test: `tests/Isla.Tests/SettingsServiceTests.cs`
- Test: `tests/Isla.Tests/SettingsViewModelTests.cs`

- [ ] **Step 1: Add failing tests to `SettingsServiceTests.cs` and `SettingsViewModelTests.cs`**

Append to `tests/Isla.Tests/SettingsServiceTests.cs`:

```csharp
    [Fact]
    public void Load_round_trips_and_normalizes_floating_position()
    {
        var svc = new SettingsService(tempDir);
        svc.Save(new AppSettings
        {
            Shape = IslandShape.Floating,
            FloatingCenterXDip = 640.5,
            FloatingTopDip = 120.25,
        });

        var loaded = svc.Load();
        Assert.Equal(640.5, loaded.FloatingCenterXDip);
        Assert.Equal(120.25, loaded.FloatingTopDip);

        // Negative or partial pair resets both to null.
        File.WriteAllText(SettingsFile, "{ \"FloatingCenterXDip\": -10, \"FloatingTopDip\": 50 }");
        var neg = svc.Load();
        Assert.Null(neg.FloatingCenterXDip);
        Assert.Null(neg.FloatingTopDip);

        File.WriteAllText(SettingsFile, "{ \"FloatingCenterXDip\": 300 }");
        var partial = svc.Load();
        Assert.Null(partial.FloatingCenterXDip);
        Assert.Null(partial.FloatingTopDip);
    }
```

Append to `tests/Isla.Tests/SettingsViewModelTests.cs`:

```csharp
    [Fact]
    public void Switching_to_notch_or_changing_monitor_clears_saved_floating_anchor()
    {
        settings.Shape = IslandShape.Floating;
        settings.FloatingCenterXDip = 500;
        settings.FloatingTopDip = 300;
        var vm = Make();

        vm.Shape = IslandShape.Notch;
        Assert.Null(settings.FloatingCenterXDip);
        Assert.Null(settings.FloatingTopDip);

        settings.Shape = IslandShape.Floating;
        settings.FloatingCenterXDip = 500;
        settings.FloatingTopDip = 300;
        vm.SelectedMonitor = vm.Monitors[2];

        Assert.Null(settings.FloatingCenterXDip);
        Assert.Null(settings.FloatingTopDip);
    }

    [Fact]
    public void SyncFromSettings_refreshes_shape_and_monitor_without_reapplying()
    {
        var vm = Make();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        settings.Shape = IslandShape.Floating;
        settings.MonitorDeviceName = @"\\.\DISPLAY1";
        vm.SyncFromSettings();

        Assert.Equal(IslandShape.Floating, vm.Shape);
        Assert.Equal(@"\\.\DISPLAY1", vm.SelectedMonitor.DeviceName);
        Assert.Contains(nameof(SettingsViewModel.Shape), changed);
        Assert.Contains(nameof(SettingsViewModel.SelectedMonitor), changed);
        Assert.Equal(0, applies);
    }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter "SettingsServiceTests|SettingsViewModelTests"`
Expected: Compile error (`FloatingCenterXDip`, `FloatingTopDip`, `SyncFromSettings` not found).

- [ ] **Step 3: Implement changes in `AppSettings.cs`, `SettingsService.cs`, and `SettingsViewModel.cs`**

1. In `src/Isla/Settings/AppSettings.cs`, right after `MonitorDeviceName`:
```csharp
    /// <summary>Saved monitor-local DIP anchor (pill horizontal center X, pill top Y) when Floating; null = top-center.</summary>
    public double? FloatingCenterXDip { get; set; }

    public double? FloatingTopDip { get; set; }
```

2. In `src/Isla/Settings/SettingsService.cs`, inside `Normalize(AppSettings s)`:
```csharp
        if (s.FloatingCenterXDip is not { } fx || s.FloatingTopDip is not { } fy
            || !double.IsFinite(fx) || !double.IsFinite(fy)
            || fx < 0 || fy < 0)
        {
            s.FloatingCenterXDip = null;
            s.FloatingTopDip = null;
        }
```

3. In `src/Isla/Settings/SettingsViewModel.cs`:
   - Update `Shape` setter:
     ```csharp
     public IslandShape Shape
     {
         get => settings.Shape;
         set => Change(settings.Shape != value, () =>
         {
             settings.Shape = value;
             if (value == IslandShape.Notch)
             {
                 settings.FloatingCenterXDip = null;
                 settings.FloatingTopDip = null;
             }
         });
     }
     ```
   - Update `SelectedMonitor` setter:
     ```csharp
     public MonitorOption SelectedMonitor
     {
         get => selectedMonitor;
         set
         {
             if (value is not null && SetProperty(ref selectedMonitor, value))
             {
                 Change(true, () =>
                 {
                     settings.MonitorDeviceName = value.DeviceName;
                     settings.FloatingCenterXDip = null;
                     settings.FloatingTopDip = null;
                 });
             }
         }
     }
     ```
   - Add `SyncFromSettings()`:
     ```csharp
     /// <summary>Refreshes Shape and SelectedMonitor after the user drags the island directly.</summary>
     public void SyncFromSettings()
     {
         OnPropertyChanged(nameof(Shape));
         var match = Monitors.FirstOrDefault(o => o.DeviceName == settings.MonitorDeviceName) ?? Monitors[0];
         if (!Equals(selectedMonitor, match))
         {
             selectedMonitor = match;
             OnPropertyChanged(nameof(SelectedMonitor));
         }
     }
     ```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter "SettingsServiceTests|SettingsViewModelTests"`
Expected: Passed (all existing + 3 new tests).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Settings/AppSettings.cs src/Isla/Settings/SettingsService.cs src/Isla/Settings/SettingsViewModel.cs tests/Isla.Tests/SettingsServiceTests.cs tests/Isla.Tests/SettingsViewModelTests.cs
git commit -m "feat: persist and normalize monitor-relative floating anchor in settings"
```

---

### Task 4: Win32 `GetCursorPos` & `IslandWindow` Free Drag + Live Magnetic Dock

**Files:**
- Modify: `src/Isla/Interop/NativeMethods.cs`
- Modify: `src/Isla/Island/IslandWindow.xaml`
- Modify: `src/Isla/Island/IslandWindow.xaml.cs`
- Test: `tests/Isla.Tests/XamlHygieneTests.cs`

- [ ] **Step 1: Add failing XAML test to `tests/Isla.Tests/XamlHygieneTests.cs`**

Append to `tests/Isla.Tests/XamlHygieneTests.cs`:

```csharp
    [Fact]
    public void IslandWindow_exposes_ExpandedHeader_drag_bar()
    {
        var islandPath = Path.Combine(SourceRoot(), "Island", "IslandWindow.xaml");
        var text = File.ReadAllText(islandPath, Encoding.UTF8);

        Assert.Contains("x:Name=\"ExpandedHeader\"", text);
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter XamlHygieneTests`
Expected: FAIL (`Not found: "x:Name="ExpandedHeader""`).

- [ ] **Step 3: Add `POINT` and `GetCursorPos` to `src/Isla/Interop/NativeMethods.cs`**

Right below `RECT` in `src/Isla/Interop/NativeMethods.cs`:

```csharp
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);
```

- [ ] **Step 4: Add `x:Name="ExpandedHeader" Background="Transparent"` in `src/Isla/Island/IslandWindow.xaml`**

Change line 53 of `src/Isla/Island/IslandWindow.xaml`:
```xml
                    <DockPanel x:Name="ExpandedHeader" DockPanel.Dock="Top" Margin="0,0,0,10" Background="Transparent" Cursor="Hand">
```

- [ ] **Step 5: Implement free drag, magnetic dock, cancel/revert, and edge-safe repositioning in `src/Isla/Island/IslandWindow.xaml.cs`**

Key changes in `src/Isla/Island/IslandWindow.xaml.cs`:

1. Add event args record right above `IslandWindow`:
   ```csharp
   public sealed record IslandPlacementCommitEventArgs(IslandShape Shape, MonitorInfo Monitor, Point? FloatingAnchorDip);
   ```
2. Hook `ExpandedHeader` alongside `Pill` and `HiddenHitArea` for `MouseLeftButtonDown`, `MouseMove`, `MouseLeftButtonUp`, and `LostMouseCapture`.
3. Add `public event EventHandler<IslandPlacementCommitEventArgs>? PlacementCommitted;`.
4. Add state fields:
   - `private Point? floatingAnchor;`
   - `private bool isFreeDragging;`
   - `private bool isSnappedToNotch;`
   - `private bool canSnapToNotch;`
   - `private NativeMethods.POINT? dragStartCursorPx;`
   - `private double grabOffsetFromPillCenterXDip;`
   - `private double grabOffsetFromPillTopDip;`
   - `private IReadOnlyList<MonitorInfo> dragMonitors = [];`
   - `private IslandShape preDragShape;`
   - `private MonitorInfo? preDragMonitor;`
   - `private Point? preDragAnchor;`
   - `private UIElement? dragCaptureOwner;`
5. Update `PlaceOn(MonitorInfo target, Point? floatingAnchorDip = null)`:
   ```csharp
   public void PlaceOn(MonitorInfo target, Point? floatingAnchorDip = null)
   {
       monitor = target;
       floatingAnchor = floatingAnchorDip;
       if (hwnd == IntPtr.Zero)
       {
           return; // applied in OnSourceInitialized
       }

       MoveWindowTo(target, shape, vm.State, floatingAnchor);
   }

   private void MoveWindowTo(MonitorInfo target, IslandShape targetShape, IslandState targetState, Point? anchorDip)
   {
       var (x, y) = IslandLayout.WindowPositionPx(target, targetShape, targetState, anchorDip);
       NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
           NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
   }
   ```
6. Update `OnDpiChanged`: skip `PlacementInvalidated` while `isFreeDragging` is true.
7. Update `ApplyState`: after `IslandAnimator.AnimateTo(...)`, if `monitor is not null && hwnd != IntPtr.Zero && !isFreeDragging`, call `MoveWindowTo(monitor, shape, state, floatingAnchor)`.
8. Add `ApplyShapeVisual(IslandShape nextShape)` helper (used mid-drag for instant zero-flicker Notch ↔ Floating morph without resetting timers or focus).
9. Update `OnPressed`:
   - If `sender == Pill && vm.State == IslandState.Expanded` → return (don't intercept widget content).
   - If `sender == ExpandedHeader` → only start when `vm.State == IslandState.Expanded` AND click did not originate inside a `System.Windows.Controls.Primitives.ButtonBase`.
   - Record `NativeMethods.GetCursorPos(out var cursorPx)` and `NativeMethods.GetWindowRect(hwnd, out var winRect)` + current `monitor.DpiScale` + `IslandLayout.Compute(shape, vm.State)` to compute `grabOffsetFromPillCenterXDip` and `grabOffsetFromPillTopDip`, save `preDragShape`/`preDragMonitor`/`preDragAnchor`, capture mouse, and set `e.Handled = true`.
10. Update `OnDragMoved`:
   - Read `NativeMethods.GetCursorPos(out var cursorPx)`.
   - If `!isFreeDragging`: compute `(dxDip, dyDip)` from `(cursorPx - startPx) / scale` and dispatch `IslandDragRules.ClassifyDragStart(vm.State, shape, dxDip, dyDip, released: false)`:
     - `HideUp` → `EndDrag()`, `vm.HideForNowCommand.Execute(null)`
     - `RevealDown` → `EndDrag()`, `RestoreFromHidden()`
     - `BeginFreeDrag` → enter `isFreeDragging = true`, `dragMonitors = MonitorService.GetMonitors()`, `isSnappedToNotch = false`, `canSnapToNotch = preDragShape == IslandShape.Floating`, `ApplyShapeVisual(IslandShape.Floating)` (if previously `Notch`), and fall through immediately to position update!
   - If `isFreeDragging`:
     - Find `targetMonitor = IslandDragRules.FindMonitorAtPoint(dragMonitors, cursorPx.X, cursorPx.Y, monitor)`.
     - Compute `pillCenterXDip` and `pillTopDip` relative to `targetMonitor.BoundsPx` using `targetMonitor.DpiScale` and the stored grab offsets.
     - If `!canSnapToNotch && (pillTopDip >= IslandDragRules.DockSnapExitDip || (preDragMonitor is not null && targetMonitor.DeviceName != preDragMonitor.DeviceName))` → `canSnapToNotch = true`.
     - Evaluate `nextSnapped = IslandDragRules.ShouldSnapToNotch(pillTopDip, isSnappedToNotch, canSnapToNotch)`.
     - If `nextSnapped`: set `isSnappedToNotch = true`, `ApplyShapeVisual(IslandShape.Notch)`, `monitor = targetMonitor`, `floatingAnchor = null`, `MoveWindowTo(targetMonitor, IslandShape.Notch, vm.State, null)`.
     - Else: set `isSnappedToNotch = false`, `ApplyShapeVisual(IslandShape.Floating)`, `var clamped = IslandLayout.ClampFloatingAnchor(targetMonitor.BoundsDip, new Point(pillCenterXDip, pillTopDip), vm.State)`, `monitor = targetMonitor`, `floatingAnchor = clamped`, `MoveWindowTo(targetMonitor, IslandShape.Floating, vm.State, clamped)`.
11. Update `OnReleased`:
   - If `isFreeDragging`: capture final `(shape, monitor, floatingAnchor)`, call `EndDrag()`, raise `PlacementCommitted?.Invoke(this, new IslandPlacementCommitEventArgs(committedShape, committedMonitor, committedAnchor))`, call `SyncAutoHideTimer()`.
   - Else: run `IslandDragRules.ClassifyDragStart(..., released: true)` → if `Click`, call `OnPillClick()`.
12. Add `CancelDrag()`: restores `preDragShape`, `preDragMonitor`, `preDragAnchor`, re-moves window, calls `EndDrag()`. Wired to `LostMouseCapture` (when `isFreeDragging`) and `Key.Escape` in `OnKeyDown` (if `isFreeDragging`, cancel drag and return without collapsing!).
13. Update `OnHideAgainTick`: return immediately if `isFreeDragging`.

- [ ] **Step 6: Run tests to verify `XamlHygieneTests` and build pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter XamlHygieneTests`
Expected: Passed (all tests pass, 0 warnings).

- [ ] **Step 7: Commit**

```powershell
git add src/Isla/Interop/NativeMethods.cs src/Isla/Island/IslandWindow.xaml src/Isla/Island/IslandWindow.xaml.cs tests/Isla.Tests/XamlHygieneTests.cs
git commit -m "feat: add multi-monitor free drag and live magnetic top-edge dock to IslandWindow"
```

---

### Task 5: Wire Placement Persistence & Live Settings Sync in `App.xaml.cs` + Release Build

**Files:**
- Modify: `src/Isla/App.xaml.cs`

- [ ] **Step 1: Update `src/Isla/App.xaml.cs`**

Make these exact edits in `src/Isla/App.xaml.cs`:

1. Store `private SettingsViewModel? settingsViewModel;` next to `settingsWindow`.
2. In `OnStartup`, subscribe `window.PlacementCommitted += OnPlacementCommitted;` right next to `window.PlacementInvalidated += (_, _) => Replace();`.
3. In `ShowSettings()`, store `settingsViewModel = vm;` and clear `settingsViewModel = null;` inside `settingsWindow.Closed`.
4. Add `OnPlacementCommitted`:
   ```csharp
   private void OnPlacementCommitted(object? sender, IslandPlacementCommitEventArgs e)
   {
       currentMonitor = e.Monitor;
       settings.Shape = e.Shape;
       settings.MonitorDeviceName = e.Monitor.IsPrimary && settings.MonitorDeviceName is null
           ? null
           : e.Monitor.DeviceName;
       settings.FloatingCenterXDip = e.FloatingAnchorDip?.X;
       settings.FloatingTopDip = e.FloatingAnchorDip?.Y;
       settingsService.Save(settings);
       settingsViewModel?.SyncFromSettings();
   }
   ```
5. In `Replace()`:
   ```csharp
   private void Replace()
   {
       var picked = MonitorPicker.Pick(MonitorService.GetMonitors(), settings.MonitorDeviceName);
       if (picked is not null)
       {
           currentMonitor = picked;
       }
       if (currentMonitor is not null)
       {
           Point? savedAnchor = settings.Shape == IslandShape.Floating
               && settings.FloatingCenterXDip is { } fx
               && settings.FloatingTopDip is { } fy
               ? new Point(fx, fy)
               : null;
           window?.PlaceOn(currentMonitor, savedAnchor);
       }
   }
   ```

- [ ] **Step 2: Run full Release test suite and verify build**

Run: `dotnet test E:\antigravity\isla\Isla.slnx -c Release`
Expected: Exit code 0, all tests pass, 0 warnings, 0 errors, updated Release `Isla.exe` produced.

- [ ] **Step 3: Commit**

```powershell
git add src/Isla/App.xaml.cs
git commit -m "feat: persist dragged island placement and sync open Settings window"
```
