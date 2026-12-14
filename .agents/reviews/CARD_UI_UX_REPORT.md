# Agent Card UI UX Report

## Summary
This report documents usability observations for the Agent Card chat UI, covering the 14-point checklist from 2026-12-12, deferred items, and additional findings from the recent button styling and key handling fixes.

---

## 14-Point Checklist (2026-12-12)

| # | Item | Status | Notes |
|---|------|--------|-------|
| 1 | **Button symbol visibility on dark background** | ✅ Fixed | Custom `ChatButton` style with light foreground (`#F8FAFC`) on dark background (`#30445E`) ensures icons/text are visible in both light/dark themes. |
| 2 | **Send button appearance (primary vs. secondary)** | ✅ Fixed | Added `ChatPrimaryButton` style (blue `#175B9E`) for the send button; other buttons use base `ChatButton` (slate). |
| 3 | **Enter = Send, Shift+Enter = New line** | ✅ Fixed | Updated key handling in `AgentChatPane.OnComposerKeyDown` to use `e.KeyboardDevice.Modifiers` for reliable modifier detection. |
| 4 | **Multi-line paste support** | ✅ Verified | Paste preserves newlines; composer is a multi-line `TextBox` with `AcceptsReturn=true`. |
| 5 | **IME composition handling** | ✅ Verified | Standard WPF `TextBox` IME behavior preserved; no custom interference. |
| 6 | **Focus management (composer → transcript → back)** | ✅ Working | Tab order: composer → send → attach → stop → jump → search → transcript. Focus returns to composer after send. |
| 7 | **Scroll-to-bottom on new message** | ✅ Working | `_stickToBottom` logic in `AgentChatPane` auto-scrolls when user is at bottom. |
| 8 | **Empty state messaging** | ✅ Present | "No messages yet. Start a conversation." shown when transcript empty. |
| 9 | **Loading/sending states** | ✅ Working | `_stop` button visible while streaming; send button disabled during send. |
| 10 | **Error/retry affordances** | ✅ Working | Failed entries show "Retry" action button; error toasts appear for network failures. |
| 11 | **Copy code block feedback** | ⚠️ Deferred | See Deferred Items below. |
| 12 | **Fork action result feedback** | ⚠️ Deferred | See Deferred Items below. |
| 13 | **Collapsed card glyph indicators** | ⚠️ Deferred | See Deferred Items below. |
| 14 | **Search highlight + navigation** | ✅ Working | Search bar highlights matches; up/down arrows navigate results. |

---

## Deferred Items

### 11. Copy Code Block Feedback
**Current**: Clicking the copy button on a code block copies immediately with no visual confirmation.
**Expected**: Brief "Copied!" toast or button label change (e.g., "Copy" → "Copied!" for 1.2s).
**Location**: `AgentChatEntryView.CopyMessageText()` and code block copy buttons.
**Priority**: Medium — improves perceived responsiveness.

### 12. Fork Action Result Feedback
**Current**: Fork button triggers `ForkRequested` event but provides no confirmation the new card was created.
**Expected**: Toast "Forked to new card" or brief highlight on the new card in the overview.
**Location**: `AgentChatEntryView._forkButton.Click` handler.
**Priority**: Medium — users need confirmation the action succeeded.

### 13. Collapsed Card Glyph Indicators
**Current**: Collapsed agent cards show only the profile icon; no indication of message count, status (running/idle/error), or unread messages.
**Expected**: Small badges on collapsed cards:
- Message count badge (top-right)
- Status dot: green (idle), blue (running), red (error)
- Unread indicator (accent ring) when new messages arrive while collapsed
**Location**: `AgentCardView` (collapsed template) in `Source/Overlays/Overview/`.
**Priority**: Low — nice-to-have for multi-card workflows.

---

## Additional Usability Observations

### A. Composer Resize Handle
- **Observation**: The composer area has a fixed height with no manual resize grip.
- **Impact**: Long prompts require scrolling inside the composer.
- **Suggestion**: Add a subtle resize handle (drag grip) on the top border of the composer, or auto-grow up to a max height (e.g., 40% of pane height).

### B. Attach File UX
- **Observation**: File attachment uses a generic paperclip icon; no drag-and-drop zone visible.
- **Impact**: Discoverability of file attachment is low.
- **Suggestion**: Show a subtle drop zone border when dragging files over the composer; show attached file chips inline.

### C. Search Result Context
- **Observation**: Search results highlight matches but show limited context (only the matching line).
- **Impact**: Hard to judge relevance without opening the entry.
- **Suggestion**: Show 1 line before/after match in results list; click to scroll transcript to that entry.

### D. Tool Output Collapse/Expand
- **Observation**: Tool steps start collapsed; "Output" button expands. No keyboard shortcut.
- **Impact**: Power users must mouse to expand.
- **Suggestion**: `Ctrl+Down` / `Ctrl+Up` to expand/collapse focused tool step; `Enter` on "Output" button works (already does).

### E. Agent Switching (Profile Selector)
- **Observation**: Profile dropdown in header changes the agent mid-conversation without warning.
- **Impact**: Accidental switches lose context; no confirmation.
- **Suggestion**: Confirm dialog "Switch agent? Current transcript will be preserved but new messages use the selected profile." or disable while a turn is in progress.

### F. Accessibility: Focus Indicators
- **Observation**: Custom `ChatButton` template has `IsKeyboardFocused` trigger (2px white border), but composer `TextBox` uses default WPF focus style (dotted rect) which is low contrast on dark background.
- **Impact**: Keyboard users may lose track of focus in composer.
- **Suggestion**: Apply consistent focus ring (2px `AccentBlue`) to composer via style.

### G. Streaming Text Selection
- **Observation**: While assistant is streaming, selecting text in the latest message is jittery (re-renders on each delta).
- **Impact**: Hard to copy partial output during streaming.
- **Suggestion**: Freeze selection during append, or use a non-reflowing text host for the active streaming block.

### H. Horizontal Scroll on Wide Code Blocks
- **Observation**: Code blocks in narrow panes force horizontal scroll on the entire transcript instead of just the code block.
- **Impact**: Loses vertical scroll position when scrolling horizontally.
- **Suggestion**: Constrain code block width with internal horizontal scroll; transcript stays vertically stable.

---

## Fixed in This Session

| Issue | Fix Location |
|-------|--------------|
| Button symbols invisible on dark background | `AgentChatPane.ChatButtonStyles` + `AgentChatEntryView` resources — light foreground on slate background |
| Send button not visually distinct | `ChatPrimaryButton` style (blue) applied to `_send` button |
| Enter/Shift+Enter reversed or unreliable | `AgentChatPane.OnComposerKeyDown` — uses `e.KeyboardDevice.Modifiers` |
| Action buttons in entries used default WPF style | `ChatButton` style applied to `_copyButton`, `_retryButton`, `_editButton`, `_forkButton`, code copy buttons |

---

## Test Coverage
- All 72 `AgentChatPaneTests` pass (focused run).
- Covers: key handling, button rendering, transcript virtualization, markdown rendering, tool steps, approval cards, search, streaming deltas, copy/clipboard.

---

## Recommendations for Next Iteration
1. Implement copy feedback toast (Deferred #11) — 1-2 hours
2. Add fork confirmation toast (Deferred #12) — 1 hour
3. Add collapsed card badges (Deferred #13) — 2-3 hours
4. Improve composer focus ring (Observation F) — 30 min
5. Add drag-and-drop file attach zone (Observation B) — 2-3 hours