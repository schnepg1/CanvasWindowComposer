# Code Review Report

- **Task ID**: `native_project_kanban`
- **Branch**: `agent/native-project-kanban`
- **Base**: `e93e4fbc43c4a8829434d8605bebc10aa58b406e`
- **Iteration**: `1`
- **Review target**: completed but uncommitted working tree, including untracked implementation and test files
- **Verdict**: `CHANGES_REQUESTED`

## Summary

The phase-1 architecture is largely faithful to the specification: the Kanban module is UI-free, Workspace v1→v2 migration and deep cloning are present, aggregate mutations are validated before commit, project identity/deletion rules are implemented, WPF ownership has an HWND fallback, and no dispatcher/Hermes execution path or native hook was added.

Approval is blocked by one concrete task-creation retry defect and incomplete verification. The focused Kanban evidence is genuinely green, including all 106 Kanban/ProjectBoard results inside the full main run. However, the mandatory full run is red (20 non-native and 10 native failures), and the supplied logs do not prove that all of those failures are baseline/environment debt. One native failure is new relative to the earlier full run. The required visible-WPF smoke evidence is also absent.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Blocker (verification) | `TestResults/run-20261207-125154-19020/unit/ESCEHA_DESKTOP-MROPOJ2_2026-12-07_12_52_02_net10.0.trx`; `TestResults/run-20261207-125154-19020/native/ESCEHA_DESKTOP-MROPOJ2_2026-12-07_12_52_33_net10.0.trx` | 14032-14033; 2175-2176 | The mandatory full suite finished with 20 main non-native and 10 native failures. No clean-base A/B evidence establishes these as unrelated baseline debt, and `DrawerDragFeedbackNativeTests.BackpackDragHoldsTheReceivingDrawerOpenUntilItLeaves` is new versus the earlier full run. | Obtain a clean final full run, or provide same-host A/B evidence against `e93e4fb` plus only the minimal tray compile repairs. Fix every failure introduced by this diff. At minimum, rerun the new drawer failure in isolation and then rerun the serialized native phase. Do not require unrelated, proven baseline rendering failures to be fixed as part of Kanban. |
| Major | `Source/Application/ProjectTaskEditorWindow.cs` | 20, 221-236 | Retrying Save after a failed create persistence operation creates a second task. The first Create can succeed in memory and return a valid `CreatedTaskId`, but `_task` remains null; the next Save therefore enters the Create branch again with a fresh ID. If the second save succeeds, both tasks are persisted. | Once a create has been accepted in memory, make subsequent Save attempts update `CreatedTaskId` (target `Backlog`) rather than call Create again. Preserve the editor/dirty error behavior. Add a false→true save-result STA regression that clicks Save twice and asserts one board task, a stable task ID, and no duplicate create. |
| Major (verification) | `.agents/specs/ARCHITECTURE_PLAN_native_project_kanban.md`; `Tests/Application/ProjectBoardWindowTests.cs` | 481-486; 6-275 | T9 requires visible normal/high-DPI, minimum-size, keyboard/scrolling, owned-modality, and restart-persistence smoke coverage. Only logical-tree STA tests and automated counts were supplied; no smoke result or explicit unexecuted note was recorded. Logical-tree tests do not validate real owner behavior, DPI layout, or restart persistence. | Perform and record the specified visible smoke pass, including board/editor ownership, long titles, scrolling at 900×560, high DPI, and restart persistence. |
| Nit | `Modules/CanvasView/packages.lock.json` | 1 | This file is dirty only in working-tree metadata/line endings: `git hash-object` equals the base blob and `git diff` has no content change. | Leave this unrelated file out of the final change set. |

## Detailed functional finding: failed-create retry duplicates data

The failure sequence is deterministic from the current code:

1. `KanbanService.CreateTask` applies the domain create, retains the task in memory, returns `PersistenceFailed`, and leaves the out task ID valid (`Source/Workspace/KanbanService.cs:34-46,71-77`). This is the required Workspace failure semantics.
2. `ProjectTaskEditorWindow.Save` stores that ID in `CreatedTaskId`, keeps the editor open, but leaves `_task` null (`Source/Application/ProjectTaskEditorWindow.cs:221-235`).
3. A second Save follows `_task == null` and calls `CreateTask` again. Nothing in `KanbanService.CreateTask` is idempotent, so another task ID and task are produced.
4. The existing persistence-failure test stops after the first failed Save (`Tests/Application/ProjectBoardWindowTests.cs:252-275`), and the service-level retry test explicitly switches to `UpdateTask` (`Tests/Workspace/KanbanServiceTests.cs:112-133`), so neither test catches the UI retry path.

This violates the plan's “retry does not duplicate it” requirement (`.agents/specs/ARCHITECTURE_PLAN_native_project_kanban.md:461`) and can turn one user action into duplicate persisted cards after a transient disk/save failure.

## Architecture and specification audit

| Area | Assessment | Evidence |
| :--- | :--- | :--- |
| Module/layering | PASS | `Modules/Kanban/CanvasDesktop.Kanban.csproj:1-7` targets `net10.0` with no references/packages. Domain files contain no WPF, Win32, application, Herdr, Hermes, timer, or dispatcher dependency. Workspace remains UI-free. |
| Schema and detached views | PASS | Stable string statuses and the specified v1 board/task fields are in `Modules/Kanban/KanbanModels.cs:5-54`. `KanbanRules.Clone` and `ToView` deep-copy dependency lists and return read-only detached collections (`Modules/Kanban/KanbanRules.cs:38-78,239-250`). No run/lease/agent execution fields were added. |
| DAG and manual lifecycle | PASS | Iterative Kahn traversal, sorted dependencies, live unmet calculation, and the complete manual transition table are implemented (`Modules/Kanban/KanbanRules.cs:13-36,80-132,181-222`). Running edit/delete/entry guards are in `Modules/Kanban/KanbanBoardService.cs:58-72,110-122`. |
| Atomic aggregate edits | PASS | Create/update validate a cloned replacement before committing, delete refuses referenced/running tasks, and no-op updates retain timestamps (`Modules/Kanban/KanbanBoardService.cs:20-49,74-107,110-122`). |
| Workspace migration and atomic persistence | PASS (static and focused tests) | Workspace version 2, v1 in-memory migration, v2-only save validation, backup fallback for `InvalidDataException`, deep board cloning, and the shared 16 MiB pre-replacement guard are present (`Source/Workspace/WorkspaceStore.cs:11-68`; `Source/Workspace/WorkspacePersistence.cs:94-118`). Global board/project/task and regular-zone checks are in `WorkspaceStore.cs:121-133`. |
| Command scoping and save semantics | PASS | Every command resolves an eligible active-desktop project; reads are detached/lazy; accepted operations save and notify once; failed saves retain memory and return the required wording (`Source/Workspace/KanbanService.cs:31-87`). |
| Project deletion | PASS | Zone and board are removed before one Persist call (`Source/Workspace/ZoneService.cs:56-63`). Both confirmation surfaces warn about board/tasks (`Source/Application/ZoneWorkspaceWindow.cs:647-654`; `Source/Application/WorkspaceInteractionDialogs.cs:188-207`). Existing mission-only direct removal paths were not broadened. |
| WPF ownership/dispatcher/modal behavior | PASS statically; visible smoke pending | `ZoneUi.OpenBoard` resolves the current active-desktop zone and uses an owned `ShowDialog` with an HWND fallback (`Source/Overlays/ZoneUi.cs:58-75`). The nested editor does the same (`Source/Application/ProjectBoardWindow.cs:268-291`). Board/event callbacks are on the existing UI path and unsubscribe on close (`ProjectBoardWindow.cs:125-133`). No background callback or new dispatcher was introduced. |
| Phase-1 scope | PASS, with the requested compile-repair exception | No production Hermes/dispatcher/worker/lease/heartbeat/SQLite/native-hook code was added. No canvas geometry/layout/render-pump behavior is part of the Kanban implementation. The seven OverviewManager edits are limited to repairing the broken tray-drop delegation supplied in the base. |

## Tray-drop compile repair assessment

The seven OverviewManager file edits are a faithful completion of the existing `AgentTrayDropSession` extraction, not a new Kanban execution or native-input path:

- Static `TrayPointerDip` calls now target `AgentTrayDropSession.TrayPointerDip`.
- Preview, release, highlight, repeated-click, clear, and last-click calls now use `_trayDrops` and its existing methods.
- Comparison with the pre-extraction implementation at `e93e4fb^^` shows the same operations and state transitions; no drop classifier, host contract, commit behavior, hook, layer coordinator, or render-pump logic was changed by this working tree.
- The focused tray repair log confirms 12/12 passed (`TestResults/run-20261207-114033-16220/filtered/ESCEHA_DESKTOP-MROPOJ2_2026-12-07_11_40_41_net10.0.trx:90`).
- These edits remain broader than the original Kanban file plan and touch native-integration call sites, so the new full-native drawer failure still needs disposition rather than being waved through as unrelated.

## Test Verification Assessment

| Suite/evidence | Result | Reviewer assessment |
| :--- | :--- | :--- |
| Locked restore and Release build | REPORTED PASS | The programmer reports 0 errors and one pre-existing xUnit2013 warning. No standalone restore/build log was supplied; the reviewer did not independently rebuild. The TRX files confirm a test assembly was produced and executed. |
| Focused Kanban/ProjectBoard | PASS — 106/106 | Verified at `TestResults/run-20261207-125104-7164/filtered/ESCEHA_DESKTOP-MROPOJ2_2026-12-07_12_51_12_net10.0.trx:654`. |
| Kanban + Zone/Workspace regression | PASS — 143/143 | Verified at `TestResults/run-20261207-113949-11144/filtered/ESCEHA_DESKTOP-MROPOJ2_2026-12-07_11_40_14_net10.0.trx:876`. |
| Tray-drop repair | PASS — 12/12 | Verified at `TestResults/run-20261207-114033-16220/filtered/ESCEHA_DESKTOP-MROPOJ2_2026-12-07_11_40_41_net10.0.trx:90`. |
| Full main non-native | FAIL — 2266 passed, 20 failed | Verified at final main TRX lines 14032-14033. All 106 Kanban/ProjectBoard results in this same TRX passed, so “no Kanban tests failed” is confirmed. |
| Full main native | FAIL — 323 passed, 10 failed | Verified at final native TRX lines 2175-2176. The new drawer failure appears at lines 166-176 and maps to `Tests/Overlays/DrawerDragFeedbackNativeTests.cs:150-180`. |
| Standalone AI | PASS — 105/105 | Verified at final unit TRX `..._12_52_01_net10.0.trx:647-648`. |
| Standalone Dictation | PASS — 62/62 | Verified at final unit TRX `..._12_52_00_net10.0.trx:389-390`. |
| New native categorization | PASS | All new tests are managed domain/file/STA tests; no inappropriate native category or real native desktop behavior was added. |
| Coverage adequacy | INSUFFICIENT | Add the failed-create retry regression, resolve the full-suite gate, and record the required visible smoke evidence. |

### Full-suite failure attribution

The final failures are in rendering/layout/native integration areas rather than Kanban:

- **Main non-native (20)**: `AnnotationTextReviewRegressionTests` (1), `WorkspaceViewTests` (3), `ActiveWindowPlaceholderGlowTests` (4), `PlaceholderIconRenderingTests` (5), `DynamicLodTests` (1), `AgentPlugLayoutTests` (2), `ZoneResizeTests` (2), `AgentCardTests` (1), and `AgentContextRadiusOverlayTests` (1).
- **Native (10)**: `UnifiedDockTests` (1), `CanvasPanelNativeTests` (1), `DrawerDragFeedbackNativeTests` (1), `OverviewWindowInteractionIntegrationTests` (1), `WebResourcePlacementNativeTests` (2), `ShapeEditorTests` (2), `OverviewToolIntegrationTests` (1), and `AgentRuntimeOverviewIntegrationTests` (1).

Twenty-nine of the final 30 failures also occur in `TestResults/run-20261207-112453-12524`: the same 20 main non-native failures (`..._11_25_00_net10.0.trx:14027`) and nine native failures (`..._11_25_34_net10.0.trx:2160`). This establishes repeatability across two implementation runs, **not** a clean-base baseline. Both runs contain the Kanban implementation and tray repairs, and the raw supplied base had compile errors.

The sole final-only failure is `BackpackDragHoldsTheReceivingDrawerOpenUntilItLeaves`, failing its close-state assertion at `Tests/Overlays/DrawerDragFeedbackNativeTests.cs:180`. It may be flaky/environmental, but that is unproven until a targeted serialized rerun passes or an appropriate control reproduces it.

Accordingly:

- **No Kanban test failure currently needs fixing**; that part of the programmer's claim is correct.
- **Do not classify all 30 as unrelated baseline debt yet.** A valid control is the base plus only the seven-file tray compile repair, run on the same host, because the raw base cannot build.
- **Any failure present identically in that control can be documented as unrelated baseline/environment debt** and need not be repaired under this feature.
- **Any final-only/control-delta failure must be fixed or demonstrated flaky by a clean targeted rerun and a subsequent clean serialized phase.** The new drawer failure is the minimum such case.

## Repository cleanliness

- No production binaries, TestResults, user files, or launch locks appear in the untracked implementation set.
- `git diff --check` reported no whitespace errors for tracked content; no trailing whitespace was found in new C# files.
- Lock-file dependency additions are project/transitive restore changes, not package-version upgrades. ZonePreview also picks up previously missing current application dependencies; this is consistent with the plan's request to synchronize that non-solution lock graph.

## Recommendation & Next Step

`CHANGES_REQUESTED`. The Programmer must fix the failed-create retry path and add its regression test, resolve the red full-suite verification gate with either clean results or rigorous baseline A/B evidence, and record the required visible WPF smoke pass. Re-review after those items; do not proceed to Merger on the current evidence.
