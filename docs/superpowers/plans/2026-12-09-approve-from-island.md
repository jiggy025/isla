# Approve From the Island Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Approve or Deny a pending Claude permission request from the island's peek or General list.

**Architecture:** For Claude `PermissionRequest`, `Isla.Hook` opens a two-way connection to Isla's pipe, sends the request (with a request id and a readable summary), and waits for one reply line; it prints Claude's official allow/deny JSON or nothing. Isla keeps the connection open while the request is pending, shows Approve/Deny, and writes exactly one reply. Both ends verify the other is the installed Isla / Isla.Hook. A Settings switch (on by default) gates it and makes sure the hook entry's timeout is long enough.

**Tech Stack:** C#/.NET 10 WPF, CommunityToolkit.Mvvm (hand-written SetProperty), xUnit, Windows named pipes (`GetNamedPipeServerProcessId` / `GetNamedPipeClientProcessId`).

**Spec:** `docs/superpowers/specs/2026-12-09-approve-from-island-design.md`

## Global Constraints
- Approve/Deny apply to one request only; never write permission rules (`updatedPermissions`), never `updatedInput`.
- Any failure, timeout, wrong peer, Isla not running, or switch off → the hook prints nothing and exits 0 (Claude's normal prompt).
- Hook wait limit 300 s; the PermissionRequest hook entry's `timeout` is 330 s. Other Isla hook entries keep 5 s.
- Deny message text: `Denied from Isla`.
- Never truncate the shown command; if the summary can't be shown whole, show no Approve button.
- UI copies existing styles (row and pill buttons already in General / Claude peek). No new colours, sizes or radii.
- Claude only; Antigravity behaviour unchanged.

## Review Focus
1. Two requests pending in one session: each row's buttons answer its own request (routing by request id).
2. The hook process is killed by Claude while waiting: Isla's row clears and no reply is written to a dead pipe.
3. A non-Isla program connects with a request frame: no buttons; a non-Isla pipe server answers the hook: hook ignores it.
4. Switch turned off while a request is pending: the waiting hook gets "no decision" at once.
5. Isla restarts while a hook waits: hook falls back (connection lost) and Claude shows its prompt.

---

### Task 0: Experiment — how Claude waits for a PermissionRequest hook

**Files:** none committed (throwaway project folder in the scratchpad).

- [ ] In a scratch folder, add `.claude/settings.local.json` with a PermissionRequest command hook that logs its start time, sleeps 20 s, and prints nothing. Never edit `~/.claude/settings.json` for this.
- [ ] With Jiggy at the keyboard: run terminal `claude` in that folder and ask for a command needing permission. Record whether Claude's own prompt appears before the 20 s end, and whether answering it ends the hook process (log the exit time).
- [ ] Same in a Claude Desktop Code session opened on that folder.
- [ ] Record results and the resulting ruling in the ledger: (a) terminal shows its prompt while waiting → buttons for terminal too; otherwise terminal gets no buttons (`CLAUDE_CODE_ENTRYPOINT` ≠ `claude-desktop`); (b) whether Claude ends the hook when answered elsewhere.

### Task 1: Hook side

**Files:** Create `src/Isla.Hook/PermissionRelay.cs`. Modify `src/Isla.Hook/Program.cs` (`Run`), `src/Isla.Hook/HookFraming.cs`. Test: `tests/Isla.Tests/PermissionRelayTests.cs`.

**Interfaces — Produces:**
- `static string ToolSummary.Describe(string? toolName, JsonElement? toolInput)` — Bash → `command`; Edit/Write/Read/NotebookEdit → `file_path`; others → `key=value` pairs (compact JSON values); null input → tool name.
- Request frame: today's `BuildPipeLine` JSON plus `"request_id"` (new GUID "N") and `"summary"`; event stays `PermissionRequest`.
- Reply line from Isla: `{"request_id":"...","decision":"allow"|"deny"|"none"}`.
- `static string? PermissionDecisionJson.For(string decision)` → allow/deny JSON per spec (deny message `Denied from Isla`), `null` for anything else.
- `static bool PeerCheck.IsTrustedIsla(string? serverExePath, string hookDirectory, string localAppData)` — true only for `Isla.exe` in the hook's own folder or under `%LOCALAPPDATA%\Isla\`.
- `PermissionRelay.Run(...)`: offers buttons only when `CLAUDE_CODE_ENTRYPOINT` allows it per Task 0's ruling; connects (`PipeDirection.InOut`, connect timeout 150 ms), checks the server process, sends the frame, reads one reply (300 s), prints `PermissionDecisionJson.For(...)` if the reply's `request_id` matches.

- [ ] **Tests:** `Describe_*` for Bash/Edit/MCP/null; `Decision_json_allow_and_deny_match_spec_and_unknown_is_null`; `Peer_check_accepts_only_installed_isla_paths`; `Relay_prints_allow_when_isla_replies_allow` and `Relay_prints_nothing_when_*` (no server, wrong request_id, "none", server closes) using an in-test `NamedPipeServerStream` with a unique pipe name and an injected peer check.
- [ ] Run → FAIL. Implement. Run `dotnet test` → green. Commit `feat(hook): relay Claude permission requests to Isla and print its decision`.

### Task 2: Pipe server — hold permission requests open

**Files:** Modify `src/Isla/Widgets/Claude/ClaudePipeServer.cs`, `ClaudeHookEvent.cs` (`RequestId`, `Summary`), `IClaudeEventSource`. Create `src/Isla/Widgets/Claude/PendingPermission.cs`. Test: `tests/Isla.Tests/ClaudePipeServerPermissionTests.cs`.

**Interfaces — Produces:**
- `sealed class PendingPermission { string RequestId; string SessionId; string ToolName; string Summary; string Cwd; bool TrySend(string decision); event EventHandler? Closed; }` — `TrySend` writes the reply line once (later calls return false); `Closed` fires (on the UI thread) when the hook disconnects or after a reply.
- `IClaudeEventSource` gains `event EventHandler<PendingPermission>? PermissionRequested;`
- Server: `PipeDirection.InOut`; a frame with `request_id` from a client whose process is the installed `Isla.Hook.exe` (`GetNamedPipeClientProcessId`, injectable check) raises `PermissionRequested` and keeps the stream open; other clients' frames are handled as today (plain event, no buttons).
- [ ] **Tests:** `Request_from_trusted_client_raises_PermissionRequested_and_reply_reaches_client`; `Second_TrySend_is_ignored`; `Client_disconnect_fires_Closed`; `Untrusted_client_request_is_a_plain_event`; existing pipe tests still pass.
- [ ] Run → FAIL. Implement. `dotnet test` → green. Commit `feat(claude): keep permission requests open for an island reply`.

### Task 3: Session model

**Files:** Modify `ClaudeCodeWidgetViewModel.cs`, `ClaudeSessionViewModel.cs`. Create `src/Isla/Widgets/Claude/PermissionRequestViewModel.cs`. Test: `tests/Isla.Tests/ClaudePermissionTests.cs`.

**Interfaces:**
- Consumes: Task 2's `PendingPermission`, `PermissionRequested`.
- Produces: `ClaudeSessionViewModel.PendingPermissions` (`ObservableCollection<PermissionRequestViewModel>`); `PermissionRequestViewModel { ToolName, Summary, Cwd, CanApprove, IRelayCommand ApproveCommand, DenyCommand }`; `ClaudeCodeWidgetViewModel.IsApproveEnabled` (bool, set by App).
- Rules: add on `PermissionRequested` (session created if missing, status NeedsYou); remove on reply, `Closed`, or session events Stop/StopFailure/SessionEnd/UserPromptSubmit (which also `TrySend("none")`); NOT on Notification/PreToolUse/PostToolUse. `IsApproveEnabled == false` → `TrySend("none")` at once, no row. `CanApprove` false when the summary is cut by the 64 KB frame limit.
- [ ] **Tests:** `Request_adds_row_and_session_needs_you`; `Two_requests_route_their_own_replies`; `Approve_sends_allow_and_removes_row`; `Deny_sends_deny`; `Closed_removes_row_without_reply`; `Stop_clears_and_sends_none`; `Notification_and_PostToolUse_do_not_clear`; `Disabled_answers_none_immediately`.
- [ ] Run → FAIL. Implement. `dotnet test` → green. Commit `feat(claude): track pending permission requests per session`.

### Task 4: UI — General rows and Claude peek

**Files:** Modify `GeneralPeekItemViewModel.cs`, `GeneralSpaceViewModel.cs` (one list row per pending request, before the session's own row), `GeneralSpaceExpandedView.xaml`, `ClaudePeekView.xaml`. Test: `GeneralSpaceViewModelTests.cs`.

- [ ] **Tests:** `Pending_permission_gets_its_own_row_with_summary_and_buttons`; `Row_without_CanApprove_has_no_approve`; XAML hygiene tests pass.
- [ ] Implement: row shows `ToolName: Summary` (wrapping) and the folder; Deny and Approve pill buttons styled like the list's existing "Clear"/"Open" pills; the Claude peek shows the newest pending request with the same two buttons.
- [ ] `dotnet test` → green; Release build 0 warnings. Commit `feat(general): Approve and Deny buttons for Claude permission requests`.

### Task 5: Setting and hook timeout

**Files:** `AppSettings.cs` (`bool? ApproveFromIsland`), `SettingsService.Normalize` (null → true), `SettingsViewModel.cs` + `SettingsWindow.xaml` (switch in the AI group), `ClaudeHooksMerger.cs` (PermissionRequest entry `timeout` 330, others 5), `IAiHookController.cs` (`EnsurePermissionTimeout(out string? error)` rewrites only when Isla's PermissionRequest entry has another timeout), `App.xaml.cs` (startup + on switch: ensure timeout when hooks connected and switch on; set `claude.IsApproveEnabled`). Comments saying Isla "never gates … permissions" updated per spec.
- [ ] **Tests:** `Merge_gives_PermissionRequest_a_330s_timeout_and_others_5s`; `EnsurePermissionTimeout_updates_an_old_5s_entry_and_leaves_a_correct_one_untouched`; `Approve_switch_defaults_on_and_saves`.
- [ ] Run → FAIL. Implement. `dotnet test` → green. Commit `feat: Approve from the island setting, on by default`.

### Task 6: Install and check
- [ ] Pack the next version, install (start Setup without `-Wait`; check the version afterwards).
- [ ] Jiggy triggers a real permission request in a Claude Desktop session: the peek and General row show the full command; **Jiggy** clicks Approve once and Deny once (Claude must act on each); answering in Claude instead clears the row. Check `~/.claude/settings.json` got the 330 s timeout and kept everything else.
- [ ] Final review (fresh reviewer, most capable model), fixes per executing-plans, merge on Jiggy's OK.
