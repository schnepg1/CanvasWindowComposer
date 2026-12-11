# Code Review Report — Fluent Chat UI for Agent Cards

VERDICT: CHANGES_REQUESTED

- **Task ID**: `agent_chat_ui`
- **Branch**: `agent/agent-chat-ui` (base `main` @ `1258bc6`)
- **Iteration**: 1
- **Reviewer**: Code Reviewer Role
- **Spec**: `.agents/specs/ARCHITECTURE_PLAN_agent_chat_ui.md`
- **Diff**: `git diff main...HEAD` (26 files, +2663/−37), working tree clean, no untracked files

## Summary

The feature is substantially complete and faithful to the plan: the enum + validation
+ persistence, the `IAgentConsolePane` contract and factory, the UI-free transcript
engine/sanitizer/markdown, the Fluent `AgentChatPane`, both hosts, the mode menu and
chrome label are all present. The terminal path is preserved (`AgentTerminalPane`
gained only `Visual => this`). No forbidden WPF/Win32 patterns were introduced: no
blocking `Dispatcher.Invoke`, no `CompositionTarget.Rendering`, no `RenderFramePump`,
no `TopMost`/`SetWindowPos`, no new top-level window. The chat-specific test suites
pass at HEAD.

One genuine concurrency defect in the new transcript source blocks approval: a
re-entrant `Attach` (normal in Mission Control's Watch → Take-control flow) cancels
and disposes the *newest* connection/attachment, leaving the pane detached. There
are also smaller engine/test-completeness gaps.

## Findings

### Blocker

None.

### Major

| # | File:Line | Issue | Smallest fix |
| :-- | :-- | :-- | :-- |
| M1 | `Source/Ai/Chat/HerdrChatTranscriptSource.cs:95-102`, `:174-180`, reachable from `Source/Overlays/Overview/MissionControlWindow.cs:724-741` and `:803-804` | **Re-entrant `Attach` self-cancels the newest connection.** `Attach` returns only when `Pump` ends. `MissionControlWindow.Expand` calls `_terminalPane.Attach(observe)` on every Watch/Take-control click while `_terminalPane != null`. A second `Attach` runs the synchronous prefix (`DetachTransport` cancels `_attachment`, disposes `_connection`, creates a new linked CTS) and then hits an `await`. The first call's `finally` then runs `DetachTransport(recordDetached:false)`, which unconditionally does `Interlocked.Exchange(ref _connection, null)` and `_attachment?.Cancel()`. So it (guaranteed) cancels the **second** attachment and disposes the **second** connection. Net effect: switching Watch ↔ Take control silently leaves the chat pane unattached (composer disabled) until the drawer is reopened. This is a new defect: `AgentTerminalPane`'s `finally` does not cancel `_attachment`, only nulls it when it is still the same one. Not covered by any test. | Make `Attach` single-flight and ownership-local: keep the `attachment`/`connection` of this call in locals; in `finally` cancel/dispose **only** those (e.g. `if (ReferenceEquals(Interlocked.CompareExchange(ref _attachmentField, null, attachment), attachment)) attachment.Cancel();` and `Interlocked.CompareExchange(ref _connection, null, connection)?.Dispose();`). Guard against overlap with an `Interlocked`/`SemaphoreSlim` single-flight so a second `Attach` first awaits/cancels the previous one before creating a new attachment. Add a test that drives two consecutive attaches (Watch then Take control) through the real source seam or via a small transport factory and asserts `IsAttached` stays true and `IsObserving` flips. |

### Minor

| # | File:Line | Issue | Smallest fix |
| :-- | :-- | :-- | :-- |
| m1 | `Modules/Ai/Chat/AnsiTextSanitizer.cs:39-56`, `Modules/Ai/Chat/ChatTranscriptEngine.cs:78` | `AnsiTextSanitizer.Flush()` is never called by the engine. A trailing incomplete UTF-8 sequence and a trailing lone `\r` (and any pending partial line) are dropped at stream end, so the last partial line of a response can be lost. | Add `ChatTranscriptEngine.Complete()` that appends `_sanitizer.Flush()` through the normal routing, flushes `_line`, closes streaming, and call it from `HerdrChatTranscriptSource.Attach` once `Pump` returns (before `AppendSystem("Detached")`). Add a test. |
| m2 | `Modules/Ai/Chat/ChatTranscriptEngine.cs:238-243`, `:137-142` | Once `Tick` closes the assistant entry (`Streaming=false`) after the 500 ms quiet window, later output appended to the same entry never re-enters streaming (`EnsureAssistantLocked` leaves `Streaming` false). Result: after any >500 ms mid-response pause, the "Streaming…" state and the coalescing timer never reactivate, so later partial (newline-less) output is not flushed live. | When appending non-empty text to an assistant entry that is not streaming (or in `EnsureAssistantLocked`), set `Streaming = true` and preserve the existing `_lastOutput` logic so the pane's `UpdateTimer` restarts. Add a clock-driven test: feed, `Tick` to close, feed again, assert streaming reopens. |
| m3 | `Modules/Ai/Chat/ChatTranscriptEngine.cs:15-17`, `:252-279` | Only the 256 KiB per-entry cap is tested. The 1000-entry cap and the ~4 MiB total cap are implemented but untested; `AddRawLocked` (system/truncation notices) also bypasses the total-length cap, and `StopBufferingLocked`'s notice can be silently dropped when `_entries.Count == MaximumEntries`. | Add engine tests that drive the entry-count cap and total-length cap via the injected clock, asserting `Truncated`/system notice. Make `AddRawLocked` also observe a bounded total, and reserve room for the truncation notice. |
| m4 | `Source/Overlays/Overview/AgentChatPane.cs:366-396`, `:528-622` | Each coalesced refresh replaces the entry record, and `ChatEntryView.Rebuild` re-parses Markdown and rebuilds the entire visual tree (paragraph `Run`s + code `Border`s) for the streaming entry every 120 ms. Bounded but wasteful for large responses. | Keep a per-entry text-length/revision guard and update only the changed text host (or at least skip rebuild when text is unchanged). Optional given caps. |

### Nit

| # | File:Line | Issue | Smallest fix |
| :-- | :-- | :-- | :-- |
| n1 | `Source/Overlays/Overview/AgentChatPane.cs:32` | `MonoFont` static is declared but unused (the used one is `ChatEntryView.MonoFont`). | Remove the unused field. |
| n2 | `Source/Overlays/Overview/AgentChatPane.cs:224` | Plan row-2 status names "Reading history…"; implementation shows "Connecting to Herdr…". | Either implement the history-label or update the plan deviation. |
| n3 | `Source/Overlays/Overview/AgentChatPane.cs:62-63` | Fluent dictionaries are re-merged per pane instance; multiple chat panes duplicate resources. | Cache/share the merged dictionaries, or document as accepted. |
| n4 | `.agents/specs/ARCHITECTURE_PLAN_agent_chat_ui.md:386-390` | The plan's "known pre-existing failures" list omits the two `AgentCardTests` failures that fail on this machine (see Test Verification). | Add them to the documented pre-existing list. |

## Spec conformance

- §3.1 enum/property/`[JsonIgnore(WhenWritingDefault)]`/`Enum.IsDefined` validation:
  present (`Modules/CanvasView/Annotations.cs:10,42-44,206`). `SetAgentConsoleMode`
  writes then `_annotationStore?.Save()` then overlay swap (`OverviewManager.Missions.cs:375-388`).
- §3.2 `IAgentConsolePane` + `AgentTerminalPane.Visual => this` + factory: present.
- §3.3 `AgentChatPane`: Fluent dictionaries merged in-ctor (dark), virtualized
  `ListBox` (`Recycling`, pixel scroll), composer (max 140, `MaxLength=10_000`),
  Send/Stop, Enter/Shift+Enter, observe/in-flight disabling, empty-state placeholder,
  no-live-terminal system entry, sticky auto-scroll + "Jump to latest",
  `SetHostResizing` no-op, `Attach` does not `Focus`/`Activate`, full dispose.
- §3.4 engine API, sanitizer, markdown, caps, injected clock: present.
- §3.5 source: Find→IsLive gate, `Connect(..., observe, 120, 40, token)`, no
  `Resize`, `SendToLiveAgent` path only, Stop-as-`0x03` only when `IsObserver == false`,
  `Clear` = local `Reset`, `Changed` on pump thread coalesced in the pane.
- §3.6 hosts: overlay `ConsolePane`/`Mode`/`ModeChangeRequested`/`SetMode`, host
  `SetMode` + `Show` mode param, `StopAgentSession` uses `ConsolePane.Disconnect()`;
  Mission Control factory + `Visual` + dispose on collapse/close; chrome label.
- §3.7 context menu "Console view" submenu (renamed; documented deviation) with
  Terminal/Chat check marks, routed via `pass.BeginInvoke(() => SetAgentConsoleMode(...))`.
- §3.8 safety: verified no blocking `Dispatcher.Invoke`, no `CompositionTarget`,
  no `SetWindowPos`/`TopMost`, no `RenderFramePump`; the only new timer is the
  120 ms coalescing timer, stopped when idle (`UpdateTimer`).
- §8 non-goals: no new NuGet/csproj/lock changes, no JSON provider, no full
  Markdown/HTML, no PTY resize from chat, no layer/DWM/modal changes, no migration.
- Deviations section is present and matches the code (send order, header toggle,
  menu label, Mission Control read-only, scaled drawer threshold, test isolation).

## Terminal path check

`AgentTerminalPane` diff is one line (`Visual => this`); `AgentTerminalOverlayWindow`
still routes `ClearRequested`/`DetachRequested` to the current `_pane` field, and the
host's reuse path is unchanged when `existing.Mode == card.AgentConsoleMode`. No
double attach was found in the overlay path (mode-change attach happens exactly once:
`SetAgentConsoleMode` → `_terminalOverlays.SetMode` → `overlay.SetMode` + one
`Attach`; `Show`'s reuse branch is skipped because the annotation/mode is already
updated). The extra header button is a feature addition, not a behavior change.

Note: `MissionControlWindow` now calls `_herdr.FindAgent(card.Layout.AgentRole)` even
for terminal mode; `HerdrSessions.FindAgent` falls back to `DefaultAgent` and cannot
throw, so terminal behavior is unaffected.

## Test Verification Assessment

- **I did not run a build or any tests**: a serialized test run is active in this
  worktree and the brief forbids `dotnet build`/`dotnet test`/`Run-Tests.ps1`. I
  audited the recorded artifacts instead.
- Build claim: the diff contains **no** `.csproj`/`Directory.Build.props`/`*.lock.json`
  changes, so the plan's "no new NuGet packages" non-goal holds. I could not
  independently confirm the "build clean at every commit" claim.
- Artifacts at HEAD (`088e516`):
  - `TestResults/run-20261211-125858-29040` and `run-20261211-130229-24316`:
    `ChatTranscriptEngineTests` 12/12 PASS; `AgentChatPaneTests` (10) PASS;
    `AgentTerminalOverlayTests` (incl. `ChatMode_CreatesChatPaneAndSetModeSwapsPresentations`)
    PASS; `AgentCardTests.AgentCardContextMenu_ConsoleViewSubmenuSwitchesBetweenTerminalAndChat`
    PASS; `AnnotationPersistenceTests.ChatConsoleModeRoundTripsAndTerminalModeIsOmittedFromJson`
    and `UndefinedConsoleModeIsRejectedByValidation` PASS.
  - `run-20261211-125406-5112` (12:54, before final test fix `088e516`) recorded the
    chat-persistence round-trip failing; it passes in both later runs.
- Two failures appear in **every** run:
  `AgentCardTests.AgentCardInteraction_DoesNotLaunchDetachedPopupWindow_AndHandlesInPlaceControls`
  (`Tests/Ai/AgentCardTests.cs:445`, `handled == false`) and
  `AgentCardTests.ExpandingCollapsedAgentCardAlsoFliesToIt` (`:363`, center-Y off by 16).
  Evidence they are **pre-existing / environment**, not branch regressions: both also
  fail in `run-20261211-124719-27104` (12:47:22), which predates the branch's only
  `AgentCardTests` edit (`a709357`, 12:51:55) and the scale-defaults file, i.e. the
  base test code already fails on this machine (monitor working-area assumption of
  1040 and avatar hit point). They should still be added to the plan's known-failures
  list (n4).
- Test quality: the engine tests assert real state transitions (user/assistant/tool,
  CSI/OSC/CR, split UTF-8, echo, quiet-window completion, per-entry truncation,
  reset, delivery mapping, markdown). The pane tests use a fake `IChatTranscriptSource`
  and assert enable/disable, send/clear, observe, no-live-terminal and clear-keeps-attached;
  they are non-vacuous. Gaps: no re-attach/observe-switch test (M1), no total/entry-count
  cap test (m3), no sanitizer-flush/stream-end test (m1), no reopen-streaming test (m2).
  Categories are correct (`[Collection("ShellViews")]` + `OnSta` for panes/overlays;
  `Tests/Ai/Module` for the engine).

## Recommendation & Next Step

Verdict **CHANGES_REQUESTED**. Fix M1 (re-entrant `Attach` ownership + single-flight)
and add the missing re-attach test; address m1–m3 (sanitizer completion, streaming
reopen, cap tests) in the same iteration. Then re-run the serialized suite and
resubmit; n1–n4 are optional.

## What I checked / did not check

- Checked: full `git diff main...HEAD`; all new and modified files; host wiring and
  mode-swap/disposal paths in both hosts; dispatcher/threading and forbidden-API
  sweep; persistence + validation; test files and their categories; recorded
  `TestResults/run-*` TRX outcomes and failure messages; commit log and timestamps.
- Did not check: ran no build or test (serialized run active); did not execute the app
  or a real Herdr session; did not measure memory/CPU; did not verify full-suite base
  parity myself (relied on recorded runs for the two AgentCardTests failures).
