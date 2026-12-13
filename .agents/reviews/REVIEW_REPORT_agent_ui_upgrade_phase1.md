# Code Review Report

- **Task ID**: `agent-ui-upgrade` (phase 1, items P1-01 … P1-05)
- **Branch**: `agent/agent-ui-phase1-foundation` (base `8f55ba0`, head `4b6bb94`)
- **Iteration**: 2 (re-review of the six required changes only)
- **Verdict**: `APPROVED` (iteration 1 on `32cb54d`: `CHANGES_REQUESTED`)

## Summary

The phase builds and the phase's own chat tests are green (83 tests). The row layout,
the Markdown model, the tokenizer and the theme token are well built and in the right
layers. Three acceptance criteria are only partly met and one of them hides a real
correctness bug:

1. **P1-03 is not equal to a full parse.** A reviewer fuzz probe over shrink and edit
   mutations found 21 divergences between `ChatIncrementalMarkdown.Parse` and
   `ChatMarkdown.Parse`. The reuse rule treats a paragraph that was flushed by a
   *following* block start as "closed", but that following line can be re-classified
   when the text shrinks. Phase 2 (`TruncateFrom`, edit-and-resend, tool-output rewrite)
   builds directly on this.
2. **P1-02 user rows are always 78 % wide.** Measured: a one-word prompt ("hi") gives a
   bubble of 390 px in a 500 px viewport. The plan asked for `MaxWidth` ~78 %, not a
   fixed column. Short prompts therefore still read as wide blocks, which is the gap the
   item exists to close.
3. **P1-01 selection is per block.** Keyboard-only selection is not reachable
   (`IsTabStop = false`) and a selection cannot cross a block boundary, so a
   multi-paragraph answer cannot be selected in one gesture.
4. **P1-02 virtualization is not verified.** The test only asserts attached properties.
   Each block is a `RichTextBox`, which brings its own internal `ScrollViewer` — exactly
   the risk the plan told the programmer to measure before ticking P1-02.

The gate claim is substantively true and was verified independently (see below).

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Blocker | `Modules/Ai/Chat/ChatIncrementalMarkdown.cs` | 57–71 | Reuse treats a block as reusable when `Closed` is true and `Ends[i] <= cut`. A paragraph is marked closed when the *next* line started a new block (table, list, heading, rule, quote, fence). If that next line loses its role after a shrink/edit, the paragraph must absorb it again, but it is reused. Repro: `"ax#`h]* h# hx# h\n| a |\n| -"` → `"ax#`h]* h# hx# h\n| a"`. Full parse = 1 paragraph; incremental = 2 paragraphs. A reviewer fuzz over 6 seeds × 120 mutations produced 21 such divergences. | Reuse a block only when its terminator is local (blank line or closing fence) and the following line in the new text keeps that role; otherwise re-parse from one block earlier (`firstInvalid - 1`). Add a property test that mutates with truncation and replacement, not only with `transcript[..length]`. |
| Major | `Source/Overlays/Overview/AgentChatEntryView.cs` | 240–258 | The user row is a 78 % star column, so the bubble is always 78 % wide regardless of content. Measured with a probe: `"hi"` in a 500 px viewport → `Bubble.ActualWidth = 390`. The plan asked for right alignment with `MaxWidth` ~78 %. | Make the bubble size to content up to a 78 % cap (do not put a stretching `RichTextBox` in an auto-sized stack, or measure and cap the host width), then assert the short-prompt width in the test instead of only asserting `<= ratio`. |
| Major | `Source/Overlays/Overview/AgentChatEntryView.cs` | 340–420, 503 | One read-only `RichTextBox` per block. Selection cannot cross blocks, and `IsTabStop = false` makes the text unreachable without a mouse click, so P1-01's "selectable with the mouse **and keyboard**" is only partly met. | Either host the whole message in one selectable document (per-code-block Copy can stay a separate strip) or keep per-block hosts, set `IsTabStop = true` and restate the acceptance line on the board as per-block selection. Do not leave the criterion asserted and unmet. |
| Major | `Tests/Ai/AgentChatPaneTests.cs` | `Transcript_StaysVirtualizedWithFiveHundredEntries` | Asserts only `IsVirtualizing`, `VirtualizationMode` and the scrollbar property. It never realizes containers, measures or scrolls, and every item now contains one `RichTextBox` (own `ScrollViewer`) per block. The plan's risk 4 and the P1-02 accept line ("no per-item ScrollViewer growth") are not evidenced. | Add a measured check (realized container count, or time to scroll to the end of 500 entries with 3 blocks each) and record the number in the board. If the per-block host is kept, say so on the board as a deviation. |
| Minor | `Source/Overlays/Overview/AgentChatEntryView.cs` | 158 | New compiler warning `CS8604`: `CodeCopyButton` can return null and `WriteText` dereferences `feedback` in `ShowCopied`. The board records "0 warnings/errors". The build has this warning plus the pre-existing `xUnit2013`. | Take `Button` as non-null (look the button up in the visual) or guard `ShowCopied`. Correct the board's gate line. |
| Minor | `Source/Overlays/Overview/AgentChatEntryView.cs` | 193 | `Render` rewrites `_copyButton.Content = "Copy"` on every entry change, so a streaming delta clears the "Copied" label inside its 1.2 s window. | Reset the label only from the timer, and only when it shows "Copied". |
| Minor | `Modules/Ai/Chat/ChatMarkdown.cs` | 105–115 | `TableText` contains dead code (`int before = output.Length; _ = before;`). Table copy output also has no header separator, which is acceptable but undocumented. | Remove the dead lines. |
| Minor | `Modules/Ai/Chat/ChatMarkdown.cs` | `ParseInline` | A link label is not parsed for emphasis: `[**bold**](https://x)` renders literal `**bold**`. `[a](https://exa mple.com)` is accepted as a link because `Uri.TryCreate` tolerates the space, and the click then silently fails. | Parse the label with `ParseInline` (or document that labels are plain). Reject links whose href contains whitespace. |
| Minor | `Source/Overlays/Overview/AgentChatEntryView.cs` | `CreateSelectableHost` | The `font` parameter is always `null`; the `if (font is not null)` branch is dead. | Remove the parameter or use it. |
| Nit | `Tests/Ai/AgentChatPaneTests.cs` | `EntryView_StreamingAppendKeepsClosedBlockVisuals` | `Assert.True(RebuiltBlockVisuals <= 2)` is satisfied by the actual value 2; it does not distinguish "reused closed block" from "rebuilt everything". | Assert `Assert.Equal(2, …)` and `Assert.Same` on the leading visual, or assert `Assert.Equal(1, …)` for a case that truly rebuilds one block. |

## Acceptance criteria, item by item

| Item | Met? | Notes |
| :--- | :--- | :--- |
| P1-01 selectable text and copy | **Partly** | Read-only `RichTextBox`, no edit, no spell-check, `Ctrl+C` inside a host, per-message `Copy` (plain text) and per-code-block `Copy` (raw code) all work and are tested. Clipboard failure is safe: `WriteText` catches everything and `WriteClipboard` catches `ExternalException`/`ThreadStateException`; the test injects a throwing writer. Missing: selection across blocks, keyboard-only reachability. The real clipboard was never exercised (declared on the board). |
| P1-02 chat row layout | **Partly** | Three shapes exist, assistant path has no `Border`, tool/system row is one line, horizontal scrollbar disabled. Bubble width is fixed at 78 % (measured 390/500 for "hi"). Virtualization is asserted, not measured. |
| P1-03 incremental rebuild | **No** | Reuse works for appends and for a changed earlier block, and a recycled container cannot show a stale snapshot (id change resets the snapshot — verified by probe, including role change and shrink). But output does not equal a full parse on shrink/edit (Blocker above). CPU per tick is linear in the total text (three O(n) scans: `Normalize`, `CommonPrefixLength`, and the two `Replace` scans inside `ParseSpans`), so total work per message is O(n²); only the *parse* is incremental. That is acceptable for now but should be stated on the board. |
| P1-04 Markdown blocks | **Yes, with declared deviations** | Every construct parses and renders; unsafe schemes (`javascript:`, `file:`, protocol-relative) stay plain text; links open only through `AiServices.OpenBrowser` (`UseShellExecute`, `Handled = true`), never in the app window; unterminated fences swallow the rest and are covered; ragged table rows are padded/truncated (verified); malformed input never throws; existing `ChatTranscriptEngineTests` parse case still passes; no new package. Deviations on the board (plain table cells, no inline markup in labels) are real ones. The blank-line rule changes block counts for multi-paragraph text — no existing test breaks, and a paragraph's internal `\n` is still rendered as a line break (measured: a two-line paragraph is >1.6× the height of a one-line paragraph). |
| P1-05 syntax highlighting | **Yes** | Tokens cover the text with no gaps or overlaps in 6 languages, 2 000-line block tokenizes in well under the timeout, unknown language is one plain token, copy still yields raw text, single pass without regex, palette is static and frozen, palette lives in `Source` (correct layer). |

## Layering, state and theme

- `Modules/Ai` still references only `Modules/CanvasView`; no new `Source/` reference, no
  new `InternalsVisibleTo`, no new package, `packages.lock.json` untouched.
- `ChatIncrementalMarkdown` and `ChatSyntaxHighlight` are UI-free and use `System`/
  `System.Collections.Generic` only.
- No new global mutable state: new statics are `readonly` (`MonoFont`, frozen palette
  brushes, keyword sets, limits).
- `MissionControlTheme.WarningText` (`#FDE68A`) is defined once in the theme class next
  to the other accents and used only by the tool/system row glyph and text. On
  `WindowBackground` (`#0F172A`) the contrast is about 14:1, which reads well. This
  overlay has a single dark palette and the pane merges `ApplicationTheme.Dark`, so there
  is no light path to check; the review does not claim one.

## Test Verification Assessment

Commands were run only in review worktrees, never in the primary checkout, and only one
run at a time under the runner's mutex. `CanvasDesktop.exe --exit` was run first
(no instance was active).

- Build of `32cb54d` (`dotnet build CanvasDesktop.slnx -c Release --no-restore`): PASS,
  0 errors, 2 warnings (1 new `CS8604` in the new file, 1 pre-existing `xUnit2013`).
- Phase chat tests (`Tools\Run-Tests.ps1`, filter `AgentChatPane|ChatMarkdown|
  ChatIncrementalMarkdown|ChatSyntaxHighlight|ChatTranscriptEngine`): PASS — 58 module
  + 25 main-suite tests, 0 failures. The programmer's chat-run claim holds.
- Reviewer probes (throwaway, not committed): 
  - incremental vs full parse fuzz: **FAIL**, 21 divergences (Blocker);
  - idle/shrink/role-change on a recycled view: PASS (no stale blocks, no orphan visuals);
  - short user prompt width: **FAIL**, 390 px of 500;
  - paragraph newline rendering, ragged tables, code copy, empty copy, heading/list/
    table render: PASS (`"\n\n"` copies whitespace — trivial).
- Gate claim, verified independently: a scratch worktree of `8f55ba0` (unmodified main)
  was built and run with the same failing classes (216 tests): **25 failed**, of which
  **25 of the 27** phase-1 failures reproduce (list compared with
  `TestResults/run-20261212-133806-10412`). The two extras are desktop/DPI UI tests:
  `PlaceholderIconRenderingTests.CloseUpFolderUsesADpiSizedIconAboveItsTitleAndOverviewCachesOnlyText`
  fails on main in isolation too, and
  `UnifiedDockTests.DockFollowsTaskbarSettingImmediatelyAndAcrossCanvasModeChanges`
  fails on both trees in the full-class run and passes on main in isolation (flaky,
  taskbar-dependent). **The gate failure is not caused by this branch**, and the board's
  figure "21 of 174" is not reproducible exactly (this run: 25 of 216), so the board
  number should be corrected. No chat, Markdown or syntax-highlight test fails on either
  tree.
- Native tagging: no new test creates an HWND, so no `[Trait("Category", "Native…")]`
  is required. The new pane tests sit in the existing `[Collection("ShellViews")]` class
  and run in the unit phase, which is correct.
- Coverage adequacy: **NOT SUFFICIENT** for P1-03 (append-only property test), P1-02
  (bubble width, virtualization) and P1-01 (cross-block and keyboard selection).

## Manual work carried forward to P4-02

These need a human look; none was viewed in this review:

1. Select across two paragraphs of one answer, and select a long answer with drag.
2. `Ctrl+C` after mouse selection; `Copy` per message; `Copy` per code block; copy with
   the clipboard locked by another app.
3. A short user prompt (should be a narrow bubble) and a long one.
4. Stream a long answer and watch for stutter at 120 ms deltas.
5. Scroll 500 entries and check the scroll feels linear.
6. Click inside assistant text and confirm the `ListBoxItem` selection highlight does not
   appear behind the row (no `ItemContainerStyle` is set).
7. Heading, list, table, quote and rule spacing against the previous single-card look.

## Recommendation & Next Step

Programmer must clear the Blocker and the three Majors in iteration 2, then request a
re-review of `agent/agent-ui-phase1-foundation`. P2-01 must not start on
`TruncateFrom` until the incremental parser is proven equal to a full parse across
shrinks, because it is the first feature that rewrites entry text.

### Required changes

1. Fix incremental reuse so the result equals `ChatMarkdown.Parse` after a shrink or an
   edit, and add a property test that truncates and replaces text (the current one only
   walks `transcript[..length]`).
2. Make the user bubble size to its content up to a 78 % cap, and assert a short prompt's
   width in a test.
3. Resolve selection: one selectable document per message, or `IsTabStop = true` plus a
   corrected P1-01 acceptance line that says selection is per block.
4. Measure the 500-entry transcript (realized containers and scroll cost) and record the
   number, or list the per-block `RichTextBox` as a board deviation.
5. Remove the `CS8604` warning and the null-feedback path; correct the board's
   "0 warnings" and "21 of 174" lines.
6. Minor items: "Copied" label reset only from the timer, dead code in `TableText`, dead
   `font` parameter, link label emphasis/whitespace, and the weak `<= 2` assertion.

## Iteration 2 re-review (head `4b6bb94`)

Scope: only the six required changes. No other part of the phase was re-reviewed.

1. **Incremental reuse (Blocker resolved).** The same reviewer fuzz probe that produced
   21 divergences at `32cb54d` produces 0 at `4b6bb94` in a fresh worktree. Added probes
   also pass: truncation of 3 transcripts at every length, and 20 targeted edit pairs —
   the iteration-1 blocker case, a table whose blank line is deleted, a table followed by
   a blank line, a table ended by a plain line that becomes a row, adjacent fences,
   four-backtick fences, a quote that ends at a fence, a quote whose fence becomes text,
   and heading/list/rule lines that lose their role. The gate is now
   `Closed && Ends[i] < cut` plus a terminator check for paragraphs and quotes; the strict
   comparison keeps the terminator line inside the unchanged prefix.
2. **Bubble (resolved).** Measured widths on a 500 px row: `hi` = 60, `a short prompt` =
   100, a 300-char unbroken word = 387 (cap 390), an inline-code prompt = 180,
   whitespace-only = 60, a long prompt = 379. It measures with `FormattedText`. Not
   blocking: the width does not re-measure on a font-size change (`before=100 after=100`
   with `FontSize = 24`), because it only runs on entry change and size change. P3-06
   changes the chat font size at runtime, so that item must re-measure the bubble. Theme
   and DPI do not change the width in DIPs.
3. **Selection (resolved as decided).** Every block host is a tab stop and a pane test
   asserts it; the board's P1-01 accept line now states per-block selection with the
   per-message Copy for a larger range.
4. **Measurement (trustworthy, with stated limits).** Reproduced in my own worktree:
   `entries=500 engine=500 realized=4 textHosts=6 buildMs=203 scrollMs=0 managedKb=1204`
   against the board's 261 ms / 1 377 KB. It is a real layout pass with a finite viewport,
   so 4 realized containers of 500 is genuine virtualization evidence. The limits the
   board records are correct: one synthetic host, no window or render pass, one coalesced
   refresh, JIT included, and `scrollMs=0` is not meaningful. The test guards
   `realized < 100` and `build < 60 s`.
5. **Board (accurate now).** The gate line records the reviewer's 25-of-216 baseline and
   states that the earlier 21-of-174 figure and the iteration-1 "0 warnings" claim were
   wrong; the per-block `RichTextBox` is recorded as a deviation. One nit: the build still
   prints one pre-existing `xUnit2013` warning, so "0 warnings" is still not literal. No
   new warning remains.
6. **Minors (fixed).** `CS8604` gone (non-null button with an unreachable fallback), the
   Copied label is owned by its timer, dead `TableText` code and the dead `font` parameter
   removed, link labels parse emphasis and whitespace hrefs stay plain, and the rebuilt
   block assertion is exact.

Verification at `4b6bb94` in review worktrees only: build clean apart from the
pre-existing `xUnit2013`; the filtered chat run green (29 main-suite tests plus the module
chat tests); 21 parser probes and 6 UI probes green.

**Verdict: `APPROVED`.** The six required changes are resolved and no blocker remains.
Unverified and unchanged: all visual behaviour — selection, copy, row shapes, highlighting
and the bubble — still needs the P4-02 manual pass.
