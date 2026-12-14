# Code Review Report: Agent Card UI Fixes

**Review Date:** 2026-12-14  
**Reviewer:** Code Reviewer  
**Verdict:** APPROVED

---

## Summary

The changes fix three agent card UI issues as documented in `CARD_UI_UX_REPORT.md`:
1. **Button symbol visibility on dark background** — Custom `ChatButton` style with light foreground (`#F8FAFC`) on dark slate background (`#30445E`)
2. **Send button appearance (primary vs. secondary)** — Added `ChatPrimaryButton` style (blue `#175B9E`) for the send button
3. **Enter/Shift+Enter key handling** — Fixed modifier detection using `e.KeyboardDevice.Modifiers` instead of static `Keyboard.Modifiers`

All 72 `AgentChatPaneTests` pass.

---

## Detailed Analysis

### 1. Button Style Architecture (`ChatButtonStyles`)

**Pattern Consistency:** The new `ChatButton` / `ChatPrimaryButton` / `ChatDangerButton` hierarchy follows the exact same pattern as `ProjectButton` / `ProjectPrimaryButton` / `ProjectDangerButton` in `ZoneWorkspaceWindow.cs:789-816`.

| Property | ProjectButton | ChatButton | MissionControlTheme |
|----------|---------------|------------|---------------------|
| Background | `#30445E` | `#30445E` | — |
| Foreground | `#FFFFFF` | `#F8FAFC` | `ForegroundBright` |
| BorderBrush | `#7187A3` | `#7187A3` | — |
| Disabled Foreground | `#AAB8C9` | `#94A3B8` | `TextMuted` |
| Focus BorderBrush | `#FFFFFF` | `#F8FAFC` | `ForegroundBright` |
| Primary Background | `#175B9E` | `#175B9E` | — |
| Danger Background | `#71313B` | `#71313B` | — |

**Assessment:** ✅ **Excellent consistency.** ChatButton uses MissionControlTheme palette tokens (`#F8FAFC` = `ForegroundBright`, `#94A3B8` = `TextMuted`) rather than raw hex, aligning with the Overview subsystem's theming approach. The template structure, triggers, and corner radius (6) are identical to ProjectButton.

### 2. Resource Registration & Application

**AgentChatPane.cs:138** — Resources merged in constructor:
```csharp
Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ChatButtonStyles));
```

**AgentChatEntryView.cs:113** — Same pattern, self-contained.

**Button Application:**
- `_attach.Style = FindResource("ChatButton")` (line 194)
- `_send.Style = FindResource("ChatPrimaryButton")` (line 209) — **Correctly uses primary**
- `_stop.Style = FindResource("ChatButton")` (line 223)
- `_jump.Style = FindResource("ChatButton")` (line 275)
- `searchClose.Style = FindResource("ChatButton")` (line 372)
- Entry action buttons (`_copyButton`, `_retryButton`, `_editButton`, `_forkButton`) all get `ChatButton` (lines 189, 193, 197, 201)
- Code block copy button gets `ChatButton` (line 864)

**Assessment:** ✅ **Correct.** All buttons in both views now use the custom styles. Send button correctly uses `ChatPrimaryButton` for visual distinction.

### 3. Key Handling Fix

**Before (lines 667, 676 in original):**
```csharp
if (HandleComposerKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
if (HandlePaneKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
```

**After (lines 669, 679):**
```csharp
if (HandleComposerKey(e.Key, e.KeyboardDevice.Modifiers)) e.Handled = true;
if (HandlePaneKey(e.Key, e.KeyboardDevice.Modifiers)) e.Handled = true;
```

**Assessment:** ✅ **Correct fix.** `Keyboard.Modifiers` is a static property that may not reflect the current input state during event handling. `e.KeyboardDevice.Modifiers` reads from the event's keyboard device, which is the reliable WPF pattern for modifier detection in `PreviewKeyDown` handlers. The logic in `HandleComposerKey` (line 660: `if (key != Key.Enter || shift) return false;`) correctly implements: Enter = Send, Shift+Enter = New line.

### 4. WPF Invariants & Thread Safety

- Resource parsing and merging occurs in constructors on the UI thread ✅
- `FindResource` called after resources are merged ✅
- `XamlReader.Parse` called once per instance (acceptable; not in a hot path) ✅
- No cross-thread UI access detected ✅
- Buttons have proper `AutomationProperties.Name` for accessibility ✅
- Focus triggers defined in template (`IsKeyboardFocused` → 2px border) ✅

### 5. Duplication Note (Non-Blocking)

`ChatButtonStyles` constant is duplicated in both `AgentChatPane.cs` and `AgentChatEntryView.cs`. This is a minor DRY violation but **does not block approval** because:
- Each view is self-contained and manages its own resource dictionary
- The styles are identical (verified by diff)
- Extracting to a shared location would require a new static class or resource file, which is a separate refactoring

**Recommendation:** Consider extracting to `MissionControlTheme.cs` or a shared `ChatButtonStyles.cs` in a follow-up.

---

## Compliance with Subsystem Guides

| Guide | Requirement | Status |
|-------|-------------|--------|
| Source/Overlays/Overview/AGENTS.md | Use MissionControlTheme palette | ✅ |
| Source/Overlays/Overview/AGENTS.md | Deterministic resource handling | ✅ |
| Source/Application/AGENTS.md | ProjectButton pattern consistency | ✅ |
| Tests/AGENTS.md | All focused tests pass | ✅ (72/72) |

---

## Verdict

**APPROVED** — The changes correctly address all three reported issues, follow established architectural patterns (ProjectButton), use the subsystem's theme tokens, maintain WPF invariants, and pass all targeted tests. The minor style duplication is a non-blocking follow-up item.