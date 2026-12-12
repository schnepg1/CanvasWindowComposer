# Code Review Report — Agent card chat UX upgrade, phase 2

- **Task ID**: `agent-ui-upgrade` (board `P2-01` … `P2-04`, review item `P4-01`)
- **Branch**: `agent/agent-ui-phase2-interaction` (code `c0259ac` → `fefee3a`, head `0802acf` → `4ca252e`)
- **Base**: `main` at `0f7e80e` (phase 1 merged as `050ce24`)
- **Iteration**: `2`
- **Verdict**: `APPROVED` (iteration 1 was `CHANGES_REQUESTED`; all three Majors are fixed and verified)

## Iteration 2 — fix round (`fefee3a`, board `4ca252e`)

I re-reviewed the fix commit only, in my own scratch worktree `CWC-review-phase2b`
(detached at `4ca252e`). I deleted every probe file after use; I changed no product
code, tests or board.

### What I checked and what I saw

- **Build** (`dotnet restore … --locked-mode`, `dotnet build … -c Release --no-restore`):
  0 errors, 1 warning (the pre-existing `xUnit2013`).
- **Module suite**: 221 of 221 pass (219 before; +2 new engine tests).
- **Focused run** (`AgentChatPane|ChatMarkdown|ChatIncrementalMarkdown|ChatSyntaxHighlight|ChatTranscriptEngine|ChatFileChange|AgentLiveContext|MissionControlWindow|SubagentPlacement`):
  86 module + 74 main-suite tests pass, 0 fail. That includes the seven new tests and the
  manager-level fork test.
- **Full serialized suite, my tree**: 28 failing (21 unit, 7 native), 2 499 unit tests
  executed (2 492 at `0802acf`). My baseline `0f7e80e` on the same machine: 39 failing.
  The failure set against iteration 1 has **no new entry**. The only test that failed here
  and not on my baseline is
  `HerdrSessionsTests.ReadinessExpiryPreservesReportingTerminalWithoutSending(status: "blocked")`;
  the three cases of that test pass alone on this tree (3 of 3), it failed on the baseline
  in the earlier session and on the phase 2 tree in the other order, and phase 2 does not
  touch the Herdr session code. Load-order flake, not a regression.

### The three Majors

1. **Abandoned edit (fixed).** `_pendingEditId` is nullable and one method,
   `CancelPendingEdit`, ends it. I read all seven call sites: `Attach` (covers watch),
   `Disconnect`, `Clear`, `RetryAsync`, a `Reset` delta, `Remove` of the edited entry, and an
   emptied composer (`OnComposerTextChanged`). The handler is added and removed
   symmetrically in the constructor and `Dispose`. My own probes, re-run on this head:
   - edit → detach → watch → unrelated prompt: **4 entries**, both turns intact (the same
     probe gave **0 entries** at `0802acf`);
   - edit → retry another answer: 4 entries, both prompts intact;
   - edit → clear → fresh prompt: the fresh prompt is sent;
   - real edit-and-resend: the edited turn and its answer are gone, the earlier turn stays
     (`keep this` + `kept answer` remain, `replace this` + `removed answer` do not), so the
     fix did not disable the feature it protects.
2. **Mission Control folder (fixed).** All three production creation sites pass a folder:
   `AgentTerminalOverlayWindow` line 215 and its `SetMode` rebuild at line 321 (both
   `_workingFolder`), and `MissionControlWindow` line 735
   (`folder ?? card.Layout.AgentWorkingFolder`). My probe built a real `MissionControlWindow`,
   showed a chat card with a temporary folder that holds `src/App.cs`, clicked Watch, and
   got `pane.WorkingFolder` = that folder and `ResolveFilePath("src/App.cs")` = the real
   full path. The no-folder branch now says "This card has no working folder…", and the
   pane test checks it does not say "outside the card folder".
3. **Bubble fits the action row (fixed).** I measured the rendered row, not only the
   model: a 500 px host with the prompt `hi` gives bubble **127.0** against a rendered row
   **107.0** (measured 106.6). With `Fork` hidden: 92.0 / 72.0. With actions busy (only
   `Copy`): 60.0 / 40.0. With a 400-character prompt in a 240 px host: 185.0 / 165.0. The
   bubble is at least as wide as the row in every state, and it refits when the row changes.

### The five Minors

- `ChatToolStepState.Cancelled`: the engine records it from `Cancel()` (my probe: state
  `Cancelled`, duration 12 s) and the row shows `⊘` with `Cancelled · 12 s`.
- `AppendFileDiff` replaces the last row for the same path, so a repeated chip click gives
  one row (engine test and the pane test both cover it). Non-consecutive clicks on the same
  chip still add a row; the board states the "last row" rule, so this is accurate.
- The board now lists all six deviations, and the P2-01 accept line says the truncation is
  inclusive. I read both.
- The manager-level fork test creates a card, checks the parent is unchanged (text, task,
  bounds, folder), checks the fork is a new id with the same folder, and checks the prefix
  reaches the first prompt. It passes in my focused run.
- The retry test's fake, the fork-prefix cap and the approval contract are unchanged, as
  the Programmer said.

### New observations (nice-to-have, none blocks a merge)

1. `MissionControlWindow` gives the pane the `folder` snapshot from `ShowAgent`, and the
   pane is created once (`if (_terminalPane == null)`). If the user types a different folder
   after the chat first expands, the chip root keeps the old folder. Fix: set
   `pane.WorkingFolder` on every `ShowAgent` when the pane already exists.
2. The bubble now widens and narrows with its action row, so it visibly resizes when a turn
   stops streaming (60 → 127 px in my probe) and when `Copy` reads `Copied`. Moving the
   action row outside the bubble, below it, would remove the jump; the row would then no
   longer need to size the bubble.
3. `RefreshNow` cancels the edit only after the `_itemIndex` lookup, so a `Remove` for an
   entry that was never in `_items` skips the cancel. I could not reach that state (an edit
   starts from a realized row), so this is defensive only: move the check above the
   `continue`.
4. Carried from iteration 1 and still open by decision: the retry test's fake cannot prove
   the single-row claim; the fork prefix has no cap (262 164 characters in my probe of the
   previous head); a send that fails after the truncation still loses the turn from the view.

### Verdict for iteration 2

`APPROVED`. The three Majors are fixed, each is covered by a test, and each of my own
probes from iteration 1 now gives the expected result. The remaining items are
nice-to-have. Nothing visual was viewed in this iteration either; the `P4-02` list at the
bottom of this report still stands, and finding 2 (the bubble) and finding 4 (live
actions) are the ones a human should look at first.

---

## Iteration 1 (original review, `0802acf`) — `CHANGES_REQUESTED`

### Summary

Phase 2 implements all four board items. The model and the engine work is solid: tool
steps are modelled explicitly, the file-change parser is UI-free and bounded, the
approval card is honestly display-only, and the transcript engine gained a `Remove`
delta that the pane applies. My own build and test runs agree with the Programmer's
claims within this machine's flakiness band, and I found no test regression on my own
trees.

The branch is **not** ready to merge because of three Majors: an abandoned edit
silently truncates the transcript on the next unrelated send, the Mission Control host
has no working folder so a file chip can never open a file (and reports a false
reason), and the new action row sits inside the user bubble, so it overflows a short
prompt's bubble. None of the three is covered by a test or was ever viewed.

Nothing visual was verified in this review. Every item below is code reading plus
headless probes; the P2-02/P2-01/P2-03/P2-04 visuals still need the `P4-02` pass.

### What I verified myself (iteration 1, `0802acf`)

All runs are in my own scratch worktree `CWC-review-phase2` (detached at `0802acf`) and
the baseline worktree `CWC-baseline-0f7e80e` (`0f7e80e`). `CanvasDesktop.exe --exit` ran
first; one test run at a time under the runner's mutex.

- **Build** (`dotnet restore CanvasDesktop.slnx --locked-mode`, then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore`): 0 errors, 1 warning, the
  pre-existing `xUnit2013` in `Tests/Workspace/WorkspaceLinkCandidateTests.cs`.
- **Module suite** (`dotnet test Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj -c Release`):
  219 of 219 pass. The same project on `0f7e80e` has 203 tests, so the "16 new tests"
  claim is exact.
- **Chat filter** (`-Filter "...AgentChatPane|...ChatMarkdown|...ChatIncrementalMarkdown|...ChatSyntaxHighlight|...ChatTranscriptEngine|...ChatFileChange|...AgentLiveContext"`):
  84 module + 49 main-suite tests pass, 0 fail. `AgentLiveContextUpdateTests` is green,
  so the `ConfirmationRequired` expectation still holds (`P2-03` accept line).
- **Full serialized suite, my phase 2 tree**: 30 failing (23 unit, 7 native).
- **Full serialized suite, my baseline tree `0f7e80e`**: 39 failing (26 unit, 13 native).
  The Programmer's figures (33 vs 27) do not reproduce exactly — this desktop is flaky
  under full-suite load — but the direction is the same and my branch run is *below* my
  own baseline, not above it.
- **Set difference, re-run alone on both trees**: only three tests failed on the phase 2
  tree and not on my baseline: `BackgroundAssetsTests.MultipleVisibleImagesAboveTheBudgetSettleInsteadOfReloadingForever`,
  `GuidianBrowserRecognitionTests.CancellingScanDoesNotInspectAnotherBrowser`,
  `HerdrSessionsTests.ReadinessExpiryPreservesReportingTerminalWithoutSending(status: "blocked")`.
  All five cases re-run alone: **5 of 5 pass on both trees**. They are load flakes, not
  phase 2 regressions. 11 tests failed only on the baseline (TeamPod badge ×5,
  AgentPlugTray ×2, AgentSkillsPlug, AgentCardRefactoring, OverviewTool right-click ×2).
  **No chat, Markdown, incremental-parse, syntax-highlight, engine or pane test fails on
  either tree.** The "no regression" claim holds on my numbers.
- **My own probes** (throwaway test file in my worktree, deleted afterwards, never
  committed):
  - After `Edit` on an old prompt, then Detach → Attach → an unrelated new prompt, the
    engine ends with **0 entries**: both turns were truncated.
  - A chip click with no working folder reports
    `Diff shown. src/App.cs is outside the card folder, so it was not opened.` — a false
    reason, and the file never opens.
  - A one-line tool step hides the Output button (`Collapsed`); a two-line step shows it
    (`Visible`).
  - A cancelled tool step is recorded `Done` with its elapsed time (12 s in the probe).
  - `ForkTranscript` returned a 262 164-character prefix for a transcript that hit the
    256 KB entry cap.
  - A user row with the text `hi` in a 500 px host: bubble width **60.0**,
    action row width **106.6** (Copy 39.0, Fork 32.4, Retry/Edit collapsed at 0).

### Deviations — judged, not accepted on trust

1. **One commit for four items** (`c0259ac`): accepted. The items share `ChatEntry`
   members, `AgentChatEntryView` chrome and pane state, so a per-item split would not
   compile on its own. The commit body and the §9 rows map every item to its behaviour.
2. **`TruncateFrom(Guid)` is inclusive**: accepted. The edited prompt is re-sent as a new
   entry, so leaving the old prompt in place would duplicate it. The engine test covers
   removal and the following feed. The board's P2-01 accept line says "truncates only
   later entries"; the board must state the inclusive behaviour in the accept line, not
   only in the progress log.
3. **Fork seeds a prompt, not rows**: accepted. A new card owns a new Herdr session, so
   seeded rows would not match its live output. The source card, transcript and git state
   stay untouched (`OverviewManager.Missions.cs:443-467`). Two limits: the forked card is
   created with the parent's `AgentWorkingFolder`, so it works in the same folder (no
   worktree — matches the brief), and a fork of a long transcript sends a very large first
   prompt (see minor 2).
4. **Approval card cannot show a command today**: accepted, and the honest state is what
   the user sees. No Approve/Deny control exists, no decision is recorded, no approval
   member was added to `IAgentSessionManager` or `AgentCardRuntimeCoordinator`, and the
   optional `pendingCommand` is display data only (`ChatTranscriptEngine.cs:139`). I
   confirmed no caller in the delivery path passes one, so the "show the command" branch
   is exercised by tests only.
5. **`AiServices.OpenFile` is new**: accepted. I searched for an existing local-file open
   path and found none (`UseShellExecute` existed only for `OpenBrowser`). The new helper
   is called only after `ResolveFilePath` proves the path is inside the card folder and
   exists; it starts the shell, not a command line.
6. **A one-line tool step shows no Output button**: accepted as behaviour (nothing to fold
   out), but it is **not written on the board**. §9 lists four deviations; the brief has
   six. See minor 3.

### Findings

| Severity | File | Line | Issue | Fix |
| :--- | :--- | :--- | :--- | :--- |
| Major | `Source/Overlays/Overview/AgentChatPane.cs` | 51, 311, 319, 357, 395 | `_pendingEditId` is set by `BeginEdit` and cleared only inside the send that uses it. `Disconnect()`, `Clear()` and `Attach()` leave it set, and nothing notices when the user replaces the composer text. Result: `Edit` on an old prompt, then Detach/Watch (same pane), then a brand-new prompt → `TruncateFrom` deletes that turn and every later one with no warning. My probe ended with 0 entries. `Retry` hits the same state, because it goes through `SendTextAsync` too. | Clear the cue in `Clear()`, `Disconnect()` and `Attach()`, and when the composer text no longer equals the edited entry's text. Better: show a persistent "Replacing this turn — cancel" strip while the cue is set. Add a test: edit → detach/attach → unrelated send keeps the transcript. |
| Major | `Source/Overlays/Overview/MissionControlWindow.cs` | 729 | The Mission Control host creates the chat pane through `AgentConsolePaneFactory.Create(_herdr, card.Id, profile, mode)` with no `workingFolder` and no fork handler, so `AgentChatPane.WorkingFolder` is null there. Every file chip in that host clicks through to "Diff shown. … is outside the card folder, so it was not opened." The board says both hosts must keep working, and `P2-04`'s click-to-open is the item's main action. | Pass `card.Layout.AgentWorkingFolder` (or route both hosts through one create call that sets folder and fork). Add a pane test for the null-folder message and a visual step in `P4-02`. |
| Major | `Source/Overlays/Overview/AgentChatEntryView.cs` | 406, 410, 421, 328 | `_actionRow` is added to `body`, and for a user row `body` is the bubble's child, while `SizeBubble()` sets the bubble width from the prompt text only. A short prompt therefore gets a bubble narrower than its own buttons: 60.0 px bubble against a 106.6 px action row at a 500 px row width (measured). The buttons overflow the tinted bubble. Phase 1 shipped one button; phase 2 adds three. | Move `_actionRow` out of the bubble (a root child under it) so it shows on hover/focus below the bubble, and keep `SizeBubble()` text-only. Add a view test that asserts each visible action button's bounds stay inside the row and outside the bubble's right edge. |
| Minor | `Modules/Ai/Chat/ChatTranscriptEngine.cs` | 308, 473 | `Cancel()` closes the open step with `CloseToolStepLocked()`, which records `Done`. A cancelled or interrupted tool step therefore reads as successfully finished, with its elapsed time. | Pass a cancelled flag (or a `Cancelled` state) so a stopped step does not claim success. |
| Minor | `Modules/Ai/Chat/ChatTranscriptEngine.cs` | 227 | `ForkTranscript` returns the whole prefix; my probe got 262 164 characters from one capped answer. The Herdr transport accepts it, but the new card starts with a huge, expensive first prompt and no summary. | Cap the prefix (for example the last N turns or N characters) and say so in the card's first line, or tell the user the prefix was trimmed. |
| Minor | `.agents/specs/ARCHITECTURE_PLAN_agent_ui_upgrade.md` | §5 P2-01 accept, §9 "Phase 2 deviations" | The board records four deviations; the brief has six. The inclusive `TruncateFrom` is only in the progress log, and the one-line step's missing Output button is nowhere. The P2-01 accept line still says "edit truncates only later entries". | Add the two missing deviations and restate the P2-01 accept line to the inclusive behaviour. |
| Minor | `Tests/Ai/AgentChatPaneTests.cs` | 841-880 | `Pane_RetrySendsThePrecedingPromptOnceAndMarksTheAnswerSuperseded` uses a fake whose `SendAsync` does not call `NoteSentPrompt`, so `Assert.Single(... ChatRole.User)` cannot prove what the real source does (a real retry adds a second user row). | Let the fake record the prompt, then assert the exact row order: prompt, superseded answer, prompt again. |
| Minor | `Source/Overlays/Overview/OverviewManager.Missions.cs` | 443-467 | `ForkAgentChat` (card creation, folder inheritance, first submit) has no automated test; only the pane's prefix handoff is tested. A wiring break here would pass the suite. | Add an `OverviewManager`-level test for the new card id, the inherited folder and the untouched source card, or list it as a named `P4-02` step. |
| Minor | `Source/Overlays/Overview/AgentChatPane.cs` | 600-625 | Every chip click both opens the file and appends another diff block; repeated clicks grow the transcript with duplicates for the same path. | Replace the previous diff row for the same path, or append only when the row is not already the last one. |
| Nit | `Source/Ai/AiServices.cs` | 24 | `Process.Start` result is not disposed (same as the existing `OpenBrowser`), so `CA2000` would flag it if enabled. | Leave it, or wrap in `using` for consistency with any later analyzer pass. |

**No true blockers.** Nothing crashes, leaks a handle or timer, writes outside the card
folder, fakes an approval, or breaks a persisted contract. The three Majors are merge
blockers by the skill's rule (any Major blocks); each has a small, local fix.

### Not found (checked and clean)

- One pane timer: `UpdateTimer` covers streaming text and running steps; no timer per
  step; the step's live duration is refreshed from the coalesce tick
  (`AgentChatPane.cs:516-524, 681-692`; `AgentChatEntryView.RefreshElapsed`).
- Dispatcher safety: all pane and view work runs on the dispatcher; `OnSourceChanged`
  still marshals; `OnSourceStatusChanged` marshals off-thread; `_liveViews` is only
  touched from UI events and `Dispose`.
- View wiring: `Loaded`/`Unloaded` handlers are added and removed symmetrically, and
  `Dispose` unhooks every live view.
- Recycling: `Reset()` clears expansion, approval, step host and snapshot on an entry id
  change, so a recycled row cannot show another step's output or another entry's
  approval card.
- Path safety: `ResolveFilePath` rejects rooted paths, any `..` segment, and any result
  outside the normalized folder, then requires `File.Exists`. Covered by a test.
- Parse bounds: `ChatFileChanges` caps files, per-file diff characters and path length,
  never throws, and counts merged per path.
- Scope: the diff touches only the files the board names plus `OverviewManager.cs` (one
  fork callback) and `AiServices.cs` (the open helper). No new package, no lock-file
  change, no committed artifacts.

### Test verification assessment

- Build: PASS (0 errors, 1 pre-existing warning).
- Module suite: PASS (219/219; 16 new).
- Chat-focused main suite: PASS (49/49).
- Full serialized suite: FAILS on this desktop, at a level **below** the measured
  baseline (`0f7e80e`: 39; phase 2: 30); every branch-only failure passes alone.
- Coverage of the four items: ADEQUATE for the engine and the view, **INSUFFICIENT** for
  the edit-cue lifecycle, the Mission Control host and the bubble/action-row geometry.

### Still needs the `P4-02` visual pass (nothing here was viewed)

1. Tool step: state glyph, label, live duration, `Output`/`Hide` fold-out, failed step
   colour, and that a one-line step shows no button.
2. Action row: Copy / Retry / Edit / Fork appear on hover or focus, disappear while a
   turn streams, and do not overflow the bubble (finding 3).
3. Retry, edit-and-resend, copy answer and fork against a live agent session, including
   the "Superseded by a retry" line and a new card created by fork.
4. Approval card with a real `ConfirmationRequired` result: the honest notice, and no
   control that looks like Approve/Deny.
5. Changed-file strip: counts, chip labels, click-to-open in the overlay host **and** in
   Mission Control (finding 2), and the diff block's rendering and highlighting.
6. Detach → Watch → unrelated prompt after an `Edit` (finding 1).

### Recommendation and next step (iteration 1)

- `CHANGES_REQUESTED`. The Programmer fixes the three Majors; the Minors are worth
  taking in the same iteration because they sit in the same files and tests.
- When the Majors are fixed, add the three tests named above and the two missing board
  deviations, then request a re-review of only those changes.

---

### Review process notes

- Branch under review: `agent/agent-ui-phase2-interaction` at `0802acf`; code commit
  `c0259ac`; base `0f7e80e`. Not pushed, no PR.
- My trees: `CWC-review-phase2` (detached at `0802acf`) for builds, tests and probes;
  `CWC-baseline-0f7e80e` for the baseline. Probe files were deleted after use and never
  committed.
- This report is on branch `agent/agent-ui-phase2-review` (worktree `CWC-review-phase2`),
  committed there and not merged anywhere.
- Iteration 2 used the worktree `CWC-review-phase2b` (detached at `4ca252e`) for the
  probes and the full suite; the baseline is still `CWC-baseline-0f7e80e`.
- I did not change product code, tests or the board.
