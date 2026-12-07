# OverviewManager Decomposition Plan

## Task board

- **Task ID:** `overview_manager_staged_decomposition`
- **Status:** `PLAN_READY` — remaining stages are not started.
- **Target branch:** `main`
- **Planning baseline:** `c599bc2` (recheck the current branch and work in flight before each stage).
- **Next stage:** S0, ownership and verification map.
- **Scope:** improve maintainability by extracting cohesive state and behavior; preserve existing user-visible behavior.
- **Native tests:** assess for each stage; UI, window lifecycle, input, rendering or native interop changes require the applicable serialized native coverage and a desktop check.

| ID | Stage | Status | Depends on | Completion evidence |
| :--- | :--- | :--- | :--- | :--- |
| S0 | Map current ownership and choose the first narrow slice | NOT_STARTED | — | — |
| S1 | Extract a cohesive annotation slice | NOT_STARTED | S0 | — |
| S2 | Resolve occupied tray and docked-editor ownership | NOT_STARTED | S1 | — |
| S3 | Extract a cohesive agent-plug state slice | NOT_STARTED | S0, S2 | — |
| S4 | Simplify remaining mission orchestration where justified | NOT_STARTED | S0 | — |
| S5 | Final boundary and regression assessment | NOT_STARTED | S1–S4 | — |

### How the orchestrator tracks work

- Treat this table as the single progress record for this task. Update a stage to `IN_PROGRESS`, `BLOCKED`, `DONE` or `SKIPPED` as appropriate; record the owner, branch, blocker or reason, implementation/review/merge commits, test results and outstanding risks in a dated entry below. `SKIPPED` requires an evidence-based reason and independent review.
- Reconcile against current `main` and active work before claiming a stage. Complete one reviewable slice at a time; split a stage into smaller tracked entries if its boundary is still too broad. Do not mark a stage done until its acceptance checks, independent review and integration are recorded.
- Follow repository `AGENTS.md` for worktrees, role handoffs, builds and serialized tests. Do not run desktop/native suites concurrently. Record existing failures separately from new regressions; a failed check is not a pass.

### Stage acceptance criteria

**S0 — Ownership map.** Reinspect the current code and tests, including the already extracted mission hosts and `AgentTrayDropSession`. List the owner and lifecycle of candidate state, callers, dependencies, thread/dispatcher affinity, event subscriptions, disposal, and the behavior and tests at risk. Pick a small annotation slice for S1; document its proposed interface and why it reduces dependencies. Identify overlapping in-flight work before implementation.

**S1 — Annotation slice.** Extract one cohesive annotation responsibility with its state and behavior together. Keep shared document, editing, rendering and tool ownership explicit. Add or adapt meaningful unit tests and relevant integration coverage for the chosen behavior, including cancellation, persistence or undo where affected. No manager-shaped dependency or duplicated source of truth.

**S2 — Docked editor.** Revisit the deferred occupied-tray/docked-editor flow after S1. Assign one owner for editor generation, selection, placement and cleanup; retain correct dock/eject, cancellation and re-anchoring behavior. Cover the affected tray and annotation integration paths. If no useful boundary exists, record why and skip with review.

**S3 — Agent plugs.** Identify a stateful plug/animation or interaction slice with a narrow contract, including its frame inputs and output snapshots. Preserve drag arbitration, hover, tray behavior and the existing shared render pump. Test state transitions and affected input/render integration. Avoid moving the entire partial mechanically.

**S4 — Missions.** Build on `MissionStatusMonitor`, `MissionWindowHost` and `AgentTerminalOverlayHost`; do not recreate those hosts. Extract remaining mission behavior only if S0 identifies a coherent owner and a measurable reduction in coupling. Preserve current session resolution, mission CRUD and window lifecycle. Cover affected mission and terminal paths, or record a reviewed rationale for skipping.

**S5 — Final assessment.** Confirm ownership, lifecycle and dependencies are clear, remove obsolete forwarding or duplicate state, and update this plan with the final boundaries and remaining limitations. Run the relevant regression suite and record results. Close the task only when all prior stages are done or explicitly skipped with rationale.

### Verification and handoff for each implementation stage

1. Establish a baseline; run locked restore and Release build, then focused tests for the changed behavior. Add tests for substantive boundary or lifecycle behavior rather than implementation details.
2. Run the applicable non-native and serialized native suites through `Tools/Run-Tests.ps1` in accordance with `Tests/AGENTS.md`. For window, input or rendering changes, record a desktop check of the affected flow, or explicitly record why it could not be performed.
3. Obtain an independent review covering behavior parity, state ownership, UI-thread affinity, event unsubscription, disposal, native handles, and rendering/input invariants. Resolve findings before integration.
4. Record commands, pass/fail counts, baseline comparison, review verdict, commits and any unresolved limitations in the progress log. Do not claim unrun tests or manual checks passed.

### Progress log

- 2026-12-07 — Plan prepared against `c599bc2`; S0–S5 remain pending. Earlier increments below are historical implementation notes, not additional completed stages in this board.

## Earlier increments and design notes

Status: increments 1-3 landed (`MissionStatusMonitor`, `MissionWindowHost`,
`AgentTerminalOverlayHost`), and increment 4a landed (`AgentTrayDropSession` behind one `ITrayDropHost` seam).
`OverviewManager.Missions.cs` is 525 LOC, down from 782, and owns no window, timer or
overlay state. Increment 4b (occupied tray / docked editor) is deferred to the annotations
increment.

## Historical baseline

At the earlier measurement, `OverviewManager` was one `internal sealed partial class` across 39 files
(`Source/Overlays/Overview/OverviewManager*.cs`), 10,135 LOC, sharing every private
field. Any partial can reach all state of the others, so no file has a reviewable
interface.

Measured cross-partial coupling (references to members declared in other partials, and
how many other files declare them):

| Partial | LOC | foreign refs | declaring files |
| :--- | ---: | ---: | ---: |
| `Annotations.cs` | 904 | 273 | 26 |
| `Missions.cs` | 782 | 163 | 11 |
| `AgentPlugs.cs` | 593 | 95 | 17 |
| `AgentPlugDocking.cs` | 502 | 113 | 20 |
| `Pointer.cs` (worst) | 643 | 430 | 25 |

The lowest fan-out in the named targets is `Missions`; `Annotations` is the most
entangled because it owns the draw loop consumers (`_passes`, `_camera`, layers).

## Rule for every increment

A coordinator is only worth extracting if its constructor takes *services*, not the
manager. A 20-argument constructor over `OverviewManager` fields is the same god object
with a new name, so each increment must first narrow the slice until the dependency list
is small enough to state:

1. Pick a slice whose state is entirely inside one partial.
2. Move the state into the coordinator; expose intent methods (`Update`, `Refresh`,
   `Observe`), never the raw dictionary/timer.
3. Pass lazily-evaluated inputs (`Func<bool> needsStatus`) so construction order in the
   `OverviewManager` ctor stays free.
4. Wire it at the composition point (`OverviewManager.cs` ctor), never from another
   partial.
5. Assert zero residual references to the moved fields before building.

## Increment 1 — mission status (done)

`MissionStatusMonitor` (127 LOC, 7 ctor inputs) owns terminal snapshots, the Herdr
connection flag, the 5 s timer and the coalesced poll. `OverviewManager` keeps only
`_missionStatus.Update()/Refresh()/StopTimer()/TerminalFor()/IsLive()/Observe()/Remove()`.
Removed from `Missions.cs`: 4 fields and 5 methods (53 net lines).

## Increment 2 — mission window host (done)

`MissionWindowHost` (142 LOC, 11 ctor inputs: panel owner, sessions, status monitor, card
query, passes, primary working area, zooming, clamp-below-taskbar, AI-teams flag setter,
transition-to-hidden, navigate) owns the `MissionControlWindow` instance, its close
handler, which card has the expanded terminal, and terminal anchoring/DPI placement. Review pass trimmed two inputs that only existed to decide "stop the timer when the
window closes": the host now takes one `closed` callback and no longer knows about the
status monitor or the zoom mode, and `IDisposable` is gone in favour of `Close()`.
The partial keeps only `CloseMissionControl() => _missionWindows.Close()`; window readers
in `AgentRuntime`, `Annotations` and `AgentPlugDocking` go through
`_missionWindows.Window`.

Show/index/agent content stays in the partial on purpose: those bodies are mission CRUD,
team-pod mutation and runtime orchestration, not window lifecycle. See increment 3 for
the remaining cohesive state.

## Increment 3 — agent terminal overlays (done)

`AgentTerminalOverlayHost` (184 LOC, 8 ctor inputs: sessions, layer coordinator, card
lookup, passes, camera, clamp-below-taskbar, disposed predicate, collapse callback) owns
the per-card overlay dictionary, the `AgentTerminal:*` layer registrations, placement and
the drop-on-collapse sweep. `Missions.cs` keeps only `OpenAgentTerminalOverlay` /
`CloseAgentTerminalOverlay` / `FocusAgentTerminalOverlay` / `CloseTerminalOverlays` /
`UpdateTerminalOverlaysPlacement` delegations plus the `ActiveTerminalOverlay(s)`
accessors tests use.

`AgentTerminalOverlayWindow` gained a `double dpiX, dpiY` overload of `UpdatePlacement`
so the host (and any future caller) does not have to name the `DpiScale` type, which has
no declaration in this repository and only resolved inside that one file.

## Increment 4 — agent plug docking (4a done)

`AgentPlugDocking.cs` touches 20 files. The seam sketched here before the cut
(`AgentPlugDockingCoordinator(AgentCardController, AgentPlugDragState, Func<CanvasCamera>,
Func<IReadOnlyList<ZoneView>>, Action reconcile)`) does not describe the file: the drag
state lives in `AgentPlugs.cs`, and what was left is two unrelated machines.

- **Drop preview and release** — pure intent state (the tray a drag would land in, the
  highlight published to the frame, the last tray click) plus the classification calls
  that feed it.
- **Occupied tray and docked editor** — clicking to edit or eject a note already docked
  in a tray, and re-anchoring the editor session while it is open.

Only the first has a dependency list small enough to state, so it moved:
**`AgentTrayDropSession`**, which takes a single `ITrayDropHost` — may a drop happen at all,
what the in-flight move carries, whether that source is still dockable, where a pointer
projects and which tray it lands in, and the commit. `OverviewManager` implements the
interface on its docking partial, so `TrayEnvironmentReady`, `TrayZones`, `PickTray`,
`TrayDragSource`, `ValidTraySource` and the docking mutations stay where they were, while
the session can reach nothing else on the manager and a fake host can drive it in a test.
An intermediate pass split those closures into `TrayDragSources` and `TrayDropTargets`;
both were field bags whose methods forwarded one-to-one, so they were folded into this one
seam. The partial loses `_trayDropIntent`,
`_trayHighlight`, `_lastTrayClick`, `ClearTrayDropIntent`, `UpdateTrayDropPreview`,
`RouteTrayRelease`, `IsRepeatedTrayClick`, `RetainsInvalidTrayIntent`, `MovedNoteDip`
and the `TrayDropIntent` / `TrayDragPayload` records; the payload is now the session's
own type and `TrayPointerDip` moved with it. `AgentPlugDocking.cs`: 502 → 399 LOC.

Deferred to increment 5 because they depend on the annotation editor's generation and
pass state rather than on drop geometry: `_dockedTrayEdit`, `QueueDockedTextEdit`,
`DockedEditorPlacement`, `RefreshDockedTrayEditor`, `HasVisibleTrayText`,
`HasExposedAgentNodeArea`, `TryUseOccupiedTray`, `EjectedNoteOrigin`. Cutting them here
would give the editor's validity rules a second owner.

## Terminal placement coverage

The arithmetic behind both hosts now lives in `TerminalPlacement`: monitor choice by the
card's overlap with each working area, the primary-else-first monitor for the drawers,
the 760x560 / 460x475 DIP boxes scaled by monitor DPI and clamped inside the working
area, and the 180 px minimum card height. `Tests/Overlays/TerminalPlacementTests.cs`
exercises it without screens or window handles (13 tests); the hosts keep only the
P/Invoke and the window lifetime. `MissionWindowHost.Position` itself (close when the
card scrolls off, navigate on layout change) still needs the manual desktop pass.

## Increment 5 — annotations

Split `Annotations.cs` along what already exists as separate layers: note geometry and
hit testing (pure, no manager state) first, then the annotation tool session, then the
clipboard bridge. `_passes`/`_camera` accesses become explicit `Func<CanvasCamera>` and
`IReadOnlyList<OverviewPass>` inputs. Do this last; it is the largest and the most
likely to disturb the draw loop.

## Verification per increment

- `dotnet build CanvasDesktop.slnx -c Release` must be warning-free.
- Full non-native suite through `Tools/Run-Tests.ps1`.
- Mission, agent-plug and annotation behaviour is verified by eye on the desktop: the
  suite covers geometry and policy, not window lifecycle. Each increment needs one
  manual pass over the flow it moves (open mission index, expand terminal, dock a plug,
  annotate + undo).
