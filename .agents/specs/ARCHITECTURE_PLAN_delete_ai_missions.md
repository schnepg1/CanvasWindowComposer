# ARCHITECTURE PLAN: Delete AI Missions from Mission Control

**Target Branch:** `delete_ai_missions` (targeted to `schnepg1/CanvasWindowComposer`)  
**Task Identifier:** `delete_ai_missions`  
**Status:** PROPOSED — Architectural specification and atomic task plan for implementation.  
**Triage:** `[TRIAGE: MULTI-AGENT]` — Spans WPF UI (`MissionControlWindow`), overlay coordination (`OverviewManager.Missions`), workspace & pod management (`TeamPodService`), canvas annotation history/undo-redo (`AnnotationDocument`), persistence (`WorkspaceDocument`/`WorkspacePersistence`), and multi-layer verification.

---

## 1. Problem Statement & Scope

### User Issue
> "from the ai missions window , missions cant be deleted"

### Root Cause Analysis
1. **Missing UI Triggers in `MissionControlWindow`**:
   - `ShowMissions(IReadOnlyList<ZoneView> missions, ...)` renders only "Jump" and "Inspect" buttons for each mission. There is no "Delete" or dismiss action.
   - `ShowMission(ZoneView mission, ...)` renders only "Lock position" / "Unlock position" in the header and "Inspect" on agent cards. There is no "Delete mission" action, nor a "Back to Missions" button to navigate back to the index.
2. **Missing Subsystem Deletion Logic in `TeamPodService`**:
   - `TeamPodService` currently provides `CreateMission`, `AddAgent`, `SetPositionLocked`, `SetWorkingFolder`, and `Reconcile`, but **no `DeleteMission` method**.
   - Normal zone deletion (`ZoneService.Remove`) explicitly excludes missions (`if (zone.IsMission) return false;`) because mission zones are bound to `AgentTaskId` and companion agent card annotations.
3. **Missing Replay Callback on Annotation Deletions in `AnnotationDocument`**:
   - `AnnotationDocument.DeleteWithConnectors` deletes annotations and connected arrows, but does not accept a companion `replay` callback for atomic undo/redo integration with `WorkspaceService` (unlike `ApplyBatch` which supports `replay` for creating missions).
   - If a mission has 0 agent cards, calling standard deletion would return `false` unless handled cleanly.
4. **Telemetry Auto-Reconciliation Hazard**:
   - When external or native telemetry updates arrive, `TeamPodService.Reconcile` checks `if (workspace.Document.Zones.Any(z => z.AgentTaskId == team.TaskId)) continue;`. If false, telemetry **automatically re-creates** the mission via `CreateTelemetryMission`.
   - Without recording explicit user deletion intent (tombstone / dismissed task tracking in `WorkspaceDocument`), deleted missions from telemetry would immediately reincarnate as "ghost" missions on the canvas.
5. **Overlay & Resource Cleanup**:
   - Agent cards can have active floating terminal overlays (`AgentTerminalOverlayWindow`) registered with `CanvasLayerCoordinator`. Deleting a mission must safely detach, unregister, and dispose all overlays and clear active terminal card references.

---

## 2. Invariants & Risk Analysis

### Invariant 1: Undo/Redo Atomicity via Annotations + Workspace Unplace
- **Requirement**: Just as `TeamPodService.CreateMission` creates both the `WorkspaceZone` and annotations within an atomic transaction undoable via `annotations.Undo(desktop)` (as proven in `TeamPodTests.RepeatedTelemetryAndWorkspaceReloadKeepOnePodAtItsSavedPosition`), deleting a mission must also be atomic.
- **Mechanism**:
  - `AnnotationDocument.DeleteWithConnectors(Guid desktop, IReadOnlyCollection<Guid> ids, Func<bool, bool>? replay = null)` accepts an optional `replay` callback.
  - When `replay` is provided, `replay(true)` unplaces the `WorkspaceZone` from `workspace.Document.Zones` and persists via `workspace.SaveNow()`.
  - `Remember(desktop, replay)` records the pre-deletion snapshot of annotations and the `replay` delegate into `_history[desktop].Undo`.
  - On `Undo(desktop)` (`redo == false`): `replay(false)` re-places the `WorkspaceZone` into `workspace.Document.Zones`, and `AnnotationDocument` restores all deleted cards, annotations, and arrows.
  - On `Undo(desktop, redo: true)` (`redo == true`): `replay(true)` unplaces the zone again, and `AnnotationDocument` re-clears the annotations.
  - Edge case: A mission with zero agent cards must still execute `replay(true)` and push history so that empty missions can be deleted and undone with 100% parity.

### Invariant 2: Telemetry Auto-Reconciliation Suppression
- **Requirement**: Deleting a mission whose `AgentTaskId` originates from or matches active telemetry (`TeamTelemetrySnapshot`) must not be resurrected on the next telemetry tick or mode change.
- **Mechanism**:
  - Add `public List<string> DismissedMissionTaskIds { get; set; } = new();` to `WorkspaceDocument` and persist it via `WorkspacePersistence.SavedState`.
  - Maintain `HashSet<string> _dismissedTasks` in `TeamPodService`.
  - When `DeleteMission` unplaces a zone: `_dismissedTasks.Add(zone.AgentTaskId)` and `workspace.Document.DismissedMissionTaskIds.Add(zone.AgentTaskId)`.
  - In `TeamPodService.Reconcile`: Skip any team where `_dismissedTasks.Contains(team.TaskId) || workspace.Document.DismissedMissionTaskIds.Contains(team.TaskId)`.
  - On Undo: Remove `zone.AgentTaskId` from `_dismissedTasks` and `DismissedMissionTaskIds`.

### Invariant 3: Unmanaged Overlays & HWND Lifecycle
- **Requirement**: Avoid Z-order corruption, memory leaks, and ghost HWNDs.
- **Mechanism**:
  - In `OverviewManager.Missions.cs`, before invoking `_teamPods.DeleteMission(missionId)`, iterate over all agent cards in the mission.
  - For each card, call `CloseAgentTerminalOverlay(card.Id)` which invokes `_layerCoordinator.Unregister(TerminalLayerName(cardId))` and `overlay.Dispose()`.
  - If `_terminalCard` is set to any card in the deleted mission, reset `_terminalCard = null`.

### Invariant 4: WPF STA Threading & Dispatcher Safety
- **Requirement**: CanvasWindowComposer runs on STA thread. `MissionControlWindow` UI interactions must execute on the STA thread.
- **Mechanism**:
  - All button clicks in `MissionControlWindow` run on the WPF Dispatcher thread.
  - Deletion callbacks dispatched to `OverviewManager` execute synchronously on the UI thread.
  - After deletion, `_feedback.Text` is updated, and `ShowMissionIndex()` is called to re-render the missions list.
  - Dissolution visual effects (`SpawnDissolution`) and `ReconcileVisuals()` run on the UI thread without blocking.

---

## 3. Component & Architecture Impact

### 1. `Modules/CanvasView/Annotations.cs`
- **Class**: `AnnotationDocument`
- **Signature Change**:
  ```csharp
  public bool DeleteWithConnectors(Guid desktop, IReadOnlyCollection<Guid> ids, Func<bool, bool>? replay = null)
  ```
- **Behavior**:
  - Finds all matching items for `ids` on `desktop`.
  - Cascades deletion to any `AnnotationKind.Arrow` whose `SourceId` or `TargetId` is in the removed set.
  - If `removed.Count == 0 && replay == null`, returns `false`.
  - If `replay != null`, invokes `replay(true)`. If `false`, returns `false` (aborts transaction).
  - Calls `Remember(desktop, replay)` to store snapshot + replay in undo history.
  - If `removed.Count > 0`, removes items from `_items`.
  - Calls `NotifyChanged(desktop)`.
  - Returns `true`.

### 2. `Source/Workspace/WorkspaceModels.cs` & `WorkspacePersistence.cs`
- **Class**: `WorkspaceDocument`
  - Add property:
    ```csharp
    public List<string> DismissedMissionTaskIds { get; set; } = new();
    ```
- **Class**: `WorkspacePersistence`
  - In `SavedState(WorkspaceDocument document)`:
    ```csharp
    DismissedMissionTaskIds = new(document.DismissedMissionTaskIds),
    ```

### 3. `Source/Workspace/TeamPodService.cs`
- **Class**: `TeamPodService`
- **Fields**:
  - `private readonly System.Collections.Generic.HashSet<string> _dismissedTasks = new(StringComparer.OrdinalIgnoreCase);`
- **New Method**:
  ```csharp
  public bool DeleteMission(Guid missionId)
  ```
  - Resolves current `desktop = workspace.Zones.DesktopId`.
  - Finds `zone = workspace.Document.Zones.FirstOrDefault(z => z.Id == missionId && z.DesktopId == desktop && z.IsMission)`. Returns `false` if not found.
  - Collects all annotation IDs where `a.DesktopId == desktop && a.AgentTaskId == zone.AgentTaskId`.
  - Constructs `bool Unplace(bool redo)` callback:
    - On `redo == true` (deletion):
      - Validates `workspace.Document.Zones.Contains(zone)`.
      - `workspace.Document.Zones.Remove(zone);`
      - Adds `zone.AgentTaskId` to `workspace.Document.DismissedMissionTaskIds` and `_dismissedTasks`.
    - On `redo == false` (undo deletion):
      - Validates `!workspace.Document.Zones.Any(z => z.Id == zone.Id)`.
      - `workspace.Document.Zones.Add(zone);`
      - Removes `zone.AgentTaskId` from `workspace.Document.DismissedMissionTaskIds` and `_dismissedTasks`.
    - Persists via `workspace.SaveNow()` (with rollback on save failure).
    - Invokes `workspace.Zones.NotifyDesktopChanged()`.
    - Returns `true`.
  - Calls `annotations.DeleteWithConnectors(desktop, missionItemIds, Unplace)`.
- **Update to `Reconcile(TeamTelemetrySnapshot snapshot, Guid desktop)`**:
  - Initializes `_dismissedTasks` from `workspace.Document.DismissedMissionTaskIds`.
  - Skips teams where `_dismissedTasks.Contains(team.TaskId) || workspace.Document.DismissedMissionTaskIds.Contains(team.TaskId)`.

### 4. `Source/Overlays/Overview/OverviewManager.Missions.cs`
- **Class**: `OverviewManager` (partial)
- **New Method**:
  ```csharp
  internal bool DeleteMission(Guid missionId)
  ```
  - Guard against `_disposed` or `_teamPods == null`.
  - Finds mission: `FindMission(missionId)`.
  - Collects all agent cards for this mission.
  - For each card, calls `CloseAgentTerminalOverlay(card.Id)`.
  - Resets `_terminalCard = null` if it belonged to this mission.
  - Collects notes for dissolution: `notesToDissolve`.
  - Calls `_teamPods.DeleteMission(missionId)`. If false, returns `false`.
  - If notes were deleted, calls `SpawnDissolution(notesToDissolve)`.
  - Calls `_annotationStore?.Save(); Selection.Clear(); ReconcileVisuals();`.
  - Returns `true`.
- **Updates to `ShowMissionIndex`**:
  - Passes `Func<ZoneView, bool> delete` delegate to `window.ShowMissions(...)`:
    ```csharp
    mission =>
    {
        if (DeleteMission(mission.Id))
        {
            ShowMissionIndex(anchor);
            return true;
        }
        return false;
    }
    ```
- **Updates to `ShowMission`**:
  - Passes `Func<bool> deleteMission`, `Action backToMissions`, and `Func<MissionAgentCard, bool> deleteAgent`:
    ```csharp
    () =>
    {
        if (DeleteMission(current.Id))
        {
            ShowMissionIndex();
            return true;
        }
        return false;
    },
    () => ShowMissionIndex(),
    card =>
    {
        DeleteAgentCard(card.Id);
        ShowMission(current);
        return true;
    }
    ```

### 5. `Source/Overlays/Overview/MissionControlWindow.cs`
- **Class**: `MissionControlWindow`
- **Method `ShowMissions`**:
  - Update signature:
    ```csharp
    public void ShowMissions(IReadOnlyList<ZoneView> missions, Func<string, bool> create, Action<ZoneView> jump,
        Action<ZoneView> inspect, Func<ZoneView, bool>? delete = null)
    ```
  - In each mission row, append a "Delete" button with `SymbolRegular.Delete20`:
    ```csharp
    if (delete != null)
    {
        var deleteBtn = ActionButton("Delete", () =>
        {
            if (!delete(mission)) _feedback.Text = "Could not delete mission.";
        }, SymbolRegular.Delete20);
        deleteBtn.Margin = new Thickness(0);
        actions.Children.Add(deleteBtn);
    }
    ```
- **Method `ShowMission`**:
  - Update signature:
    ```csharp
    public void ShowMission(ZoneView mission, IReadOnlyList<MissionAgentCard> cards, Action<MissionAgentCard> inspect,
        Func<bool, bool> setLocked, Func<string, bool> addAgent, Func<bool>? deleteMission = null,
        Action? backToMissions = null, Func<MissionAgentCard, bool>? deleteAgent = null)
    ```
  - At top of body, if `backToMissions != null`, add "All Missions" back button with `SymbolRegular.ArrowUndo20`.
  - In header next to lock button, if `deleteMission != null`, add "Delete mission" button with `SymbolRegular.Delete20`.
  - In each agent card row, if `deleteAgent != null`, add "Delete" button with `SymbolRegular.Delete20`.

---

## 4. Atomic Task Checklist

- [ ] **Task 1: Extend `AnnotationDocument.DeleteWithConnectors` for Companion Replays**
  - Target: `Modules/CanvasView/Annotations.cs`
  - Signature: `public bool DeleteWithConnectors(Guid desktop, IReadOnlyCollection<Guid> ids, Func<bool, bool>? replay = null)`
  - Behavior: Support non-null replay when `removed.Count == 0`, execute `replay(true)` before modifying state, record history with `Remember(desktop, replay)`.
  - Test: Unit test in `Tests/TeamPodTests.cs` validating empty deletion with replay undo/redo.

- [ ] **Task 2: Workspace Document Persistence for Dismissed Missions**
  - Target: `Source/Workspace/WorkspaceModels.cs` & `Source/Workspace/WorkspacePersistence.cs`
  - Add `public List<string> DismissedMissionTaskIds { get; set; } = new();` to `WorkspaceDocument`.
  - Add `DismissedMissionTaskIds = new(document.DismissedMissionTaskIds)` in `WorkspacePersistence.SavedState`.

- [ ] **Task 3: Implement `TeamPodService.DeleteMission` & Telemetry Reconcile Filter**
  - Target: `Source/Workspace/TeamPodService.cs`
  - Add `public bool DeleteMission(Guid missionId)`.
  - Implement `Unplace(bool redo)` companion function managing `workspace.Document.Zones` and `DismissedMissionTaskIds`.
  - In `Reconcile`, filter out teams matching `_dismissedTasks` or `workspace.Document.DismissedMissionTaskIds`.
  - Test: Add `TeamPodTests` verifying deletion, undo restoration, redo re-deletion, and telemetry suppression.

- [ ] **Task 4: Coordinate Mission Deletion in `OverviewManager`**
  - Target: `Source/Overlays/Overview/OverviewManager.Missions.cs`
  - Add `internal bool DeleteMission(Guid missionId)`.
  - Clean up unmanaged `AgentTerminalOverlayWindow` instances, reset `_terminalCard`, spawn card dissolution effects, clear selection, and refresh visuals.
  - Wire deletion callbacks into `ShowMissionIndex` and `ShowMission`.

- [ ] **Task 5: Update `MissionControlWindow` UI with Fluent Actions**
  - Target: `Source/Overlays/Overview/MissionControlWindow.cs`
  - In `ShowMissions`: add "Delete" action button (`SymbolRegular.Delete20`) to each mission row.
  - In `ShowMission`: add "All Missions" back button, add "Delete mission" header button, add "Delete" button on agent cards.
  - Test: Update `Tests/MissionControlWindowTests.cs` to test delete buttons rendering and callback invocation.

- [ ] **Task 6: Verification & Test Execution**
  - Run non-native unit tests:
    `powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt -Filter "Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview"`
  - Run desktop integration tests under named mutex:
    `powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt`

---

## 5. Test & Verification Strategy

### New & Updated Tests

#### 1. `Tests/MissionControlWindowTests.cs`
- **`ShowMissionsRendersDeleteButtonAndInvokesCallback`**:
  - Initializes `MissionControlWindow` on STA thread.
  - Calls `ShowMissions` with a test mission and a delete tracking delegate.
  - Finds the Delete button in the rendered row.
  - Triggers click and asserts that the delete delegate was called with the correct `ZoneView`.
- **`ShowMissionRendersDeleteMissionAndBackButton`**:
  - Calls `ShowMission` with delete mission and back delegates.
  - Verifies presence and click execution of "Delete mission" and "All Missions" buttons.
- **`ShowMissionRendersDeleteAgentButton`**:
  - Verifies agent card row contains "Delete" button and triggers agent deletion callback.

#### 2. `Tests/TeamPodTests.cs`
- **`DeleteMissionRemovesZoneAndAnnotationsWithAtomicUndoRedo`**:
  - Set up `WorkspaceHarness`, `AnnotationDocument`, `TeamPodService`.
  - Create mission via `CreateMission`, add 2 agents via `AddAgent`.
  - Assert 1 zone and 2 agent annotations exist.
  - Call `service.DeleteMission(zone.Id)`.
  - Assert zone removed from `workspace.Document.Zones` and annotations removed from `annotations.Items`.
  - Call `annotations.Undo(desktop)`:
    - Assert zone is restored with original properties (`Name`, `AgentTaskId`, `Bounds`, `Color`).
    - Assert all 2 agent annotations are restored.
  - Call `annotations.Undo(desktop, redo: true)`:
    - Assert zone and annotations removed again.
- **`DeletedMissionIsNotResurrectedByTelemetryReconciliation`**:
  - Reconcile a telemetry snapshot to spawn a mission.
  - Delete the mission via `service.DeleteMission(id)`.
  - Re-reconcile with the exact same snapshot.
  - Assert that `workspace.Document.Zones` does not recreate the deleted mission.
  - Perform `Undo(desktop)`:
    - Assert mission is restored.
  - Re-reconcile telemetry:
    - Assert mission remains intact without creating duplicate pods.
- **`DeleteEmptyMissionWithoutAnnotationsSucceedsAndUndosCleanly`**:
  - Create mission, do not add agents.
  - Call `DeleteMission`.
  - Assert zone removed.
  - Assert `Undo` restores zone cleanly.

---

## 6. Edge Cases & Failure Modes

1. **Mission Has Live Running Terminal Sessions**:
   - When user deletes a mission, `OverviewManager.DeleteMission` closes any active `AgentTerminalOverlayWindow`. The terminal pane detaches cleanly, ensuring no HWND leaks or lingering WPF visual trees.
2. **Deletion When Position is Locked**:
   - `zone.MissionPositionLocked` protects against accidental canvas drag gestures (`TryPlanMove`). Deliberate deletion in `MissionControlWindow` overrides the lock and removes the mission, preserving the lock state if undone.
3. **Save Failure During Deletion**:
   - If `workspace.SaveNow()` returns `false` (e.g. disk I/O failure), `Unplace` restores `workspace.Document.Zones` and rolls back `DismissedMissionTaskIds`, returning `false`. `AnnotationDocument` does not apply the deletion, and `_feedback.Text` reports failure.
4. **Desktop Switching Mid-Operation**:
   - `Unplace` verifies `workspace.Zones.DesktopId == desktop`. If the user switched desktops simultaneously, the operation safely aborts without cross-desktop contamination.
5. **Double Clicks on Delete Button**:
   - First click removes the mission and navigates/refreshes the view. Subsequent clicks do nothing because the zone is no longer present in `_zones.Items`.
