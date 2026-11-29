# Real Multi-AI Subscription Limits Implementation Plan (v2)

**Goal:** Rebuild `AI Limits` around real 5-hour and Weekly subscription `%` + exact reset times from Claude Code `statusLine`, Antigravity CLI `statusLine`, and Codex local session logs, removing fake token/turn budgets.

### Task 1: `StatusLineParser`, `StatusLineMerger`, `AiLimitsCacheStore` & `--statusline` CLI in `Isla.Hook` (TDD)
- Create: `src/Isla.Hook/StatusLineLimits.cs` (`StatusLineLimitWindow`, `StatusLineLimitSnapshot`, `StatusLineParser`, `AiLimitsCacheStore`, `StatusLineMerger`)
- Modify: `src/Isla.Hook/Program.cs` (handle `--statusline --agent claude|antigravity [--cache <path>] [--pipe <name>]`)
- Test: `tests/Isla.Tests/StatusLineLimitsTests.cs`

### Task 2: Replace Fake Token/Turn Providers with `StatusLineCacheUsageProvider` + Updated `CodexUsageProvider` & `AiLimitsWidgetViewModel` (TDD)
- Remove: `src/Isla/Widgets/AiLimits/ClaudeCodeUsageProvider.cs`, `src/Isla/Widgets/AiLimits/HookActivityUsageProvider.cs`
- Create: `src/Isla/Widgets/AiLimits/StatusLineCacheUsageProvider.cs`, `src/Isla/Widgets/AiLimits/IAiStatusLineController.cs`
- Modify: `src/Isla/Widgets/AiLimits/AiUsageModels.cs`, `src/Isla/Widgets/AiLimits/CodexUsageProvider.cs`, `src/Isla/Widgets/AiLimits/AiLimitsWidgetViewModel.cs`
- Modify: `src/Isla/Settings/AppSettings.cs`, `src/Isla/Settings/SettingsService.cs`, `src/Isla/Settings/SettingsViewModel.cs`
- Test: `tests/Isla.Tests/AiUsageProvidersTests.cs`, `tests/Isla.Tests/AiLimitsWidgetViewModelTests.cs`, `tests/Isla.Tests/SettingsServiceTests.cs`, `tests/Isla.Tests/SettingsViewModelTests.cs`

### Task 3: Redesigned Stacked 5h/Weekly UI, Settings StatusLine Toggles & `App.xaml.cs` Instant Pipe Refresh (TDD)
- Modify: `src/Isla/Widgets/AiLimits/AiLimitsExpandedView.xaml`, `src/Isla/Settings/SettingsWindow.xaml`, `src/Isla/App.xaml.cs`
- Run full Release build & test suite (`dotnet test Isla.slnx -c Release`)
