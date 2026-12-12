# Code Review Report — Agent card chat UX upgrade, phase 3 (re-review)

- **Task ID**: `agent-ui-upgrade` (`P3-01`–`P3-06`, review item `P4-01`)
- **Branch**: `agent/agent-ui-phase3-polish`, fix commit `08066d7`, reviewed HEAD `2793cc8`, base `main` `0a12e7a`
- **Review branch**: `CWC-review-phase3r` (based at `08066d7`)
- **Iteration**: `2` (re-review of the fix round only)
- **Verdict**: `CHANGES_REQUESTED`

## Summary

The three Majors are fixed and the fixes are real in the code, not just in tests: the
drawer header now reads live terminal state, pop-out/dock hand the composer draft over,
and Mission Control applies the chat font scale. The build is clean (0 errors, no new
warnings) and the stable full-suite result is the known desktop baseline.

I found **no Major regression**. The reason for `CHANGES_REQUESTED` is narrower:

1. The dock fix (a requested Minor) is only conditional. It relies on
   `ToggleAgentConsoleDrawer`, which *toggles* the card height. When the drawer was opened
   from a compact card through Mission Control → Pop out → Dock, the toggle **expands** the
   card and re-opens/reuses the overlay instead of closing it, so the "two panes" symptom
   survives in that flow.
2. Two of the Major fixes have tests that do not guard the runtime wiring that was the
   actual defect (state-dot provider assignment, and Mission Control's *initial* font
   application). The code is correct today, but a targeted regression would pass.

Everything else in the nine Minors is properly addressed.

## What I verified

All runs used only the serialized runner, one at a time, after confirming no
`CanvasDesktop` instance was running. My review worktree is
`G:\Coding\Projects\Canvas\CanvasWindowComposer-CWC-review-phase3r` (branch
`CWC-review-phase3r`, based at `08066d7`). I changed no product code or tests.

- **Build** (`dotnet restore CanvasDesktop.slnx --locked-mode`, then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore --no-incremental`):
  **0 errors, 1 warning** — only the pre-existing `xUnit2013` at
  `Tests/Workspace/WorkspaceLinkCandidateTests.cs:99`. The two warnings from the previous
  round (`CS4014`, `xUnit2013`) are gone: no new warnings.
- **Focused phase-3 run** (`run-20261212-193025-18736`):
  **35 module + 114 main-suite = 149/149 pass, 0 fail.**
- **Full serialized run, fix branch #1** (`run-20261212-193056-12708`):
  Dictation **62/62**, module **223/223**, main unit **26 failed / 2 507 passed**,
  native **7 failed / 328 passed** → **33 failed total**.
- **Full serialized run, fix branch #2** (`run-20261212-193831-5712`), immediately after:
  **27 failed total**, failure set **identical** to `main` (below).
- **Full serialized run, `main` `0a12e7a`** (`G:\...\CWC-review-main-0a12e7a\run-20261212-193518-32580`):
  Dictation **62/62**, module **221/221**, main unit **20 failed / 2 479 passed**, native
  **7 failed / 328 passed** → **27 failed total**.
- The two fix-branch failure sets are point-for-point identical: **fix run #2 = main = 27**.
  Both are within the documented 27–29 desktop baseline.

### Claim check

| Claim from the fix round | Result |
| :--- | :--- |
| Build 0 errors, no new warnings | **Verified** (1 pre-existing warning only) |
| Three Majors fixed | **Verified in code and by focused tests** (see below) |
| Nine Minors addressed | **8 of 9 verified; dock is only conditionally fixed** |
| Full run 36 failures, 9 extras are flake | **Accepted, with evidence** — see flake analysis |
| No phase-3 test in the failure set | **Verified** — no chat/pane/summary/font/scale test failed |

### Flake analysis (the "9 extras")

The fix round's `run-20261212-191716-9104` produced **36** failures = the 27 known
baseline + these 9 extras:

| # | Extra test | In my fix run #1 | In my fix run #2 | On `main` |
| :--- | :--- | :---: | :---: | :---: |
| 1 | `AgentCardRefactoringTests.NearbyZoomFramesReuseTelemetryArtworkAtTheirExactRowWidths` | FAIL | pass | pass |
| 2–6 | `TeamPodTests.FluentBadgeContainsStateAndDetailAndRendersAtNarrowWidths` (5 states) | FAIL | pass | pass |
| 7 | `BackgroundAssetsTests.MultipleVisibleImagesAboveTheBudgetSettleInsteadOfReloadingForever` | pass | pass | pass |
| 8 | `HerdrSessionsTests.ReadinessExpiryPreservesReportingTerminalWithoutSending(status: null)` | pass | pass | pass |
| 9 | `TeamTelemetryTests.ProviderRecoversAfterPartialWriteAndAtomicReplacementWithoutLosingTeams` | pass | pass | pass |

- My fix run #1 reproduced 6 of the 9; my immediate second full run on the **same** branch
  reproduced **none** and landed exactly on the 27 known failures.
- `main` at `0a12e7a` full run also produced exactly the same 27 and none of the 9 extras.
- All 9 pass alone on the fix branch (`run-20261212-194336-21444`: 10 main + 1 module pass).
- The observed failures are diagnostic, not product regressions: the TeamPod cases threw
  `InvalidOperationException` "the calling thread cannot access this object" inside
  `FrameworkElement.OnStyleChanged` (a cross-thread WPF/style-dictionary timing problem in
  test code), and the AgentCardRefactoring case was a telemetry-artwork `GeometryDrawing`
  assertion mismatch. Phase 3 does not touch TeamPod, background assets, Herdr sessions or
  team telemetry.
- Conclusion: non-deterministic load/timing flakes (36 → 33 → 27 across three runs of the
  same branches), not a phase-3 regression. The stable result is 27, inside the baseline.

## The three Majors

| Major | Fixed? | Code evidence | Would the new test fail without the fix? |
| :--- | :--- | :--- | :--- |
| **1. Header state dot had no runtime caller** | **Yes** | `AgentTerminalOverlayWindow` now has `AgentStateProvider` and `RefreshAgentState` (`AgentStateProvider` at line 366, `RefreshAgentState` at 399) and repaints on status changes; the host assigns the provider (`AgentTerminalOverlayHost.cs:108`) and pushes refreshes via `ApplyAgentStates()` (line 168), called from `OverviewManager.AgentRuntime.cs:109` and `OverviewManager.Annotations.cs:94`. The provider (`OverviewManager.cs:395–398`) reads `_missionStatus.TerminalFor(id).AgentState` and parses it, matching the existing `MissionReport` logic. | The provider/refresh API and its assertions are new, so reverting the fix fails to compile. **But** no test asserts the host→manager wiring; see Finding B. |
| **2. Pop-out/dock lost the source pane draft** | **Yes** | `OnComposerTextChanged` now calls `SaveDraft()` on every keystroke (`AgentChatPane.cs:838`); `SaveDraft` is internal (line 1239) and `RestoreDraft` runs in the constructor (line 402) and on `Attach` (541). The host flushes and closes on dock (`AgentTerminalOverlayHost.cs:96–104`) and `FocusAgentTerminalOverlay` flushes the docked pane before pop-out (`OverviewManager.Missions.cs:375–380`). | The new `Pane_DraftSurvivesAHandoverWithoutDisposingTheSourcePane` types into pane A (save on change) then constructs pane B (restore); without the save-on-change line pane B is empty and the test fails. |
| **3. Mission Control panes never applied `ChatFontSize`** | **Yes** | `MissionControlWindow.ApplyFontScale()` sets the chat/terminal size (lines 85–90); it is called when the pane is created (line 776) and on every scale change via `OverviewManager.Missions.cs:428, 437, 446`. The `AgentChatPane.FontSize` setter pushes the value into the transcript/composer/status. | The test compiles only with the new API and the second assertion exercises the setter. **But** the first assertion reads the `FontSize` getter, which the constructor already initializes from `AgentCardScale.ChatFontSize`; a regression that drops only the creation-time `ApplyFontScale()` call would still pass while the transcript stays at the inherited default. See Finding C. |

## The nine Minors

| Minor | Addressed? | Evidence |
| :--- | :--- | :--- |
| SummaryChanged not forwarded from Mission Control panes | **Yes** | `_summaryRelay` subscribes on chat creation and detaches on collapse/close (`MissionControlWindow.cs:85–96, 770–774, 791`); `ShowMissionAgent` passes `publishSummary` (`OverviewManager.Missions.cs:187`). Test `DockedChatPanePublishesItsSummaryToTheCollapsedCard` passes. |
| Search counted filtered-out rows | **Yes** | `UpdateSearchMatches` filters by `SelectedRole` (`AgentChatPane.cs:1124–1135`), recomputes on filter change (1202), adds `SearchMatchCount`. Test `Pane_SearchMatchesRespectTheRoleFilter` passes. |
| Pane-level Ctrl+Enter / Esc missing | **Yes** | `HandlePaneKey` (654–668) handles Ctrl+F, Ctrl+Shift+C, Ctrl+Enter send and Esc (completion → search → stop), wired through `OnPanePreviewKeyDown` (644–648) with the `TextBox` guard. Test `Pane_LevelShortcutsSendAndStopWithoutComposerFocus` passes. |
| Send failure status overwritten by duration | **Yes** | The catch clears `_turnStartedAt` before `Status(ex.Message)` (`AgentChatPane.cs:705–712`), so `UpdateBusyIndicator` returns early (748). Test `Pane_SendFailureKeepsTheErrorMessageInTheStatus` passes. |
| Hints omitted the final shortcuts | **Yes** | Status hint (217) and empty-state hint (284–287) both list Ctrl+Enter, Ctrl+Shift+C, Esc; asserted by `Pane_EmptyStateShowsAHintUntilATranscriptEntry`. |
| Two new build warnings | **Yes** | `_ = Dispatcher.BeginInvoke(...)` (569) and `Assert.Single(...)` (Tests:1415); build has only the pre-existing warning. |
| Dock left the overlay open | **Partially** | `onDock` now calls `_collapse(cardId)` (`AgentTerminalOverlayHost.cs:102`), but `_collapse` is `ToggleAgentConsoleDrawer`, not a close. See Finding A. |
| Two different "Answered in" durations | **Yes** | Engine starts the turn clock at the prompt (`ChatTranscriptEngine.cs:101`) and uses it as `StartedAt` (509), so the entry `Duration` is send-to-idle. The status line now prefers that same value via `CurrentTurnAnswerDuration()` (`AgentChatPane.cs:749–775`); the fallback is the local clock only when there is no answer row. Engine test expected value updated 3 s → 5 s. |
| Brush allocation did not match its comment | **Yes** | Per-state frozen brushes are built once into `StateBrushes` (`AgentTerminalOverlayWindow.cs:418–430`) and reused; comment is now accurate. |

## Findings

| Severity | File | Line | Issue | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| **Minor** | `Source/Overlays/Overview/AgentTerminalOverlayHost.cs`; `Source/Overlays/Overview/OverviewManager.Missions.cs` | 96–104; 331–355 | **Dock close is conditional.** `onDock` calls `_collapse(cardId)`, which is `ToggleAgentConsoleDrawer`. When the drawer/overlay was opened from a compact card (Mission Control opened by a single click, then Watch, then Pop out), the card height is below the 200·scale threshold, so the toggle sets `TerminalOpenCardHeight` and calls `OpenAgentTerminalOverlay` again — the overlay stays open and the card expands. The "two panes that can diverge" symptom therefore survives in that flow. | Close the overlay explicitly on dock (for example `CloseAgentTerminalOverlay(cardId)` / a dedicated collapse that sets `CardHeight` *and* closes), rather than relying on the height toggle. Add a host-level test. |
| **Minor** | `Tests/Ai/AgentTerminalOverlayTests.cs` | 517–545 | The state-dot test exercises `AgentTerminalOverlayWindow.AgentStateProvider`/`RefreshAgentState` in isolation. It does not assert the runtime wiring that was the original defect: the host assigning the provider and `ApplyAgentStates()` being driven from `ObserveMissionTerminals`/telemetry. A regression that dropped the host assignment would still pass. | Add a test that builds `AgentTerminalOverlayHost` with a state delegate, opens a drawer, and asserts the header label/brush follows the delegate. |
| **Minor** | `Tests/Overlays/MissionControlWindowTests.cs` | 118–151 | The font test asserts `TerminalPane.FontSize` (the getter) after `Watch`. `AgentChatPane` initializes `_fontSize` from `AgentCardScale.ChatFontSize` in the constructor, so this assertion passes even if the creation-time `ApplyFontScale()` call is removed while the transcript stays at the inherited default. | Assert the actual rendered size (for example `AgentChatPane.Transcript.FontSize`, or the rendered text), and drive the manager's chat-scale path instead of calling `window.ApplyFontScale()` directly. |
| **Minor** | `Tests/Ai/AgentChatPaneTests.cs` | 1239–1258 | The draft test covers the save-on-change/restore path but not the host handover actions (`onDock` flush/collapse, `FocusAgentTerminalOverlay` flush). The core pane behavior is guarded; the host wiring is not. | Optional: add a host-level handover test. The product code itself is correct. |

## Test Verification Assessment

- **Build**: PASS — 0 errors, no new warnings.
- **Focused**: PASS — 149/149.
- **Full serialized suite**: stable at the known baseline. Fix run #2 and `main` `0a12e7a`
  both produce the identical 27-failure set. Fix run #1's 33 is explained by 6
  non-reproducible load flakes that pass alone.
- **Coverage adequacy**: SUFFICIENT for the functional fixes; the two Major-fix tests noted
  in Findings B and C should be strengthened so a targeted regression cannot slip through.
- **Not verified**: visual behaviour (header, pop-out, dock, font) was not viewed;
  `P4-02` remains the manual UX gate and is still open.

## Recommendation & Next Step

`CHANGES_REQUESTED` — one small product change plus test strengthening. No Majors remain:
make the dock action close the overlay unconditionally (Finding A), then strengthen the
state-dot runtime test (B) and the Mission Control font test (C). Re-run the focused and
full serialized suites afterwards and request another re-review.
