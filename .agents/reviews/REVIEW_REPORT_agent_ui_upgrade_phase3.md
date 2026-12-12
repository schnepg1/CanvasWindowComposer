# Code Review Report — Agent card chat UX upgrade, phase 3

- **Task ID**: `agent-ui-upgrade` (`P3-01`–`P3-06`, review item `P4-01`)
- **Branch**: `agent/agent-ui-phase3-polish` (`2793cc8`, base `main` `0a12e7a`)
- **Iteration**: `1`
- **Verdict**: `CHANGES_REQUESTED`

## Summary

Phase 3 implements all six items and the headless evidence is strong: build has 0 errors,
the focused phase-3 run is green, and the full serialized suite is one failure *below* the
baseline with no phase-3 test in the failure set. No Blockers were found.

The branch is **not** ready to merge because of three Majors:

1. the header's "live" state dot has no production caller and permanently reads `Idle`;
2. pop-out/dock do not save the source pane's draft, so the other host opens with a stale
   or empty composer; and
3. Mission Control chat panes never apply the new chat font size.

Several Minors (search/filter interaction, incomplete pane-level shortcuts, a send-failure
status overwrite, missing shortcut text in the hint, and two new build warnings) should be
fixed in the same round. Nothing visual was viewed; `P4-02` remains the manual UX gate.

## What I verified

All runs used only the serialized runner, one at a time, after `CanvasDesktop.exe --exit`.
My worktree is `G:\Coding\Projects\Canvas\CanvasWindowComposer-CWC-review-phase3`
(branch `CWC-review-phase3`, based at `2793cc8`). I changed no product code or tests.

- **Build**: `dotnet restore CanvasDesktop.slnx --locked-mode`, then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore --no-incremental` —
  **0 errors, 3 warnings**.
  - new `CS4014` at `Source/Overlays/Overview/AgentChatPane.cs:568`
    (unawaited `Dispatcher.BeginInvoke`);
  - new `xUnit2013` at `Tests/Ai/AgentChatPaneTests.cs:1330`;
  - pre-existing `xUnit2013` at `Tests/Workspace/WorkspaceLinkCandidateTests.cs:99`.
- **Focused phase-3 run** (`TestResults/run-20261212-183512-30060`):
  **35 module + 113 main = 148/148 pass, 0 fail.**
- **Full serialized run** (`TestResults/run-20261212-183557-30608`):
  **3 147 executed, 3 119 passed, 28 failed** (21 unit, 7 native). Module assembly
  **223/223**; dictation **62/62**. No chat, pane, summary, overlay, Mission Control or
  scale test failed.
- **Baseline** (`CWC-baseline-0f7e80e`, `run-20261212-152848-27940`):
  **3 079 executed, 3 050 passed, 29 failed.**
- **Programmer's cited run** (`agent-ui-phase3-polish`,
  `run-20261212-160304-17288`): **28 failed**, as claimed. Its only new-vs-baseline
  failure is `GuidianBrowserRecognitionTests.ConfirmReportsRetryableWhileAnotherReadIsStuck`.
  My full run instead hit
  `CodexOutputNotifyTests.ResolvesConfigThroughSelectedBatchLauncherWithoutActivatingSession`
  once with an `IOException` file lock; a focused re-run
  (`TestResults/run-20261212-184050-21116`) was **4/4 pass**. Both are load flakes, not
  phase-3 regressions.
- The 28 failures are the known desktop baseline set (glow, placeholder icon, agent card,
  shape, dock, desktop/DPI, overview, native placement). Relative to baseline, phase 3 did
  **not** fail `CanvasPeekIntegrationTests.ChromeOwnsItsGestureThroughReleaseOverAppContent(button: Left)`
  or `TemporaryDrawerViewTests.StartingAnotherDragCancelsThePendingSingleClickNavigation`.

### Claim check

| Claim | Result |
| :--- | :--- |
| Build 0 errors | **Verified** |
| Build 0 warnings | **Not verified** — 3 warnings, including two new ones |
| Module tests 223/223 | **Verified** |
| Focused 35/35 module + 113/113 main | **Verified** exactly |
| Full gate 28 failures vs baseline 29 | **Verified** (my run 28, Programmer 28, baseline 29) |
| No new phase-3 test failure | **Verified**; the only new entries are load flakes that pass alone |

## Deviations judged

| Deviation | Judgment | Reason |
| :--- | :--- | :--- |
| Search highlight is row selection, not inline text highlight | **Acceptable** (Minor limitation) | The row is the match and `ScrollIntoView` steps through it. The implementation is honest about not rebuilding text per match. The separate search/filter interaction below is a defect. |
| Draft store is process-local and dies with the app | **Acceptable** | The plan requires a draft to survive pane dispose/detach and the Chat↔Terminal toggle, not an app restart. The pane dispose/recreate test covers the promised lifetime. |
| A turn with no answer shows its time only in the status line | **Acceptable** | The status line shows `Answered in …`; `UpdateBusyIndicator` also publishes `_lastTurnDuration`, so the collapsed summary can show the duration even with no answer row. |
| Mission Control panes publish no summary | **Defect (Minor)** | A card first expanded in Mission Control never publishes `SummaryChanged`, so its collapsed card keeps static content. The overlay path works; the secondary host does not. |
| Header state dot gets no runtime status push | **Defect (Major)** | `SetAgentState` exists but has no production caller; the dot and label are permanently `Idle`. P3-04 asked for live running/idle/waiting state from the runtime status, and the acceptance says the header shows the current state. |

## Findings

| Severity | File | Line | Issue | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| **Major** | `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs` | 163, 372 | `SetAgentState` is called only by `Tests/Ai/AgentTerminalOverlayTests.cs:525`. The header dot and `Idle` label are initialized once and never receive the runtime status, so a busy agent still reads `Idle`. | Subscribe to the pane/session status (`IsBusy`, `AgentStatusReport`, or the existing status callback) and call `SetAgentState` on attach/status changes; test working → idle and a waiting state. |
| **Major** | `Source/Overlays/Overview/AgentTerminalOverlayHost.cs`; `Source/Overlays/Overview/OverviewManager.Missions.cs`; `Source/Overlays/Overview/AgentChatPane.cs` | 124; 164, 186, 374; 1194, 581, 1640 | Pop-out and dock open the other host without saving the current pane's draft. `AgentChatDraftStore` is written only on `Dispose`, `Disconnect`, and `RememberPrompt`; the new pane's `Attach` reads a stale/empty draft. P3-04's acceptance says pop-out and dock both preserve the draft. | Save/disconnect the source pane before `Focus`/`ShowMissionAgent`, or save on composer text changes with a debounce. Add a test that types in pane A, opens pane B, and asserts pane B's composer text. Decide whether dock should also close/reuse the floating overlay. |
| **Major** | `Source/Overlays/Overview/MissionControlWindow.cs`; `Source/Overlays/Overview/AgentConsolePaneFactory.cs`; `Source/Overlays/Overview/AgentChatPane.cs` | 741–753; 6–12; 516–528 | Mission Control creates the chat pane but never sets `FontSize`. Only `AgentTerminalOverlayWindow.ApplyFontScale` pushes `AgentCardScale.ChatFontSize`, so Mission Control's transcript stays at the inherited default, and changing chat size does not update an open Mission Control pane. P3-06 names `MissionControlWindow.cs` and says the pane's `FontSize` reads the chat value. | Set `chat.FontSize = AgentCardScale.ChatFontSize` when the pane is created and reapply on chat-size changes (for example through the mission-window host). Add a test that the Mission Control chat pane's font tracks the setting. |
| Minor | `Source/Overlays/Overview/MissionControlWindow.cs` | 741–753 | Mission Control subscribes only to `StatusChanged`; it never forwards `AgentChatPane.SummaryChanged` to `AgentCardRuntimeCoordinator`. A card that only ever opened in Mission Control keeps its static collapsed content. | Wire the coordinator (or a callback on the window) exactly as `AgentTerminalOverlayHost` does for the overlay. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs` | 1093–1119 | Search matches iterate `_items`, not the filtered `_view`. With a role filter active, hidden rows are counted and `StepSearch` sets `SelectedItem` to an entry not in the view, so `Enter` can advance the counter with no visible highlight. | Filter matches through the active role predicate, or clear/recompute search when the filter changes. Add a search + filter test. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs` | 643–656 | The pane-level handler covers only `Ctrl+F` and `Ctrl+Shift+C`. `Ctrl+Enter` send and `Esc` stop work only from the composer, contrary to the code comment and progress log that say shortcuts also reach the pane from a focused row. | Handle `Ctrl+Enter` and `Esc` at pane level too (with the existing `TextBox` guard), and add a test. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs` | 673–742 | On a send exception the catch sets `Status(ex.Message)`, then `finally` calls `UpdateBusyIndicator`; because `_turnStartedAt` is still set and the engine is idle, it overwrites the error with `Answered in …`. The transcript keeps the system error, but the status line is wrong. | Clear `_turnStartedAt` on failure or skip the duration status when the turn failed. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs` | 217, 284 | The composer hint and empty-state hint omit `Ctrl+Enter`, `Ctrl+Shift+C`, and `Esc`. P3-03 asked to document the final key mapping in the hint. | Update both strings to include the final mapping. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs`; `Tests/Ai/AgentChatPaneTests.cs` | 568; 1330 | New `CS4014` (unawaited `Dispatcher.BeginInvoke`) and `xUnit2013` (`Assert.Equal` for a collection size) make the build 3 warnings, contradicting the "0 warnings" claim. | Use `_ = Dispatcher.BeginInvoke(...)` and `Assert.Single(...)`. |
| Minor | `Source/Overlays/Overview/OverviewManager.Missions.cs` | 186 | Dock opens Mission Control but leaves the floating overlay open, so the user sees two panes that can diverge. | Close or reuse the overlay as part of the dock action, and state the intended behaviour. |
| Minor | `Modules/Ai/Chat/ChatTranscriptEngine.cs`; `Source/Overlays/Overview/AgentChatPane.cs` | 502; 735–739, 1218–1241 | The assistant footer measures the answer stream (timing starts when the assistant entry is created), while the status line and collapsed summary measure send-to-idle. Both use the label `Answered in`, so one turn can show two different durations. | Use one definition (prefer send-to-idle for a "turn") or label the footer as answer time. |
| Minor | `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs` | 367–380 | The comment says the dot "keeps its cached brush", but `SetAgentState` allocates and freezes a new brush on every call. | Cache the brush per state or correct the comment. |

## Test Verification Assessment

- **Unit tests**: PASS within the known baseline; no phase-3 regression found.
- **Native desktop tests**: PASS within the known baseline; no phase-3 regression found.
- **Focused tests**: PASS, 148/148.
- **Coverage adequacy**: SUFFICIENT for the headless model, pane and formatting work. The
  three Majors above are not covered: there is no state-dot runtime test, no pop-out/dock
  draft test, and no Mission Control chat-font test. The full gate is also only useful
  with the baseline set difference, which I checked.
- **Not verified**: visual behaviour (header, pop-out, dock, search, filter, font) was not
  viewed. `P4-02` remains open and should not be assumed.

## Recommendation & Next Step

`CHANGES_REQUESTED`. Fix the three Majors and the Minors that belong to their paths, add
the missing tests, and re-run the focused and full serialized suites. Then request a
re-review. The branch is otherwise within the phase-3 scope and its test evidence is
consistent with the repo's baseline flakiness.
