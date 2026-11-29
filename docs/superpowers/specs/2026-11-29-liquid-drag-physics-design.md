# Liquid / Slime Drag Physics & Floating Auto-Hide Design

**Date:** 2026-11-29  
**Project:** Isla (`src/Isla`)  
**Scope:** Refined liquid/slime drag animation (rubber-band Notch pull-off with pinching cubic-Bézier metaball neck, spring-interpolated free-drag glide with subtle velocity squash-and-stretch and micro-tilt, smooth liquid top-edge absorption, and zero-idle settle) plus skipping idle auto-hide while Floating.

---

## 1. Visual & Physical Behavior

1. **Notch Pull-Off (Slime Tension & Breakaway):**
   - Straight upward pull (`dy <= -14 DIPs`, `|dx| < 14 DIPs`) on a docked Notch still triggers `HideUp` immediately.
   - Hand jitter (`pull <= 4 DIPs`) triggers zero visual distortion so normal clicks stay crisp.
   - Pulling past `4 DIPs` up to `42 DIPs` (`BreakawayDistance`) keeps the window at the top edge while elastically translating `Pill` via GPU `TranslateTransform` (`0 → 26 DIPs` downward with exponential rubber-band resistance, leaning horizontally up to `±36 DIPs`), subtly stretching it (`ScaleX: 1.0 → 0.95`, `ScaleY: 1.0 → 1.08`), progressively rounding its top corners, and rendering a smooth concave cubic-Bézier `LiquidBridge` `Path` bridging `y = 0` to the pill's body that pinches down to a ~9 px strand right before breakaway.
   - Releasing before breakaway boings the pill smoothly back into the top Notch via an underdamped spring (`ω = 26`, `ζ = 0.55`).
   - Crossing `42 DIPs` snaps the neck cleanly away, enters `Floating` at the pill's exact stretched screen position (zero jump), and injects a refined droplet recoil impulse (`ScaleVelX += 2.2`, `ScaleVelY -= 2.2`).
2. **Free-Drag Spring Glide + Subtle Velocity Deformation:**
   - Window position `(PosXPx, PosYPx)` chases target `(TargetXPx, TargetYPx)` via a 2D spring (`ω = 28`, `ζ = 0.88`, clamped `dt <= 33 ms`, sub-stepped when `dt > 16 ms`).
   - DIP velocity drives volume-preserving squash-and-stretch (`ScaleX`/`ScaleY` capped at `±7%` via an underdamped jelly spring `ω = 24`, `ζ = 0.52`) and trailing micro-skew (`SkewX` capped at `±3.5°`).
3. **Magnetic Top-Edge Absorption ("Eaten by the Top"):**
   - Entering the top dock zone glides smoothly via the position spring to top-center `y = 0` rather than teleporting.
   - Within `26 DIPs` of the top edge, `LiquidBridge` briefly flares to visually melt the pill into the ceiling, corners flatten to `Notch`, and a soft merge squish (`ScaleVelX += 1.8`, `ScaleVelY -= 1.4`) settles it flush into the top edge.
4. **Zero Idle CPU & Animation Respect:**
   - After mouse release, `CompositionTarget.Rendering` runs only until all springs satisfy `IsSettled` (~200–280 ms), then snaps exact final pixels, resets transforms to identity, collapses `LiquidBridge`, and unhooks `CompositionTarget.Rendering`.
   - When `SystemParameters.ClientAreaAnimation == false`, skips springs/bridge and moves directly.
5. **Floating Skips Idle Auto-Hide:**
   - `HoverPolicy.ShouldArmAutoHide(state, seconds, shape)` and `HoverPolicy.ShouldHideAgain(state, mouseOver, sinceRestore, seconds, shape)` return `false` when `shape == IslandShape.Floating`, so a floating pill never auto-hides back to the top bump until docked back to `Notch` (explicit right-click "Hide for now" still works).

---

## 2. Components

- **`src/Isla/Island/LiquidDragPhysics.cs`:** Pure, zero-WPF physics & geometry engine (`LiquidPullState`, `LiquidBridgeShape`, `LiquidDragPhysics`).
- **`src/Isla/Island/IslandGestures.cs`:** Optional `IslandShape shape = IslandShape.Notch` parameter on `HoverPolicy.ShouldArmAutoHide` and `HoverPolicy.ShouldHideAgain`.
- **`src/Isla/Island/IslandWindow.xaml` & `.xaml.cs`:** Adds `LiquidBridge` `Path` and `PillScale`/`PillSkew`/`PillTranslate` transforms; integrates pull-off tension, spring glide, dock merge bridge, and post-release settle into the VSync `CompositionTarget.Rendering` loop.

---

## 3. Testing Plan

- **`tests/Isla.Tests/LiquidDragPhysicsTests.cs`:** Pull-off jitter deadzone, rubber-band monotonic cap & breakaway threshold, Bézier neck pinch geometry, spring convergence & large-`dt` stability, velocity squash/skew caps, jelly impulse oscillation & settle detection.
- **`tests/Isla.Tests/IslandGesturesTests.cs`:** `HoverPolicy` skips auto-hide when `IslandShape.Floating` and still arms/hides when `IslandShape.Notch`.
- **`tests/Isla.Tests/XamlHygieneTests.cs`:** Verifies `LiquidBridge`, `PillScale`, `PillSkew`, and `PillTranslate` exist in `IslandWindow.xaml`.
