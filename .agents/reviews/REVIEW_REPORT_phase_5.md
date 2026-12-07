# Code Review Report — Phase 5 Context Radius and Frozen JSON

| Review item | Value |
| --- | --- |
| Task ID | Agent Card Plugs, Phase 5 |
| Branch | `agent/phase5-context-radius` |
| Iteration | 2 |
| Base | `9a0348b` on `agent_card_plugs_refactoring` |
| Reviewed commits | `2d50208`, `789f3f5`, `0ef794e` |
| Iteration 2 diff | `789f3f5..0ef794e` |
| Verdict | `APPROVED` |

## Summary

Commit `0ef794e` resolves both major findings from iteration 1. Enter held before opening the radius editor requires a release and fresh press to confirm. A captured child whose immediate parent is in inventory has no parent ID in the snapshot, even when its grandparent is captured. Both regression tests passed in the focused and full Release runs. The five remaining native failures match the documented baseline. [Architecture plan §4.5](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#45-phase-5-kontext-radius-modal-lupe--gefrorener-json-kontext-snapshot) · [Programmer checklist §9](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#9-programmer-checkliste-für-phase-5) · [Phase 5 Architect planning approval](../specs/archive/ARCHITECT_REVIEW_phase_5.md)

## Findings and resolutions

| Severity and status | File and line | Resolution | Regression evidence |
| --- | --- | --- | --- |
| Major, resolved | [OverviewOverlay.cs:301](../../Source/Overlays/Overview/OverviewOverlay.cs#L301) · [OverviewManager.AgentContext.cs:231](../../Source/Overlays/Overview/OverviewManager.AgentContext.cs#L231) | The WinForms pass carries bit 30 of the native Enter keydown through synchronous key dispatch and restores the previous message state in `finally`. The modal gate requires a first press and a clear previous-state bit. A repeat is therefore consumed even when its initial keydown preceded the session or the per-key set was cleared by focus loss. Keyup clears the entry so a fresh press can confirm. [Keyboard route](../../Source/Overlays/Overview/OverviewManager.Keyboard.cs#L10) | The `NativeRendering` test sends native Enter keydown and keyup messages to the WinForms HWND. It sends the initial down before opening and two repeats after. The draft stays open with the same revision and no snapshot. Keyup preserves the draft, and the next fresh press writes a snapshot in exactly one revision. The existing size-error test still checks repeat suppression after a failed commit. [New native regression](../../Tests/AgentContextOverviewIntegrationTests.cs#L199) · [Size-error regression](../../Tests/AgentContextOverviewIntegrationTests.cs#L235) |
| Major, resolved | [OverviewManager.AgentContext.cs:356](../../Source/Overlays/Overview/OverviewManager.AgentContext.cs#L356) | The capture adapter builds `ZoneHierarchy` from all stored zones on the active desktop and carries the inventory flag into the extractor. The extractor filters inventory and radius, then keeps a parent ID only when the immediate parent is included. The grandparent remains a separate captured zone. [Extractor filter](../../Modules/CanvasView/AgentCards/AgentContextExtractor.cs#L45) | The regression calls the production capture adapter and extractor with three nested project zones. It verifies the child's immediate parent while all three are visible, then inventories the middle zone and verifies the exact surviving zone IDs and the child's null parent ID. [Adapter regression](../../Tests/AgentContextExtractorTests.cs#L81) |

No new blocker or major finding in the fix diff.

## Specification audit

| Checklist area | Assessment |
| --- | --- |
| Immutable model and persistence | The snapshot and nested entries use immutable values. Array setters defensively copy and sort the entries and member IDs, and structural equality and hashing compare their contents. Slot validation requires a matching Context center, radius and owner desktop. The Version 1 JSON round-trips Unicode and empty collections, omits unset optional values, validates IDs and references, and preserves legacy radii and backup recovery. The candidate and save path share the UTF-8 serializer and whole-document 16 MiB limit. [Snapshot model](../../Modules/CanvasView/AgentCards/AgentContextSnapshot.cs) · [Slot model](../../Modules/CanvasView/AgentCards/AgentPlugModels.cs#L18) · [Document validation](../../Modules/CanvasView/Annotations.cs#L188) · [Persistence](../../Source/Overlays/Overview/AnnotationPersistence.cs#L74) |
| Tray priority and separation | The editor displays the occupied tray's precedence and can still freeze a radius in that slot. Docking and ejection change only the note reference. The integration test persists a snapshot and a docked note together and reloads both. Phase 6 owns runtime prompt resolution. [Precedence message](../../Source/Overlays/Overview/OverviewManager.Zones.cs#L346) · [Docking and ejection](../../Source/Overlays/Overview/AgentCardController.cs#L233) · [Persistence integration](../../Tests/AgentContextOverviewIntegrationTests.cs#L100) |
| Magnifier, visibility and drawing | Search and Pinboard have their own DIP bounds above the tray. Magnifier activation reuses pass projection, LOD, taskbar and paint-order checks. A settled, visible expanded Context displays a saved circle. Hover highlights it or previews the default when no radius is saved. Collapse, retraction, pill mode, LOD and full occlusion hide passive circles. The draft replaces passive circles, is clipped to each pass and paints above canvas content. Its panel appears on the opening pass and shares hit and paint bounds. Static circles add no timer demand. [Node layout](../../Source/Overlays/Overview/AgentPlugNodeLayout.cs) · [Node renderer](../../Source/Overlays/Overview/AgentPlugNodeRenderer.cs#L32) · [Visibility and hit testing](../../Source/Overlays/Overview/OverviewManager.AgentContext.cs#L24) · [Overlay](../../Source/Overlays/Overview/AgentContextRadiusOverlay.cs) · [Passive paint](../../Source/Overlays/Overview/MissionCardLayer.cs#L40) · [Modal paint](../../Source/Overlays/Overview/OverviewAnnotationSurface.cs#L163) |
| Modal input and capture | The session participates in `HasBlockingModalOrDropdownUi` and `CanvasInputSuspended`. It owns pointer and keyboard dispatch ahead of ordinary tools, consumes horizontal wheel and pinch, and uses the same fractional scale for vertical wheel and Up/Down with clamping to `[120, 8000]`. The center drag uses existing capture, preserves the handle's grab offset, and keeps the last valid position outside the visible passes. Capture loss, focus loss, and owner invalidation close the session. Enter confirmation requires a fresh press. [Modal guard](../../Source/Overlays/Overview/OverviewManager.Peek.cs#L30) · [Input suspension](../../Source/Overlays/Overview/OverviewManager.Annotations.cs#L36) · [Wheel and pinch](../../Source/Overlays/Overview/OverviewManager.Pointer.cs#L349) · [Session](../../Modules/CanvasView/AgentCards/AgentContextRadiusSession.cs) |
| Extraction and freeze | Circle-to-rectangle intersection includes tangency. Capture includes eligible free notes, stored placeholders with titles, URLs and paths, and saved zones. It filters inventory, pinned items, docked notes, and links without two captured endpoints. It preserves existing immediate parent IDs only when those parents are included. Enter and the button share a guarded commit. The controller preflights the candidate then calls one revision-checked `ApplyBatch` for the center, radius and snapshot. Cancel and Escape discard the draft. Tests assert one revision, undo/redo, reload and stability after source edits and card movement. [Extractor](../../Modules/CanvasView/AgentCards/AgentContextExtractor.cs) · [Confirmation and capture](../../Source/Overlays/Overview/OverviewManager.AgentContext.cs#L317) · [Transaction](../../Source/Overlays/Overview/AgentCardController.cs#L213) · [Commit and history assertions](../../Tests/AgentContextOverviewIntegrationTests.cs#L91) |

### WPF and repository checks

The change reuses the WinForms capture and WPF annotation surfaces on the overview UI thread. The Enter fix stays within the existing WinForms event dispatch and creates no new hook or unmanaged handle. The fix diff contains five C# files, and the full Phase 5 diff contains 30. Both ranges pass `git diff --check`. [Key dispatch](../../Source/Overlays/Overview/OverviewOverlay.cs#L301) · [Capture cleanup](../../Source/Overlays/Overview/OverviewManager.AgentContext.cs#L282)

## Test verification assessment

| Final recorded Release run | Passed | Failed | Phase 5 passed |
| --- | ---: | ---: | ---: |
| [Focused suite](../../TestResults/run-20261120-183235-25212/filtered/) | 162 | 0 | 21 |
| [Full suite, non-native](../../TestResults/run-20261120-183323-15340/unit/) | 2,131 | 0 | 16 |
| [Full suite, native](../../TestResults/run-20261120-183323-15340/native/) | 315 | 5 | 5 |

The focused TRX includes all §4.5.5 filter groups. The earlier two-test run failed at the expected assertions. The key repeat had closed the draft, and the captured child had the grandparent's ID. Both cases passed in the current focused run and in their respective full-suite phases. Coverage is sufficient for both fixes. The 21 Phase 5 cases comprise five snapshot, four overlay, four session, three extractor and five overview integration cases. [Earlier regression run](../../TestResults/run-20261120-183134-10684/filtered/) · [Extractor tests](../../Tests/AgentContextExtractorTests.cs) · [Native integration tests](../../Tests/AgentContextOverviewIntegrationTests.cs)

The final TRX paths identify the Phase 5 worktree's Release binaries. The runs precede the fix commit timestamp. The available Release assemblies match their portable PDBs, whose source checksums match all 30 changed files at `0ef794e`. The result directories follow the repository runner's layout. This review used the recorded runs, which establish outcomes. The exact runner invocation and mutex acquisition remain unverified. [Repository runner](../../Tools/Run-Tests.ps1)

### Native baseline comparison

All five failures match by full test name and parameters, complete error message and first test-source frame across the iteration 1 native run, the local baseline replay and the target branch's post-Phase-4 native run. The Phase 4 report records the same comparison against `39eabd2`, and the same signatures appear in the Phase 3 exception list. The five earlier exceptions are scoped to their respective releases under §4.5.5. [Iteration 1 native TRX](../../TestResults/run-20261120-181412-41900/native/) · [Local replay](../../TestResults/run-20261120-175341-9340/filtered/) · [Target branch native TRX](../../../agent_card_plugs_refactoring/TestResults/run-20261120-172711-52164/native/) · [Phase 4 comparison](REVIEW_REPORT_phase_4.md#test-verification-assessment) · [Phase 3 evidence](../specs/archive/PHASE_3_NATIVE_VERIFICATION.md#release-evidence)

| Case | Error | First test-source frame |
| --- | --- | --- |
| `SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` (`keyboard: False`) | `Nullable object must have a value.` | `WebResourcePlacementNativeTests.cs:143` |
| `SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` (`keyboard: True`) | `Nullable object must have a value.` | `WebResourcePlacementNativeTests.cs:143` |
| `WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership` | Expected `Hidden`, actual `Zooming` | `OverviewToolIntegrationTests.cs:30` |
| `ShapeEditorUIAllowsStylingDepthAndDimensions` | `Sequence contains no matching element` | `ShapeEditorTests.cs:127` |
| `InteractControlWheelPansCanvasWithoutActivatingApp` | Expected `1`, actual `0,90000000000000002` | `OverviewWindowInteractionIntegrationTests.cs:288` |

## Recommendation and next step

Code review approves `0ef794e` under the requested baseline comparison. Phase 5 release acceptance for the five recorded native failures remains with the Architect. [Phase 5 verification matrix](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#455-verifikation--testmatrix)

VERDICT: APPROVED
