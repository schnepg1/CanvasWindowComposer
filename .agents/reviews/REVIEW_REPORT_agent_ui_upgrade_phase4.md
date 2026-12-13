# Code Review Report — Agent UI upgrade, phase 4 (P4-01, P4-02)

- **Task ID**: `agent-ui-upgrade`
- **Branch**: `phase4-visual-fixes` at `7487271`, on `main` `25b4685`
- **Commits reviewed**: `e3cee43`, `b8f4cfb`, `7487271`
- **Verdict**: `CHANGES_REQUESTED`
- **Majors**: 5 · **Minors**: 10
- **Reviewer notes**: read-only. No product code changed. No merge, no push.

## 1. What I did

- Read `AGENTS.md`, `.agents/skills/code-reviewer/SKILL.md`, the board
  `.agents/specs/ARCHITECTURE_PLAN_agent_ui_upgrade.md` (P4-01, P4-02 in §7) and
  `.agents/reviews/REVIEW_REPORT_weak_model_audit.md`. The audit report exists only in
  commit `54ddece` (branch `CWC-review-phase3`); it is not on `main` and not on this
  branch. I read it from that commit and reviewed none of the review branches.
- Read every hunk of `git diff main...phase4-visual-fixes` (14 source/test files) and the
  surrounding code in `AgentChatPane`, `AgentChatEntryView`, `AgentTerminalOverlayWindow`,
  `AgentTerminalOverlayHost`, `AgentTerminalPane`, `MissionWindowHost`,
  `OverviewManager.*`, `AgentSessionsDrawerWindow`, `HerdrSessions`.
- Built the branch: `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors.
- Focused test run through `Tools\Run-Tests.ps1 -NoBuild -NoPrompt -Filter
  "FullyQualifiedName~AgentChatPane|FullyQualifiedName~AgentTerminalOverlay|FullyQualifiedName~CanvasLayerCoordinator"`,
  `TestResults/run-20261213-123421-18100` — **101 of 101 pass**.
- Counterfactual runs in a throw-away worktree in the temp folder, detached at
  `7487271`. Each patch keeps the code compiling and removes one behaviour (details in
  §2). The worktree was removed after the runs.
- Opened all 8 `round3` screenshots, the round-2 screenshots for points 1, 2, 5, 6, 8,
  9, 11, 12, 13 and the round-1 screenshots `03`, `04-empty-window-a`, `06`.
- **Not done**: I did not run the full serialized suite and I did not run the app, so no
  behaviour below is confirmed by me in the running product.

## 2. Fix-by-fix assessment and test discrimination

| Commit and claim | Is the fix real? | Does the new or changed test fail without it? |
| :--- | :--- | :--- |
| `e3cee43` palette stays visible and the composer stays usable while an attach is still running | Yes. `RefreshAttachment` (`AgentChatPane.cs:1411`) now sets `_attached` on the source's `Changed` event instead of after `Attach` returns, and the `Popup` is replaced by `_completionPanel` inside the pane's grid (`AgentChatPane.cs:355-383`, `980`). | **Proven, twice.** Remove the early `RefreshAttachment` path so `_attached` is set only in `Attach`'s `finally` → `Pane_RestoresVisibleSlashPaletteWhileLiveAttachIsStillRunning` (`Tests/Ai/AgentChatPaneTests.cs:1534`) fails at `Assert.True(pane.Composer.IsEnabled)`. Restore the old `&& IsLoaded` gate on the palette → the same test fails at the `Visibility` assertion. The test is not vacuous. |
| `e3cee43` Terminal mode shows the live state | Yes for the header. `RefreshAgentState` now takes a `HerdrSessions.Terminal` snapshot and falls back to `Live` when the pane has a connection (`AgentTerminalOverlayWindow.cs:403-424`). | **Proven.** Replace `bool live = terminal is { IsLive: true };` with `terminal is not null` → `HeaderShowsAgentStateAClockAndNamedIconButtons` (`Tests/Ai/AgentTerminalOverlayTests.cs:517`) fails at `Assert.Null() Failure` (the finished terminal reports Working again). |
| `e3cee43` console controls stay visible (status line wraps instead of trimming) | Yes. `_statusText` moves to its own header row with `TextWrapping.Wrap` (`AgentTerminalOverlayWindow.cs:185-188`, `266-283`). | The added assertions read the row and the wrapping, so they fail if the layout reverts. Adequate; nothing outside a render test can check clipping. |
| `e3cee43` expanded Sessions drawer sits above a card's terminal overlay | Yes. `CanvasLayerTier.ExpandedAgentSessions = 46` (`CanvasLayerCoordinator.cs:17`), a second registration at `OverviewManager.Panels.cs:83-89`, and `CoverageChanged` from the drawer (`AgentSessionsDrawerWindow.cs:29-30`, `57`, `118-123`). | Only the tier order is tested (`CanvasLayerCoordinatorTests.cs:141`). Removing `CoverageChanged` or the `CoversCanvas` split leaves that test green — see Minor 8. |
| `b8f4cfb` live terminal state for cards with no reported state | Yes for the plumbing, but the card status now shows **Idle** where telemetry used to be read — see **Major 1**. `HerdrSessions` normalises the raw string (`HerdrSessions.cs:504-514`), `OverviewManager` passes the live snapshot, and the overlay rejects undefined values. | The overlay part is proven (previous row). The `HerdrSessions` parse and the manager path are untested — see **Major 3**. |
| `b8f4cfb` draft handover on pop-out and dock | The code is plausible: `RetireDraftOwnership` (`AgentChatPane.cs:1240`), `ReloadDraftFromStore` (`1246`), and the three handover call sites (`OverviewManager.cs:392`, `OverviewManager.Missions.cs:414-420`, `AgentTerminalOverlayHost.cs:103`, `147`). | **No test exists.** `RetireDraftOwnership` and `ReloadDraftFromStore` appear in no test file. `Pane_DraftSurvivesAHandoverWithoutDisposingTheSourcePane` (`Tests/Ai/AgentChatPaneTests.cs:1240`) still only tests save-on-change into a fresh pane. See **Major 2**. |
| `7487271` "the last four P4-02 points" | **This commit adds 8 PNG files and no code.** Everything it points at (`retry`/`edit`/`copy`/`fork`, the changed-file strip, the idle/thinking/finished states) already exists on `main` from phases 2 and 3. There is no code anywhere on this branch for a shortcut table or for tab order. | Not applicable. See Minor 9. |

## 3. Findings

### Major

| # | File and line | Finding | Required action |
| :--- | :--- | :--- | :--- |
| 1 | `Source/Overlays/Overview/OverviewManager.Missions.cs:47` (with `:35`, `:49`) | `MissionReport` now returns `AgentExecutionState.Idle` for a live terminal whose state is missing or undefined, and it does that **instead of** returning the telemetry `workflow` report it collected on line 35. A card that has a real telemetry state (`Working`, `Blocked`, …) is relabelled Idle as soon as the terminal is live but has no state string. The drawer header shows `Live` for the same terminal (`AgentTerminalOverlayWindow.cs:424`), so the two surfaces disagree. The audit asked to surface liveness, not to invent Idle. | Keep `workflow` when it carries a state. When it does not, return liveness only (null state, or a dedicated live/no-status value) so the card and the header tell the same story. |
| 2 | `Source/Overlays/Overview/AgentChatPane.cs:1240`, `:1246`; `OverviewManager.cs:392`; `OverviewManager.Missions.cs:414-420`; `AgentTerminalOverlayHost.cs:103`, `:147` | The second Major from the audit ("pop out A, edit to B, dock, the stale source overwrites B") is changed in code but has **no test**, while the audit explicitly asked to "retire the source pane during handover and test both directions with distinct drafts". A regression here is silent and loses user text. | Add two tests: (a) dock direction — pane A holds "A", overlay pane holds "B", dock, the Mission Control pane shows "B" and the store still holds "B" after A is disposed; (b) pop-out direction — the overlay picks up an edit made in the docked composer, and the docked pane's later dispose does not overwrite it. |
| 3 | `Source/Ai/HerdrSessions.cs:504-514`; `Source/Overlays/Overview/OverviewManager.cs:395`; `OverviewManager.Missions.cs:33-50` | The audit asked to "cover the actual manager input, including a live terminal with no reported status". No test exercises the `HerdrSessions` normalisation (`Trim`, `TryParse`, `IsDefined`), and none exercises the `_missionStatus.Connected` gate or `MissionReport`. `HeaderShowsAgentStateAClockAndNamedIconButtons` injects strings straight into `ObservedTerminal`, so the production parse path can break without a red test. | Add a `HerdrSessions` test with a terminal record that has `status.state = "unrecognized"` and `"999"`, and a manager-level test for a live terminal with no status. |
| 4 | `.agents/reviews/evidence/phase4/round3/04-retry.png`, `04-copy-answer.png`, `09-finished-duration.png` | The round-3 screenshots do not show the points they are cited for. `04-retry.png` shows the assistant row with **only `Copy`** — `Retry` is hidden while the turn streams (`AgentChatEntryView.cs:671-677`), and the pane reads `Working 0:00` with Stop enabled. `04-copy-answer.png` shows no copy feedback at all (no `Copied`). `09-finished-duration.png` has no assistant row, so the answer footer is not visible. Points 4 and 9 cannot be marked ok on this evidence. | Re-take with a finished (not streaming) turn: retry visible and pressed, the second answer shown, `Copied` visible, and a finished answer with its footer duration. |
| 5 | `.agents/reviews/evidence/phase4/round2/12-collapsed-chat-drawer.png`, `13-collapsed-chat-drawer.png` | P4-02 point 13 ("collapsed card shows last line, steps, elapsed") has **no supporting screenshot**. The folded card in both images shows only the agent name and a dot. The expanded drawer shows the answer line and a second line (`Step 1/9`) drawn over the wrapped text (`AgentCardChromeRenderer.cs:207-209` draws line 0 at `10*scale` and line 1 at `24*scale` with no height check). I could not tell from the image whether the second line is the summary or harness text, so I make no code claim — but the point is unverified and the overlap must be re-checked in the real app. | Capture the real collapsed card after a finished turn, or record the point as "not verified". Reproduce the overlap before ticking P3-05 in P4-02. |

### Minor

| # | File and line | Finding | Required action |
| :--- | :--- | :--- | :--- |
| 1 | `Source/Overlays/Overview/AgentChatPane.cs:465` | The doc comment for `IsCompletionOpen` still says "whether or not a host window shows the **popup**". The popup no longer exists. | Reword to the palette panel. |
| 2 | `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs:396` | `if (!StateBrushes.TryGetValue(state, out var brush)) return;` cannot be reached: `StateBrushes` is filled for every `AgentExecutionState`, and both callers already check `IsDefined` and `ContainsKey`. If it ever were reached it would silently keep the previous state. | Remove the guard or turn it into a skip that also clears the label. |
| 3 | `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs:424` | The `Live` label is drawn with the **Idle** brush, so the dot colour says Idle while the text says Live. Major 1 gives the card the Idle colour as well, so a live-but-unreported agent looks idle everywhere. | Use one liveness colour and one label for the header and the card. |
| 4 | `Source/Overlays/Overview/OverviewManager.Missions.cs:58-61` | `MissionRuntimeLabel` repeats the `TryParse` + `IsDefined` check that `HerdrSessions` now normalises, and the two branches return the same string. | One helper for "reported state or null", used by the label, the header and the card. |
| 5 | `.agents/reviews/evidence/phase4/` | Only `round3/` is committed. The round-1 and round-2 screenshots (19 + 15 files) are untracked, and `REVIEW_REPORT_weak_model_audit.md` is not on `main` or on this branch. A fresh checkout cannot see most of the P4-02 evidence. `03-mission-control-agent-sessions.png` (round 1) is a blank 226×900 image. | Commit the evidence the report cites, or cite only committed files. Delete or replace the blank image. |
| 6 | `.agents/specs/ARCHITECTURE_PLAN_agent_ui_upgrade.md:607-608` | The board rows for `P4-01` and `P4-02` are empty and there is no `TestResults` run recorded for this branch, while every earlier phase recorded one. My focused run is `TestResults/run-20261213-123421-18100` (101/101). | Record the run directory and the verdict in §9 when the fixes land. |
| 7 | `Tests/CanvasView/CanvasLayerCoordinatorTests.cs:141` | `ExpandedAgentSessions_RaisesAboveTerminalButBelowContextPopups` only checks three static tier values. It does not touch `CoversCanvas` or `CoverageChanged`, so the drawer wiring that the commit adds is untested. | Add a drawer test: open → `CoverageChanged` fires once; close → fires at the end of the animation; a half-open drawer reports `CoversCanvas`. |
| 8 | `.agents/reviews/evidence/phase4/round2/14-live-terminal-header.png`, `06-overview-collapsed-agent-card.png` | Every header icon button renders as an empty square in both the harness shot and the real-app shot, so the P3-04 icon buttons have no visible glyph. The pass did not catch this. | Check the Fluent icon font in the published app and fix or record it. |
| 9 | `7487271` | The commit is `docs(phase4)` and adds 8 LFS pointer files only. The review request attributes the changed-file strip, the three states, the shortcut table and tab order to it. No code on this branch adds a shortcut table or changes tab order; the two hint strings predate it. | Correct the claim, and tick point 10 only if a real check is recorded. |
| 10 | `Source/Overlays/Overview/OverviewManager.Missions.cs:415` | `RetireDraftOwnership` is one-way. If the pop-out then opens nothing (`AgentTerminalOverlayHost.Show` returns null for a missing card), the docked pane stays alive and will never save its draft again on dispose. | Retire after the overlay is known to be open, or make the flag reversible when focus fails. |

## 4. P4-02 — the 14 points, point by point

| # | Point | Evidence | Verdict |
| :--- | :--- | :--- | :--- |
| 1 | select text, copy message, copy code block | `round2/02` (selection highlighted), `round2/03` (`Copied` on the message), `round2/04-chat-copied-code` (`Copied` on the code block and on the message) | **ok** |
| 2 | user row right-aligned, assistant borderless, tool row thin | `round2/01`: right-aligned user bubble, borderless assistant body, one-line tool row with `0.8 s` and `Output` | **ok** |
| 3 | long answer streams without stutter | `round2/11` is a still image; nothing measures frame time | **not verified** (as claimed) |
| 4 | retry, edit-and-resend, copy answer, fork | `round3/04-retry` shows no `Retry` (streaming row, only `Copy`); `04-copy-answer` shows no `Copied`; `04-edit-and-resend` shows the text back in the composer only; `04-fork` shows only the status line `Forked a new agent card…`, no new card | **wrong** (retry and copy not shown; edit and fork partial) |
| 5 | collapse/expand a tool step, read its duration | `round2/01` collapsed with `0.8 s`; `round2/05` expanded output with `Copy` | **ok** |
| 6 | approval card shows the command or the honest unsupported state | `round2/10`: command `dotnet build CanvasDesktop.slnx`, the "no approval channel" notice, no Approve/Deny | **ok** |
| 7 | changed-file strip counts and click-to-open | `round3/07`: `2 files changed +2 -2`, two file buttons with `+1 -1`, the diff block. No click-to-open is shown | **ok for counts, not verified for click-to-open** |
| 8 | history `↑`, `@file`, `/`, attachment, growth past 140 DIPs, draft across Chat↔Terminal | `round2/07` (`@` list), `06` (`/` list), `08` (composer taller than 140 DIPs). Those two palette shots show the old popup, which this branch replaced. Nothing shows `↑` history, an attachment, or a draft surviving the toggle | **not verified** (and stale for the palettes) |
| 9 | Stop disabled while idle, thinking/elapsed/duration | `round3/09-idle-stop-disabled` (Stop dim, status `Reading history…`), `09-thinking-elapsed` (`Thinking…`, Stop enabled), `round2/11` (`Working 0:04`), `round3/09-finished-duration` (`Answered in 0.0 s` in the status bar only), `round2/01` (footer `Answered in 0.8 s`) | **ok, except the finished-duration shot** (Major 4) |
| 10 | every shortcut and tab order | no screenshot; the hint strings exist but tab order is only asserted in tests | **not verified** — and no code for it on this branch (Minor 9) |
| 11 | header state, clock, pop-out, dock, tooltips | `round2/14` (`Live`, `21:07`), `round2/06` (`Unknown`, `20:29`); the pop-out, dock and tooltips are not shown; the icon buttons are empty squares | **not verified** (Minor 8; draft handover untested, Major 2) |
| 12 | headings/list/table/link/highlight | `round2/01`: heading, bullets, table with header row, link colour, highlighted `var`/`"ready"` | **ok** |
| 13 | collapsed card shows last line, steps, elapsed | no screenshot shows it; the folded card shows only the name and a dot | **wrong** (Major 5) |
| 14 | chat size independent of terminal size | `round2/09` shows larger chat text only; nothing changes the terminal size in the same shot | **not verified** |

**Points with the same problem as point 3** (no evidence that can show the claim):
point 10 (no evidence at all), point 14 (a single image cannot show independence),
and the draft/attachment part of point 8.

## 5. Evidence audit

- `round3/04-retry.png` — does not show retry. The assistant row is streaming
  (`Working 0:00`, Stop enabled) and `UpdateActionAvailability` hides Retry then.
- `round3/04-edit-and-resend.png` — shows `fix the bug` restored in the composer. It
  does not show the truncation or the resend. Partial.
- `round3/04-copy-answer.png` — no `Copied` feedback. Does not show a copy.
- `round3/04-fork.png` — only the status text `Forked a new agent card from this
  transcript.` The new card is not in the shot. Partial.
- `round3/07-changed-file-strip.png` — shows the strip with `2 files changed +2 -2`, the
  two file buttons and the diff. Counts are real; the click is not shown.
- `round3/09-thinking-elapsed.png` — shows `Thinking…` and Stop enabled. The file name
  promises an elapsed value; none is visible.
- `round3/09-idle-stop-disabled.png` — shows Stop dim in an empty pane with
  `Reading history…`.
- `round3/09-finished-duration.png` — `Answered in 0.0 s` in the status bar, no answer
  row. A 0.0 s turn is not a convincing finished-turn capture.
- `round2/01`, `02`, `03`, `04`, `05`, `10`, `11` — each shows the point it is cited
  for (row shapes, selection, `Copied`, expanded step, approval card, streaming).
- `round2/06`, `07`, `08` — show the **old popup** palettes and the grown composer. The
  popup was replaced in `e3cee43`, so these shots no longer match the branch.
- `round2/09` — larger chat text, no terminal-size comparison.
- `round2/12`, `13` — the folded card shows no summary (Major 5).
- `round2/14`, `round1/06`, `round1/04-empty-window-a` — header state and clock, with
  empty square icons. `round1/04-empty-window-a` also shows the pre-fix mismatch
  (`● Unknown` header, `Address: t107 State: live` console), which the branch fixes.
- `round1/03-mission-control-agent-sessions.png` — blank image (Minor 5).
- All `round3` files are valid PNG renders and their strings match the code
  (`FormatElapsed` gives `0:00`, `FormatDuration` gives `0.0 s`); they are not hand-made.

## 6. Conventions

- Names, layout and the theme are kept: the new panel reuses `MissionControlTheme`, the
  transcript engine stays UI-free, and every WPF change stays in the overlay layer.
- No debug logging, no commented-out code, no temporary or build files are committed.
  The only dead weight is Minor 1 and Minor 2.
- No new timer, no new Win32 handle, no new dispatcher call that is not on the pane's own
  dispatcher. `HerdrSessions` gaining a `CanvasDesktop.CanvasView` reference is
  consistent with seven existing files in `Source/Ai`.

## 7. Merge recommendation

**Do not merge `phase4-visual-fixes` into `main` yet.**

Fix before merge:

1. Major 1 — do not relabel a card Idle and drop its telemetry state.
2. Major 2 — add the two draft-handover tests.
3. Major 3 — test the `HerdrSessions` input path and the manager path.
4. Major 4 and 5 — re-take the evidence for points 4, 9 and 13, or record those points
   as not verified.

The build is clean and the 101 focused tests pass. The full serialized suite has not
been run on this branch by anyone, so P4-03 still needs it after the fixes.

## 8. Only the owner can decide

- Which label a live terminal with **no reported state** must show: `Idle`, `Live`, or a
  separate "live · no status" pill. The branch mixes `Idle` (card) and `Live` (header).
- Whether the round-1 and round-2 screenshots may be used as evidence although they are
  untracked and show the pre-fix build.
- Whether point 3 (streaming stutter) needs a measured run or can stay unverified.
- Whether the header icon buttons may ship while their glyphs render as empty squares.
