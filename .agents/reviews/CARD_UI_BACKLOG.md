## Composer Focus Ring

**What**: The composer `TextBox` uses the default WPF focus style (dotted rectangle) which is low contrast on dark backgrounds, making keyboard focus hard to see.

**Where**: `Source/Application/AgentChatPane.xaml` — composer `TextBox` style/resources.

**Size**: Small — only a style setter for `FocusVisualStyle` or a custom `ControlTemplate` with a 2px `AccentBlue` border; no new controls or state.

**Risk**: Low — purely visual; must verify contrast in both light and dark themes and that it doesn't conflict with existing `ChatButton` focus styles.

**Prompt**: In `Source/Application/AgentChatPane.xaml`, add a `Style` targeting `TextBox` (keyed as `ComposerTextBoxStyle`) that sets `FocusVisualStyle` to a custom `ControlTemplate` drawing a 2px `AccentBlue` (`#175B9E`) border with 2px corner radius. Copy the focus ring approach from `ChatButton`’s `IsKeyboardFocused` trigger in the same file. Leave the composer’s `AcceptsReturn`, `TextWrapping`, and binding logic untouched. Verify the ring appears on Tab focus in both light and dark themes and does not clip at the composer’s top border.

---

## Copy Code Block Feedback

**What**: Clicking the copy button on a code block copies immediately with no visual confirmation that the action succeeded.

**Where**: `Source/Overlays/Overview/AgentChatEntryView.xaml.cs` — `CopyMessageText()` and the code block copy button click handlers.

**Size**: Small — adds a transient "Copied!" label change or toast using existing `ToastService`; no new controls or persistent state.

**Risk**: Low — UI-only feedback; must ensure the toast/label reverts after ~1.2s even if the user clicks rapidly, and that it doesn't interfere with clipboard operations.

**Prompt**: In `AgentChatEntryView.xaml.cs`, modify the code block copy button click handler to show a brief "Copied!" confirmation. Use the existing `ToastService.Show("Copied!", ToastType.Success, TimeSpan.FromSeconds(1.2))` pattern used elsewhere in the overlay. Alternatively, if a toast feels heavy, toggle the button’s `Content` from "Copy" to "Copied!" for 1.2s via a `DispatcherTimer`, then restore. Leave the actual `Clipboard.SetText` call and markdown parsing unchanged. Verify rapid clicks don’t queue multiple toasts or leave the button stuck in "Copied!" state.

---

## Search Result Context

**What**: Search results highlight matches but show only the matching line, making it hard to judge relevance without opening the entry.

**Where**: `Source/Overlays/Overview/AgentChatPane.xaml` — search results `ListView` item template and `Source/Overlays/Overview/AgentChatPane.xaml.cs` — search query logic.

**Size**: Medium — requires expanding the result item template to show 1 line before/after the match and updating the search query to capture context lines; modifies existing virtualization but adds no new controls.

**Risk**: Medium — changes the search result data shape and virtualization; must verify performance with large transcripts and that clicking a result still scrolls the transcript to the correct entry.

**Prompt**: In `AgentChatPane.xaml.cs`, update the search method to return `SearchResult` objects containing `BeforeContext`, `MatchLine`, and `AfterContext` strings (1 line each). In `AgentChatPane.xaml`, expand the `ListView.ItemTemplate` for search results to display all three lines with the match highlighted in `MatchLine`. Copy the highlight style from the existing `TextBlock` in the transcript entry. Leave the transcript scrolling logic (`ScrollToEntry`) and virtualizing panel unchanged. Verify search remains fast on 10k+ message transcripts and that keyboard navigation (up/down) still works.

---

## Tool Output Collapse/Expand Keyboard Shortcuts

**What**: Tool steps start collapsed; users must mouse-click "Output" to expand, with no keyboard shortcut for power users.

**Where**: `Source/Overlays/Overview/AgentChatEntryView.xaml` — tool step expander template and `Source/Overlays/Overview/AgentChatEntryView.xaml.cs` — key handling.

**Size**: Small — adds `KeyDown` handling for `Ctrl+Down`/`Ctrl+Up` on focused tool step; reuses existing expand/collapse logic.

**Risk**: Low — input handling only; must ensure shortcuts don’t conflict with composer or global shortcuts and that focus stays on the tool step after toggle.

**Prompt**: In `AgentChatEntryView.xaml.cs`, add a `PreviewKeyDown` handler on the tool step `Expander` (or its header) that detects `Ctrl+Down` to expand and `Ctrl+Up` to collapse the focused step. Reuse the existing `IsExpanded` toggle logic triggered by the "Output" button. Leave the expander’s visual template, animation, and mouse behavior untouched. Verify `Ctrl+Down`/`Ctrl+Up` work when a tool step header has focus, and that they don’t fire when the composer or transcript has focus.

---

## Agent Switch Confirmation

**What**: The profile dropdown in the header changes the agent mid-conversation without warning, risking accidental context loss.

**Where**: `Source/Application/AgentChatPane.xaml` — profile `ComboBox` selection change handler and `Source/Application/AgentChatPane.xaml.cs` — `OnProfileChanged`.

**Size**: Small — inserts a confirmation dialog before committing the profile switch; no new persistent state.

**Risk**: Low — adds a modal dialog; must ensure it doesn’t block streaming or background operations and that "Cancel" truly reverts the `ComboBox` selection.

**Prompt**: In `AgentChatPane.xaml.cs`, modify `OnProfileChanged` to show a `MessageBox` (or custom `ConfirmDialog` if one exists in `Source/Application/`) with "Switch agent? Current transcript will be preserved but new messages use the selected profile." Only apply the new profile on "Yes"; on "No", revert the `ComboBox` `SelectedItem` to the previous profile without re-triggering the handler. Leave the transcript preservation logic and profile loading unchanged. Verify rapid profile clicks don’t stack dialogs and that switching during an active streaming turn is either blocked or confirmed safely.

---

## Composer Resize Handle

**What**: The composer area has a fixed height with no manual resize grip, forcing scrolling for long prompts.

**Where**: `Source/Application/AgentChatPane.xaml` — composer border/grid layout and `Source/Application/AgentChatPane.xaml.cs` — layout logic.

**Size**: Large — introduces a new `Thumb`/`GridSplitter` control for drag resizing, adds max-height clamping (40% of pane), and persists the height setting; new control + new persisted state.

**Risk**: Medium — layout changes can break virtualization or cause clipping; must verify the resize handle works at all pane widths, doesn’t overlap the attach/send buttons, and persists correctly across sessions.

**Prompt**: In `AgentChatPane.xaml`, wrap the composer `TextBox` in a `Grid` with a top `GridSplitter` (height 4px, `VerticalAlignment=Top`, `Cursor=SizeNS`, subtle grip glyph). Bind the composer row’s `MaxHeight` to `ActualHeight * 0.4` of the chat pane. In `AgentChatPane.xaml.cs`, persist the composer height to `SettingsStore` on drag completion and restore on load. Copy the `GridSplitter` styling from `Source/Overlays/Overview/` if a similar splitter exists there. Leave the composer’s `AcceptsReturn`, `TextWrapping`, and focus behavior untouched. Verify the handle appears only on hover, drag clamps at min/max, and height persists across app restarts.

---

## Attach File UX

**What**: File attachment uses a generic paperclip icon with no drag-and-drop zone or attached file chips, making discoverability low.

**Where**: `Source/Application/AgentChatPane.xaml` — attach button and composer area; `Source/Application/AgentChatPane.xaml.cs` — `_attachButton_Click` and drop handlers.

**Size**: Large — adds a drag-and-drop overlay zone, file chip `ItemsControl` inline in the composer, and drop event handling; new controls + new transient state (attached files list).

**Risk**: Medium — drag-drop can interfere with composer text selection; must verify file chips don’t break `TextBox` layout, drop zone appears only on drag-over, and attached files are cleared on send.

**Prompt**: In `AgentChatPane.xaml`, add a `Border` drop zone (`AllowDrop=True`, dashed `AccentBlue` border, "Drop files here" text) that overlays the composer when `DragEnter` fires with files. Add an `ItemsControl` below the `TextBox` (inside the same `Grid` row) bound to `AttachedFiles` collection, rendering each as a `Chip` with filename, size, and remove button. In `AgentChatPane.xaml.cs`, implement `DragEnter`/`DragLeave`/`Drop` to populate `AttachedFiles`, and clear it in `SendMessageAsync`. Copy the `Chip` style from `Source/Application/Common/` if available, else mimic `ChatButton`’s slate background. Leave the existing `_attachButton_Click` (file picker) as a fallback. Verify drag-drop works for multiple files, chips don’t widen the composer beyond pane width, and files are sent with the message.

---

## Streaming Text Selection Stability

**What**: While the assistant is streaming, selecting text in the latest message is jittery because the transcript re-renders on each delta.

**Where**: `Source/Overlays/Overview/AgentChatEntryView.xaml` — streaming message `TextBlock`/`RichTextBox` host and `Source/Overlays/Overview/AgentChatEntryView.xaml.cs` — `AppendStreamingDelta`.

**Size**: Large — requires a non-reflowing text host (e.g., a `RichTextBox` with frozen paragraphs or a custom `TextBlock` that appends without layout invalidation) or a selection-freeze mechanism during append; new control or significant rewrite of streaming render path.

**Risk**: High — core streaming UX; changes can break markdown rendering, virtualization, or scroll-to-bottom. Must verify selection works mid-stream, copy captures selected text, and performance doesn’t degrade on long responses.

**Prompt**: In `AgentChatEntryView.xaml.cs`, refactor `AppendStreamingDelta` to use a `RichTextBox` with `IsReadOnly=True` and `Document` containing a single `Paragraph` that appends `Run`s for each delta, avoiding full `TextBlock` text replacement. Alternatively, implement a `FreezeSelection` scope that saves/restores `Selection.Start/End` around each append. Copy the markdown-to-`Run` conversion from the existing `RenderMarkdown` method. Leave the transcript virtualization, scroll-to-bottom (`_stickToBottom`), and tool step rendering untouched. Verify selection persists across deltas, `Ctrl+C` copies the selected fragment, and 10k+ token streams don’t lag.

---

## Horizontal Scroll on Wide Code Blocks

**What**: Code blocks in narrow panes force horizontal scroll on the entire transcript instead of just the code block, losing vertical scroll position.

**Where**: `Source/Overlays/Overview/AgentChatEntryView.xaml` — code block `ScrollViewer`/`Border` template in the markdown render output.

**Size**: Medium — constrains code block width with `MaxWidth` and internal `ScrollViewer.HorizontalScrollBarVisibility=Auto`; modifies existing template, no new controls.

**Risk**: Medium — affects markdown rendering layout; must verify code blocks don’t expand beyond pane width, internal scroll works with touch/mouse wheel, and vertical transcript scroll remains stable.

**Prompt**: In `AgentChatEntryView.xaml`, locate the `CodeBlock` template (or the `ScrollViewer` wrapping `<pre><code>` in the markdown renderer). Set `MaxWidth` to `ActualWidth` of the chat pane (bind via `RelativeSource AncestorType=ScrollViewer` for the transcript) and ensure the inner `ScrollViewer` has `HorizontalScrollBarVisibility=Auto` and `VerticalScrollBarVisibility=Disabled`. Copy the scrollbar styling from the transcript’s `ScrollViewer` in `AgentChatPane.xaml`. Leave the markdown parser, syntax highlighting, and copy button untouched. Verify a 200-char line in a 400px pane shows internal horizontal scroll only, and vertical scroll position doesn’t jump when scrolling the code block horizontally.

---

## Collapsed Card Glyph Indicators

**What**: Collapsed agent cards show no message count, status dot, or unread ring, forcing users to expand every card to check activity.

**Where**: `Source/Application/AgentCard.xaml` — collapsed card template; `Source/Application/AgentCard.xaml.cs` — card state and binding.

**Size**: Medium — adds three lightweight glyphs (count badge, status dot, unread ring) to the collapsed template and binds them to existing `AgentCardViewModel` properties; no new services or persistent state.

**Risk**: Low — purely visual additions to an existing template; must verify glyphs don't overflow at minimum card width, status dot color mapping matches expanded card, and unread ring clears on card expansion.

**Prompt**: In `AgentCard.xaml`, extend the collapsed `ControlTemplate` (triggered by `IsExpanded=False`) to include a `StackPanel` in the header row showing: (1) a message count badge (`TextBlock` bound to `MessageCount`, visibility collapsed when zero), (2) a status `Ellipse` (4px) bound to `AgentStatus` with color converter matching the expanded card's `StatusColor` logic, and (3) an unread ring (`Border` with `CornerRadius=8`, `BorderBrush=AccentBlue`, `BorderThickness=2`) bound to `HasUnreadMessages` visibility. Copy the `StatusToColorConverter` and badge styling from the expanded card template. Leave the expand/collapse animation, drag handle, and context menu untouched. Verify at 240px card width all three glyphs remain legible, status dot updates live when agent goes busy/idle, and unread ring disappears immediately on expand.

---

(End of file)