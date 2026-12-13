# Phase 3 follow-up audit

**Verdict** `CHANGES_REQUESTED`

Reviewed `08066d7`, `d6e0950`, merge `25b4685`, report import `4b45769`, and board update `62ba812`. Product references point to the merge tree. Documentation references point to the two documentation commits. This audit used source inspection, counterfactual test analysis, and archived TRX results. It ran no new tests.

## Findings

| Severity | File and line | Finding and remedy |
| --- | --- | --- |
| Major | `Source/Overlays/Overview/OverviewManager.cs:395`, `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs:392`, `Source/Ai/HerdrSessions.cs:500` | Production wiring exists, but live Herdr terminals can omit agent status. The provider returns null and only a busy chat pane takes the fallback, so Terminal mode still displays Unknown. The phase 4 screenshot pass observed this failure. A numeric undefined status can also parse and throw at the brush dictionary lookup. Normalize reported states, reject undefined values, and surface terminal liveness when execution state is unavailable. Cover the actual manager input, including a live terminal with no reported status. |
| Major | `Source/Overlays/Overview/AgentTerminalOverlayHost.cs:99`, `Source/Overlays/Overview/MissionWindowHost.cs:56`, `Source/Overlays/Overview/AgentChatPane.cs:1685` | Pop out an expanded Mission Control chat with draft A, edit the popped-out composer to draft B, then click Dock. The host saves B, but inspect replaces Mission Control and disposes its still-open pane, saving stale A over B. The overlay then closes and saves B again. The common text is available when Watch creates a fresh pane, but the two hosts are still concurrent and can overwrite one another's text/history on teardown. In the reverse direction, popping out again focuses an existing overlay without reloading edits made in the docked composer. Transfer draft ownership or retire the source pane during handover and test both directions with distinct drafts. |
| Minor | `Tests/Ai/AgentTerminalOverlayTests.cs:565`, `Tests/Ai/AgentTerminalOverlayTests.cs:611`, `Tests/Overlays/MissionControlWindowTests.cs:145` | Follow-up tests cover the compact manager method, host provider assignment, and actual transcript font size. They still bypass the Dock click/delegate, manager state sourcing and refresh triggers, and manager scale propagation respectively. Route tests through those entry points where possible. The compact test's optional composer write is unused by its assertions and typically skipped because its fixture defaults to Terminal mode. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs:644`, `Tests/Ai/AgentChatPaneTests.cs:1261` | The shortcut test calls the handler directly. Removing the routed subscription or breaking focus routing would leave it green. The enclosing preview handler exempts every TextBox, including the search field, so the new shortcuts do not apply uniformly to all non-composer focus. Specify intended routing and observe it with actual focus. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs:1190`, `Source/Overlays/Overview/AgentChatPane.cs:1206` | The role-to-index mapping is duplicated between the filter application and search. A future insertion or reordering can make selection and search disagree. Use `SelectedRole` for both. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs:217`, `Tests/Ai/AgentChatPaneTests.cs:1322` | The hint strings contain the new shortcuts, but the busy composer layout trims the longer status hint and the test checks only the empty-state string. Test the applicable surface and provide a way to see the full shortcut text at normal widths. |
| Minor | `Modules/Ai/Chat/ChatTranscriptEngine.cs:395`, `Source/Overlays/Overview/AgentChatPane.cs:751`, `Tests/Ai/Module/ChatTranscriptEngineTests.cs:80` | The new timing origin correctly includes first-byte wait, and the pane now prefers the assistant duration. The engine stamps completion at the first qualifying quiet window and preserves that timestamp on subsequent completion. If a quiet pause splits streamed output while the same assistant row survives, the shared time describes the first completion rather than the final output. The modified engine test does not exercise that case or verify footer/status agreement. |
| Minor | `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase3_rereview.md:51`, `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase3_rereview.md:94`, `.agents/specs/ARCHITECTURE_PLAN_agent_ui_upgrade.md:910` | Re-review correctly qualifies the first dock fix and identifies weak tests. It overstates the state fix, and the board repeats that assessment as a completed Major. The re-review's “two fix-branch failure sets” phrase contradicts its own 33/27 counts. Fix run #2 and the baseline are the two matching sets. |
| Minor | `.agents/specs/ARCHITECTURE_PLAN_agent_ui_upgrade.md:924` | Follow-up totals are correct, but the 28 failures differ from the 27-failure baseline by three test names. Record the comparison and keep the two extra failures unclassified until separately reproduced or explained. |

## Fix-by-fix assessment

Counterfactuals below keep the test compiling and remove the behavior under review.

| Commit and claim | Assessment and test discrimination |
| --- | --- |
| `08066d7` header state | Provider and refresh plumbing are real. The header test fails if the window ignores supplied state. It passes if the production provider is removed or cannot interpret live status. |
| `08066d7` draft handover | Save-on-change is real. `Pane_DraftSurvivesAHandoverWithoutDisposingTheSourcePane` fails if the change save is removed. It does not exercise pre-existing destination panes or stale sources during close. |
| `08066d7` Mission Control chat fonts | Creation and settings propagation are wired correctly. The first creation assertion read a getter already initialized from the scale and would pass without the creation call. The later assertion tests the setter independently. |
| `08066d7` summary relay | The call passes the card ID, subscribes during creation and detaches during collapse/close. `DockedChatPanePublishesItsSummaryToTheCollapsedCard` fails if the relay is removed. It does not exercise the manager cache or renderer. |
| `08066d7` role-filter search | Correct predicate and recomputation. `Pane_SearchMatchesRespectTheRoleFilter` detects hidden matches counted after setting the role. Its existing ordering does not guard removing the recomputation when an already-active search's role changes. |
| `08066d7` pane shortcuts | Ctrl+Enter and Esc handling exist. The unit test fails if either key action is removed from the tested handler. It does not exercise WPF routing. |
| `08066d7` send status | Clearing the local timer before setting the error prevents the finally block from replacing the message. `Pane_SendFailureKeepsTheErrorMessageInTheStatus` guards that synchronous path. |
| `08066d7` hint text | Both strings changed. The empty-state assertions fail without its shortcuts. The composer hint and its rendered clipping are untested. |
| `08066d7` compiler and analyzer warnings | Explicit discard and `Assert.Single` directly address the cited diagnostics. Archived reports record the one remaining pre-existing warning. No counterfactual build was run. |
| `08066d7` Dock closes | Partial at this commit. The callback invokes a toggle that opens the overlay whenever the card is compact. The re-review identified this correctly. |
| `08066d7` duration alignment | The existing module test distinguishes five seconds end-to-end from three seconds after first output. The pane preference and multi-burst completion cases need their own checks. |
| `08066d7` cached brushes | Freezing and reusing brushes achieves the allocation fix and supports sharing across WPF dispatchers. No assertion distinguishes brush reuse from equivalent per-update allocations. |
| `d6e0950` compact close and dedicated Dock delegate | Both are real. The manager test fails if the compact close is replaced with the old toggle. It does not fail if the host wires Dock to the old toggle, and covers neither the expanded case nor draft handover. |
| `d6e0950` host state test | Fails if the host stops assigning the supplied provider. Its simulated transition invokes window refresh directly and does not prove `ApplyAgentStates` or the production provider. |
| `d6e0950` rendered font test | Fails if creation omits `ApplyFontScale` at a nondefault size, or if the pane setter stops applying the size. It calls `window.ApplyFontScale()` directly for the live change. |

## Merge, reports, and conventions

- `25b4685` has first parent `0a12e7a` and second parent `d6e0950`. The merge tree is identical to `d6e0950`. `4b45769` adds exactly the two review Markdown files. `62ba812` changes the board only. The first review and re-review correctly report that P4-02 visual verification was pending.
- The two reports' original technical findings describe their respective snapshots. Their absolute wording about readiness and baseline equivalence needs the qualifications above. The board distinguishes the bypassed approval from the recorded `CHANGES_REQUESTED` verdicts. The merge and documentation commits add no product fixes of their own.
- `.gitattributes:6` sets `*.md text eol=crlf`. Both reports show `i/lf w/crlf attr/text eol=crlf` on a fresh checkout. LF in Git and CRLF in the Windows working tree are expected. The add-time LF-to-CRLF warning reflects working-tree conversion, with no report-content correction required. `git diff --check 0a12e7a 62ba812` is clean.
- Source conventions remain intact in the audited changes. The WPF changes remain in the overlay layer, the transcript engine stays UI-free, the state palette reuses existing telemetry colors, and no new native handles, rendering loops, debug logging, or generated files appear in the commits. The findings above capture the duplicate role mapping, layout hint and state brush hazards, and test-only draft write.

## Archived test evidence

| Run | Result verified from TRX |
| --- | --- |
| Initial review focused `183512-30060` and full `183557-30608` | 148/148 focused. Full 3,119 passed, 28 failed, comprising 21 unit and 7 native failures. |
| `08066d7` Programmer full `191716-9104` | 36 failed, including one AI-module failure. |
| `08066d7` rereview focused `193025-18736` and full `193056-12708` / `193831-5712` | 149/149 focused. Full runs had 33 and 27 failures. The 27 names are identical to the `0a12e7a` baseline run `193518-32580`. |
| `d6e0950` focused `201451-20964` and full `201514-10180` | 100/100 focused, all main suite. The full run has 20 main unit and 8 native failures. Compared with baseline, `QueuedTargetSwitchOrControlSelectionKeepsButtonUp(control: False)` and `AutomaticHistoryDefersSnapshotsAndManualPreservationStillCaptures` appear, while `FullHeightNotesKeepTheEndCaretOutsideTheFormattingToolbar` drops out. |
| `25b4685` post-merge full `201953-28216` | 28 failed, comprising 21 unit and 7 native. Only `CodexOutputNotifyTests.ResolvesConfigThroughSelectedBatchLauncherWithoutActivatingSession` was extra against the 27-name baseline. Dictation 62/62 and AI module 223/223. |

Passing focused tests show the tested behaviors. The baseline-equivalent rereview run and post-merge comparison support the historical test gate within the desktop's known failures. The runtime header and two-pane handover defects warrant changes regardless of those counts.
