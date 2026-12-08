# Source/Workspace — Agent Guide

Persisted workspace state: saved places, placeholders, copies, zones, web
resources and their launch/target identity. Read [../../AGENTS.md](../../AGENTS.md)
first.

## Structure

| Files | Responsibility |
| :--- | :--- |
| `WorkspaceModels.cs`, `WorkspaceContracts.cs`, `ZoneContracts.cs`, `KanbanContracts.cs` | Persisted data and interfaces. |
| `WorkspacePersistence.cs`, `WorkspaceStore.cs` | Atomic JSON save/load, `.bak` recovery. |
| `WorkspaceService*.cs` | Command surface used by the UI and the tray. |
| `WorkspaceMatcher.cs`, `WorkspaceTargetIdentity.cs`, `WorkspaceWindowInspector.cs` | Re-identifying windows across restarts. |
| `ZoneService.cs`, `ZoneHierarchy.cs`, `ZoneLayoutPlanner.cs` | Areas, membership, layout and project-board removal. |
| `KanbanService.cs` | Active-desktop project guard, detached board reads and Workspace-backed task commands. |
| `WebDestinationParser.cs`, `ChromeProfiles.cs` | Web resource targets; `Source/Artwork` owns artwork. |

## Hard invariants

- **Never persist an HWND.** Persisted items store identity (executable path,
  target, title, desktop id), never a native handle.
- **Writes are atomic.** Save to a temporary file and replace, keeping the `.bak`
  copy. A crash mid-save must leave the previous workspace loadable.
- **Recovery beats repair.** If a saved entry cannot be matched, surface it as a
  placeholder and keep the record; do not delete user data because a window was
  missing at startup.
- **Launch only through `WorkspaceLauncher`.** Absolute `.exe` paths, existing
  absolute file/folder targets; no shell, no `runas`, no URL interpretation.
  Elevation is refused, not escalated.
- **Geometry stays UI-free.** Workspace geometry uses `Canvas`/`WorldRect`
  constants. Do not reference `OverviewCamera`: camera limits live on `Canvas`
  (`Canvas.ZoomMin`, `Canvas.ZoomMax`) and the overview consumes them.

## Boundaries

`Source/Workspace/` owns state and operations. Dialog and window chrome belongs in
`Source/Application/`; rendering belongs in `Source/Overlays/`; card and logo artwork
(and anything needing `System.Drawing` or WinForms) belongs in `Source/Artwork/`.
Workspace files carry no UI-toolkit imports, and `SubsystemLayeringTests` enforces it. When a new
operation needs a dialog, add an interface method or callback here and implement
the window in `Source/Application/`.

The dependency runs one way: overlays and the application may use workspace
types, but workspace code may not use overlay types.
`Tests/Workspace/SubsystemLayeringTests.cs` enforces that.

The namespace is `CanvasDesktop.Workspace`. Do not add UI framework usings to new
model, persistence or matching files — those files must stay testable without a
desktop.

## Verification

Covered by `Tests/Workspace/` (state, matching, persistence, zones) and the
native placement tests for anything that moves real windows. See
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
