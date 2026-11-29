# Multi-AI Daily & Weekly Limits Widget Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a standalone `AI Limits` widget tracking Claude Code (local JSONL tokens), Codex (local JSONL 5h/7d % & reset timers), and Antigravity/custom AI agents (persisted hook & manual turns) with once-per-window 80%/100% visual peeks and live Settings configuration.

**Architecture:** Clean pluggable `IAiUsageProvider` interface with mtime-cached local log readers (`ClaudeCodeUsageProvider`, `CodexUsageProvider`) and persisted turn store (`HookActivityUsageProvider`), aggregated in `AiLimitsWidgetViewModel` (`IWidget`, `IPeekSource`) with dedicated `AiLimitsExpandedView` and `AiLimitsPeekView`, configurable via `AppSettings.AiLimits` and the Settings `Widgets` tab.

**Tech Stack:** C# / .NET 10 WPF (`net10.0-windows10.0.19041.0`), `System.Text.Json`, `CommunityToolkit.Mvvm` 8.4.0, xUnit 2.9.3.

**Design Spec:** `docs/superpowers/specs/2026-11-29-ai-limits-widget-design.md`

---

### Task 1: `AiLimitsSettings` & `WidgetIds.AiLimits` in Settings Layer (TDD)
- Modify: `src/Isla/Settings/AppSettings.cs`, `src/Isla/Settings/SettingsService.cs`, `src/Isla/Settings/SettingsViewModel.cs`
- Test: `tests/Isla.Tests/SettingsServiceTests.cs`, `tests/Isla.Tests/SettingsViewModelTests.cs`

### Task 2: Core Models, `ClaudeCodeUsageProvider`, `CodexUsageProvider`, and `HookActivityUsageProvider` (TDD)
- Create: `src/Isla/Widgets/AiLimits/AiUsageModels.cs`
- Create: `src/Isla/Widgets/AiLimits/ClaudeCodeUsageProvider.cs`
- Create: `src/Isla/Widgets/AiLimits/CodexUsageProvider.cs`
- Create: `src/Isla/Widgets/AiLimits/HookActivityUsageProvider.cs`
- Test: `tests/Isla.Tests/AiUsageProvidersTests.cs`

### Task 3: `AiLimitsWidgetViewModel` & Once-Per-Window Smart Peek Alerts (TDD)
- Create: `src/Isla/Widgets/AiLimits/AiLimitsWidgetViewModel.cs`
- Test: `tests/Isla.Tests/AiLimitsWidgetViewModelTests.cs`

### Task 4: `AiLimitsExpandedView`, `AiLimitsPeekView`, `WidgetTemplates`, `SettingsWindow`, and `App.xaml.cs` Wiring (TDD)
- Create: `src/Isla/Widgets/AiLimits/AiLimitsExpandedView.xaml` & `.xaml.cs`
- Create: `src/Isla/Widgets/AiLimits/AiLimitsPeekView.xaml` & `.xaml.cs`
- Modify: `src/Isla/Island/WidgetTemplates.xaml`, `src/Isla/Settings/SettingsWindow.xaml`, `src/Isla/App.xaml.cs`
- Test: `tests/Isla.Tests/XamlHygieneTests.cs` + full Release build & test suite (`dotnet test Isla.slnx -c Release`)
