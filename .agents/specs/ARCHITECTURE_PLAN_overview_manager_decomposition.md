# OverviewManager Decomposition Plan

Status: increments 1-3 landed (`MissionStatusMonitor`, `MissionWindowHost`,
`AgentTerminalOverlayHost`). `OverviewManager.Missions.cs` is 525 LOC, down from 782, and
owns no window, timer or overlay state.

## Current shape

`OverviewManager` is one `internal sealed partial class` across 39 files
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

## Increment 4 — agent plug docking

`AgentPlugDocking.cs` touches 20 files, mostly card-controller queries and geometry. The
seam is `AgentPlugDockingCoordinator(AgentCardController, AgentPlugDragState,
Func<CanvasCamera>, Func<IReadOnlyList<ZoneView>>, Action reconcile)`. Do this after
increment 2 so the card-controller call surface is already stable.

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
