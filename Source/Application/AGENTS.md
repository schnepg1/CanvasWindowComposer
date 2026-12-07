# Source/Application — Agent Guide

The app shell: process entry, tray icon, lifecycle, settings UI, updates and
launch security. Read [../../AGENTS.md](../../AGENTS.md) first.

## What belongs here

- `Program.cs`, `TrayApp.cs`, `ApplicationLifecycle.cs` — startup, single-instance
  guarding, graceful exit and window restoration.
- `AppConfig.cs`, `SettingsWindow.cs`, `FlightSettingsControl.cs`,
  `ZoomSettingsControl.cs`, `ZoomSpectrumControl.cs` — user settings.
- `AppUpdates.cs`, `UpdateWindow.cs` — Velopack update flow.
- `WorkspaceComposition.cs`, `ForegroundCoordinator.cs`, `DesktopStateCache.cs`,
  `OverviewZoomDefaults.cs` — app-level wiring shared by subsystems.
- **UI dialog and window types** used by the workspace (`WorkspaceDialogs`,
  `WorkspaceInteractionDialogs`, zone member/skill windows).
- `ProjectBoardWindow.cs`, `ProjectTaskEditorWindow.cs` — owned modal project
  board/task chrome over detached Kanban views and `IKanbanCommands`.
  `Source/Workspace/`
  owns the data and the operations; this folder owns the chrome.

## Namespace

`CanvasDesktop.Hosting`. Do not name a namespace `CanvasDesktop.Application`: it
shadows WPF's `Application` type inside the namespace and breaks every
`Application.Current` reference.

## Rules

- **Launch security is load-bearing.** `Program.cs` refuses to run elevated and
  only accepts absolute `.exe`/file/folder targets through the guarded launcher.
  Do not relax a check to make a test or a manual run pass; update the test in
  `Tests/Application/` and the rationale in `LOCAL-SETUP.md` together.
- **Exit must restore windows.** Shutdown saves the workspace and returns managed
  windows to the nearest monitor's working area. New teardown paths must call the
  same lifecycle, not a partial one.
- **Dispatcher affinity.** Anything touching windows or WPF objects runs on the UI
  dispatcher. Background work (update checks, telemetry) must marshal before
  touching UI state.
- **No `Environment.Exit` in normal flow.** Let `ApplicationLifecycle` unwind so
  the workspace is saved.

## Verification

Lifecycle, settings and update behaviour is covered by
`Tests/Application/`. Exit-path and hook changes also need the native desktop
suite through `Tools\Run-Tests.ps1` — see [../../Tests/AGENTS.md](../../Tests/AGENTS.md).
