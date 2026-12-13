# Code Review Report — Agent UI upgrade, phase 4 re-review

- **Task ID**: `agent-ui-upgrade`
- **Branch reviewed**: `phase4-visual-fixes` at `4be3dae` (parent `7487271`, fix commit `b7938d2`)
- **Previous report**: `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase4.md` at `f6233a6` (5 Majors, 10 Minors)
- **Iteration**: 2
- **Verdict**: `CHANGES_REQUESTED`
- **Majors open**: 3 · **Minors open**: 9
- **Reviewer notes**: read-only. No product code changed. No merge, no push.

## 1. What I did

- Read `AGENTS.md`, `Tests/AGENTS.md`, `Source/Ai/AGENTS.md`,
  `Source/Application/AGENTS.md`, `.agents/skills/code-reviewer/SKILL.md` and the
  previous report. I did not read any other role skill.
- Read every hunk of `git diff 7487271..4be3dae` (7 source/test files, 38 evidence
  images) and the surrounding code in `OverviewManager.Missions.cs`,
  `AgentChatPane.cs`, `AgentTerminalOverlayWindow.cs`, `TelemetryStatusPill.cs`,
  `HerdrSessions.cs`, `WindowsNativeTelemetryProvider.cs`.
- Ran `publish-workspace/CanvasDesktop.exe --exit` first (no Canvas process was
  active), then `dotnet restore CanvasDesktop.slnx --locked-mode` and
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — **0 errors**.
- Ran the focused suites through `Tools/Run-Tests.ps1 -NoBuild -NoPrompt -Filter
  "FullyQualifiedName~AgentChatPane|FullyQualifiedName~AgentCardTests|FullyQualifiedName~HerdrSessions|FullyQualifiedName~AgentTerminalOverlay"`
  — `TestResults/run-20261213-130121-16184`.
- Ran the full serialized suite once, `-NoBuild -NoPrompt` —
  `TestResults/run-20261213-130227-21340`.
- Re-ran the seven full-run-only failures alone —
  `TestResults/run-20261213-130937-19284` (7 of 7 pass).
- Ran two counterfactual patches in a throw-away worktree at `4be3dae`, and one
  comparison build at `7487271`. Both worktrees were removed after the runs.
- Opened all nine `round3` images, `round2/06`, `round2/12-native`, `round2/14`,
  and the round-1 header shot.
- Rendered the seven header glyphs offscreen with the same WPF construct the code
  uses (script in the temp folder, nothing added to the repo).
- **Not done**: I did not run the app. No behaviour below is confirmed by me in the
  running product; the icon check is a harness render, not an app screenshot.

## 2. The five Majors, one by one

| # | Claim | Result |
| :--- | :--- | :--- |
| 1 | One label and one brush for a live terminal with no reported state | **Mostly fixed, one part open.** `AgentExecutionState.Live` is added, `MissionReport` returns the reported state, else `Live`, else the workflow report; the header (`RefreshAgentState`) uses the same parse-and-`IsDefined` rule and `StateBrushes[Live]`, which is `TelemetryStatusPill.ColorFor(Live)` = `#94A3B8`. So the card and the header now use one value, one word and one brush. The card label `no status reported` comes from `MissionRuntimeLabel` (seen in `13-collapsed-summary.png`). **Open:** a live terminal with no reported state still drops the telemetry `workflow` report (`MissionReport`, line 54). `GetReportForCard` reads team telemetry independently of Herdr, so a card can hold both. The mandated fix was "keep `workflow` when it carries a state"; the code returns `Live` instead. |
| 2 | Draft handover tested in both directions | **Fixed, with a gap.** `Pane_DraftHandoverPopOutKeepsOverlayDraftAfterDockedDispose` and `Pane_DraftHandoverDockedReloadsNewestOverlayDraft` use distinct drafts `A`/`B` and assert both the composer text and the store. **Gap:** both tests call `RetireDraftOwnership` / `ReloadDraftFromStore` directly, so `OverviewManager.FocusAgentTerminalOverlay` (flush, focus, retire only when the overlay opened, then reload) is still untested. |
| 3 | `HerdrSessions` parse and the manager path tested | **Fixed.** `ReadTerminalDropsUnrecognizedAgentState` drives the real `ReadTerminal` with `"unrecognized"`, `"999"` and `""` and asserts `null`; the existing positive cases (`HerdrSessionsTests.cs:56`, `:80`) stop it from passing by accident. `MissionReport_UsesReportedStateOrLiveForUnreportedTerminal` builds a real `OverviewManager`, a real `MissionAgentCard` and calls the real `MissionReport`; it injects a typed `HerdrSessions.Terminal`, so it does not cover the parse (covered above) or the `_missionStatus.Connected` gate. |
| 4 | Round-3 evidence shows retry, copy, fork and the finished footer | **Partly fixed.** See §4. |
| 5 | Evidence for the collapsed card summary (last line, steps, elapsed) | **Not fixed.** The new `13-collapsed-summary.png` shows an expanded card, not a collapsed one. See §4. |

## 3. Counterfactual results

| Change | Test | Without the change |
| :--- | :--- | :--- |
| Draft handover (`b8f4cfb`): `RetireDraftOwnership` and `ReloadDraftFromStore` made no-ops in a worktree at `4be3dae` | `Pane_DraftHandoverPopOutKeepsOverlayDraftAfterDockedDispose`, `Pane_DraftHandoverDockedReloadsNewestOverlayDraft` | **Both fail**, 0 of 2 (`Assert.Equal() Failure: Strings differ`). Unpatched in the same worktree: **2 of 2 pass**. |
| Live label (`b7938d2`): `MissionReport` returns `Idle` instead of `Live` for an unreported live terminal | `MissionReport_UsesReportedStateOrLiveForUnreportedTerminal` | **Fails**, `Expected: Live / Actual: Idle`. |

Both counterfactual patches keep the tree compiling. The new tests are not
vacuous.

## 4. Evidence audit — round 3 and the collapsed summary

| Image | What it shows | Verdict |
| :--- | :--- | :--- |
| `round3/04-retry.png` | User row `fix the bug` twice, first answer `answer text` marked `Superseded by a retry`, second answer `Second answer`, `Copy Retry Fork` on both answer footers, `Answered in 1.0 s` on both | **PASS for retry.** Note: the status bar still reads `Working 0:00` with Stop enabled, which reads as a live turn next to a visible Retry. |
| `round3/04-copy-answer.png` | 960×720 with a **white** background and one small strip `Copied Retry Fork` in the top-left, in default light WPF button styling | **FAIL.** The word `Copied` is readable, but this is a cropped fragment, not a view of the dark pane. It cannot show copy feedback in the product. |
| `round3/04-fork.png` | The original card and the status line `Forked a new agent card from this transcript.` | **PARTIAL.** The new card is not in the shot, so the fork result is still unshown. |
| `round3/09-finished-duration.png` | The finished answer rows with `Answered in 1.0 s` | **PASS on content.** But it is **byte-identical to `04-retry.png`** (md5 `2f8fe57a7978dbd43079f88feba4f7b3`, 21,655 bytes, same LFS oid `e8fc02f6…`), so one capture serves two points. |
| `round3/13-collapsed-summary.png` | Card header `Codex`, `Stop`, `No status reported`, `(no directory)`, `Open chat` | **FAIL.** This is an expanded card with the runtime label. There is **no last answer line, no step count and no elapsed time** in the image. P4-02 point 13 stays unverified. |
| `round3/04-edit-and-resend.png` | Prompt back in the composer, first answer truncated to `…` with `Copy` only | **PARTIAL** (unchanged): the truncation and the restored prompt are shown, the resend is not. |
| `round3/09-idle-stop-disabled.png`, `09-thinking-elapsed.png` | Stop dim with `Reading history…`; `Thinking…` with Stop enabled | Unchanged, ok. |

## 5. Icon glyphs — do the header icons render?

The change replaces `SymbolIcon` with a `TextBlock` in `Segoe UI Emoji` at 13 px
for `⌨ 📄 ↻ ↩ × ↗ 📌`.

- **All seven code points exist in `seguiemj.ttf`** (`CharacterToGlyphMap` check).
- I rendered the exact construct offscreen — same `Button`, `FontSize = 13`,
  `FontFamily`, and `Foreground = #CBD5E1`: **all seven glyphs draw.** WPF draws
  them as thin monochrome line icons that take the foreground colour; there is no
  colour emoji. They read as keyboard, document, refresh, return arrow, `×`,
  diagonal arrow and pin. They are recognisable and look modern.
- **I did not see them in the app.** No screenshot taken after the fix exists.
  `round2/14-live-terminal-header.png` and `round2/06-slash-palette.png` were
  captured at 12:51, before `b7938d2` at 12:54:36, although they are committed in
  `4be3dae` (12:54:46). Both still show **empty squares**.
- **Fits the visual language?** Only partly. The header would use a second icon
  family next to the Fluent `SymbolIcon` set in `UnifiedDockControl`,
  `MissionControlWindow`, `BackpackPanel` and `DrawerAppIcon`. On this Windows 11
  machine **"Segoe Fluent Icons" is installed**, yet the captures show squares in
  the header **and** in the drawer (`round2/12-native-drawer-actions.png`,
  top-right, four squares). The emoji change therefore works around one header; it
  does not explain or fix the other empty icons. A modern look needs one icon set
  that renders on every surface, not one fixed header over broken neighbours.

## 6. Test numbers

| Run | Result |
| :--- | :--- |
| Build (Release, locked restore) | 0 errors |
| Focused (`AgentChatPane`, `AgentCardTests`, `HerdrSessions`, `AgentTerminalOverlay`), `run-20261213-130121-16184` | **185 of 187 pass**, 0 skipped |
| Full suite, `run-20261213-130227-21340` | unit **27 fail / 2516 pass** of 2543; native **7 fail / 328 pass** of 335 → **34 failing**; Ai module 223/223, Dictation 62/62 |
| The seven full-run-only failures re-run alone | **7 of 7 pass** |

- The focused failures are `AgentCardTests.AgentCardInteraction_DoesNotLaunchDetachedPopupWindow_AndHandlesInPlaceControls`
  and `AgentCardTests.ExpandingCollapsedAgentCardAlsoFliesToIt`. Both **also fail
  in a worktree at `7487271`** with the same filter, so the fix round did not cause
  them.
- 34 is **above the 27–29 baseline**. The excess is the five
  `TeamPodTests.FluentBadgeContainsStateAndDetailAndRendersAtNarrowWidths` cases
  (cross-thread `InvalidOperationException`), `AgentCardRefactoringTests.NearbyZoomFramesReuseTelemetryArtworkAtTheirExactRowWidths`
  and `BackgroundAssetsTests.MultipleVisibleImagesAboveTheBudgetSettleInsteadOfReloadingForever`
  (reload count 7 vs 6). All seven pass alone, the phase 2 log already records the
  first six as full-run load flakes, and none of the three classes is touched by
  this branch.

## 7. Majors that remain

| # | File | Finding | Required action |
| :--- | :--- | :--- | :--- |
| 1 | `Source/Overlays/Overview/OverviewManager.Missions.cs:47-54` | A card with a live terminal and no reported state loses its telemetry state and shows `Live`. The earlier `Idle` label is gone, but the information loss the first review named is still there. The fix was "keep `workflow` when it carries a state". | Return `workflow` when `workflow` carries a state; use `Live` only when it does not. |
| 2 | `.agents/reviews/evidence/phase4/round3/04-copy-answer.png`, `04-fork.png` | Copy feedback is a white fragment, and the fork result is not shown. P4-02 points 4 and 13 cannot be signed off on this evidence. | Re-capture both from the running app: `Copied` inside the dark pane, and the new card after the fork. |
| 3 | `.agents/reviews/evidence/phase4/round3/13-collapsed-summary.png` | The shot shows an expanded card. The last answer line, the step count and the elapsed time are not in the image. | Capture a real collapsed card after a finished turn, or record point 13 as "not verified". |

## 8. Minors that remain

| # | File | Finding | Must fix before merge? | Reason |
| :--- | :--- | :--- | :--- | :--- |
| 1 | `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs:420-425` | The header repeats the `TryParse` + `IsDefined` rule that `OverviewManager.TryReportedState` now owns, so the "one source of truth" is two implementations with the same result. | No | The two copies agree today; the risk is a later edit to one only. |
| 2 | `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs:403-407` | The `StateBrushes.TryGetValue` fallback is still unreachable (`StateBrushes` covers every enum value). It now clears the label to `Unknown`, so it is harmless dead code. | No | No reachable path, no wrong output. |
| 3 | `Tests/Ai/AgentChatPaneTests.cs:1700-1758` | The draft tests call the pane seam methods directly; `FocusAgentTerminalOverlay` (flush → focus → retire only if opened → reload) is not exercised. | No | The primitives are now proven; the wiring has a pointer guard from Minor 10. |
| 4 | `Source/Overlays/Overview/OverviewManager.Missions.cs:69-72` | `ObserveTerminalForTesting` and `MissionReportForTesting` are new test seams in production code. | No | Internal, small, and it made a real manager test possible. |
| 5 (old) | `.agents/reviews/evidence/phase4/` | The 42 images are now tracked as LFS objects against the `schnepg1` LFS endpoint, and the blank `03-mission-control-agent-sessions.png` is gone. Only `REVIEW_REPORT_weak_model_audit.md` is still absent (it lives only in `54ddece` on `CWC-review-phase3`). | No | The images a reader needs are committed; one cited report is still missing. |
| 6 (old) | `.agents/specs/ARCHITECTURE_PLAN_agent_ui_upgrade.md:607-612` | The `P4-01`, `P4-02` and `P4-04` rows are still empty and no `TestResults` run is recorded in §9. | **Yes** | The plan's own gate needs the run directory and the tick, and P4-03 must not start without it. |
| 7 (old) | `Tests/CanvasView/CanvasLayerCoordinatorTests.cs:142` | No test touches `CoverageChanged` or `CoversCanvas` for the expanded drawer. | No | The tier-order test covers the ordering risk, and the drawer has its own panel tests. |
| 8 | `.agents/reviews/evidence/phase4/round3/04-retry.png` | The shot used for the finished turn still shows `Working 0:00` with Stop enabled. | No | The answer footer duration it is cited for is visible. |
| 9 (old) | — | The claim about the shortcut table and tab order is corrected in the review text only; no code was ever on this branch. | No | No behaviour depends on it. |

## 9. Merge recommendation

**Do not merge `phase4-visual-fixes` into `main` yet.**

The fix round is real work: the live label has one value and one brush, both draft
directions now have discriminating tests, the `HerdrSessions` parse and the
manager path are covered, the icon glyphs render, and the sink-hole in
`RetireDraftOwnership` is closed. Three Majors still block approval:

1. Major 1 — keep the telemetry state for a live terminal with no reported state.
2. Major 2 — real captures for copy feedback and the fork result.
3. Major 3 — a real collapsed card for P4-02 point 13.

The build is clean, the focused suite is 185 of 187 with two pre-existing failures,
and the full suite is 34 failing against the 27–29 baseline with all seven extra
failures passing alone.

## 10. Only the owner can decide

- Which icon family the app should use: repair the `SymbolIcon` rendering once for
  every surface, or move all icon buttons to text glyphs. The emoji header is
  acceptable alone and inconsistent next to broken or Fluent neighbours.
- Whether P4-02 point 13 can be signed off without a collapsed-card screenshot.
- Whether `Live` should outrank a reported telemetry state for a live terminal.
