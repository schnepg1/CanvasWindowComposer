# Architect Review — Phase 1 Agent Card Refactoring & Plug-Fundament

**Verdict — APPROVED**

**Implementation disposition — Commit `54819363681a2b0b308a1139de607e91191feec8` is approved by the Architect with the five named native baseline exceptions and the file locations recorded below.**

The original architecture approval used source inspection and geometry checks against `a04f92d277c65c82b0c60d8fd779aa3a9dac0813` in `schnepg1/CanvasWindowComposer`. The implementation disposition draws on the cold code review and the recorded test artifacts. [Phase 1 specification](ARCHITECTURE_PLAN_agent_card_plugs.md#phase-1-agent-card-refactoring--plug-fundament) · [Code review](../../../../agent_card_phase1/.agents/specs/REVIEW_REPORT_phase_1.md)

## Implementation review disposition

I accept the five pre-existing native desktop failures reproduced in the Programmer's reported `dc7ef9` baseline comparison. The filtered baseline and both full implementation runs match on the five test case names, error messages, and first test-source frames and line numbers. Lower reflection and invocation frames differ in four cases. The baseline TRX identifies the `phase1-native-baseline-fe8ddf0d` checkout and contains no commit SHA. Git could not resolve `dc7ef9` locally. The implementation's verifiable direct parent is `bdc7ef9bd45e213c19793cba6a7aa9458cb7bf33`, which added the architecture documents only. The exception is based on the recorded failure signatures. [Code review and test artifacts](../../../../agent_card_phase1/.agents/specs/REVIEW_REPORT_phase_1.md#test-evidence-and-native-baseline)

The exception covers only these five cases with the signatures listed in the plan:

- `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` with `keyboard: false`.
- `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` with `keyboard: true`.
- `OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership`.
- `ShapeEditorTests.ShapeEditorUIAllowsStylingDepthAndDimensions`.
- `OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp`.

The Phase 1 gate requires the full serialized Release run, a clean focused and non-native result, and zero additional or changed native failures. The latest artifacts record 136 focused and 2,042 non-native passes. The native phase recorded 299 passes and the five accepted failures, which still produce a failing runner exit. [Amended acceptance criterion and exact signatures](ARCHITECTURE_PLAN_agent_card_plugs.md#15-implementierungsfreigabe-und-native-baseline-ausnahme)

The Programmer should keep `AgentCardController.cs`, `AgentCardLayout.cs`, `AgentCardChromeRenderer.cs`, and `AgentSatellitePillRenderer.cs` directly under `Source/Overlays/Overview/`. The four types retain the intended responsibilities and sit alongside `MissionCardLayer.cs` and the existing Agent Card UI helpers. [Code review findings](../../../../agent_card_phase1/.agents/specs/REVIEW_REPORT_phase_1.md#findings)

## Findings resolved

### Controller ownership and existing contracts

The controller owns the card query, picking, profile changes, resizing, and subagent placement. The existing manager adapters preserve entry points for input, rendering, menus, and prompt drop. The specification preserves topmost eligible-card selection after the 6×4 DIP projection check, compact-pill click expansion, desktop-scoped obstacles with the card or parent excluded, and profile ordering through the injected session manager. The host closes and unregisters the terminal overlay before a collapse changes bounds, and continues to own visual reconciliation, dialogs, session polling, and camera navigation. [Revised controller and host contract](ARCHITECTURE_PLAN_agent_card_plugs.md#11-controller-ownership--host-adapter), [Existing picking](../../../Source/Overlays/Overview/OverviewManager.Missions.cs#L753), [Existing placement and teardown](../../../Source/Overlays/Overview/OverviewManager.Missions.cs#L602)

### Version-1 persistence and validation

A missing `AgentPlugs` property loads as null, and null plug state is omitted on save. Existing backup recovery remains in the persistence path. The owner predicate matches card eligibility, including valid cards in inventory. Validation constrains slot count, rejects null elements, undefined or duplicate kinds and invalid geometry, and leaves legacy cards valid. Immutable storage, full slot-value comparison by kind, and a matching hash code protect the document's history and revision from equivalent edits with a different slot order. The frozen context snapshot belongs to Phase 5, and the knowledge provider belongs to Phase 6. [Revised persistence and validation contract](ARCHITECTURE_PLAN_agent_card_plugs.md#12-version-1-persistenz--validierungsvertrag), [Version-1 persistence](../../../Source/Overlays/Overview/AnnotationPersistence.cs#L30), [Document equality and history](../../../Modules/CanvasView/Annotations.cs#L191)

### Rendering and picking geometry

One projection per rendered card and one pointer conversion from monitor-local pixels to DIPs give the renderers and hit testing the same coordinate space. World height still selects the satellite pill, and the terminal overlay retains its world-space drawer geometry. Within the full-card layout, the header clears its adjacent elements by at least 4 DIPs at the 160-DIP minimum width. The environment row ends at y = 94 relative to the card, and the toggle starts at y = 101 at its first visible height. The drawer ends 10 DIPs above the toggle whenever both are visible. I also checked 198 size combinations around the visibility and width thresholds. All visible rectangles fit inside the card and had disjoint interiors. [Layout and renderer contract](ARCHITECTURE_PLAN_agent_card_plugs.md#13-geteilter-layout-vertrag--überlappungsfreie-geometrie), [Pointer construction](../../../Source/Overlays/Overview/OverviewManager.Tools.cs#L35), [Terminal overlay placement](../../../Source/Overlays/Overview/AgentTerminalOverlayWindow.cs#L291)

### Programmer checklist and verification

The five-step checklist orders the model, layout, renderers, controller wiring, and verification. It supplies acceptance cases for version-1 files, malformed slot state, no-op history, control disjointness, scaled DPI, culling, and terminal cleanup. Use the focused filter and full Release run in §1.4 through `Tools/Run-Tests.ps1`. The full suite serializes desktop tests under the repository's named mutex. [Verification commands](ARCHITECTURE_PLAN_agent_card_plugs.md#14-verifikation-phase-1), [Five-step checklist](ARCHITECTURE_PLAN_agent_card_plugs.md#5-programmer-checkliste-für-phase-1), [Serialized runner](../../../Tools/Run-Tests.ps1#L39)

## Implementation notes

- Keep the controller's profile source current if the host replaces `HerdrSessions`. Treat null, default, and empty slot arrays as equivalent zero-slot states for validation, equality, and hashing. Later consumer phases define the semantics for populated docking, context, and brain fields before using them in UI or runtime behavior. [Session manager property](../../../Source/Overlays/Overview/OverviewManager.Missions.cs#L12), [Plug model contract](ARCHITECTURE_PLAN_agent_card_plugs.md#12-version-1-persistenz--validierungsvertrag)
- Use `Tests/AgentCardRefactoringTests.cs` for the new cases specified in checklist step 5. Section 1.4 still uses separate suite names to describe the coverage. Migrate the existing Close button geometry assertions to the new contract. The right inset changes from 8 to 10 DIPs, and the top offset changes from 11 to 12 DIPs. Keep the containment and disjointness assertions. [Current geometry assertions](../../../Tests/AgentCardTests.cs#L283), [New geometry](ARCHITECTURE_PLAN_agent_card_plugs.md#13-geteilter-layout-vertrag--überlappungsfreie-geometrie)
- Include the amended plan and this approval in the Phase 1 review handoff.
