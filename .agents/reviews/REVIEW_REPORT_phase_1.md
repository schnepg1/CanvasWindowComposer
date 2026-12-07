# Code Review Report — Agent Card Refactoring and Plug Foundation

| Review field | Result |
| --- | --- |
| Task | Agent Card Plugs, Phase 1 |
| Branch | `gent/phase1-refactoring` |
| Iteration | 1 |
| Reviewed head | `54819363681a2b0b308a1139de607e91191feec8` |
| Reviewed base | `bdc7ef9bd45e213c19793cba6a7aa9458cb7bf33` |
| Verdict | **APPROVED** |

## Summary

Phase 1 meets the amended acceptance criteria for commit `54819363681a2b0b308a1139de607e91191feec8`. The Architect accepted the five matching native baseline failures and approved keeping the four extracted Agent Card files directly under `Source/Overlays/Overview/`. Both review findings are resolved. The latest recorded runs passed 136 focused and 2,042 non-native cases. The native phase recorded 299 passes and the five accepted failures. [Architecture plan §1.5](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#15-implementierungsfreigabe-und-native-baseline-ausnahme) · [Architect disposition](../specs/archive/ARCHITECT_REVIEW_phase_1.md#implementation-review-disposition)

The requested base `dc7ef9` did not resolve locally. The reviewed head's direct parent is `bdc7ef9`, which added the approved plan and architect approval. I reviewed that parent-to-head diff. The worktree was clean at the start and `git diff --check` reported no whitespace errors. This was a source and test-artifact review with no build or test rerun.

## Findings

| Original severity | Finding | Disposition |
| --- | --- | --- |
| **Major** | Five recorded native failures prevented acceptance under the original clean full-suite criterion. | **Resolved.** The Architect amended the gate for the reviewed commit to accept only the five documented native failure signatures. Both full native runs match the filtered baseline on all five cases, and the focused and non-native results are clean. The raw native outcome remains `Failed`. [Amended gate](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#15-implementierungsfreigabe-und-native-baseline-ausnahme) · [Architect disposition](../specs/archive/ARCHITECT_REVIEW_phase_1.md#implementation-review-disposition) |
| Minor | The four extracted files were placed directly under `Source/Overlays/Overview/`, whereas the original plan specified an `AgentCards/` subdirectory. | **Resolved.** The Architect approved that location for `AgentCardController.cs`, `AgentCardLayout.cs`, `AgentCardChromeRenderer.cs`, and `AgentSatellitePillRenderer.cs`. The amended plan uses those paths. [Approved file placement](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#15-implementierungsfreigabe-und-native-baseline-ausnahme) |

## Section 5 checklist

| Step | Assessment | Evidence |
| --- | --- | --- |
| 1. Immutable model and version-1 persistence | **Met** | Optional `AgentPlugs` is omitted when null. The shared card predicate and slot validation enforce ownership, at most four unique defined kinds, non-null entries, finite points, and a positive finite radius at most 100,000. The tests cover inventory cards, legacy JSON, populated round-trip, backup recovery, defensive copying, and no-op history. [Model](../../Modules/CanvasView/AgentCards/AgentPlugModels.cs#L16) · [Validation](../../Modules/CanvasView/Annotations.cs#L130) · [Tests](../../Tests/AgentCardRefactoringTests.cs#L14) |
| 2. Shared control layout and DPI fix | **Met** | The header starts at 160×50 DIPs. The telemetry, environment, toggle, and drawer height gates are 75, 105, 135, and 180 DIPs. Rendering and picking use the same rectangles. The click handler converts `pointer.Position` with `pointer.View.LocalToDip(pointer.Position)` before testing them. [Layout](../../Source/Overlays/Overview/AgentCardLayout.cs#L16) · [Picking](../../Source/Overlays/Overview/AgentCardController.cs#L33) · [Disjointness test](../../Tests/AgentCardRefactoringTests.cs#L159) |
| 3. Renderer extraction | **Met** | The layer projects each card once, culls below 6×4 DIPs and outside the viewport, and selects the pill at world height ≤60. STA drawing coverage includes normal chrome, mini preview, compact pill, and the scaled-DPI monitor case. [Layer](../../Source/Overlays/Overview/MissionCardLayer.cs#L38) · [STA rendering tests](../../Tests/AgentCardRefactoringTests.cs#L305) |
| 4. Controller and host adapters | **Met** | Query filters on desktop, overview mode, startup intro, inventory and card eligibility. Picking selects the last eligible world hit after the 6×4 DIP check. Avatar cycling uses the current session manager and updates default titles. Menu selection edits only the role. Expand checks in-place 280×140 against the container and obstacles before invoking the planner. Spawn inherits role and folder by default. The card or parent ID is excluded from obstacles as applicable, and collapse invokes host teardown before editing bounds. The host retains save, visual refresh, dialogs, polling, camera and window ownership. [Controller](../../Source/Overlays/Overview/AgentCardController.cs#L18) · [Host adapters](../../Source/Overlays/Overview/OverviewManager.Missions.cs#L577) · [Controller verification](../../Tests/AgentCardRefactoringTests.cs#L192) |
| 5. Focused and full verification | **Met under §1.5** | All 14 new test cases passed within the 136-case focused run. The non-native phase passed 2,042 cases. The full run ended with 299 native passes and exactly the five failures accepted by the Architect. [Focused artifacts](../../TestResults/run-20261120-000627-42648/filtered/) · [Full-run artifacts](../../TestResults/run-20261120-000750-56836/) · [Native exception](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#15-implementierungsfreigabe-und-native-baseline-ausnahme) |

## Technical audit

### Document immutability, persistence and history

Each slot contains immutable values. The state copies the incoming immutable-array buffer on construction and when assigning `Slots` via an init accessor. Null, default, and empty arrays normalize to the same zero-slot state. Equality includes `Expanded` and all slot values, ordered by kind, and hashing uses the same ordering. The tests mutate the input buffer after committing an edit and prove that undo restores the original values. Equivalent updates through `Put`, `Update`, and `ApplyBatch` leave the revision and redo entry intact. `ApplyDerivedChange` also compares the resulting sequence before mutation. [State model](../../Modules/CanvasView/AgentCards/AgentPlugModels.cs#L7) · [Document edits](../../Modules/CanvasView/Annotations.cs#L166) · [Equality and history tests](../../Tests/AgentCardRefactoringTests.cs#L109)

The file format remains version 1. The test uses a legacy fixture without `AgentPlugs`, saves it without the property, round-trips a populated inventory card, and invalidates the primary radius to verify recovery from the backup. The revised z-order validation checks the final item before recording history, so a public `SendToBack` call cannot store a background annotation carrying plug state. Normal annotation selection and editing already exclude items with an agent task ID. [Persistence](../../Source/Overlays/Overview/AnnotationPersistence.cs#L8) · [Z-order transaction](../../Modules/CanvasView/Annotations.cs#L265) · [Annotation tool](../../Modules/CanvasView/AnnotationCanvasTool.cs#L27) · [Persistence tests](../../Tests/AgentCardRefactoringTests.cs#L14)

### WPF Dispatcher and STA safety

The shared mission palette freezes its solid brushes at construction. The renderer freezes its shared brushes and pens before use. The telemetry badge uses a VisualBrush around a live WPF visual. Its cache belongs to the renderer instance and runs on the overview UI dispatcher, which draws all monitor passes through `OnRender`. The profile context-menu callback is posted with the pass's `BeginInvoke`. The earlier focused TRX captured a cross-dispatcher exception in `SolidColorBrush.Color` from the prompt dialog palette test. The same test passes in the later focused and non-native runs. [Palette](../../Source/Overlays/Overview/MissionControlTheme.cs#L9) · [Drawing helpers](../../Source/Overlays/Overview/AgentCardChromeRenderer.cs#L195) · [Telemetry visual](../../Source/Overlays/Overview/TelemetryStatusPill.cs#L42) · [WPF render path](../../Source/Overlays/Overview/OverviewAnnotationSurface.cs#L143) · [Menu dispatch](../../Source/Overlays/Overview/OverviewManager.WindowMenus.cs#L173) · [Earlier focused run](../../TestResults/run-20261119-235538-58548/filtered/)

### Win32 ownership and teardown

The diff adds no hook, HWND allocation, P/Invoke, DWM thumbnail, or Direct3D resource. On card collapse the controller invokes the host callback before calling `Update`. The host removes the overlay from its active map, unregisters it from `CanvasLayerCoordinator`, and disposes it. Existing teardown stops the resize timer, unsubscribes status callbacks, disposes the terminal pane and its WebView, and closes the WPF window. The host checks the owner's WinForms handle and uses the established `WindowInteropHelper` ownership path. The callback-order test observes the original bounds during teardown and the existing terminal tests exercise ownership, placement, and disposal. [Collapse](../../Source/Overlays/Overview/AgentCardController.cs#L96) · [Host window lifecycle](../../Source/Overlays/Overview/OverviewManager.Missions.cs#L425) · [Z-order registration](../../Source/Overlays/Overview/OverviewManager.Missions.cs#L518) · [Window interop and disposal](../../Source/Overlays/Overview/AgentTerminalOverlayWindow.cs#L433) · [Pane disposal](../../Source/Overlays/Overview/AgentTerminalPane.cs#L373) · [Terminal tests](../../Tests/AgentTerminalOverlayTests.cs#L205)

### Layout and DPI

At the minimum header width, the title clears Start/Stop by 8 DIPs and Start/Stop clears Close by 4 DIPs. The environment row ends at y=94 relative to the top and the toggle first appears at y=101. When the drawn drawer and toggle are both visible, the drawer ends 10 DIPs above the toggle. The disjointness test checks containment and pairwise intersections across 104 sizes. The STA test checks drawn bounds and invokes each matching control at 100% DPI and 150% DPI with monitor X = −1920. The pointer producer retains WinForms monitor-local pixels, so `LocalToDip` divides by the DPI scale with the monitor origin already accounted for by the world-to-local projection. [Layout](../../Source/Overlays/Overview/AgentCardLayout.cs#L16) · [Pointer construction](../../Source/Overlays/Overview/OverviewManager.Tools.cs#L35) · [Coordinate transforms](../../Modules/CanvasView/CanvasViewTransform.cs#L38) · [Geometry and DPI tests](../../Tests/AgentCardRefactoringTests.cs#L159)

The disjointness guarantee covers the canvas drawing and its hit rectangles. The approved plan retains the native overlay's separate world-space geometry. At zoom 1 and 150% DPI, a 340-world-unit open card has a native drawer bottom about 198.7 DIPs below the card top and a canvas toggle beginning about 192.7 DIPs below it. The existing native placement can therefore cover the top 6 DIPs of the toggle where their widths overlap. This follows from the retained geometry and predates the extraction. The scaled-DPI drawing test exercises a DrawingVisual and synthetic input. The terminal placement tests exercise the native placement calculation independently. [World-space drawer](../../Source/Overlays/Overview/AgentCardLayout.cs#L39) · [Terminal placement](../../Source/Overlays/Overview/AgentTerminalOverlayWindow.cs#L287) · [Drawing test](../../Tests/AgentCardRefactoringTests.cs#L305) · [Terminal DPI test](../../Tests/AgentTerminalOverlayTests.cs#L69)

## Test evidence and native baseline

| Evidence | Passed | Failed | What the artifacts establish |
| --- | ---: | ---: | --- |
| [Focused Release run](../../TestResults/run-20261120-000627-42648/filtered/) | **136** | 0 | 131 desktop and 5 AI cases. All 14 Phase 1 refactoring cases appear and pass, including both DPI theory rows. |
| [Full Release run, non-native phase](../../TestResults/run-20261120-000750-56836/unit/) | **2,042** | 0 | 1,895 desktop, 105 AI, and 42 dictation cases. |
| [Full Release run, native phase](../../TestResults/run-20261120-000750-56836/native/) | **299** | **5** | 304 executed, TRX outcome `Failed`. The [earlier full native run](../../TestResults/run-20261119-235805-15380/native/) reported the same totals and failing cases. |
| [Filtered native baseline](../../TestResults/phase1-native-baseline/filtered/) | 0 | **5** | The five rerun cases reproduce the branch's failures. |

Each accepted failure below has the same test case name, error message, and first test-source frame and line across the two native branch runs and the targeted baseline. The baseline TRX points to the separate `phase1-native-baseline-fe8ddf0d` checkout. Its metadata lacks the source commit. The Architect based the exception on the matching signatures recorded in these artifacts. [Latest native TRX](../../TestResults/run-20261120-000750-56836/native/ESCEHA_DESKTOP-MROPOJ2_2026-11-20_00_08_33_net10.0.trx) · [Baseline TRX](../../TestResults/phase1-native-baseline/filtered/ESCEHA_DESKTOP-MROPOJ2_2026-11-20_00_02_23_net10.0.trx) · [Architect disposition](../specs/archive/ARCHITECT_REVIEW_phase_1.md#implementation-review-disposition)

| Case | Matching failure |
| --- | --- |
| `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement`, `keyboard: false` | `InvalidOperationException` for an empty nullable at [line 143](../../Tests/WebResourcePlacementNativeTests.cs#L143). |
| `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement`, `keyboard: true` | Same error at [line 143](../../Tests/WebResourcePlacementNativeTests.cs#L143). |
| `OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership` | Expected `Hidden`, actual `Zooming` at [line 30](../../Tests/OverviewToolIntegrationTests.cs#L30). |
| `ShapeEditorTests.ShapeEditorUIAllowsStylingDepthAndDimensions` | `InvalidOperationException` because the sequence has no matching element at [line 127](../../Tests/ShapeEditorTests.cs#L127). |
| `OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp` | Expected zoom 1, actual about 0.9 at [line 288](../../Tests/OverviewWindowInteractionIntegrationTests.cs#L288). |

The `filtered`, `unit`, and `native` artifact directories match the serialized runner's output layout. The TRX files establish outcomes. The exact runner command, mutex acquisition, locked restore and build commands, and tested Git SHAs were unavailable in the supplied artifacts. The full-run native phase would cause the runner to exit with code 1. [Runner](../../Tools/Run-Tests.ps1#L39)

## Recommendation

Phase 1 at `54819363681a2b0b308a1139de607e91191feec8` is cleared for the Merger stage under the amended acceptance criteria. The native exception covers only the five documented signatures. [Acceptance criteria](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#5-programmer-checkliste-für-phase-1)
