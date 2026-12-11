# Review log — Fluent chat UI (fix rounds)

Branch `agent/agent-chat-ui`. Full review of the feature: `REVIEW_REPORT_agent_chat_ui.md` (iteration 1,
`CHANGES_REQUESTED`). This file records the targeted re-reviews and their resolution.

## Iteration 2 — `codex gpt-6.1-terra` (reviewer lane), diff `acccb6c..644ad49`

`CHANGES_REQUESTED`:

- M1 (re-entrant `Attach`) — fixed; gate plus attachment-local cleanup, new regression test.
- m1 (stream completion), m2 (streaming reopens) — fixed.
- m3 (caps) — partially fixed: raw entries bypassed the per-entry cap.
- New major: a prompt sent after truncation was lost (buffering stayed stopped).
- New major: an error-ended stream did not flush the partial line and the decoder tail.

## Iteration 3 — `codex gpt-6.1-terra` (programmer lane), diff `644ad49..8158463`

Fixes: resume after truncation by resetting the transcript with a visible notice, flush before reporting a
terminal error, per-entry cap on raw entries. Build clean, filtered suite green.

Re-review (`codex gpt-6.1-terra`, diff `644ad49..8158463`): `CHANGES_REQUESTED` — one boundary case: at 999
entries, recording the prompt (or flushing a pending line) hits the cap and the prompt was dropped.

## Iteration 4 — orchestrator fix, diff `8158463..28a3663`

`ChatTranscriptEngine.NoteSentPrompt` now reserves room for the prompt after the pending-line flush and
re-records the prompt after a reset (`ResumeAfterTruncationLocked`). Two boundary tests added. The
`PromptAtTheEntryCapIsRecordedAfterTheTranscriptResets` test was verified to fail with the guard removed
(1 failed, 0 passed) and pass with it (20/20 engine tests).

Re-review (`codex gpt-6.1-terra`, diff `8158463..HEAD`): `CHANGES_REQUESTED` for one test-strength reason — the
entry-cap test sent 1000 prompts before the checked one, so the reset had already happened. Fixed: the loop
sends 999 prompts and the test asserts no truncation before the boundary prompt, so it now exercises the
corrected path only.

Verification at `28a3663` + test fix:

- `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors, 1 pre-existing xUnit analyzer warning.
- Filtered serialized run (engine, pane, overlay, persistence) — 58/58 pass.
- Full serialized run — unit 20 failed / 2442 passed, native 7 failed / 328 passed. Every failure also fails on
  unmodified `main` (`1258bc6`: 40 failures, 32 unit + 8 native). One extra failure,
  `TeamTelemetryTests.ProviderRecoversAfterPartialWriteAndAtomicReplacementWithoutLosingTeams`, appeared in one
  run only and passed on three immediate re-runs (flaky file-replacement test).
- Not verified: the app was not launched; nobody looked at the chat pane on screen or against a live agent
  session. Memory and CPU cost of the chat pane versus the WebView2 terminal is unmeasured.
