# Phase 4 Code Review

| Field | Result |
| --- | --- |
| Task | Agent Card SIM-tray text note docking |
| Branch | `agent/phase4-sim-tray-docking` |
| Phase 4 base | `39eabd2` on `agent_card_plugs_refactoring` |
| Iteration 1 commit | `c4b1644d1a1ccb8722803239ec184007d9084f53` |
| Reviewed fix commit | `a097a654e667a627b673126045a4101a42b5937a` |
| Review iteration | 2 |
| Verdict | **`APPROVED`** |

## Summary

All three major findings from iteration 1 are resolved. Occupied tray proximity consumes the release without editing the note or prompting. A stationary drag gains a highlight as an animated tray enters range, and the animation timer stops after the drop and remaining motion settle. The editor opens from exposed tray text, survives partial occlusion, and closes when the tray is fully covered. All 21 Phase 4 cases passed in the latest focused and full Release runs. The only five full-run failures match the documented baseline. [Approved plan §4.4](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#44-phase-4-textkarten-drag-and-drop-im-sim-karten-tray-verfahren) · [§8 checklist](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#8-programmer-checkliste-für-phase-4) · [Phase 4 Architect review](../specs/archive/ARCHITECT_REVIEW_phase_4.md)

## Findings and resolutions

| Iteration 1 finding | Iteration 2 disposition | Evidence |
| --- | --- | --- |
| **Major** Proximity to an occupied tray could fall through to the move or prompt path. | **Resolved.** The classifier considers occupied trays under the same 24-DIP proximity, occlusion and ordering rules. The host gates the highlight and edit on a free slot and consumes the classified tray release before the prompt or move branch. The regression releases outside the node and agent body with the moved note center over a prompt target. It asserts zero change notifications, zero prompt calls, the same revision and note, retained occupancy, and released capture. The classifier test also checks that a retracting tray remains ineligible for proximity. | [Classifier](../../Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs#L34) · [Release route](../../Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs#L198) · [Exclusivity guard](../../Source/Overlays/Overview/OverviewManager.Selection.cs#L214) · [Regression](../../Tests/AgentPlugDropZoneTests.cs#L65) |
| **Major** An animated tray entering range could accept the drop before the preview showed a highlight. | **Resolved.** The shared animation tick checks for an eligible pending selection move after advancing the cable poses, including when the drag has no prior tray candidate. It publishes the highlight before reevaluating timer demand. The regression keeps capture on the same pointer position while advancing a fake clock from outside proximity into range. It asserts the new highlight and a running dispatcher timer, one revision on release, immediate highlight and capture cleanup, and a stopped timer once the remaining animation settles. | [Frame order and timer](../../Source/Overlays/Overview/OverviewManager.Frames.cs#L17) · [Regression](../../Tests/AgentPlugTrayOverviewIntegrationTests.cs#L16) |
| **Major** Fixed sample points could reject a click on exposed tray text and close a partially visible editor. | **Resolved.** The queued open revalidates the actual click point against the current scene and excludes Eject. Session refresh and save check whether the clipped tray still has an interactive text area after subtracting Eject, front nodes, card bodies, plug chrome and taskbar preview cutouts. Card and socket geometry are shared with pointer hit testing. The regression covers an exposed corner with all former sample points covered, a covered original click with text still visible elsewhere, full coverage that discards the draft, and coverage introduced before the queued open. It asserts the existing note and docking state survive. The native test exercises card occlusion. Other occluder sources were verified by inspection. | [Queued open and session visibility](../../Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs#L285) · [Shared occluders](../../Source/Overlays/Overview/AgentCardController.cs#L38) · [Save guard](../../Source/Overlays/Overview/OverviewManager.Annotations.cs#L481) · [Regression](../../Tests/AgentPlugTrayEditorTests.cs#L61) |

## Phase 4 checklist

| Step | Review result |
| --- | --- |
| Docking graph and free visibility | The original note and its connectors remain in the document while the shared filter hides them from free rendering, selection and actions. Graph validation, V1 repair, owner and note deletion, and history behavior passed their existing tests. [Document tests](../../Tests/AgentPlugDockingDocumentTests.cs) |
| Shared layout and painter | The shared trimmed endpoint carries the occupied preview and Eject through gear and 240 ms pill retraction. The STA rendering tests exercise two DPI values, shared pose, opacity, excerpt clip, accent color, Eject bounds, static reduced-motion feedback and the disabled Brain. The existing glyph assertion leaves exact line count and ellipsis unverified. [Layout](../../Source/Overlays/Overview/AgentPlugNodeLayout.cs) · [Rendering tests](../../Tests/AgentPlugTrayRenderingTests.cs) |
| Selection drag and exclusive drop | Both new drag regressions use the captured WinForms input path. The existing mixed-DPI case also passed and covers a valid drop, occupied and newly occupied direct releases, and the direct body prompt route. [Drop-zone tests](../../Tests/AgentPlugDropZoneTests.cs) · [Overview integration](../../Tests/AgentPlugTrayOverviewIntegrationTests.cs) |
| Editor and Eject | The new visibility regression and existing editor lifecycle case passed alongside anchor placement, Eject position and atomic connector history tests. [Editor tests](../../Tests/AgentPlugTrayEditorTests.cs) |
| Native integration and Release | All three iteration 2 tests are tagged `NativeRendering` and passed in both recorded runs. The full suite contains all groups named in §4.4.5. [Focused Release](../../TestResults/run-20261120-171621-30548/filtered/) · [Full native Release](../../TestResults/run-20261120-171650-47472/native/) |

## WPF, Win32 and repository audit

The fixes reuse the existing WinForms editor queue, WPF editor ownership and shared dispatcher timer. The geometry changes stay on that UI path. The diff introduces no unmanaged ownership, hooks, cross-thread UI calls or window-raising calls. The fix commit changes eight C# files, and `git diff --check` passed against both `c4b1644` and `39eabd2`. [Editor queue](../../Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs#L285) · [Animation clock](../../Source/Overlays/Overview/OverviewManager.Frames.cs#L17)

## Test verification assessment

| Recorded Release run | Passed | Failed | Phase 4 cases passed |
| --- | ---: | ---: | ---: |
| [Iteration 2 focused](../../TestResults/run-20261120-171621-30548/filtered/) | 151 | 0 | 21 |
| [Iteration 2 full, non-native](../../TestResults/run-20261120-171650-47472/unit/) | 2,115 | 0 | 16 |
| [Iteration 2 full, native](../../TestResults/run-20261120-171650-47472/native/) | 310 | 5 | 5 |
| [`39eabd2` targeted native baseline replay](../../TestResults/phase4-baseline-39eabd2/filtered/) | 0 | 5 | — |

The full-run Phase 4 counts are seven docking document cases, five drop-zone cases, four editor cases, three rendering cases and two overview integration cases. The iteration 2 focused run uses a narrower set of test classes than §4.4.5, and its full companion run includes the remaining specified groups. The broader specified filter passed during iteration 1. [Iteration 2 full Release](../../TestResults/run-20261120-171650-47472/) · [Iteration 1 broad focused Release](../../TestResults/run-20261120-165847-8264/filtered/)

The full native TRX and the `39eabd2` replay match by case including theory parameter, exact message and first test-source frame. The same signatures appear in the Phase 3 exception list. [Iteration 2 native TRX](../../TestResults/run-20261120-171650-47472/native/) · [Baseline replay](../../TestResults/phase4-baseline-39eabd2/filtered/) · [Phase 3 evidence](../specs/archive/PHASE_3_NATIVE_VERIFICATION.md#release-evidence)

| Test case | Error | First test-source frame |
| --- | --- | --- |
| `SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` (`keyboard: False`) | `Nullable object must have a value.` | `WebResourcePlacementNativeTests.cs:143` |
| `SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` (`keyboard: True`) | `Nullable object must have a value.` | `WebResourcePlacementNativeTests.cs:143` |
| `WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership` | Expected `Hidden`, actual `Zooming` | `OverviewToolIntegrationTests.cs:30` |
| `ShapeEditorUIAllowsStylingDepthAndDimensions` | `Sequence contains no matching element` | `ShapeEditorTests.cs:127` |
| `InteractControlWheelPansCanvasWithoutActivatingApp` | Expected `1`, actual `0,90000000000000002` | `OverviewWindowInteractionIntegrationTests.cs:288` |

This review audited the recorded TRX and existing Release outputs. The runs predate the commit timestamp. SHA-256 source checksums in the three Release PDBs match all 39 Phase 4 files, including all eight files changed by the fix. The result directory layout matches the repository runner. The TRX establishes outcomes but does not record the runner command or named mutex acquisition. [Runner](../../Tools/Run-Tests.ps1#L33)

## Recommendation and next step

The three iteration 1 findings are closed. Code review approves `a097a65` for the Merger stage under the requested baseline comparison. The five native failures remain in the test record, and the documented exception is scoped to the Phase 3 release. [Phase 3 exception](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#phase-3-mergefreigabe-und-native-baseline-ausnahme) · [Phase 4 verification](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#445-verifikation)

VERDICT: APPROVED
