# Source/System — Agent Guide

The platform service layer: Win32 interop, input hooks, screen and virtual-desktop
services, diagnostics and background projection. Read [../../AGENTS.md](../../AGENTS.md)
first.

## Namespace

`CanvasDesktop.Platform`. Do not name this namespace `CanvasDesktop.System`: from
inside it, `System.IO` and `System.Threading` would resolve to the child namespace
and every unqualified `System.*` reference would fail.

## What belongs here

| Files | Responsibility |
| :--- | :--- |
| `IWindowApi.cs`, `Win32WindowApi.cs`, `IWindowApiBatchTests` consumers | Replaceable window API seam. |
| `IInputRouter.cs`, `Win32InputRouter.cs`, `RawMouseInput.cs`, `MouseEventRingBuffer.cs` | Input plumbing. |
| `IScreens.cs`, `CachedScreens.cs`, `IVirtualDesktops.cs`, `VirtualDesktopService.cs` | Display and desktop topology. |
| `DwmThumbnailApi.cs`, `WindowPreviewCapture.cs`, `WindowPreviewCache.cs`, `CachedPreviewWindow.cs` | Preview capture and native preview surfaces. |
| `ProcessPrivileges.cs`, `Win32EventRouter.cs`, `MessageWindow.cs` | Process, event and message-window infrastructure. |
| `PerformanceDiagnostics.cs`, `WindowDiagnosticHistoryStore.cs`, `DiagnosticPowerHistory.cs` | Diagnostics and telemetry counters. |
| `IPlatformLog.cs` | Diagnostic sink seam (`IPlatformLog`, `PlatformLog`). |

## Rules

- **Interfaces first.** Consumers depend on `IWindowApi`, `IInputRouter`,
  `IScreens`, `IVirtualDesktops`, `IClock`; the `Win32*` types implement them. New
  platform calls get a seam so tests can use the doubles in `Tests/TestDoubles/`.
- **HWNDs are process-local and short-lived.** Never store an HWND on a persisted
  model or beyond the lifetime you can prove. Validate with `IsWindow` before use.
- **Declare Win32 APIs through CsWin32.** Add the symbol to `NativeMethods.txt`;
  do not hand-write `DllImport` for APIs the generator already exposes.
- **Hooks are global.** A low-level hook runs on the input path for the whole
  desktop: no blocking, no allocation storms, no exceptions escaping the callback.
- **Marshalling is explicit.** Cross-thread work goes through the app's
  dispatcher/queue; never touch UI state from a hook or worker thread.
- **Diagnostics go through `IPlatformLog`.** A service takes an optional
  `IPlatformLog` (default `PlatformLog.Default`, installed by the app shell at
  startup) and never calls `TrayApp.Log` or names an app-shell type.
  `Tests/Workspace/SubsystemLayeringTests.cs` fails the build on a regression.

## Verification

Covered by `Tests/System/` (interop seams, input, topology, diagnostics) and the
native desktop categories for real hooks and thumbnails. Those categories must run
serialized through `Tools\Run-Tests.ps1` — see [../../Tests/AGENTS.md](../../Tests/AGENTS.md).
