# Source/Backgrounds — Agent Guide

Desktop canvas backgrounds: persisted background surfaces, per-desktop
undo/redo history, image asset caching, and passive desktop/editor windows.
Read [../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `BackgroundModels.cs` | Persisted `BackgroundSurface` models. |
| `BackgroundPersistence.cs` | Atomic `.tmp`/`.bak` JSON load/save with 4 MiB cap and `.corrupt-*` recovery preservation. |
| `BackgroundService.cs` | Desktop-scoped background commands and bounded (`50`-entry) per-desktop undo/redo history. |
| `BackgroundAssets.cs`, `BackgroundVisual.cs` | Asset indexing and background visual helpers. |
| `BackgroundCoordinator.cs`, `BackgroundWindow.cs`, `DesktopBackgroundWindow.cs` | Coordinator, modeless editor window, and passive desktop surfaces. |
| `BackgroundCanvasTool.cs` | Canvas background placement/editing tool state. |

## Namespace

`CanvasDesktop.Backgrounds`.

## Rules

- **Failed loads must not clobber disk state.** `BackgroundPersistence` sets
  `CanSave = false` when loading and backup recovery fail so subsequent runs
  never overwrite corrupted user files with an empty document. Preserve atomic
  `.tmp` write + `File.Replace` with `.bak`.
- **Keep `BackgroundService` free of image and native window ownership.**
  Coordinate window lifetimes in `BackgroundCoordinator` on the UI thread, and
  keep undo/redo scoped per virtual desktop.
- **Flush before restart/update.** App update flows call
  `BackgroundCoordinator.PrepareForUpdate`; keep pending editor checks and save
  guarantees intact.

## Verification

Covered by `Tests/Backgrounds/` (`BackgroundPersistenceTests`,
`BackgroundServiceTests`, `BackgroundAssetsTests`, `BackgroundWindowTests`,
`BackgroundOverviewIntegrationTests`, etc.). See
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
