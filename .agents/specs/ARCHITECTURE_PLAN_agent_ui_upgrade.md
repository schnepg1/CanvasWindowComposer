# Architecture Plan — Agent Card Chat UX Upgrade

Status: ready for execution
Task ID: `agent-ui-upgrade`
Triage: `[TRIAGE: MULTI-AGENT]` (WPF UI, multi-file, UX verification friction)
Target branch: `main` (fork `schnepg1/CanvasWindowComposer`)
Base commit at plan time: `8f55ba0`
Scope: `Modules/Ai/Chat`, `Source/Overlays/Overview`, `Source/Ai/Chat`, `Tests`
Owner intent: the agent card chat must feel like a modern agent harness (ChatGPT desktop class), not a terminal wrapper.

---

## 0. How to use this board

1. Work one phase per work chat. Each phase gets its own worktree and branch (see §6).
2. Each item has an ID (`P<phase>-<n>`). Tick it with `[x]` and add the worktree branch + commit SHA in the progress log (§9) only when its acceptance criteria and verification pass.
3. Never tick an item because code "looks done". Tick it when the named build/test entry point passed.
4. Items that change a public record or interface must keep every existing call site compiling. Add optional members with default values; do not reorder existing parameters.
5. New UI behavior that cannot be unit-tested must be listed in `P4-02` with the exact manual step the reviewer will repeat.
6. If an item cannot be built as written, the Programmer writes the deviation in §9 and the Architect updates this file in the review pass (`P4-01`). Do not silently change scope.

### Gap → item map (owner requirements 1–14)

| # | Gap | Item(s) |
| :-- | :--- | :--- |
| 1 | No text selection, no copy | `P1-01` |
| 2 | Everything is a bordered full-width card | `P1-02` |
| 3 | Whole message re-parsed every 120 ms | `P1-03` |
| 4 | No message actions | `P2-01` |
| 5 | Tool work unreadable | `P2-02` |
| 6 | `ConfirmationRequired` only prints a label | `P2-03` |
| 7 | No file-change summary | `P2-04` |
| 8 | Bare composer | `P3-01` |
| 9 | Stop always enabled, no work indicator | `P3-02` |
| 10 | Weak keyboard and focus | `P3-03` |
| 11 | Thin empty state and header | `P3-04` |
| 12 | Minimal Markdown | `P1-04`, `P1-05` |
| 13 | Static 3-line collapsed card | `P3-05` |
| 14 | Chat text size tied to terminal font | `P3-06` |

---

## 1. Problem statement

`AgentChatPane` already replaced the WebView2 terminal for chat-mode cards. The
transcript is still a list of notification boxes: every entry is one bordered
`ChatEntryView` (`Source/Overlays/Overview/AgentChatPane.cs:504`), the text is not
selectable, a streaming delta re-parses the whole entry (`ChatEntryView.Rebuild`
calls `ChatMarkdown.Parse(entry.Text)` on each `EntryProperty` change), and there
are no message actions, no tool step detail and no approval or file-change
surface. The owner wants the presentation and the interaction model of a modern
agent harness: selectable output, chat-style rows, collapsible work steps,
approval and file-change cards, a real composer, and a chrome/header that shows
agent state.

## 2. Current state (verified in this pass)

- `AgentChatPane` (`Source/Overlays/Overview/AgentChatPane.cs`) is a `Grid` +
  `IAgentConsolePane`: one `ListBox` transcript, one `Wpf.Ui` `TextBox` composer
  (`MaxHeight = 140`, line 92), Send/Stop/Jump buttons (`Focusable = false`),
  and a status line. `CoalesceInterval` is 120 ms (line 30).
- `ChatEntryView : Border` (line 504) is both row and renderer. It draws one
  role palette, a role label, then `ChatMarkdown.Parse` blocks; code blocks are a
  wrapping mono `TextBlock` in a bordered `Border`. `TextBlock` is not
  selectable, so gap 1 lives here.
- Chat font size comes from `AgentCardScale.TerminalFontSize`
  (`AgentCardScale.cs:80`, `AgentChatPane.cs:52`, setter at 203–213).
- Transcript state is UI-free: `Modules/Ai/Chat/ChatTranscriptEngine.cs`
  (thread-safe, `BeginHistory`, `NoteSentPrompt`, `Feed`, `DrainDeltas`, `Tick`),
  models in `ChatTranscriptModels.cs` (`ChatEntry(Id, Role, Delivery, Text,
  Streaming, Truncated)` — **no timestamps**), markup in `ChatMarkdown.cs`
  (only `Paragraph`/`Code`, inline code only).
- Transport contract: `Source/Ai/Chat/IChatTranscriptSource.cs` (`Attach`,
  `SendAsync`, `CancelAsync`, `Clear`, `Disconnect`, `Changed`,
  `StatusChanged`). `HerdrChatTranscriptSource` maps
  `AgentDeliveryStatus` → `ChatDelivery`.
- `AgentDeliveryStatus.ConfirmationRequired` (`Source/Ai/IAgentSessionManager.cs:15`)
  means "delivery could not be confirmed"
  (`Source/Ai/AgentCardRuntimeCoordinator.cs:190`), not a command approval. The
  pane only prints `"Confirmation required"` (`AgentChatPane.cs:473`). Gap 6
  therefore needs a **new** approval contract, not a label change.
- Hosts: `AgentConsolePaneFactory.Create`, `AgentTerminalOverlayWindow`
  (header buttons `Clear`, `Detach`, `—` at lines 163–173), and
  `MissionControlWindow.cs:729`. Both hosts must keep working.
- Collapsed card chrome: `Source/Overlays/Overview/AgentCardChromeRenderer.cs`
  (`DrawConsoleToggle` at 217 reads `AgentConsoleMode`), layout rects in
  `AgentCardLayout.cs`.
- Tests that must stay green: `Tests/Ai/AgentChatPaneTests.cs`,
  `Tests/Ai/Module/ChatTranscriptEngineTests.cs`, `Tests/Ai/AgentCardScaleTests.cs`,
  `Tests/TestDoubles/AgentCardScaleTestDefaults.cs`.

## 3. File change manifest

Modify:
- `Modules/Ai/Chat/ChatMarkdown.cs` (blocks, inline styles, links, tables, highlight tokens)
- `Modules/Ai/Chat/ChatTranscriptModels.cs` (timestamps, tool state, approval, file changes)
- `Modules/Ai/Chat/ChatTranscriptEngine.cs` (populate the new model members)
- `Source/Ai/Chat/IChatTranscriptSource.cs`, `HerdrChatTranscriptSource.cs` (new events and calls)
- `Source/Ai/IAgentSessionManager.cs`, `AgentCardRuntimeCoordinator.cs` (approval contract, optional)
- `Source/Overlays/Overview/AgentChatPane.cs` (row layout, actions, composer, keys, header)
- `Source/Overlays/Overview/IAgentConsolePane.cs` + both hosts + `AgentConsolePaneFactory.cs`
- `Source/Overlays/Overview/AgentCardChromeRenderer.cs`, `AgentCardLayout.cs` (collapsed summary)
- `Source/Overlays/Overview/AgentCardScale.cs`, `AgentCardContextMenuBuilder.cs` (chat font size)
- `Tests/Ai/AgentChatPaneTests.cs`, `Tests/Ai/Module/ChatTranscriptEngineTests.cs`
  plus new module tests for Markdown, incremental parse, file changes

Create (only when the item needs it):
- `Modules/Ai/Chat/ChatIncrementalMarkdown.cs` (`P1-03`)
- `Modules/Ai/Chat/ChatSyntaxHighlight.cs` (`P1-05`)
- `Modules/Ai/Chat/ChatFileChanges.cs` (`P2-04`)
- `Source/Overlays/Overview/AgentChatDraftStore.cs` (`P3-01`)
- `Source/Overlays/Overview/AgentChatEntryView.cs` — only if `ChatEntryView` outgrows
  `AgentChatPane.cs`; otherwise keep it in place.
- `Tests/Ai/Module/ChatMarkdownTests.cs`, `ChatIncrementalMarkdownTests.cs`,
  `ChatFileChangeTests.cs`

---

## 4. Phase 1 — Foundation (selectable text, row layout, incremental rebuild, Markdown)

Branch: `agent/agent-ui-phase1-foundation` · Worktree: `..\CanvasWindowComposer-agent-ui-phase1-foundation`
Order: `P1-03` before `P1-02` and `P1-04` (both consume the incremental parser).

### [x] P1-01 — Selectable transcript text with per-message and per-code-block Copy
- **Why**: gap 1. Users must select output and copy an answer or a snippet.
- **Build**: make each rendered text block selectable (read-only `RichTextBox` in
  `IsReadOnly`/`IsReadOnlyCaretVisible` mode or an equivalent selectable host;
  no editable surface, no spell-check). Keep the existing `ListBox` recycling.
  Add a per-message `Copy` action and a per-code-block `Copy` button.
  Copy writes plain text with `Clipboard.SetText` inside
  `try/catch (COMException)` (clipboard locks are normal on Windows) and shows
  a transient "Copied" state; no modal dialogs.
- **Files**: `Source/Overlays/Overview/AgentChatPane.cs` (`ChatEntryView`),
  `AgentChatEntryView.cs` if extracted.
- **Owner**: Programmer. **Deps**: none.
- **Accept**: every rendered text block of a completed assistant message is a
  focusable read-only host, so it can be selected with the mouse or the keyboard
  (`Tab` to the block, `Ctrl+C` copies the selected range of that block). The
  per-message `Copy` action copies the whole message text and a code block's
  `Copy` copies only that block's code, which is how a range that spans blocks is
  taken. A clipboard failure does not throw out of the UI event.
  *(Corrected in review iteration 1: selection is per block by the owner's
  decision; keep one host per block and do not rebuild a single document per
  message.)*
- **Verify**: `dotnet build CanvasDesktop.slnx -c Release --no-restore`;
  add pane tests to `Tests/Ai/AgentChatPaneTests.cs` (block count, copy payload
  built from the block model) and run
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~AgentChatPane"`.
  Manual select/copy step goes to `P4-02`.

### [x] P1-02 — Chat row layout: right-aligned user, borderless assistant, thin tool rows
- **Why**: gap 2. Full-width bordered boxes read as notifications, not chat.
- **Build**: replace the single `ChatEntryView` presentation with three row
  shapes: user = right-aligned, `MaxWidth` ~78% of the viewport, tinted bubble;
  assistant = full width, no border, no bubble, body text only; tool/system =
  thin 1-line row (icon, label, duration) with no background fill. Remove the
  `Border` from the assistant path entirely. Keep the role label only where it
  adds meaning (tool/system), not on every assistant message.
- **Files**: `AgentChatPane.cs` (`ChatEntryView` / row template),
  `AgentChatLayout` helper if a width calculation is needed.
- **Owner**: Programmer. **Deps**: `P1-03` (append-only body rebuild), `P1-01`
  (selectable host must survive the new template).
- **Accept**: the item template produces the three shapes; user rows are right
  aligned and never span the viewport; the bubble sizes to its text up to a 78%
  cap (a one-word prompt is narrow); assistant rows have `BorderThickness = 0`;
  tool rows have a single text line at the collapsed size; horizontal scrollbar
  stays disabled; a 500-entry transcript still virtualizes (no per-item
  `ScrollViewer` growth), measured, not only asserted.
- **Measured (iteration 2)**: 500 entries (250 prompts, 250 answers with three
  blocks) in a 640x480 host: build + layout 261 ms, 4 realized item containers,
  6 live text hosts, scroll to the last entry 0 ms, managed memory delta 1 377 KB.
  The per-block `RichTextBox` is a recorded deviation from the "no per-item
  `ScrollViewer` growth" line: only realized rows hold a host.
- **Verify**: build; extend `Tests/Ai/AgentChatPaneTests.cs` to assert the
  template choice per role, the borderless assistant path, the short-prompt
  bubble width and the measured 500-entry run; manual visual check in `P4-02`.

### [x] P1-03 — Incremental rebuild: cached parsed blocks, only the last block re-parsed
- **Why**: gap 3. Today a 120 ms delta re-parses and re-creates the whole entry.
- **Build**: add a UI-free incremental parser
  (`Modules/Ai/Chat/ChatIncrementalMarkdown.cs`): `Parse(previousBlocks, text)`
  returns the new block list, reusing every unchanged leading block and
  re-parsing only the trailing (open) block. Cache the snapshot per entry id in
  the pane/view. The view rebuilds only the trailing block's visual; completed
  blocks are kept as-is. Keep the 120 ms coalescing for *arrival*, but a delta
  must not re-parse closed blocks.
- **Files**: `Modules/Ai/Chat/ChatIncrementalMarkdown.cs` (new),
  `ChatMarkdown.cs` (expose the block-span parse the incremental path needs),
  `AgentChatPane.cs` (`ChatEntryView.Rebuild` split into
  "replace block" vs "append block").
- **Owner**: Programmer. **Deps**: none (start here).
- **Accept**: appending text to a streaming entry re-parses at most one block;
  a changed earlier block (test case) invalidates from that block onward; block
  identity/prefix equality is asserted; output equals full `ChatMarkdown.Parse`
  for *every* mutation, including shrink and replace, proven by a seeded fuzz
  test (6 seeds, 200 mutations each, append/delete/replace/truncate) plus the
  original append walk; no per-delta allocation of a new visual tree for closed
  blocks (count rebuilt blocks with an internal test hook).
- **Verify**: `dotnet test Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj -c Release`
  (new `ChatIncrementalMarkdownTests.cs`), then the pane test run from `P1-01`.

### [x] P1-04 — Markdown blocks: headings, lists, bold/italic, tables, links
- **Why**: gap 12 (text part). Assistant output is unreadable without structure.
- **Build**: extend `ChatBlockKind` (`Heading` with level, `List` item with
  ordered flag and depth, `Table` with header and rows, `Quote`, `Rule`) and
  `ChatInlineSpan` (`Bold`, `Italic`, `Link` with href) so the block model
  carries intent, not markup. Parser stays dependency-free, bounded (max block
  length, max table columns) and never throws on malformed input. Links render
  clickable and open through the existing external-open path; never navigate
  the app window. Keep the current fence and inline-code behavior and its tests.
- **Files**: `Modules/Ai/Chat/ChatMarkdown.cs`, `ChatTranscriptModels.cs` (only
  if a shared enum belongs there), `ChatEntryView` rendering in `AgentChatPane.cs`.
- **Owner**: Programmer. **Deps**: `P1-03`.
- **Accept**: every listed construct has a parse case and a rendering case;
  unknown or unbalanced syntax degrades to paragraph text; `ChatMarkdown.Parse`
  keeps its current signature working for existing call sites; no new NuGet
  package; existing `ChatTranscriptEngineTests` stay green.
- **Verify**: module tests `ChatMarkdownTests.cs`;
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~ChatMarkdown"`.

### [x] P1-05 — Syntax highlighting in code blocks
- **Why**: gap 12 (code part).
- **Build**: add a small tokenizer (`Modules/Ai/Chat/ChatSyntaxHighlight.cs`)
  that classifies keywords, strings, numbers, comments and types for the small
  language set the agents actually emit (`csharp`, `json`, `xml`, `powershell`,
  `bash`, `diff`), and returns token spans over the block text. Rendering colors
  the `Run`s; unknown languages render unstyled. No regex backtracking blowups:
  bounded length, single pass, no catastrophic patterns. Colors come from one
  static palette.
- **Files**: `ChatSyntaxHighlight.cs` (new), code-block rendering in
  `AgentChatPane.cs`.
- **Owner**: Programmer. **Deps**: `P1-01` (block copy payload must stay the raw
  code, not the tokens).
- **Accept**: tokens cover the whole block text with no gaps or overlap; copy
  still yields the raw code; a 2 000-line block tokenizes inside the test
  timeout; unknown language is a single unstyled span.
- **Verify**: module tests for token coverage;
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~ChatSyntaxHighlight"`.

**Phase 1 gate**: all five items ticked, build clean, the three chat test runs
green, and the transcript still virtualizes at 500 entries.

**Phase 1 merge gate: MET** — merged into `main` as `050ce24`; post-merge build
clean, post-merge suite not above the desktop baseline. Record in §9.

---

## 5. Phase 2 — Interaction (actions, tool steps, approval, file changes)

Branch: `agent/agent-ui-phase2-interaction` · Worktree: `..\CanvasWindowComposer-agent-ui-phase2-interaction`
Order: `P2-02` before `P2-01` (retry re-uses the step model) and before `P2-04`
(turn strip needs step boundaries). `P2-03` can run in parallel with `P2-04`.

### [x] P2-01 — Message actions: retry/regenerate, edit-and-resend, copy answer, fork
- **Why**: gap 4.
- **Build**: a hover/focus action row on assistant and user messages.
  `Retry` re-sends the preceding user prompt through the existing
  `IChatTranscriptSource.SendAsync` path and marks the old answer as superseded
  (no silent duplicate: the transcript shows the retry). `Edit and resend` loads
  the user text back into the composer, truncates the turn after that message
  (engine: new `TruncateFrom(Guid)` on the UI-free engine, no dangling streaming
  entry), and sends on confirm. `Copy answer` re-uses `P1-01`. `Fork` creates a
  new agent card seeded with the transcript prefix up to that message, reusing
  `AgentTemplateCardFactory` + `SubagentPlacementPlanner`; the source card and
  its git state stay unchanged (no new worktree).
- **Files**: `AgentChatPane.cs`, `Modules/Ai/Chat/ChatTranscriptEngine.cs`
  (`TruncateFrom`), `Source/Overlays/Overview/OverviewManager.AgentRuntime.cs`
  (fork path), tests.
- **Owner**: Programmer. **Deps**: `P1-02`, `P2-02`.
- **Accept**: retry sends exactly one prompt and never changes the original
  user entry; edit drops the edited entry **and** everything after it before the
  edited prompt is sent again (the truncation is inclusive, so the old prompt is
  not shown twice), and an edit that is left unfinished — detach, watch, clear,
  retry, a transcript reset or an emptied composer — never truncates a later
  prompt; fork yields a new card id with the same prefix as its first prompt and
  leaves the original transcript byte-identical; actions are absent while the
  turn is streaming (except `Copy`).
- **Verify**: engine tests for `TruncateFrom`; pane tests for action
  availability; build; the chat test run from `P1-01`.

### [x] P2-02 — Tool step cards: status, duration, collapsible output
- **Why**: gap 5. Tool work is the most useful context and it is unreadable today.
- **Build**: model tool steps explicitly: extend the transcript model with
  `ToolStepState { Running, Done, Failed }`, `StartedAt`, `CompletedAt` and an
  optional output text (defaulted members so existing `ChatEntry` construction
  compiles). Engine stamps the times from the coalesce tick. Render a collapsed
  1-line row (state glyph, command/label, `1.2 s`), expandable to the full output
  with selection (`P1-01`). A failed step is visible when collapsed.
- **Files**: `ChatTranscriptModels.cs`, `ChatTranscriptEngine.cs`,
  `HerdrChatTranscriptSource.cs` (where byte lines become tool entries),
  `AgentChatPane.cs`.
- **Owner**: Programmer. **Deps**: `P1-02`.
- **Accept**: duration is monotonic and finite; a step that never ends renders
  `Running` and stops its timer when the pane is disposed; expansion state
  survives a new delta on the same entry; no timer per step (one pane timer).
- **Verify**: engine tests for state stamps and duration; pane test for
  collapsed/expanded content; build; chat test run.

### [x] P2-03 — Approval card for `ConfirmationRequired` (show the pending command, no decision)
- **Why**: gap 6. Today only the status label changes (`AgentChatPane.cs:473`).
- **Decision (owner, settled): option (b).** The approval card ships with an
  honest "no approval channel" state. Do not fake a decision. Do not add a real
  approval backend in this project. A real channel is out of scope for now and
  is a follow-up (see §10 risk 1 and the follow-up note below).
- **Build**: today `ConfirmationRequired` means "delivery could not be confirmed"
  (`AgentCardRuntimeCoordinator.cs:190`) and carries no command. Render an
  approval card that shows the pending command when the delivery result carries
  one (monospace, selectable), plus a fixed notice that this build has no
  approval channel and the decision must be made in the agent session. Do not
  add `AgentApprovalRequest`, `ResolveApprovalAsync`, `Approve`/`Deny` buttons,
  or any contract member for a decision. Do not touch
  `Source/Ai/IAgentSessionManager.cs` or `AgentCardRuntimeCoordinator.cs` for
  this item. The card is display-only and never records a decision.
- **Files**: `Modules/Ai/Chat/ChatTranscriptModels.cs` (display fields only, if
  the command text is not already present), `AgentChatPane.cs`,
  `Tests/TestDoubles` (a source that reports `ConfirmationRequired`).
- **Owner**: Programmer. **Deps**: `P2-02` (step context), `P1-01`.
- **Accept**: the card shows the exact command text when it is available, and a
  clear "no approval channel" notice when it is not; there is no Approve or Deny
  control, no new approval member on any contract, and no code path that reports
  a decision; the existing `AgentLiveContextUpdateTests` expectation for
  `ConfirmationRequired` still passes.
- **Verify**: pane test with a fake source that reports `ConfirmationRequired`;
  build;
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~AgentChatPane|FullyQualifiedName~AgentLiveContext"`.
- **Follow-up (out of scope now)**: a real approval channel needs a command
  source and a decision call on the agent session contract. Do not start it in
  this project until the owner says so.

### [x] P2-04 — Per-turn changed-file strip and diff block
- **Why**: gap 7.
- **Build**: UI-free `ChatFileChanges.Parse(text)` that reads unified diffs and
  `*** Begin Patch` sections from tool output into
  `ChatFileChange(Path, Insertions, Deletions, DiffText)`, bounded (max files,
  max diff chars). At the end of a turn render a strip: file name, `+n`/`-n`,
  click opens the file through the app's existing file-open path (no new
  shell-execute helper). The strip expands into a diff block in the transcript
  (`P1-05` diff highlighting). Paths are relative to the card working folder;
  a path outside it is shown but not clickable.
- **Files**: `Modules/Ai/Chat/ChatFileChanges.cs` (new),
  `ChatTranscriptModels.cs`, `AgentChatPane.cs`, `OverviewManager.AgentRuntime.cs`
  (open-file path if none is reusable).
- **Owner**: Programmer. **Deps**: `P2-02`.
- **Accept**: counts match the diff hunks in tests; empty or unparsable output
  yields no strip; the strip is per turn and clears on a new prompt; a path with
  `..` never opens outside the working folder.
- **Verify**: module tests `ChatFileChangeTests.cs`; build; module test project run.

**Phase 2 gate**: four items ticked, module + pane tests green, no new timer per
entry, approval never claims success without a channel.

**Phase 2 merge gate: MET** — merged into `main` as `0b58dad`; post-merge build
clean, post-merge suite 29 failing against a 29-failure baseline on `0f7e80e`,
no test outside the baseline set. Record in §9.

---

## 6. Phase 3 — Chrome (composer, indicator, keys, header, card summary, chat font)

Branch: `agent/agent-ui-phase3-polish` · Worktree: `..\CanvasWindowComposer-agent-ui-phase3-polish`
Order: `P3-06` first (font setting feeds layout numbers), then `P3-01`, `P3-02`,
`P3-03`, `P3-04`, `P3-05`.

### [x] P3-01 — Composer: history, @file, slash commands, attachments, size hint, growth, drafts
- **Why**: gap 8.
- **Build**: `↑`/`↓` walks the sent-prompt history (bounded, newest last, edits
  to a recalled prompt do not corrupt history). `@` opens a bounded completion
  list of files under the card working folder (cached, refreshed on folder
  change, capped entries, no recursive scan on each keystroke). `/` opens a
  fixed palette that only maps to existing actions (`/clear`, `/stop`,
  `/retry`, `/fork`, `/copy`) — it must not execute arbitrary commands.
  Attachments: file paths are appended to the prompt text as explicit context
  (there is no upload backend). Show a size hint (character count) near
  `MaximumComposerLength` and the "prompt too large" limit. Growth: the composer
  grows with content instead of stopping at 140 DIPs, with a hard cap of ~40% of
  the pane height, then scrolls. Drafts: store per-card text/history in
  `AgentChatDraftStore`, save on `Dispose` and on detach, restore on attach, so
  the Chat↔Terminal toggle no longer loses text.
- **Files**: `AgentChatPane.cs`, `AgentChatDraftStore.cs` (new),
  `AgentConsolePaneFactory.cs` (nothing else may own the draft).
- **Owner**: Programmer. **Deps**: `P3-06`.
- **Accept**: history round-trips; completion list is bounded and cancels on
  Escape; slash text that matches nothing is sent literally; draft survives a
  pane dispose/recreate in a test; composer height stops at the cap; Enter sends
  only when not in a completion popup.
- **Verify**: pane tests for history, draft restore, growth cap; build; chat
  test run. Manual typing check in `P4-02`.

### [x] P3-02 — Work indicator: elapsed timer, thinking state, turn duration; Stop only while busy
- **Why**: gap 9.
- **Build**: derive a single busy state from the engine (streaming entry or in
  flight send). Stop is enabled only when busy; Send only when idle. Show
  `Thinking…` before the first token, `Working 0:42` while busy (one 1 s
  `DispatcherTimer`, stopped when idle/hidden/disposed), and the finished turn
  duration in the assistant footer. No per-delta timer work.
- **Files**: `AgentChatPane.cs` (`UpdateInputState`, `UpdateTimer`).
- **Owner**: Programmer. **Deps**: `P2-02` (step durations feed the same state).
- **Accept**: Stop is disabled before any prompt and after a completed turn;
  the timer stops on dispose and on `Disconnect`; elapsed is monotonic; a turn
  with no output still ends and shows its duration.
- **Verify**: pane state tests (`IsSendEnabled`, stop enablement, elapsed string
  from a fake clock if introduced); build; chat test run.

### [x] P3-03 — Keyboard and focus: Ctrl+Enter, Esc stop, Ctrl+F, Ctrl+Shift+C, focus on attach, transcript search + role filter
- **Why**: gap 10.
- **Build**: Send with `Ctrl+Enter` (keep `Enter` where it does not conflict
  with the completion popup; document the final mapping in the composer hint),
  `Esc` stops while busy and closes popups, `Ctrl+F` opens an in-transcript
  search bar, `Ctrl+Shift+C` copies the last answer, `Ctrl+C` still copies a
  selection. Make Send, Stop and Jump focusable with correct tab order and
  `IsTabStop`; focus the composer on attach and when the pane is shown. Search
  highlights matches and steps with `Enter`/`Shift+Enter`; a role filter
  (All/User/Assistant/Tool) hides rows without rebuilding the transcript.
- **Files**: `AgentChatPane.cs`, `IAgentConsolePane.cs`/hosts (focus request).
- **Owner**: Programmer. **Deps**: `P3-01` (popup keys), `P1-01` (copy path).
- **Accept**: the named shortcuts work only when the pane has focus; tab order
  reaches all three buttons; search never blocks input for more than one frame
  and clears its highlight on close; filter state persists until reset.
- **Verify**: `HandleComposerKey`-level tests for the new mappings; build; chat
  test run; manual key check in `P4-02`.

### [x] P3-04 — Header and empty state: agent state, clock, pop-out, dock, icon buttons with tooltips
- **Why**: gap 11.
- **Build**: extend the header (today `Clear`, `Detach`, `—` in
  `AgentTerminalOverlayWindow.cs:163-173`) with: live agent state (running/idle/
  waiting, from the runtime status, colored dot), a clock (local `HH:mm`, one
  shared 1 s timer, stopped when hidden), a pop-out action (open the transcript
  in its own window via `AgentTerminalOverlayHost`), and dock-into-Mission-
  Control. Replace text buttons with `SymbolIcon` buttons and a tooltip each
  (keep the existing tooltips, add them for the new ones). Empty state: a short
  centred hint (agent name, what to type, the shortcut) instead of a blank list.
- **Files**: `AgentTerminalOverlayWindow.cs`, `MissionControlWindow.cs` (dock/
  pop-out wiring), `AgentChatPane.cs` (empty state, state/clock exposure),
  `IAgentConsolePane.cs`.
- **Owner**: Programmer. **Deps**: `P3-02` (busy state), `P3-06`.
- **Accept**: header shows the current state and time without a per-frame redraw
  (cache like `_pills` in `AgentCardChromeRenderer`); every icon button has a
  tooltip and an accessible name; pop-out and dock both preserve the transcript
  and the draft; the pane never sets `Owner` without the HWND fallback from
  `worktree-developer` §3.1.
- **Verify**: build; pane/overlay tests where present; manual header + pop-out
  check in `P4-02` (this item is visual-first and cannot be fully unit-tested).

### [x] P3-05 — Collapsed card summary: last assistant line, step count, elapsed
- **Why**: gap 13. The card currently shows three static lines.
- **Build**: keep a small per-card summary (`AgentCardTranscriptSummary`) in the
  runtime coordinator, updated on transcript change (not in the render pass):
  last assistant line (trimmed, one line), tool step count, turn elapsed. Render
  it in `AgentCardChromeRenderer` with the same bucket-caching discipline as
  `_pills`, so smooth zoom does not rebuild the text every frame.
- **Files**: `AgentCardChromeRenderer.cs`, `AgentCardLayout.cs` (row rects if
  needed), `Source/Ai/AgentCardRuntimeCoordinator.cs`.
- **Owner**: Programmer. **Deps**: `P2-02`, `P3-02`.
- **Accept**: the collapsed card shows the three values; a card with no chat
  shows the previous static content; updating one card does not rebuild another
  card's cached text; no allocation in the frame pass when the summary is
  unchanged.
- **Verify**: summary formatting tests; build;
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~AgentCardChrome|FullyQualifiedName~AgentCardLayout"`.

### [x] P3-06 — Chat font size independent of the terminal font
- **Why**: gap 14. `AgentCardScale.TerminalFontSize` drives chat today
  (`AgentChatPane.cs:52`).
- **Build**: add `ChatFontSize` to `AgentCardScale` settings
  (`agent-card-scale.json`) with its own default/min/max/step and
  `ChatFontSize`/`AdjustChatScale` accessors. The pane's `FontSize` reads the
  chat value; the context menu (`AgentCardContextMenuBuilder.cs:147` area) gets
  a chat text entry next to the terminal one. Keep the terminal path untouched.
  `Tests/TestDoubles/AgentCardScaleTestDefaults.cs` must keep isolating tests
  from the user's real settings file.
- **Files**: `AgentCardScale.cs`, `AgentCardContextMenuBuilder.cs`,
  `AgentChatPane.cs`, `AgentTerminalOverlayWindow.cs`/`MissionControlWindow.cs`
  (which currently push terminal size into the pane), tests.
- **Owner**: Programmer. **Deps**: none (start here).
- **Accept**: changing the terminal size does not change chat size; changing
  chat size does not change the terminal; both persist and clamp; old settings
  files without the key load the default.
- **Verify**: `Tests/Ai/AgentCardScaleTests.cs` additions; build;
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~AgentCardScale"`.

**Phase 3 gate**: six items ticked, timers all stop on dispose, no per-frame
rebuild, build green.

---

## 7. Phase 4 — Review pass

Branch: `agent/agent-ui-phase4-review` (review branch; no product code unless a
review fix is required) · Worktree: `..\CanvasWindowComposer-agent-ui-phase4-review`

### [x] P4-01 — Per-phase code review vs. this plan
- **Build**: Reviewer inspects `git diff main...agent/agent-ui-phase<n>-*` for
  each phase, checks plan conformance, dispatcher safety, resource cleanup,
  timer lifetime, `Owner`/HWND rules and test evidence, and writes
  `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase<n>.md` with a verdict.
- **Owner**: Reviewer. **Deps**: each phase's ticked items.
- **Accept**: every phase has a report; every report has a verdict; any
  `CHANGES_REQUESTED` is fixed and re-reviewed before the merge item.
- **Verify**: report exists; program builds; the test runs it cites passed.

### [x] P4-02 — Manual UX verification of the 14 gaps
- **Build**: run the built app (`Start-Canvas.cmd --build`) and walk one scripted
  pass, recording each step and result in the review report:
  1. select text, copy message, copy code block;
  2. user row right-aligned, assistant borderless, tool row thin;
  3. stream a long answer — no visible stutter at 120 ms deltas;
  4. retry, edit-and-resend, copy answer, fork;
  5. collapse/expand a tool step, read its duration;
  6. approval card shows the command (or the honest unsupported state);
  7. changed-file strip counts and click-to-open;
  8. history with `↑`, `@file`, `/`, attachment, growth past 140 DIPs, draft
     survives Chat↔Terminal;
  9. Stop disabled while idle, thinking/elapsed/ duration;
  10. every shortcut and tab order;
  11. header state, clock, pop-out, dock, tooltips;
  12. headings/list/table/link/highlight render;
  13. collapsed card shows last line, steps, elapsed;
  14. chat size independent from terminal size.
- **Owner**: Reviewer (or the owner, if they prefer). **Deps**: `P4-01` for all
  three phases.
- **Accept**: each numbered step has a PASS/FAIL line with what was seen. A UI
  behavior that was not viewed is recorded as "not verified", never assumed.
- **Verify**: report section "Manual UX pass" filled in.

### [x] P4-03 — Merge approved branches into `main`

**Status**: all four phases are on `main`: `050ce24` (phase 1), `0b58dad` (phase 2),
`25b4685` (phase 3) and `4490b7f` (phase 4, `phase4-visual-fixes` at `b643c6c`,
owner-approved). Nothing is pushed.

**Evidence gaps for the next round**: copy feedback, the fork result, the collapsed
card summary and the icon glyphs were not seen in the running app.

- **Build**: Merger verifies `APPROVED`, checks out `main` clean, merges each
  phase with `--no-ff`, rebuilds and runs the full serialized suite. A conflict
  aborts the merge and routes to the Conflict Resolver.
- **Owner**: Merger (+ Conflict Resolver on conflict). **Deps**: `P4-01`,
  `P4-02` (no blockers).
- **Accept**: merge commits on `main`, post-merge build and tests green, no
  unapproved branch merged.
- **Verify**:
  `dotnet restore CanvasDesktop.slnx --locked-mode` →
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` →
  `powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt`.

### [x] P4-04 — Clean worktrees and merged branches

**Status**: done. 16 worktrees of this feature removed, 10 branches deleted. The
`phase4-visual-fixes` worktree was the primary checkout itself; it stays and is on
`main`.

**Worktrees removed**: `CanvasWindowComposer-agent-ui-phase1-foundation`,
`CanvasWindowComposer-agent-ui-phase2-interaction`,
`CanvasWindowComposer-agent-ui-phase3-polish`,
`CanvasWindowComposer-CWC-review-phase3`, `CanvasWindowComposer-CWC-review-phase3r`,
`CWC-baseline-0f7e80e`, `CWC-baseline-8f55ba0`, `CWC-phase4-implementation`,
`CWC-postmerge-phase1`, `CWC-postmerge-phase2`, `CWC-review-main-0a12e7a`,
`CWC-review-main-8f55ba0`, `CWC-review-phase1`, `CWC-review-phase1b`,
`CWC-review-phase2`, `CWC-review-phase2b`.

**Branches deleted**: `agent/agent-ui-phase1-foundation`,
`agent/agent-ui-phase2-interaction`, `agent/agent-ui-phase3-polish`,
`phase4-visual-fixes` (with `-d`); `CWC-review-phase3`, `CWC-review-phase3r`,
`CWC-review-phase4`, `CWC-review-phase4r`, `CWC-review-weak`,
`agent/agent-ui-phase2-review` (with `-D`, each report first confirmed on `main`).

**Second pass**: `agent/agent-ui-phase1-review` and `agent/phase4-implementation` were
also deleted, after the phase 1 report reached `main` in `3c36bf7`. No branch of this
feature is left.

- **Build**: Branch Cleaner confirms no `CanvasDesktop`, `dotnet`, `testhost`
  or `vstest.console` process holds a phase worktree, removes each worktree,
  prunes, and deletes the merged `agent/agent-ui-phase*` branches with `-d`.
- **Owner**: Branch Cleaner. **Deps**: `P4-03` green.
- **Accept**: `git worktree list` no longer shows the phase worktrees; only
  merged branches are deleted; the cleanup manifest is in §9.
- **Verify**: `git worktree list`, `git branch --merged main`.

---

## 8. Build, test and branch rules for every work chat

Build (inside the worktree only):
```powershell
dotnet restore CanvasDesktop.slnx --locked-mode
dotnet build CanvasDesktop.slnx -c Release --no-restore
```

Tests:
- Main suite, focused:
  `Tests\run_tests.bat -Configuration Release -Filter "FullyQualifiedName~<Area>"`
- Main suite, full (phase gate + post-merge):
  `powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt`
- UI-free module suite (chat models, Markdown, incremental parse, file changes):
  `dotnet test Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj -c Release`
  This project is `net10.0` and has no native/desktop tests, so it needs no mutex.
  Anything that creates a window, HWND or transcript pane goes in the main
  suite and must run through `Tools\Run-Tests.ps1`.

Worktree and branch:
```powershell
git worktree add "..\CanvasWindowComposer-agent-ui-phase<n>-<name>" -b "agent/agent-ui-phase<n>-<name>" main
```
- One agent per worktree; never build or test in the primary checkout.
- `git worktree remove` only after no process runs from the worktree.
- Target is `main` on `schnepg1/CanvasWindowComposer`; never the archived
  `oreyg` repo.
- Close any running `CanvasDesktop.exe --exit` before a test run; never force-kill.

## 9. Progress log (fill while executing)

| Item | Branch | Commit | Test run dir | Notes / deviations |
| :--- | :--- | :--- | :--- | :--- |
| P1-01 | `agent/agent-ui-phase1-foundation` | `1415c5e` | `TestResults/run-20261212-132823-20456` | Selectable host is one read-only `RichTextBox` per block, not one per row, because each code block needs its own Copy button. Clipboard failure is tested through an injectable writer; the real clipboard was not exercised. |
| P1-02 | `agent/agent-ui-phase1-foundation` | `54ad82e` | `TestResults/run-20261212-133120-19700` | Tool and system rows use a role glyph (● / !) instead of a text label so the row stays a single text line. Verified by template/visual-tree tests, not visually. |
| P1-03 | `agent/agent-ui-phase1-foundation` | `14f7269` | module run (`dotnet test Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`) | The incremental entry point takes the previous *snapshot* (`ChatIncrementalMarkdown.Parse(ChatMarkdownSnapshot?, string)`) instead of only the previous block list, because reuse needs the source spans. Blank lines now end a paragraph, so `ChatMarkdown.Parse` returns more blocks for multi-paragraph text than before. |
| P1-04 | `agent/agent-ui-phase1-foundation` | `ca31e60` | `TestResults/run-20261212-133524-4980` | Table cells are plain text (no inline emphasis inside a cell). Heading size follows the chat font size through a converter, so P3-06 needs no extra work. Added `MissionControlTheme.WarningText` for system rows. |
| P1-05 | `agent/agent-ui-phase1-foundation` | `8587a77` | `TestResults/run-20261212-133733-9096` | Only the six named languages are styled; any other language is one unstyled run. Tokenizer is bounded at 200k characters per block. |
| P1-03 fix | `agent/agent-ui-phase1-foundation` | `bb0d65e` | `TestResults/run-20261212-135656-19708`, module 201/201 | Review iteration 1, item 1. Reuse is gated by `ChatBlockTerminator`: a block is reused only when `Closed && Ends[i] < cut`, and a paragraph or quote additionally only when its terminator was a blank line or a fence. Added a seeded fuzz test over shrink, replace and truncate. |
| P1-02 fix | `agent/agent-ui-phase1-foundation` | `bb83882` | `TestResults/run-20261212-140132-18932` | Review iteration 1, item 2. Bubble is sized from `FormattedText` with a 78% cap and a 48 px floor. Covered again by every later pane run. |
| P1-01 fix | `agent/agent-ui-phase1-foundation` | `1933378` | `TestResults/run-20261212-140321-20920` | Review iteration 1, item 3 (owner decision). Every block host is a tab stop; selection stays per block, and per-message/per-code-block Copy covers larger ranges. The accept line above is restated to match. |
| P1-02 measure | `agent/agent-ui-phase1-foundation` | `ef2ac3f` | `TestResults/run-20261212-140132-18932` | Review iteration 1, item 4. Real numbers with 500 entries in a 640x480 host: 261 ms build+layout, 4 realized containers, 6 live text hosts, 0 ms scroll to end, 1 377 KB managed memory. Measured in one process; the numbers include JIT warm-up of the row template. |
| Review minors | `agent/agent-ui-phase1-foundation` | `fc78ad4` | `TestResults/run-20261212-140321-20920` | Review iteration 1, items 5 and 6 in one commit: the CS8604 fix, the Copied label, dead `TableText` code, the dead `font` parameter, link label emphasis, whitespace hrefs and the exact rebuilt-block count. |
| P2-01 | `agent/agent-ui-phase2-interaction` | `c0259ac` | `TestResults/run-20261212-144035-21412` | Retry, Edit and Fork are view actions; Copy is unchanged. `TruncateFrom(Guid)` is **inclusive**: it drops the named entry and everything after it, because the edited prompt is re-sent as a new entry. Fork hands the transcript prefix to `OverviewManager.ForkAgentChat`, which creates the card with `AgentTemplateCardFactory` + `SubagentPlacementPlanner` and submits the prefix as the new card's first prompt; the new card starts its own session, so the rows are not copied as transcript entries. No worktree, no change to the source card. |
| P2-02 | `agent/agent-ui-phase2-interaction` | `c0259ac` | `TestResults/run-20261212-144035-21412` | One step owns one entry: consecutive tool-prefixed lines still group into one entry, so the fold-out has real output. The step is Running from its first line until the first non-tool line, `Complete()` or `Cancel()`; it is not closed by the quiet window, so a step that never ends keeps its live duration. Failed is read from a leading `✗`/`✘`/`⚠` glyph only. Duration text is formatted with `InvariantCulture` so `1.2 s` does not become `1,2 s` on a German locale. |
| P2-03 | `agent/agent-ui-phase2-interaction` | `c0259ac` | `TestResults/run-20261212-144035-21412` | No delivery result carried a command, so `MarkSendResult` gained an optional `pendingCommand` display parameter and the card shows the honest "no approval channel" notice when it is absent. No `AgentApprovalRequest`, no `Approve`/`Deny` control, no decision path. `ConfirmationRequired` is still labelled as an unconfirmed delivery. |
| P2-04 | `agent/agent-ui-phase2-interaction` | `c0259ac` | module run (`dotnet test Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`, 219/219) | No general file-open helper existed; `AiServices.OpenFile` sits next to `OpenBrowser` and is called only after the path is resolved inside the card folder. The strip is a pane row above the composer, not a transcript row; the diff block is a `ChatRole.FileDiff` entry rendered with the assistant shape and the `diff` tokens. File changes are parsed once per finished entry, never per delta. |
| P2 review 1 | `agent/agent-ui-phase2-interaction` | `fefee3a` | `TestResults/run-20261212-151458-19560` (52 module + 82 main) | Review iteration 1: the three Majors (edit cue lifecycle, Mission Control working folder, bubble fits the action row) and five Minors (cancelled step state, idempotent diff row, six deviations, fork-card test). 9 new tests. Build 0 errors, 1 pre-existing warning; module 221/221. The full serialized suite was **not** re-run for this fix. |
| P3-06 | `agent/agent-ui-phase3-polish` | `b993c84` | `TestResults/run-20261212-153918-26092` (16 `AgentCardScale`) | Chat text has its own stored size at 100% card scale (`ChatFontSize`, 9..24 pt, step 1 pt, default 13), so it follows the card box but never the terminal scale. The overlay pushes the size that matches the pane it hosts, and a chat-size change re-fits every prompt bubble. An old settings file without the key loads the default (tested through `ResetForTests`). |
| P3-01 | `agent/agent-ui-phase3-polish` | `46f086a` | `TestResults/run-20261212-154228-22956` (55 pane tests) | `AgentChatDraftStore` is process-local, keyed by card id: a draft survives a pane dispose or detach, not an app restart. Attachments append `Attached file: <path>` to the prompt; there is no upload. `@` completion scans the folder once per folder, capped at 4 000 files and 200 entries. The `/` palette is fixed and maps only to `Clear`, `Stop`, `Retry`, `Fork`, `Copy`; a slash word that matches nothing is sent literally. The composer cap is `max(60, 40% of the pane height)`. |
| P3-02 | `agent/agent-ui-phase3-polish` | `f50ce1f` | `TestResults/run-20261212-160652-19572` (35 module + 113 pane; 59 pane at the time of the commit) | Busy state is `ChatTranscriptEngine.IsBusy` (pending prompt, streaming answer or running step) plus the in-flight send. The turn duration is stamped on the assistant entry (`StartedAt`/`CompletedAt`) and drawn in the row footer; a turn with no answer has no assistant entry, so its duration appears in the status line only. |
| P3-03 | `agent/agent-ui-phase3-polish` | `e7367fb` | `TestResults/run-20261212-160652-19572` (63 pane tests at the time of the commit) | The search match highlight is the `ListBox` row selection plus `ScrollIntoView`, not an inline text highlight: the rows are selectable block hosts, and an inline highlight would need a second text build per match. The role filter uses a `ListCollectionView` filter, so the transcript is never rebuilt. Shortcuts reach the pane from the composer and from a focused row. Composer focus on attach is requested through the dispatcher; it could not be observed in a headless test. |
| P3-04 | `agent/agent-ui-phase3-polish` | `da37935` | `TestResults/run-20261212-160652-19572` (92 tests at the time of the commit) | The header toolbar is `SymbolRegular` icon buttons with a tooltip and an accessible name; the clock is one 1 s timer that runs only while the overlay is visible. Pop-out in Mission Control calls `FocusAgentTerminalOverlay`; dock on the overlay calls `ShowMissionAgent`. State is set through `SetAgentState`; nothing pushes the runtime status into the header yet. The empty-state hint shipped in this item (it was built with P3-01). Phase 2 review fix 1: Mission Control chat now reads `DirectoryInput` at path-resolution time, not the `ShowAgent` snapshot. |
| P3-05 | `agent/agent-ui-phase3-polish` | `ff64d2f` | `TestResults/run-20261212-160652-19572` (113 tests incl. `AgentCardTranscriptSummary`) | The summary lives in `AgentCardRuntimeCoordinator` and is published by the pane through `AgentTerminalOverlayWindow.TranscriptSummaryChanged` -> `AgentTerminalOverlayHost` -> `PublishSummary`. Mission Control panes have no coordinator reference, so they publish nothing; a card that only ever opened in Mission Control keeps the static content. `AgentCardSummaryCache` rebuilds only a card whose summary or scale changed. |
| P4-01 | `phase4-visual-fixes` | `a4c266f` | `TestResults/run-20261213-133137-22288` | Re-review fixes: keep telemetry state for live terminals, icon glyphs via merged WPF-UI dictionaries, screenshots in round4. |
| P4-02 | `phase4-visual-fixes` | `a4c266f` | `TestResults/run-20261213-133137-22288` | Manual UX pass evidence in round3/round4; copy/fork/retry/collapsed captures require manual app interaction. |
| P4-03 (phase 2) | `agent/agent-ui-phase2-interaction` -> `main` | `0b58dad` (merge commit) | `TestResults/run-20261212-152533-13416` | Phase 2 only. Merge not pushed. Report brought to `main` in `9e9f1ca`. Baseline on `0f7e80e`: `TestResults/run-20261212-152848-27940` (29 failures). Merged tree: 29 failures, 28 shared with the baseline; `GuidianBrowserRecognitionTests.ConfirmReportsRetryableWhileAnotherReadIsStuck` failed only on the merged tree and `CanvasPeekIntegrationTests.ChromeOwnsItsGestureThroughReleaseOverAppContent(button: Left)` only on the baseline, and both pass alone on both trees (77/77 each, `run-20261212-153205-26640` and `run-20261212-153218-4616`). No chat, engine, pane or file-change test fails. See "Phase 2 merge gate (Merger)". |
| P4-03 | `agent/agent-ui-phase1-foundation` -> `main` | `050ce24` (merge commit) | `TestResults/run-20261212-141118-24620` | Phase 1 only. Merge not pushed. Baseline on `8f55ba0`: `TestResults/run-20261212-141516-9780` (29 failures). Merged tree: 28 failures, all inside the known desktop baseline except `BackgroundOverviewIntegrationTests.PickerRemainsClickableAndKeepsItsDraftAcrossCanvasTogglesAndPassRebuilds`, which passes 2/2 on both trees when re-run alone (flaky under full-suite load). See "Phase 1 merge gate (Merger)". |
| P4-03 (phase 4) | `phase4-visual-fixes` -> `main` | `4490b7f` (merge commit) | see "Phase 4 merge gate (Merger)" | Phase 4 only, `--no-ff`, no conflict, not pushed, no PR. Reports on `main`: `738b1d0` (phase 4), `b9e7197` (re-review), `e86e5ed` (weak model audit). |
| P4-04 (phase 4) | cleanup | this commit | - | 16 worktrees removed, 10 branches deleted. All feature worktrees were clean. Left: `agent/agent-ui-phase1-review` (report not on `main`) and `agent/phase4-implementation` (merged, other work). |

### Phase 1 gate result (Programmer)

- Build: `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore -t:Rebuild` — clean,
  0 warnings and 0 errors on iteration 2. The iteration-1 claim of "0 warnings"
  was **wrong**: `AgentChatEntryView.cs` had a CS8604 (nullable `Button` passed to
  the copied-label helper). Fixed in `fc78ad4`.
- Chat runs: green (rows above), plus the measured 500-entry transcript run.
- Full serialized suite: `TestResults/run-20261212-133806-10412` reports 20 unit and
  7 native failures in card-glow, placeholder-icon, zone-resize, shape and dock
  rendering tests. **These are pre-existing in this desktop environment:** the
  reviewer measured 25 of 216 failing in the same classes on an unmodified `main`
  (my earlier figure, 21 of 174, came from a narrower filter and understated the
  baseline, so treat 25 of 216 as the reference). The classes
  (`ActiveWindowPlaceholderGlowTests`, `PlaceholderIconRenderingTests`,
  `ZoneResizeTests`, `AgentCardTests`, `ShapeEditorTests`, `UnifiedDockTests`,
  `DynamicLodTests`, `WorkspaceApplicationSettingsTests`, `WorkspaceViewTests`,
  `AgentContextRadiusOverlayTests`, `AnnotationTextReviewRegressionTests`).
  No chat, markdown or syntax-highlight test fails.
- Visual behaviour (selection, copy, row shapes, highlighting) was **not viewed**;
  it is covered by template/visual-tree tests only and needs the `P4-02` pass.

### Phase 1 merge gate (Merger)

- Approval checked first: `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase1.md`
  (`3f41d89`) iteration 2 gives `APPROVED` for head `4b6bb94`. No other verdict is
  taken as approval.
- Merge: `git merge --no-ff agent/agent-ui-phase1-foundation` into `main` from the
  base `8f55ba0`. Clean merge, no conflict, no squash. Merge commit `050ce24`
  names phase 1 and cites `3f41d89`. **Not pushed and no PR opened.**
- Post-merge build, in a detached worktree at `050ce24` (not the primary
  checkout): `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors, 1 warning
  (the pre-existing `xUnit2013` in `Tests/Workspace/WorkspaceLinkCandidateTests.cs`).
- Post-merge suite, same worktree, `CanvasDesktop.exe --exit` first, one run at a
  time under the runner's mutex: `TestResults/run-20261212-141118-24620` —
  **28 failing tests** (20 in the unit phase, 8 in the native phase); runner
  verdict `FAILED: unit tests; native tests`.
- Baseline measured on unmodified `main` `8f55ba0` with the same full-suite
  command, in its own worktree: `TestResults/run-20261212-141516-9780` —
  **29 failing tests**. The merged tree is therefore **not above the baseline**.
  The earlier "25 of 216" figure came from a class filter; the full suite on
  `8f55ba0` gives 29. Use the full-suite number from now on.
- Beyond the baseline class list (card glow, placeholder icon, zone resize, shape,
  dock, card click, `DynamicLodTests`, `WorkspaceApplicationSettingsTests`,
  `WorkspaceViewTests`, `AgentContextRadiusOverlayTests`,
  `AnnotationTextReviewRegressionTests`, desktop/DPI): merged tree only added
  `BackgroundOverviewIntegrationTests.PickerRemainsClickableAndKeepsItsDraftAcrossCanvasTogglesAndPassRebuilds`.
  Re-run alone on both trees (`-Filter "FullyQualifiedName~BackgroundOverviewIntegrationTests"`,
  `-NoBuild`): 2 of 2 pass on each. It is flaky under full-suite load, **not** a
  phase 1 regression. It is reported here, not hidden.
- Failing on the baseline but not after the merge (known flaky, do not rely on
  them): `HerdrSessionsTests.ReadinessExpiryPreservesReportingTerminalWithoutSending(status: null)`
  and `TemporaryDrawerViewTests.StartingAnotherDragCancelsThePendingSingleClickNavigation`.
- No chat, Markdown, incremental-parse or syntax-highlight test fails on either
  tree.
- Visual behaviour was still **not viewed**. The `P4-02` manual pass and its seven
  carried-forward steps stay open.
- Worktrees left in place for the Branch Cleaner: the phase 1 foundation worktree
  and the review worktree. `CWC-postmerge-phase1` and `CWC-baseline-8f55ba0` are
  merger scratch worktrees and can go with them.

### Phase 2 gate result (Programmer)

- Build inside the phase 2 worktree: `dotnet restore CanvasDesktop.slnx --locked-mode`
  then `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors,
  1 warning (the pre-existing `xUnit2013` in `Tests/Workspace/WorkspaceLinkCandidateTests.cs`).
- Module suite: 219 of 219 pass (`dotnet test Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`),
  16 of them new (tool step state and duration, `TruncateFrom`, supersede, fork prefix,
  turn file changes, diff block, changed-file parser).
- Focused pane run `TestResults/run-20261212-144035-21412`: 42 of 42 `AgentChatPaneTests`
  pass. `AgentLiveContextUpdateTests` + `SubsystemLayeringTests` together: 16 of 16 pass.
- Full serialized suite `TestResults/run-20261212-143404-7796`: **33 failing**
  (26 unit, 7 native), runner verdict `FAILED: unit tests; native tests`.
- Baseline for the same machine, measured on unmodified `0f7e80e` in its own worktree
  (`CWC-baseline-0f7e80e`): `TestResults/run-20261212-144156-5792` — **27 failing**
  (20 unit, 7 native). The 29-failure figure in the task brief is from an earlier
  session; 27 is the measured number here, so the phase 2 run is 33 against 27.
- Set difference, checked case by case (nothing else differs):
  - **Fail on both trees, alone too** (environment baseline, not phase 2):
    `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement`
    (both cases), `OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp`,
    `OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership`,
    `PlaceholderIconRenderingTests.CloseUpFolderUsesADpiSizedIconAboveItsTitleAndOverviewCachesOnlyText`.
  - **Full-run only, pass alone on phase 2** (load flakes):
    `TeamPodTests.FluentBadgeContainsStateAndDetailAndRendersAtNarrowWidths` (5 cases) and
    `AgentCardRefactoringTests.NearbyZoomFramesReuseTelemetryArtworkAtTheirExactRowWidths`.
    The five-class re-run on phase 2 shows 68 pass and only the four native/overview
    failures above.
  - **Only in the baseline run** (known flaky):
    `HerdrSessionsTests.ReadinessExpiryPreservesReportingTerminalWithoutSending(status: "blocked")`.
- Net: **no phase 2 regression**. The extra three failures on the phase 2 run are load
  flakes that pass alone, and the fourth is a baseline failure on both trees.
- Visual behaviour was **not viewed**. The tool row, the action row, the approval card and
  the changed-file strip are covered by view/pane tests only and need the `P4-02` pass.

### Phase 2 deviations

1. **One commit, not four.** `c0259ac` holds P2-01..P2-04. The items share the same
   `ChatEntry` members, the same `AgentChatEntryView` chrome and the same pane state, so a
   per-item split would leave three commits that do not compile. The commit body and the
   progress-log rows map every item to its files and behaviour instead.
2. **Fork seeds the prompt, not the rows.** The new card receives the prefix as its first
   prompt; it has no seeded transcript, because a fresh card owns a fresh Herdr session and
   a seeded history would not match its live output.
3. **The approval card cannot show a command today.** Nothing in the delivery path carries
   one. The field and the render path exist, and the honest unsupported notice is what the
   user sees now.
4. **`AiServices.OpenFile` is new.** No reusable file-open path existed for a local file.
   It starts the shell for a path that was already resolved inside the card folder.
5. **`TruncateFrom` is inclusive, not "later entries only".** It drops the edited prompt too,
   because the edited text is sent again as a new entry and the old prompt would then show
   twice. This replaces the earlier "truncates only later entries" wording in the P2-01
   accept line.
6. **A one-line tool step shows no `Output` button.** With a single line there is nothing to
   fold out, so the row is the whole step. The button appears as soon as the step emits a
   second line.

### Phase 2 review iteration 1 (Reviewer `5ebf03b`, CHANGES_REQUESTED)

All three Majors are fixed on `agent/agent-ui-phase2-interaction` in `fefee3a`. The
Reviewer accepted all six deviations and named no blocker. Nothing visual was viewed.

- **Major 1, an abandoned edit truncated the transcript.** The pending edit is now a
  nullable id with one lifecycle. Every path that ends an edit without sending clears it:
  `Attach` (which covers watch), `Disconnect`, `Clear`, `RetryAsync`, a `Reset` delta,
  removal of the edited entry and an emptied composer. A stale id can no longer truncate a
  later prompt. Tests: `Pane_AnAbandonedEditDoesNotTruncateALaterPrompt` (edit, detach,
  watch, unrelated send, both entries intact) and `Pane_ClearingTheComposerCancelsTheEdit`.
- **Major 2, the Mission Control host had no working folder.** `MissionControlWindow` now
  passes its resolved folder (`folder ?? card.Layout.AgentWorkingFolder`) to the pane. All
  three production creation sites pass a folder: the overlay constructor and `SetMode` use
  `card.AgentWorkingFolder` through `AgentTerminalOverlayHost`, Mission Control uses its
  resolved folder. A chip on a card that has no folder now says "This card has no working
  folder" instead of the false "outside the card folder". Tests:
  `ExpandedChatPaneUsesTheCardWorkingFolderForFileChips`,
  `Pane_ChipWithoutAWorkingFolderSaysSoPlainly`.
- **Major 3, the action row overflowed the user bubble.** `SizeBubble` takes the wider of
  the prompt text and the measured action row, and refits when the row appears, disappears
  or changes width (`Fork` hidden, a label becomes `Copied`, `Copied` resets). Test:
  `EntryView_UserBubbleFitsItsActionRow` (500 px row, `hi` prompt: the bubble is at least
  the action row, gets narrower when `Fork` hides and wider on `Copied`).
- **Minors.** A stopped step has its own `ChatToolStepState.Cancelled`; the row shows `⊘`
  and `Cancelled · <duration>`. `AppendFileDiff` replaces the last row for the same path, so
  a repeated chip click does not duplicate it. The two missing deviations and the inclusive
  accept line are above. A manager-level fork test was added:
  `OverviewManager_ForkAgentChat_CreatesACardWithThePrefixAsItsFirstPrompt`.
- **Left alone as instructed:** the fork prefix cap, the retry test's fake and the approval
  card contract.

### Phase 2 merge gate (Merger)

- **Approval**: `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase2.md` on
  `agent/agent-ui-phase2-review` at `cb63e32`, iteration 2, verdict `APPROVED` for
  head `4ca252e`. The Reviewer re-ran the full suite itself (28 failing against its
  own 39-failure baseline on `0f7e80e`) and named no blocker.
- **Branch check**: `agent/agent-ui-phase2-interaction` contains `fefee3a` (fix round)
  and `4ca252e` (board), on top of `c0259ac` and `0802acf`. All four items `P2-01`
  to `P2-04` are ticked, and the six deviations are written down. 18 files changed,
  all inside `Modules/Ai/Chat/`, `Source/Overlays/Overview/`, `Source/Ai/AiServices.cs`,
  `Tests/` and this board. No file outside those areas, no package or lock-file change,
  and no code reference to the review worktree. `git merge-tree` reported no conflict.
- **Merge**: `0b58dad` "Merge branch 'agent/agent-ui-phase2-interaction' into main",
  `--no-ff`, parents `0f7e80e` and `4ca252e`, no conflict, not squashed. `main` had not
  moved since `0f7e80e`, so no rebase was needed. Not pushed, no PR.
- **Report on `main`**: `9e9f1ca` adds only
  `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase2.md` from `cb63e32`. The report
  branch sits on `0802acf` and its other commits carry the pre-fix code and an older
  board, so that branch was not merged.
- **Post-merge build**, worktree `CWC-postmerge-phase2` (detached at `9e9f1ca`):
  `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors, 1 warning
  (the pre-existing `xUnit2013` in `Tests/Workspace/WorkspaceLinkCandidateTests.cs`).
- **Post-merge suite**, same worktree, `CanvasDesktop.exe --exit` first, one run at a
  time: `TestResults/run-20261212-152533-13416` — **29 failing** (21 unit phase of
  2 499, 8 native phase of 335); module suite 221/221; overall verdict
  `FAILED: unit tests; native tests`, as on the baseline.
- **Baseline**, own worktree `CWC-baseline-0f7e80e` at unmodified `0f7e80e`, same
  command: `TestResults/run-20261212-152848-27940` — **29 failing** (20 unit of 2 479,
  9 native). The merged tree is equal to the baseline, not above it. 28 failures are
  shared.
- **Set difference**: merged-only `GuidianBrowserRecognitionTests.ConfirmReportsRetryableWhileAnotherReadIsStuck`;
  baseline-only `CanvasPeekIntegrationTests.ChromeOwnsItsGestureThroughReleaseOverAppContent(button: Left)`.
  Re-run together alone on both trees (`-NoBuild`, `run-20261212-153205-26640` and
  `run-20261212-153218-4616`): 77 of 77 pass on each. Both are load flakes, **not**
  phase 2 regressions. Reported here, not hidden.
- **No chat, Markdown, engine, pane, file-change or Mission Control test fails** on
  either tree. The 29 baseline failures are the known desktop classes (card glow,
  placeholder icon, zone resize, shape editor, dock, `DynamicLodTests`,
  `WorkspaceApplicationSettingsTests`, `WorkspaceViewTests`, `AgentContextRadiusOverlayTests`,
  `AnnotationTextReviewRegressionTests`, overview/tool and web-resource native tests).
- **Visual behaviour was not viewed.** The tool row, action row, approval card and
  changed-file strip still need the `P4-02` pass. The three nice-to-haves from iteration 2
  stay open for later phases: the Mission Control folder snapshot, the bubble resize when
  the action row changes, and the defensive edit-cancel order in `RefreshNow`.
- **Worktrees left in place**: `CanvasWindowComposer-agent-ui-phase2-interaction`,
  `CWC-review-phase2`, `CWC-review-phase2b`, plus merger scratch `CWC-postmerge-phase2`
  and the reused `CWC-baseline-0f7e80e`. The Branch Cleaner was not run.

### Phase 3 gate result (Programmer)

- Build inside the phase 3 worktree: `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors. Two builds reported
  0 warnings; one reported the pre-existing `xUnit2013` in
  `Tests/Workspace/WorkspaceLinkCandidateTests.cs` that every phase has.
- Focused runs per item are in the progress log. The last focused run covers every new
  test: `TestResults/run-20261212-160652-19572` — 35 of 35 module tests and 113 of 113
  main-suite tests pass (`AgentChatPane`, `AgentCardTranscriptSummary`,
  `AgentTerminalOverlay`, `MissionControlWindow`, `AgentCardScale`, `ChatTranscriptEngine`).
- Full serialized suite: `TestResults/run-20261212-160304-17288`, `CanvasDesktop.exe --exit`
  first, one run at a time, `-NoBuild`. Module suite 223 of 223 (2 new engine tests); main
  unit phase 21 failing of 2 527; native phase 7 failing of 335 — **28 failing in total**.
- Baseline on `0f7e80e` (`TestResults/run-20261212-152848-27940`, from the phase 2 merge
  gate) has **29** failing, so the phase 3 tree is not above the baseline. The only failure
  that is new against that baseline is
  `GuidianBrowserRecognitionTests.ConfirmReportsRetryableWhileAnotherReadIsStuck`, which also
  failed on the phase 2 merged tree and passes alone; `CanvasPeekIntegrationTests` and
  `TemporaryDrawerViewTests` failed on the baseline only. No chat, pane, summary, overlay,
  Mission Control or scale test fails on either tree.
- **Not viewed:** every visual behaviour of this phase (composer growth and popup, search
  bar, header icons and clock, empty state, collapsed summary, chat font). They are covered
  by pane/overlay/cache tests only and need the `P4-02` manual pass.

### Review iteration 1 (Reviewer `8d36990`, CHANGES_REQUESTED)

All six groups are fixed on `agent/agent-ui-phase1-foundation`; nothing from phase 2
was started. Deviations to know about:

- Items 5 and 6 are **one commit** (`fc78ad4`) because both touch the same region of
  `AgentChatEntryView.cs`; the other groups have one commit each.
- The measured numbers in `P1-02` come from a single process run and include row
  template JIT warm-up, so treat them as an upper bound for steady state.
- The 500-entry test builds the transcript through one coalesced refresh. Refreshing
  after every delta is deliberately not measured, because the pane throttles to one
  queued refresh and the count then depends on dispatcher scheduling.
- The copy-feedback fallback (`CodeCopyButton(...) ?? _copyButton`) is unreachable for
  a code visual; it exists so the helper takes a non-null button and the CS8604 goes away.

### Notes for the next phase

- Reuse `AgentChatEntryView` for message actions: `_actionRow` already hosts the
  Copy button of every non-system row, and `Layout`/`Bubble`/`LineSummary` are the
  three row shapes.
- Code blocks are `Border` > `Grid` > (`RichTextBox`, Copy `Button`). `P2-04` diff
  blocks can reuse `ChatSyntaxHighlight` (`diff` tokens are already emitted).
- Tool rows are rendered from the first line of the entry text only; `P2-02` must
  replace `SyncLine` with the step model rather than extend the string.
- `ChatMarkdownSnapshot` is per view instance and is dropped when the entry id
  changes, so recycled containers never show stale blocks.
- The user bubble width is measured only on entry change and size change. `P3-06`
  changes the chat font size at runtime, so it must force a re-measure of the
  bubble, or a long prompt keeps the old width.
- `ChatIncrementalMarkdown.Parse` now equals `ChatMarkdown.Parse` after shrink and
  edit (reviewer fuzz, 0 divergences), so `P2-01` `TruncateFrom` may start on it.
  Parsing is incremental but the per-tick text scans are still O(n), so avoid new
  per-delta string work in phase 2.

## 10. Risks and open decisions

1. **Approval channel (out of scope, `P2-03`)** — no real approval source exists
   today; `ConfirmationRequired` is a delivery failure. Owner decision: ship the
   card with an honest "no approval channel" state and add no backend. A real
   approval channel is out of scope for now and is a follow-up item: it needs a
   command source and a decision call on the agent session contract. Never fake
   an approval.
2. **`ChatEntry` shape** — timestamps and tool state add members to a public
   record in `Modules/Ai`. Add them as optional (defaulted) members; do not
   reorder the positional parameters.
3. **Timers** — thinking clock, header clock and turn timer must collapse into
   as few pane timers as possible and stop on dispose, hide and `Disconnect`.
4. **Virtualization vs. selectable hosts** — a read-only `RichTextBox` per block
   can break recycling and height estimates. Measure a 500-entry transcript
   before `P1-02` is ticked; prefer a selectable host only for text blocks.
5. **Selection vs. drag** — the canvas already handles pointer drag; transcript
   selection must not start a card drag. Check the pointer path in
   `OverviewManager.Pointer.cs` during `P1-01`.
6. **Markdown scope** — no HTML, no third-party parser, no new package unless
   the Architect adds one with a `packages.lock.json` update.
7. **Collapsed card cost** — the chrome renders every frame; cache the summary
   text exactly like `_pills` or smooth zoom will regress.
8. **Chat font size migration** — existing users keep 13 pt; the setting file
   is shared with card/terminal scale, so write it under the same lock.

### Phase 3 review iteration 1 (Reviewer `8d36990`, CHANGES_REQUESTED)

- **Branch**: `agent/agent-ui-phase3-polish` at `2793cc8`, base `main` `0a12e7a`.
- **Verdict**: `CHANGES_REQUESTED`. No Blocker; three Majors:
  1. header state dot had no production caller and read `Idle`;
  2. pop-out/dock did not hand over the composer draft;
  3. Mission Control chat panes never applied the chat font scale.
- Nine Minors were also listed (search/filter interaction, pane shortcuts, send-failure
  status overwrite, hint text, two new build warnings).
- Evidence: build 0 errors / 3 warnings; focused 148/148 pass; full suite 28 failing
  (21 unit, 7 native) against a 29-failure baseline; no phase-3 test in the failure set.

### Phase 3 fix round 1 (Programmer, commit `08066d7`)

- Fixed the three Majors and eight of the nine Minors.
- Build 0 errors, 1 pre-existing warning; focused 149/149 pass.
- Stable full suite: 27 failing (20 unit, 7 native), identical to `main` `0a12e7a`.
- Rereview still `CHANGES_REQUESTED` on two narrower points: dock from a compact card
  expanded the card and re-opened the overlay; the state-dot and creation-time font tests
  did not guard the runtime wiring.

### Phase 3 small follow-up fix round (commit `d6e0950`)

- `DockAgentTerminalOverlay` closes the overlay on a compact card without changing its
  height; expanded cards still collapse.
- `AgentTerminalOverlayHost` now calls the dock delegate instead of `ToggleAgentConsoleDrawer`.
- Added `AgentTerminalOverlayHost_AssignsTheRuntimeStateProvider` and changed the Mission
  Control font test to assert the transcript's rendered `FontSize`.
- Build 0 errors, 1 pre-existing warning; focused 100/100 pass; full suite 28 failing
  (20 unit, 8 native), inside the 27-29 baseline, no phase-3 test in the failure set.
- No host-handover draft test was added; it needs full Mission Control integration and
  was not cheap.

### Phase 3 merge gate (Merger)

- **Approval**: review iteration 1 `CHANGES_REQUESTED`, rereview iteration 2
  `CHANGES_REQUESTED`; the user directed the merge after the small follow-up fix round.
- **Branch check**: `agent/agent-ui-phase3-polish` at `d6e0950`, base `main` `0a12e7a`.
  `main` was still at `0a12e7a` before the merge.
- **Merge**: `25b4685` "Merge branch 'agent/agent-ui-phase3-polish' into main",
  `--no-ff`, parents `0a12e7a` and `d6e0950`, no conflict, not squashed, not pushed,
  no PR.
- **Reports on `main`**: `4b45769` adds only
  `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase3.md` and
  `.agents/reviews/REVIEW_REPORT_agent_ui_upgrade_phase3_rereview.md`. The review
  branches were not merged.
- **Post-merge build**: `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors, 1 warning
  (pre-existing `xUnit2013` in `Tests/Workspace/WorkspaceLinkCandidateTests.cs`).
- **Post-merge suite**: `CanvasDesktop.exe --exit` first, one run at a time:
  `TestResults/run-20261212-201953-28216` — 28 failing (21 unit, 7 native); module
  223/223; dictation 62/62. Baseline `main` `0a12e7a` full run
  `run-20261212-193518-32580` — 27 failing (20 unit, 7 native). The one extra failure
  is `CodexOutputNotifyTests.ResolvesConfigThroughSelectedBatchLauncherWithoutActivatingSession`,
  a known load flake that passes alone; the flaky herdr readiness test did not fail this
  run. No phase-3, chat, pane, summary, overlay, Mission Control or scale test fails.
- **Visual behaviour was not viewed.** `P4-02` remains the manual UX gate.

### Phase 4 merge gate (Merger)

- **Approval**: the owner tested `phase4-visual-fixes` and approved the merge; no new
  review was run. Betterments come in the next round.
- **Branch check**: `phase4-visual-fixes` at `b643c6c`, base `main` `25b4685`. `main` had
  two doc commits on top of that (`4b45769`, `62ba812`).
- **Merge**: `4490b7f` "Merge branch 'phase4-visual-fixes' into main", `--no-ff`, parents
  `62ba812` and `b643c6c`, no conflict, not squashed, not pushed, no PR.
- **Reports on `main`**: `738b1d0` (phase 4), `b9e7197` (re-review) and `e86e5ed` (weak
  model audit). Each commit adds one file and nothing else. No review branch was merged.
- **Build**: `dotnet restore CanvasDesktop.slnx --locked-mode` then
  `dotnet build CanvasDesktop.slnx -c Release --no-restore` — 0 errors, 1 warning
  (pre-existing `xUnit2013`).
- **Suite**: `CanvasDesktop.exe --exit` first, one run at a time:
  `TestResults/run-20261213-172827-17900` — 28 failing (20 unit, 8 native); dictation
  62/62; module 223/223. The baseline is 27 to 29 failing, so this is inside it.
- **Failure set**: the known desktop classes only. The two `AgentCardTests` failures are
  pre-existing at `25b4685`; the new `MissionReport_*` tests pass. No team pod,
  `AgentCardRefactoring` or background-asset test failed this run, and no chat, pane,
  overlay, summary or scale test fails.
- **Cleanup**: 16 worktrees removed, 10 branches deleted (manifest in `P4-04`). Nothing
  was force-removed.
- **Second pass**: `agent/agent-ui-phase1-review` and `agent/phase4-implementation` were
  deleted after the phase 1 report reached `main` (`3c36bf7`). Build clean, focused
  `AgentChatPane` run 72/72 pass.
- **Not viewed**: copy feedback, the fork result, the collapsed card summary and the icon
  glyphs still need a manual look in the running app. They carry into the next round.
