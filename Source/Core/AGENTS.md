# Source/Core — Agent Guide

Core window-management model and placement engine: virtual `Canvas` geometry,
`WindowManager` reconciliation, placement planning, preview caching, and
pan/zoom inertia trackers. Read [../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `Canvas.cs` | Pure camera + world map + screen/world projections (`ZoomMin`, `ZoomMax`, `AbsoluteZoomMax`, `ZoomStep`). |
| `WindowManager*.cs` | Coordinates enumeration, positioning, reconciliation, automatic parking, deferred events, and desktop handoff via `IWindowApi`. |
| `WindowPlacementPlanner.cs` | Pure placement decision policy (`CanvasCamera`, `WindowPlacementPlan`); no HWNDs or Win32 calls. |
| `WindowPreviewCache.cs`, `LruMemoryCache.cs` | Bounded LRU thumbnail/preview caching. |
| `InertiaTracker.cs`, `SmoothZoomTracker.cs`, `DesktopViewport.cs` | Camera motion physics and viewport helpers. |
| `WindowVisibilityTracker.cs`, `WindowSearchService.cs`, `CanvasWindowPlacement.cs` | Visibility tracking, search indexing, and placement structs. |

## Namespace

`CanvasDesktop.Core`.

## Rules

- **`Canvas` and `WindowPlacementPlanner` stay pure.** Camera math and
  placement policy must not depend on `IWindowApi`, live HWNDs, `IAppConfig`,
  or overlay controls so they remain fast-testable without a desktop.
- **Single source of zoom limits.** Read camera limits from `Canvas`
  (`Canvas.ZoomMin`, `Canvas.ZoomMax`, `Canvas.AbsoluteZoomMax`,
  `Canvas.ZoomStep`) rather than duplicating constants.
- **Platform interop goes through `IWindowApi` and `IInputRouter`.** Do not
  introduce direct Win32 calls inside `WindowManager` when a seam exists in
  `Source/System/`.
- **Avoid expanding `WindowManager` without decomposition.** Extract pure
  planners/trackers into dedicated files rather than adding UI or overlay state
  directly to `WindowManager`.

## Verification

Covered by `Tests/Core/`, including real-window native categories
(`NativeParking`, `NativePlacement`). Never run native suites concurrently; use
`Tools\Run-Tests.ps1` with `CanvasDesktop` closed — see
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
