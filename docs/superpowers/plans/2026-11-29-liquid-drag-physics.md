# Liquid / Slime Drag Physics Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add refined liquid/slime drag animations (Notch pull-off Bézier neck & breakaway recoil, spring-glided free drag with subtle velocity squash-and-stretch/micro-tilt, smooth top-edge absorption, zero-idle settle) and skip idle auto-hide when Floating.

**Architecture:** Place all rubber-band pull math, cubic-Bézier liquid bridge coordinates, and 2D position/jelly spring solvers inside a pure `LiquidDragPhysics` module (`src/Isla/Island/LiquidDragPhysics.cs`). Extend `HoverPolicy` with an optional `IslandShape` parameter so Floating skips idle auto-hide, and connect GPU transforms + `LiquidBridge` `Path` into `IslandWindow`'s existing VSync `CompositionTarget.Rendering` loop.

**Tech Stack:** C# / .NET 10 WPF (`net10.0-windows10.0.19041.0`), `System.Windows.Media` (`PathGeometry`, `BezierSegment`, `ScaleTransform`, `SkewTransform`, `TranslateTransform`), xUnit 2.9.3.

**Design Spec:** `docs/superpowers/specs/2026-11-29-liquid-drag-physics-design.md`

---

### Task 1: `LiquidDragPhysics` Pure Spring & Metaball Bridge Engine (TDD)
- Create: `src/Isla/Island/LiquidDragPhysics.cs`
- Test: `tests/Isla.Tests/LiquidDragPhysicsTests.cs`
- Verify RED → implement → verify GREEN → commit.

### Task 2: Skip Idle Auto-Hide While Floating in `HoverPolicy` (TDD)
- Modify: `src/Isla/Island/IslandGestures.cs`
- Test: `tests/Isla.Tests/IslandGesturesTests.cs`
- Verify RED → implement → verify GREEN → commit.

### Task 3: `IslandWindow` Liquid Bridge Visuals & VSync Spring Integration (TDD)
- Modify: `src/Isla/Island/IslandWindow.xaml`
- Modify: `src/Isla/Island/IslandWindow.xaml.cs`
- Test: `tests/Isla.Tests/XamlHygieneTests.cs`
- Verify RED → implement → run full Release test suite & rebuild `Isla.exe` → commit.
