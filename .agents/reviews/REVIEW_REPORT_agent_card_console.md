# Code Review Report

- **Task ID** `agent_card_console`
- **Branch** `agent/agent_card_console` at `6ecbe21` against `main` at `a7f3395`
- **Iteration** 2
- **Verdict** CHANGES_REQUESTED

## Summary

The updated footprint gives a default card enough room for the console through 200% DPI. Restoration assertions now check actual visibility and the clock. The revised chrome and deterministic test setup address the first review’s rendering failures. A manually widened card can still get stuck with an invisible console.

## Findings

| Severity | File | Line | Issue description | Recommended action |
| --- | --- | --- | --- | --- |
| Major | Source/Overlays/Overview/TerminalPlacement.cs | 27–36 | At 100% DPI and default card scale a manually resized 600 × 140 card expands to 600 × 340. Its scale is 600 / 280, requiring at least 385.72 DIPs to create a drawer. TerminalDrawerRect returns null so the height correction is skipped. KeepsTerminalDrawer also returns false, making each subsequent toggle attempt the same failed open. | First ensure the height reaches the drawer threshold for the chosen width in both world and projected units. Then measure and reserve the minimum usable area. Cover 600 and 900 unit widths at 100% and 125% with assertions for both KeepsTerminalDrawer and VisibleDrawer. |

## Test Verification Assessment

- Filtered run `run-20261225-192736-2972` passed 203 of 203. The prior Fast run had 11 failures. The full Fast rerun has not been verified.
- Serialized desktop run `run-20261225-192816-44896` was in progress at review. The reviewer performed no builds, test execution or interaction with the app.
- Diff whitespace checks passed. The added thread-local WPF resource cache respects dispatcher ownership. No new hooks, threading hazards or committed build products were found.

## Recommendation and Next Step

Correct wide-card expansion, exercise the new cases and confirm desktop results before integration.

## Iteration 3 — self-review of 61ab779

**Verdict** APPROVED for local integration. After the separate reviewers reached their usage limit, the final review was performed in the main session. The previous request is resolved. Wide drawers now meet both the world and projected thresholds before layout. The 600 and 900 unit cases both pass at 100% and 125%. On the dispatcher, explicit Show and Hide synchronize the WPF window with the canvas and preserve the existing coordinator and ownership model. The click test uses the drawn avatar bounds. The device rounding check verifies both the exact projected edge and the physical half-pixel tolerance. Checked changed paths and whitespace against local main c7582b3. No new native hooks or unowned windows.

Release build passed. 203 focused tests passed on iteration 2. On iteration 3, 235 of 236 selected checks passed together. The native peek foreground interaction failed twice in groups and passed in isolation in peek-alone.log. All card and terminal checks passed in both runs. Full suite outside scope.
