# Architecture Plan: Canvas-Native Project Kanban

| Field | Value |
| :--- | :--- |
| Task ID | `native_project_kanban` |
| Status | **PLAN_READY** |
| Worktree | `G:\Coding\Projects\Canvas\CanvasWindowComposer-native-kanban` |
| Branch / base | `agent/native-project-kanban` / `e93e4fbc43c4a8829434d8605bebc10aa58b406e` |
| Intended integration | `schnepg1/CanvasWindowComposer`, normally `main`; see the stacked-base warning in §13 |
| Triage | **MULTI-AGENT** — new module, Workspace schema/persistence, multiple UI files, shared-state regression risk |
| Phase to implement | **Phase 1 only**: project boards, task CRUD, dependencies, durable persistence, native WPF UI |
| Estimated implementation tasks | 9 |
| New native-category tests required | **No**; managed domain, file, and STA/WPF tests are sufficient. The normal full suite still includes the existing native phases. |
| Production packages added | **None** |

---

## 1. Problem statement and fixed scope

Canvas already has the correct project boundary: a non-mission, non-temporary `WorkspaceZone`. Phase 1 adds exactly one durable Kanban board to each such project area. A board exists independently of a project folder, so non-coding projects and areas without an attached folder work identically. Nested project areas have independent boards.

The first delivery must be useful as manual project tracking while establishing a clean execution boundary for a later deterministic Herdr dispatcher. It must not pretend that an agent ran merely because a user moved a card.

### Phase 1 delivers

- A Canvas-owned, UI-free Kanban domain assembly with its own versioned board schema.
- One board per regular project zone, keyed by the zone's stable `Guid`, not by name or folder path.
- Task create, read, edit, delete, archive/unarchive, explicit status transitions, and same-board prerequisite dependencies.
- Cycle prevention, dependency-aware entry into `Ready`, deterministic task ordering, and detached UI snapshots.
- Durable storage in the existing atomic `workspace.json` transaction, including `.tmp` replacement and `.bak` recovery.
- A native dark Fluent WPF board and task editor launched from the existing Projects window.
- Honest manual lifecycle behavior: no manual transition can create or alter `Running` execution state.

### Phase 1 explicitly does not deliver

- No dispatcher, worker loop, lease, heartbeat, run ID, agent assignment, retry policy, completion protocol, Herdr CLI/API call, or external runtime dependency.
- No Hermes code, Hermes-compatible schema, import path, or compatibility shim.
- No drag/drop, priorities, labels, comments, attachments, custom columns, cross-project dependencies, cross-project dashboard, or canvas-world task cards/connectors.
- No automatic dependency-driven status changes and no automatic archiving.
- No SQLite package, new background thread, timer, render pump, D3D/DWM work, native hook, or persisted HWND.
- No changes to project-zone geometry, canvas layout, membership, camera state, or existing `WorkflowLayoutEngine` behavior.

---

## 2. Reconnaissance findings and patterns to reuse

The following are concrete base-commit findings, not proposed parallel architectures:

- `WorkspaceZone.Id` (`Source/Workspace/WorkspaceModels.cs`) is the durable project identity. `ZoneService` scopes commands to the active virtual desktop and rejects temporary/mission projects where required.
- `WorkspaceDocument`, `WorkspacePersistence.SavedState`, and `WorkspaceStore` provide one atomic document transaction. `WorkspaceStore` writes and flushes a same-directory `.tmp`, replaces the primary while retaining `.bak`, tries primary then backup on load, preserves corrupt bytes, and disables writes after an unrecoverable load through `WorkspacePersistence`.
- `WorkspacePersistence.SavedState` manually clones persisted state. Boards must be added there explicitly; adding a model property alone would lose boards on save or leave mutable aliases.
- `ZoneService` follows the required UI-free command pattern. A sibling `KanbanService` can own board commands without giving WPF access to the mutable document.
- `ZoneWorkspaceWindow` is the existing project chrome. Its optional-callback constructor pattern allows a new `Open board…` callback without breaking existing tests or `Tools/ZonePreview` call sites.
- `ZoneUi` creates the Projects window and owns its lifetime. `ZoneMembersWindow`/`ZoneSkillsWindow` establish the owned-modal-dialog pattern. `ZoneTheme.Apply` supplies the existing dark Fluent styling without another package or a style refactor.
- `WorkflowLayoutEngine` already uses topological ranking and connector source/target concepts. Reuse the **DAG reasoning and prerequisite → dependent direction**, not its window/zone generation code. Extracting or modifying that engine would add regression surface without helping a column board.
- `Tests/Kanban` can follow the `Tests/CanvasView` precedent: pure module tests live in the main test project while the module itself remains `net10.0`. A separate test project and duplicate xUnit dependency are unnecessary.
- `Tests/TestDoubles/WorkspaceHarness.cs` and `MemoryWorkspaceStore` cover command/persistence behavior without a desktop. `ZoneWorkspaceViewTests` establishes bounded STA tests for WPF logical trees.
- No Hermes symbol or schema exists in this base. `agent/project-issue-tracker` contains only a different, planning-only issue-tracker proposal; it has no implementation to reuse and must not become a compatibility constraint.

---

## 3. Target architecture and phase boundaries

```text
Regular WorkspaceZone (stable ProjectId)
              |
              v
Source/Workspace/KanbanService        Source/Application
  - active-desktop/project guard        ProjectBoardWindow
  - lazy board creation                 ProjectTaskEditorWindow
  - one save + Changed per mutation       ^ owned modal WPF; detached views only
  - Workspace status semantics           |
              |                          |
              v                          |
Modules/Kanban (net10.0, no UI/OS/app) ---+
  KanbanBoard / KanbanTask schema v1
  transition and dependency rules
  validation, cloning, immutable views
  manual CRUD aggregate service
              |
              v
WorkspaceDocument.KanbanBoards
  WorkspaceStore atomic JSON + .bak

Later phase, not compiled in phase 1:
  deterministic execution coordinator
    -> separate run/lease store (SQLite is the likely choice then)
    -> IAgentExecutionAdapter implemented by a Herdr adapter
    -> atomic Ready -> Running lease acquisition
    -> heartbeat/completion/recovery protocol
    -> Running -> Review; human Review -> Done
```

### Dependency direction

- `Modules/Kanban` references only the .NET base library. It must not reference WPF, WinForms, Win32, `Source/`, CanvasView, Ai, Herdr, or Hermes.
- `Source/Workspace` may use Kanban module contracts. It remains UI-free and must not reference overlays or hosting types.
- `Source/Application` and `Source/Overlays/ZoneUi.cs` may use Workspace and Kanban view contracts.
- The WPF windows receive `IKanbanCommands`; they never receive or mutate `WorkspaceDocument`, `KanbanBoard`, or `KanbanTask` persistence objects.

---

## 4. Phase-1 domain contract

### 4.1 Persisted model (`Modules/Kanban/KanbanModels.cs`)

Use mutable classes only at the persistence/aggregate boundary, matching Workspace's existing JSON style. Public consumers receive immutable views.

```csharp
public enum KanbanTaskStatus
{
    Backlog = 0,
    Ready = 1,
    Running = 2,
    Review = 3,
    Done = 4,
    Blocked = 5,
    Archived = 6
}

public sealed class KanbanBoard
{
    public int SchemaVersion { get; set; } = 1;
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public List<KanbanTask> Tasks { get; set; } = new();
}

public sealed class KanbanTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public KanbanTaskStatus Status { get; set; }
    public List<Guid> DependencyIds { get; set; } = new();
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
```

Serialize `KanbanTaskStatus` as its stable string name using the built-in `System.Text.Json` enum converter. Keep the existing Workspace PascalCase property naming; do not introduce a second JSON policy or an external schema dialect.

Additional contracts in the same file:

- `KanbanTaskDraft(string Title, string Description, IReadOnlyCollection<Guid> DependencyIds)` — create/edit input; no status, timestamps, board ID, or task ID supplied by WPF.
- `KanbanTaskView` — immutable task ID, title, description, status, sorted dependencies, sorted `UnmetDependencyIds`, created/updated timestamps.
- `KanbanBoardView(Guid Id, Guid ProjectId, IReadOnlyList<KanbanTaskView> Tasks)` — a detached, internally consistent snapshot.
- `KanbanError`: `None`, `ProjectNotFound`, `TaskNotFound`, `InvalidInput`, `InvalidBoard`, `InvalidTransition`, `DependenciesNotReady`, `DependencyCycle`, `TaskReferenced`, `ExecutionControlled`, `LimitReached`, `PersistenceFailed`.
- `KanbanResult(KanbanError Error, string? Message)` with `Success => Error == KanbanError.None`. Every failure has a user-safe message; success has a null message.

There are deliberately **no** `AgentId`, `RunId`, lease, heartbeat, attempt, worker output, or execution status fields in the v1 task schema.

### 4.2 Limits and normalization (`KanbanRules.cs`)

Define public constants so UI validation and persistence validation cannot drift:

- `CurrentBoardSchemaVersion = 1`
- `MaximumTasksPerBoard = 2000`
- `MaximumDependenciesPerTask = 64`
- `MaximumTitleLength = 200`
- `MaximumDescriptionLength = 32000`

Rules:

1. Trim `Title`; require 1–200 characters after trimming. Preserve description text but require non-null and at most 32,000 characters.
2. Require non-empty board/project/task/dependency IDs.
3. Dependencies belong to the same board, are unique, exclude self, and are stored sorted by `Guid`.
4. `DependencyIds` means **prerequisites**. If `A.DependencyIds` contains `B`, the conceptual edge is `B → A`.
5. Reject direct and transitive cycles using iterative DFS or Kahn's algorithm with ordinal ID tie-breaking. Do not recurse over user-controlled graphs.
6. `CreatedAtUtc`/`UpdatedAtUtc` are normalized to UTC. Require finite/non-default values, zero offset after normalization, and `UpdatedAtUtc >= CreatedAtUtc`.
7. Require defined status values and a non-null task/dependency list. Require `SchemaVersion == 1`.
8. Workspace validation additionally requires unique board IDs, unique `ProjectId`, globally unique task IDs, at most one board per regular zone, and no orphan/temporary/mission-zone boards.
9. Expose `KanbanRules.Clone(KanbanBoard)`, `ToView(KanbanBoard?)`, `TryValidate(KanbanBoard?, out string error)`, `AllowedTransitions(KanbanTaskStatus)`, and `UnmetDependencies(...)`. Cloning is a deep copy, including dependency lists.
10. Snapshot order is status enum order, then `CreatedAtUtc`, then `Id`; WPF must not depend on JSON list order. Unmet dependencies are those whose current status is not `Done`.

### 4.3 Manual lifecycle — no fake runs

`KanbanRules.AllowedTransitions` is the only UI/policy transition table:

| Current | Allowed manual targets |
| :--- | :--- |
| `Backlog` | `Ready`, `Blocked`, `Archived` |
| `Ready` | `Backlog`, `Review`, `Blocked`, `Archived` |
| `Running` | **None — execution-controlled** |
| `Review` | `Ready`, `Done`, `Blocked`, `Archived` |
| `Done` | `Review`, `Archived` |
| `Blocked` | `Backlog`, `Ready`, `Archived` |
| `Archived` | `Backlog` |

Additional invariants:

- New tasks always start in `Backlog`.
- Entering `Ready` requires every dependency to be `Done`. `Archived`, missing, `Running`, or any other state does not satisfy a prerequisite.
- `Blocked` is explicitly user-selected; unresolved dependencies do not silently change a card to `Blocked`.
- `Ready → Review` means the user is recording work completed outside Canvas. The editor must state this; it does not represent an agent completion.
- `Running` is included only as the future execution-owned state. Phase 1 cannot transition into or out of it, edit a running task, or delete/archive it. If such a record is encountered, render it read-only.
- Readiness is a transition gate and a live view calculation, not a maintained invariant. Reopening a prerequisite does not rewrite dependent cards. Existing `Ready` cards may display unmet dependencies; any later dispatcher must re-evaluate readiness at lease acquisition.

### 4.4 Aggregate mutations (`KanbanBoardService.cs`)

Use a UI-free service over one board with explicit signatures equivalent to:

```csharp
public KanbanResult CreateTask(
    KanbanTaskDraft draft, Guid newTaskId, DateTimeOffset utcNow, out Guid createdTaskId);
public KanbanResult UpdateTask(
    Guid taskId, KanbanTaskDraft draft, KanbanTaskStatus targetStatus, DateTimeOffset utcNow);
public KanbanResult DeleteTask(Guid taskId);
```

Behavior:

- Validate the aggregate and all inputs before applying an edit. A domain failure leaves the board byte-for-byte logically unchanged.
- Create enforces the task limit and starts in `Backlog`; `createdTaskId` is empty only when domain creation itself was rejected.
- Update handles text, dependencies, and one optional status change as **one logical mutation**. Validate the replacement graph and transition before assigning fields. Update `UpdatedAtUtc` only for an actual change; never change `CreatedAtUtc` or ID.
- Delete rejects `Running` and rejects deletion when **any** task, including an archived task, references the target. Do not cascade dependency removal. The UI offers archive as the non-destructive alternative.
- No-op updates return success without fabricating a new timestamp.

---

## 5. Workspace command adapter

### 5.1 `IKanbanCommands` (`Source/Workspace/KanbanContracts.cs`)

```csharp
internal interface IKanbanCommands
{
    event Action? Changed;
    KanbanBoardView? GetBoard(Guid projectId);
    KanbanResult CreateTask(Guid projectId, KanbanTaskDraft draft, out Guid taskId);
    KanbanResult UpdateTask(
        Guid projectId, Guid taskId, KanbanTaskDraft draft, KanbanTaskStatus targetStatus);
    KanbanResult DeleteTask(Guid projectId, Guid taskId);
}
```

`GetBoard` returns null when the regular project has no persisted board yet and always returns a detached view. Opening or searching a board must not create a board or cause a save.

### 5.2 `KanbanService` (`Source/Workspace/KanbanService.cs`)

Construct it beside `ZoneService` in `WorkspaceService` and expose `internal KanbanService Kanban { get; }` (or `IKanbanCommands` if a concrete test seam is unnecessary):

```csharp
KanbanService(
    WorkspaceDocument document,
    Func<Guid> activeDesktop,
    Func<bool> save,
    Func<Guid>? newId = null,
    Func<DateTimeOffset>? utcNow = null);
```

- Resolve the project by `ProjectId` **and active desktop** on every command. Only `!IsTemporaryArea && !IsMission` zones are eligible. Stale IDs cannot mutate another desktop or recreate a deleted project.
- Use injected GUID/UTC factories for deterministic direct service tests; production defaults are `Guid.NewGuid` and `DateTimeOffset.UtcNow`.
- On first successful create, construct a board with a new board ID and `ProjectId`, apply domain creation, then add it to `Document.KanbanBoards`. Do not retain an empty board if domain validation fails.
- Existing-board mutations apply the domain operation, then call the supplied save exactly once and raise `Changed` exactly once. A domain rejection neither saves nor raises `Changed`.
- Follow existing ZoneService failure semantics: a failed save leaves the validated mutation in memory for Workspace retry, still raises `Changed`, and returns `PersistenceFailed` with “in memory; not saved” wording. Never report “Saved.” The create `out taskId` remains valid after a persistence failure because the task exists in memory.
- `WorkspaceService` uses `() => Save("kanban")`; existing `Status`, `AutosaveFailing`, and `SaveStateChanged` behavior therefore remains centralized.
- All calls occur on the existing application/UI path. Do not add locks or background access in phase 1.

---

## 6. Persistence model and migration

### 6.1 Embedded atomic JSON is the phase-1 choice

Add to `WorkspaceDocument`:

```csharp
public List<KanbanBoard> KanbanBoards { get; set; } = new();
```

A representative v2 fragment is:

```json
{
  "Version": 2,
  "KanbanBoards": [
    {
      "SchemaVersion": 1,
      "Id": "0f0c...",
      "ProjectId": "a9b2...",
      "Tasks": [
        {
          "Id": "71c4...",
          "Title": "Draft launch checklist",
          "Description": "",
          "Status": "Backlog",
          "DependencyIds": [],
          "CreatedAtUtc": "2026-12-07T10:00:00+00:00",
          "UpdatedAtUtc": "2026-12-07T10:00:00+00:00"
        }
      ]
    }
  ]
}
```

Reasons for JSON now:

- Board and zone lifecycle share one transaction; there is no cross-file orphan window.
- Existing atomic replacement, backup recovery, load-failure write lockout, status reporting, and test doubles are reused unchanged in principle.
- Phase 1 has a single application writer, low mutation frequency, bounded records, and no lease/heartbeat queries.
- No production package or native SQLite asset is needed.

`WorkspacePersistence.SavedState` must deep-clone every board and task. `WorkspaceStore.Validate` must call board validation and check all Workspace-level identity/project invariants before either load or save.

### 6.2 Workspace format v1 → v2 is required for downgrade safety

Do **not** leave `WorkspaceDocument.Version` at 1. An older build would ignore the unknown board property and silently drop boards on its next save.

- Set `WorkspaceStore.CurrentVersion = 2`; new `WorkspaceDocument.Version` defaults to 2.
- Load accepts version 1 or 2. A v1 document receives default empty `KanbanBoards`, is migrated in memory to v2, then validated. Existing v1 geometry, zones, cameras, and recovery behavior remain unchanged.
- Save accepts and writes only v2. Normal startup/change persistence writes the migrated version through the existing atomic path.
- Unsupported versions and invalid board data follow existing failure behavior: try `.bak`; if neither copy is valid, preserve both files and disable saving for the session.
- Older Canvas builds do not silently accept a v2 primary as their v1 format. Existing backup/corrupt-preservation behavior remains the final guard against downgrade data loss.
- Extract the existing 16 MiB load limit to a shared constant and enforce it on the temporary serialization before replacement as well. An oversized save must delete `.tmp` and leave both prior primary and `.bak` untouched rather than create a file the next load rejects.

### 6.3 Project removal is an explicit board deletion

`ZoneService.Remove` removes the zone and its `KanbanBoards` entry in the same in-memory mutation and same save. Existing mission-only direct zone-removal paths do not own regular-project boards and need no Kanban dependency.

Update both user confirmation surfaces before implementation is considered complete:

- `ZoneWorkspaceWindow.Remove`: state that the project board/tasks are deleted with the area while windows/files remain.
- `WorkspaceInteractionDialogs.CreateDeleteAreaDialog`: add the same warning for both border-only and delete-everything choices.

No silent cascade occurs without these confirmations. A failed save follows existing zone semantics: the deletion remains in memory for retry and is not reported as durably saved.

### 6.4 Migration seam and future run storage

`IKanbanCommands`, `KanbanBoardService`, independent `SchemaVersion`, and detached views are the seams. A later `IKanbanBoardRepository` can extract the current embedded-Workspace adapter without changing WPF or lifecycle rules. Board JSON may remain the board source of truth even after execution storage arrives.

For future worker runs, prefer a **separate SQLite run/lease journal**, introduced only with that phase. Atomic JSON is a poor fit for frequent heartbeats, compare-and-swap leases, concurrent readers, and recovery queries; rewriting `workspace.json` per heartbeat would also risk layout writes and cause churn. Do not add SQLite speculatively now. The later migration must be transactional/versioned and must retain the Workspace `.bak` until board data is verified in any replacement store.

---

## 7. Native WPF behavior

### 7.1 Entry point and ownership

- Add `Action<Guid>? openBoard = null` as the final optional constructor parameter of `ZoneWorkspaceWindow`.
- Add an `Open board…` button in the selected-project details. It is visible when the callback exists and enabled only for a regular, non-mission, non-temporary area. A project folder is **not** required.
- `ZoneUi` supplies the callback, resolves the current zone, creates `ProjectBoardWindow`, sets `Owner` to the Projects window, and calls `ShowDialog()`.
- The board and editor are ordinary owned WPF windows, not new canvas overlays. Use `ZoneTheme.Apply`; do not set `Topmost`, call `SetWindowPos`, register a new render pump, or change `OverviewManager`/`CanvasLayerCoordinator`. The already coordinated owner supplies the canvas-layer relationship.
- Keep the existing constructor calls source-compatible. No board window geometry or HWND enters Workspace state.

### 7.2 `ProjectBoardWindow`

Suggested dimensions are 1180×720 with a 900×560 minimum; use horizontal scrolling rather than compressing columns into unreadability.

- Header: project name, active/archived counts, `New task`, `Show archived`, and `Close`.
- Columns in lifecycle order: `Backlog`, `Ready`, `Running`, `Review`, `Done`, `Blocked`. `Archived` appears only when `Show archived` is checked; archived cards are excluded otherwise.
- Each card is keyboard accessible and shows title, dependency count, unmet-dependency warning when applicable, and updated timestamp. Activate a card to open its editor. Sort by `CreatedAtUtc`, then `Id` within each column.
- `Running` has no add/drop/manual move affordance. Its empty explanation is “Reserved for agent execution in a later phase.” Any loaded running card is read-only.
- No drag/drop is required in phase 1. Status is an explicit editor choice filtered through `AllowedTransitions` and revalidated by the service.
- A short header note states: “Canvas does not start agents in this phase. Moving a task to Review records work completed outside Canvas.”
- Refresh from `IKanbanCommands.Changed` and `IZoneCommands.Changed`; unsubscribe on close. Preserve `Show archived` and selected task where practical. If the project disappears or becomes ineligible after a desktop switch/removal, close the board or make it read-only with a clear message; never retain a writable stale `ProjectId`.
- Empty projects show a useful empty state and do not create/save a board until the first valid task is created.

### 7.3 `ProjectTaskEditorWindow`

Use an owned modal dialog with stable automation names:

- `TaskTitle`: single-line, max 200, required after trim.
- `TaskDescription`: multiline, max 32,000.
- `TaskStatus`: current status plus only allowed manual targets. New tasks are fixed to `Backlog`; running tasks have the entire editor read-only.
- `TaskDependencies`: checkbox list of every other task in the same board, sorted by title then ID. Display each prerequisite's current status. Keep archived dependencies visible rather than silently dropping them.
- `Save`, `Delete`, and `Cancel`. Delete is hidden for new tasks, disabled for running tasks, and requires a confirmation that names the task. Suggest archive instead when deletion is rejected because another task depends on it.

Save calls exactly one create/update command. On validation, cycle, readiness, reference, or persistence failure, keep the editor open and dirty and show the returned message. On success, close only that editor and refresh the board. Never write status directly to a view or model.

---

## 8. Exact proposed file/layout changes

### New production/module files

| File | Responsibility |
| :--- | :--- |
| `Modules/Kanban/CanvasDesktop.Kanban.csproj` | `net10.0`, nullable + implicit usings, no package/project references |
| `Modules/Kanban/packages.lock.json` | Empty net10 lock graph, generated by restore |
| `Modules/Kanban/AGENTS.md` | UI-free, no app/OS references, versioned-contract and deterministic-time rules |
| `Modules/Kanban/KanbanModels.cs` | Schema, draft/view/result contracts, enum serialization |
| `Modules/Kanban/KanbanRules.cs` | Limits, normalization, validation, clone/views, DAG/readiness, transition table |
| `Modules/Kanban/KanbanBoardService.cs` | Atomic aggregate CRUD and manual status updates |
| `Source/Workspace/KanbanContracts.cs` | `IKanbanCommands` UI/application seam |
| `Source/Workspace/KanbanService.cs` | Zone/desktop guard, lazy creation, Workspace save/event adapter |
| `Source/Application/ProjectBoardWindow.cs` | Native board columns/cards and lifecycle-safe refresh |
| `Source/Application/ProjectTaskEditorWindow.cs` | Create/edit/dependencies/status/delete dialog |

### Modified production and build files

| File | Exact change |
| :--- | :--- |
| `CanvasDesktop.slnx` | Add `Modules/Kanban/CanvasDesktop.Kanban.csproj`; no new test project |
| `Source/CanvasDesktop.csproj` | Add the Kanban project reference |
| `Source/GlobalUsings.cs` | Add `global using CanvasDesktop.Kanban;` |
| `Source/Workspace/WorkspaceModels.cs` | Add `List<KanbanBoard> KanbanBoards`; default Workspace version 2 |
| `Source/Workspace/WorkspacePersistence.cs` | Include deep-cloned boards in `SavedState` and therefore fingerprints/saves |
| `Source/Workspace/WorkspaceStore.cs` | v1→v2 migration, v2-only saves, board/global validation, save-size guard |
| `Source/Workspace/WorkspaceService.cs` | Construct/expose `KanbanService` with the same Document/desktop/save callbacks |
| `Source/Workspace/ZoneService.cs` | Remove the project board in the same confirmed zone-removal mutation |
| `Source/Application/ZoneWorkspaceWindow.cs` | Optional open-board callback/button; board-aware removal warning |
| `Source/Application/WorkspaceInteractionDialogs.cs` | Board/task deletion warning in area confirmation |
| `Source/Overlays/ZoneUi.cs` | Supply callback and own the modal board interaction; no layer/render changes |
| `Source/packages.lock.json` | Add only the new project lock entry through restore |
| `Tests/packages.lock.json` | Restore-updated transitive project entry |
| `Tools/PerformanceHarness/packages.lock.json` | Restore-updated transitive project entry |
| `Tools/ZonePreview/packages.lock.json` | Keep the non-solution app's dependent lock graph synchronized too |
| `Tests/CanvasDesktop.Tests.csproj` | Add `Using Include="CanvasDesktop.Kanban"` if tests do not use explicit usings |

### New focused tests

| File | Coverage |
| :--- | :--- |
| `Tests/Kanban/KanbanRulesTests.cs` | Validation, transition matrix, readiness, cloning/views, DAG edge cases |
| `Tests/Kanban/KanbanBoardServiceTests.cs` | CRUD, timestamps, atomic rejection, deletion references, running guard |
| `Tests/Workspace/KanbanPersistenceTests.cs` | v1 migration, roundtrip, backup recovery, invalid data, size guard, downgrade-safe version |
| `Tests/Workspace/KanbanServiceTests.cs` | Desktop/project scoping, lazy create, save/events, failure retention, zone lifecycle |
| `Tests/Application/ProjectBoardWindowTests.cs` | STA columns, archived/running behavior, editor operations/errors, entry callback |

### Targeted existing tests and guides

- Extend `Tests/Workspace/ZoneTests.cs`, `WorkspaceTests.cs`, and `ZoneWorkspaceViewTests.cs` only where their existing persistence/removal/project-button behavior needs v2 or board assertions. Do not rewrite unrelated tests to match implementation details.
- Update root `AGENTS.md` with `Modules/Kanban`; `Source/Workspace/AGENTS.md` with the new command/persistence files; `Source/Application/AGENTS.md` with board chrome; and `Tests/AGENTS.md` with `Tests/Kanban/`. These are required structure-guide updates, not optional documentation.

No changes are planned under `Native/`, `Source/System/`, `Modules/Ai`, `Source/Ai`, `Modules/CanvasView/Workflow*`, or `OverviewManager*`.

---

## 9. Atomic implementation checklist

### T1 — Create the isolated module and solution wiring

- **Files:** module csproj/AGENTS/lock file, `CanvasDesktop.slnx`, app project/global usings, dependent lock files, root/Tests guides.
- **Work:** Add only the `net10.0` assembly and project references. Use no package reference. Generate locks through NuGet, including the non-solution ZonePreview lock.
- **Verification:** locked restore and Release build succeed; inspect diffs to ensure no package upgrades or unrelated lock churn. Domain has no UI/app references.

### T2 — Implement versioned models and deterministic rules

- **Files:** `KanbanModels.cs`, `KanbanRules.cs`, `KanbanRulesTests.cs`.
- **Work:** Implement §4.1–§4.3 exactly, including deep cloning, detached views, iterative cycle detection, stable sorting, and the complete manual transition table.
- **Verification:** Theory-test every current/target status pair; direct/indirect/self cycles; archived/non-done dependencies; invalid IDs/lists/timestamps/schema/limits; clone/view mutation isolation.

### T3 — Implement aggregate CRUD

- **Files:** `KanbanBoardService.cs`, `KanbanBoardServiceTests.cs`.
- **Work:** Implement create/update/delete with all validation before mutation and one update path for draft + status.
- **Verification:** Create defaults and normalization; created/updated timestamps; no-op updates; invalid operations leave state unchanged; referenced and running deletion/edit guards; task/dependency limits.

### T4 — Integrate v2 Workspace persistence

- **Files:** `WorkspaceModels.cs`, `WorkspacePersistence.cs`, `WorkspaceStore.cs`, `KanbanPersistenceTests.cs`, focused existing Workspace tests.
- **Work:** Add boards, deep clones, validation, migration, and pre-replacement size enforcement. Do not bypass existing atomic write/recovery code.
- **Verification:** Legacy minimal v1 JSON loads with no boards and saves v2; all task fields survive roundtrip; corrupt primary recovers the board-containing backup; invalid primary+backup remain byte-identical and disable writes; duplicate/orphan/cyclic boards are rejected; oversized save cannot replace prior files; serialized data contains no handle/HWND field.

### T5 — Add the Workspace command service

- **Files:** `KanbanContracts.cs`, `KanbanService.cs`, `WorkspaceService.cs`, `KanbanServiceTests.cs`, Workspace guide.
- **Work:** Implement active-desktop regular-zone resolution, lazy board creation, detached reads, one save/event per accepted mutation, and existing save-failure semantics.
- **Verification:** Opening does not write; two projects/desktops cannot see each other's tasks; nested projects remain independent; stale/deleted IDs fail; first create makes exactly one board; save failure retains one in-memory task and retry does not duplicate it; events/unchanged no-ops are counted.

### T6 — Close the project-deletion lifecycle

- **Files:** `ZoneService.cs`, both deletion confirmation surfaces, focused Zone/WPF tests.
- **Work:** Delete board and zone together only after existing confirmation and update both warning texts.
- **Verification:** Board disappears with its project in the same saved document; another project is unaffected; cancellation changes nothing; failed save is not called durable; existing border-only/everything behavior for windows/notes is unchanged.

### T7 — Build the board and connect the Projects entry

- **Files:** `ProjectBoardWindow.cs`, `ZoneWorkspaceWindow.cs`, `ZoneUi.cs`, Application guide, board/ZoneWorkspace STA tests.
- **Work:** Implement columns, cards, empty states, archive visibility, running explanation, project eligibility, owned modal creation, event cleanup, and optional-callback compatibility.
- **Verification:** Correct project ID is launched; regular areas without folders work; temporary/mission areas cannot open; cards group/sort correctly; archived toggling and read-only running work; no new canvas layer/native behavior is introduced.

### T8 — Implement task editor operations

- **Files:** `ProjectTaskEditorWindow.cs` (plus board partial/helper only if strictly needed), `ProjectBoardWindowTests.cs`.
- **Work:** Add title/description/dependency/status editing, create/save/delete confirmations, and failure/dirty-state behavior using only `IKanbanCommands`.
- **Verification:** STA tests drive create, edit, legal status change, dependency cycle rejection, not-ready rejection, referenced delete rejection, running read-only state, and save failure. Confirm no direct mutable model is exposed and success messages never appear on persistence failure.

### T9 — Full regression, visual smoke, and handoff audit

- Run the locked build and complete serialized Release suite in §10.
- Manually smoke the owned board over visible Canvas at normal/high DPI and minimum size: open/close, keyboard navigation, all columns, long titles, horizontal/vertical scrolling, editor modality, and restart persistence.
- Audit the final diff for Hermes/Herdr/runtime references, accidental execution fields, UI references in module/Workspace, missing board clone/validation paths, unrelated lock changes, and stacked-base scope.
- Record test results and any unexecuted manual check honestly for the Reviewer. Do not commit from the Architect role.

---

## 10. Verification commands and native requirements

From this worktree, the Programmer runs (the Architect has not run them):

```powershell
dotnet restore CanvasDesktop.slnx --locked-mode
dotnet build CanvasDesktop.slnx -c Release --no-restore

powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 `
  -Configuration Release -NoPrompt `
  -Filter "FullyQualifiedName~Kanban|FullyQualifiedName~ProjectBoard"

powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 `
  -Configuration Release -NoPrompt
```

Use `--force-evaluate` only for the intentional T1 lock-file generation, including a targeted restore for `Tools/ZonePreview/CanvasDesktop.ZonePreview.csproj`; return to `--locked-mode` afterward. Do not update package versions.

All new tests are non-native: domain tests are in-memory, persistence tests use per-test temporary directories, and WPF tests use the existing bounded STA pattern without showing real desktop windows. Do not assign a `Native*` category merely because WPF objects are constructed. No new test should move a real window, create a thumbnail/D3D device, inspect foreground state, or install an input hook.

The unfiltered `Run-Tests.ps1` invocation remains mandatory and executes existing native categories under `Global\CanvasWindowComposer.Tests`. Close Canvas through its tray/`--exit` path first. Do not run direct `dotnet test` in parallel or bypass the mutex.

---

## 11. Edge cases and required failure behavior

| Case | Required behavior |
| :--- | :--- |
| Workspace predates boards | Load v1 with an empty board list, preserve all existing state, migrate atomically to v2 on save |
| Primary JSON damaged | Recover board and layout together from `.bak`; preserve corrupt primary bytes |
| Primary and backup invalid/unsupported | Keep files unchanged, expose Workspace error, disable all writes for the session |
| Save fails after a valid mutation | Retain one in-memory mutation, notify UI, return `PersistenceFailed`, allow normal Workspace retry; never claim durable success |
| Save would exceed 16 MiB | Remove `.tmp`; prior primary and `.bak` remain intact |
| Dependency is archived/reopened/not done | Show unmet; reject a new transition into `Ready`; do not silently rewrite existing statuses |
| Dependency edit would cycle | Reject whole update; preserve previous title/description/status/dependencies |
| Delete prerequisite | Reject while any task references it; offer archive; never silently erase references |
| Project renamed/moved/recolored/folder changed | Board unchanged because identity is `WorkspaceZone.Id` |
| Project removed after confirmation | Zone and board removed in one Workspace mutation; unrelated boards unchanged |
| Desktop changes with board open | Commands re-resolve project/desktop; stale writes fail; window closes or becomes explicitly read-only |
| Running record appears | Read-only; no manual status/edit/delete/archive operation and no claim that a live process exists |
| Old application opens new data | v2 prevents silent acceptance/drop of boards; recovery files are preserved by existing load rules |

---

## 12. Versioned path to later Herdr execution (design only)

A later architecture phase should add these contracts without redefining the phase-1 board:

1. **Execution catalog:** explicitly configured Canvas agent definitions and capability/eligibility rules. A Herdr identifier is adapter data, not a board-task compatibility format.
2. **Run journal:** separate versioned records containing `RunId`, `TaskId`, `BoardId`, agent identity, attempt, run state, lease expiry, heartbeat, timestamps, and completion/failure evidence. Prefer SQLite transactions for lease compare-and-swap and heartbeat queries.
3. **Deterministic dispatcher:** one serialized writer; projects ordered by `ProjectId`, candidates by `CreatedAtUtc` then `TaskId`; filter `Ready`, all dependencies currently `Done`, eligible agent, and no active lease. Use injected UTC and monotonic clocks.
4. **Atomic acquisition:** one transaction changes `Ready → Running` and creates the active lease. A board status alone never proves a live worker.
5. **Execution adapter:** a narrow `IAgentExecutionAdapter` implemented later for Herdr. It starts/cancels/observes external work; domain code remains runtime-agnostic.
6. **Heartbeat/recovery:** heartbeats update only the run journal. Expiry stops/reconciles the adapter and follows an explicit retry-to-`Ready` or human-attention-to-`Blocked` policy. Never rewrite Workspace layout or JSON on every heartbeat.
7. **Completion/review:** valid completion evidence changes `Running → Review`; it does not auto-complete to `Done`. Humans retain `Review → Done` or `Review → Ready`. Recovery is idempotent on `RunId` and stale completions cannot overwrite a newer attempt.

If board persistence itself later needs new fields, increment `KanbanBoard.SchemaVersion` and supply an explicit migration. Do not repurpose `Description`, dependency IDs, or status names as an execution side channel.

---

## 13. Merge and regression risk assessment

- **Stacked-base hazard:** `e93e4fb` is also the head of `agent/overview-mission-decomposition` and contains two overview-refactor commits beyond `origin/main` (`ca98437`, `e93e4fb`). Merging this branch directly into a target lacking that base also merges those changes. The Merger must confirm that the integration target intentionally contains/accepts the overview decomposition; otherwise the Kanban commits must be transplanted onto an approved fresh base through the normal reviewed git workflow. Do not hide this in a merge.
- The plan deliberately avoids `OverviewManager*` and the files changed by those two commits, so direct Kanban conflict surface is low.
- `WorkspaceStore`, `WorkspacePersistence.SavedState`, `ZoneService`, and `ZoneWorkspaceWindow` are shared/high-traffic files. Keep edits additive/localized and use the final optional callback to avoid call-site churn.
- Workspace v2 is the largest behavioral risk. Legacy-load, backup, invalid-load lockout, downgrade safety, and full existing Workspace tests are mandatory before approval.
- Save failure mutates memory before persistence in existing ZoneService semantics. The new adapter must match rather than invent rollback behavior that would make later periodic saves inconsistent.
- The planning-only `agent/project-issue-tracker` branch represents possible future product overlap, not code conflict. Do not combine its folder/GitHub store, external schema, or UI into this phase without a new user decision.
- No native rendering, HWND lifetime, or dispatcher-affinity extension is introduced. WPF remains on its UI thread, Workspace/module files remain UI-free, and no file I/O is added to render/frame callbacks.

---

## Handoff contract

```yaml
status: "PLAN_READY"
task_id: "native_project_kanban"
target_branch: "main (confirm stacked base e93e4fb before merge)"
plan_path: ".agents/specs/ARCHITECTURE_PLAN_native_project_kanban.md"
estimated_tasks: 9
requires_native_tests: false
phase_1_only: true
production_code_modified_by_architect: false
builds_run_by_architect: false
```
