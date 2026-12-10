# Approve or deny Claude's permission requests from the island

## Why
When Claude Code stops to ask permission ("Isla needs you"), Jiggy has to switch to the Claude
window to answer. Isla already knows about the request (it shows the "needs you" pill, peek and
General list row), so answering right there saves the trip.

## Goals
- **Approve** and **Deny** buttons for a pending Claude permission request, on the "needs you"
  peek and on the session's row in General's Claude list.
- Each answer applies to **this one request only**.
- The row always shows exactly what is being approved: tool name, the **full** command / file
  path / input summary (wrapped, never truncated), and the project folder.
- After answering, the row disappears and the session returns to "Working". Deny tells Claude
  "Denied from Isla".
- Answering in Claude instead (the normal prompt) clears the island row on its own.
- Several pending requests each get their own row and buttons.

## Non-goals
- "Always allow" / permanent permission rules (decided: no — a mis-click on a small, quick target
  would permanently widen what Claude may do; permanent rules belong in Claude's own prompt).
- Antigravity: keeps today's "needs you" only (not confirmed its hooks can answer requests).
- Editing the command before approving (`updatedInput`).

## Anti-goals (would make this a failure even if it works)
- Approving something the user couldn't fully read (truncated command).
- A stuck or slow island ever blocking Claude: if Isla isn't running, crashed, or nobody answers,
  Claude must fall back to its normal prompt.
- Another local program being able to fake an approval.
- New visual styles: buttons and rows copy Isla's existing styles ("copy, don't design").

## Facts this relies on (Claude Code hooks docs, read 2026-12-09)
- `PermissionRequest` fires when Claude is about to ask permission. Stdin carries `session_id`,
  `cwd`, `tool_name`, `tool_input` (e.g. `{"command": "..."}`), optional `permission_suggestions`.
- A hook answers on stdout with
  `{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}`
  or `{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"..."}}}`.
  Exit 0 without a decision = no answer (normal flow). Exit code 2 is not a decision here.
- Default command-hook timeout is 600 s; a per-hook `timeout` (seconds) can be set.
- In the Desktop app the hook runs alongside the app's permission card and **whichever decides
  first applies**. A hook cannot approve what a deny rule refuses.
- Unverified: whether the **terminal** CLI shows its prompt while the hook is still waiting.

## Approaches considered
1. **Hook waits for Isla over a two-way pipe (picked).** The hook sends the request to Isla and
   waits for a reply on the same connection; Isla shows buttons and writes back allow/deny/none.
   Uses the official decision output; falls back cleanly.
2. Separate "decision file" the hook polls: slower, races, and leaves files behind.
3. Simulating a click on Claude's own permission card (UI automation): brittle, breaks with app
   updates, and is exactly the kind of "approve on the user's behalf" automation to avoid.

## Design

### Hook side (`Isla.Hook`)
- For `PermissionRequest` from Claude only: instead of today's fire-and-forget line, open a
  **two-way** connection to Isla's pipe, send the request (existing frame plus a request id and a
  display summary of `tool_input`), and wait for one reply line.
- Reply `allow` → print the allow decision JSON; `deny` → print deny with message
  "Denied from Isla"; anything else, no reply, or error → print nothing, exit 0 (normal prompt).
- Wait limit: **5 minutes**, unless the terminal experiment (below) says otherwise for terminal
  sessions. Connecting must fail fast (Isla not running → immediate fall-through).
- Before trusting a reply, check the pipe **server** is the installed Isla
  (`GetNamedPipeServerProcessId` → process path equals the Isla.exe beside this hook, or under
  `%LOCALAPPDATA%\Isla`). Otherwise: no decision.
- Isla's hook install (`ClaudeHooksMerger`) sets `"timeout"` on the PermissionRequest entry a bit
  above the wait limit, so Claude never kills the hook first.

### Isla side
- `ClaudePipeServer`: the connection for a permission request stays open; the server hands the
  request to the UI with a way to send exactly one reply, and closes it after replying, when the
  hook disconnects, or when the request is resolved some other way.
- Session model: a pending request (id, tool, full summary, cwd) on the session; cleared on
  reply, on the hook disconnecting (Claude answered elsewhere / timed out), or when a later event
  for the session arrives (e.g. PostToolUse, Stop).
- UI: Approve/Deny on the Claude peek and on the General list row for that session, using the
  existing row and button styles; full summary text wraps.

### Display summary of `tool_input`
- Bash: the `command`. Edit/Write/Read: the `file_path`. MCP tools: tool name plus compact
  key=value of the input. Fallback: compact JSON. Never truncated by the hook; the UI wraps.
- Capped only by the existing 64 KB frame limit (very long inputs: show as much as fits and say
  "…open Claude to see all", with no Approve button — can't approve what can't be read).

## First step: terminal experiment
Before building the UI: a throwaway hook that waits 20 s, run in the terminal `claude`, to see
whether Claude's own prompt appears during the wait. If it doesn't, terminal sessions get a short
wait (or Isla only offers buttons for Desktop sessions). Desktop is documented as concurrent.

## Answers to the builder check (2026-12-09)
- **Several requests per session** (answered in the conversation): pending requests are a
  *list* per session, each with its own id; replies are routed by request id, not by session.
  The General list shows one row per pending request.
- **What clears a pending request** (my call): the reply being sent, the hook's connection
  closing, or a "turn is over" event for that session (Stop, StopFailure, SessionEnd,
  UserPromptSubmit). Not Notification (it follows a request ~6 s later), and not
  PreToolUse/PostToolUse (parallel tools and subagents share the session).
- **Does Claude end the hook when the user answers in Claude?** (my call: test it) The first-step
  experiment checks this in both Desktop and terminal. If Claude lets the hook run on, the
  "turn is over" events above are the fallback and the row may linger until then.
- **Terminal vs Desktop** (my call): the hook reads `CLAUDE_CODE_ENTRYPOINT` (Desktop sets
  `claude-desktop`). If the experiment shows the terminal prompt waits for the hook, terminal
  sessions get **no** buttons (today's "needs you" only) rather than a shorter wait, because any
  wait would delay Claude (anti-goal).
- **Faked requests** (my call): Isla only offers buttons for requests whose pipe *client* is the
  installed `Isla.Hook.exe` (`GetNamedPipeClientProcessId` → path check). Frames from
  `--notify` or any other program never get buttons. Spoofing a plain "needs you" row stays as
  today (no buttons, so nothing can be approved through it).
- **Existing installs / opt-in:** see "Setting" below.

## Setting (decided by Jiggy: a switch, on by default)
- Settings → AI gets a switch "Approve Claude's requests from the island", **on by default**
  (new `AppSettings` property; unset = on).
- **On:** when Isla's Claude hooks are connected, Isla makes sure the PermissionRequest hook entry
  in `~/.claude/settings.json` has the longer `timeout` (startup check plus when the switch is
  turned on), the same "repair what Isla owns" approach as the statusLine fix. Existing installs
  therefore start working after the update without re-toggling hooks. Writes go through
  `AtomicFile` and keep a `.bak`, like every other hook change.
- **Off:** Isla shows no buttons and answers every waiting hook "no decision" immediately, so
  Claude shows its normal prompt at once. The hook entry may keep the longer timeout; it never
  waits when Isla says no.
- Code comments that say Isla "never gates, blocks, or overrides tool permissions" get updated:
  it still never decides on its own; it only relays the user's click.

## Left to the builder
Wire format of the request/reply lines, class names, where the pending-request state lives, test
names. Exact wording of "Denied from Isla" may stay as is.

## Change (2026-12-10, decided by Jiggy): description first, Approve as a split button
- The peek shows Claude's own plain-language `description` of the command (from `tool_input.description`,
  e.g. "Create an empty test folder") instead of the raw command. No description (e.g. file edits) →
  the existing summary (file path / command) as before.
- Hovering the description shows the full command (tooltip).
- Buttons: `Deny` and a split `Approve ▾`: the main part approves; ▾ opens a menu with `Approve` and
  `Review`. Review expands the island on General's list, where the row shows the description and the
  full command underneath.
- Risk accepted by Jiggy: the default click approves on Claude's description rather than the literal
  command (a confused or prompt-injected Claude could describe a command misleadingly). Mitigations kept:
  the command is one hover / one Review away; Approve stays hidden when the command arrived cut off.
