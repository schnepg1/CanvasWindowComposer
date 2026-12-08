# Tests — Agent Guide

Test projects live under `Tests/`. Read [../AGENTS.md](../AGENTS.md) first for
Phase 0 triage, worktree isolation and the machine-wide test mutex.

## Projects

| Project | Target | Notes |
| :--- | :--- | :--- |
| `Tests/CanvasDesktop.Tests.csproj` | `net10.0-windows` | The main suite: app, overlays, workspace, native desktop tests. |
| `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj` | `net10.0` | AI module contract tests. References `Modules/CanvasView` for the telemetry contracts. |
| `Tests/Dictation/CanvasDesktop.Dictation.Tests.csproj` | `net10.0` | Dictation module tests. |

The main project excludes the two standalone module folders:

```xml
<Compile Remove="Ai\Module\**" />
<Compile Remove="Dictation\**" />
```

Do not add main-suite files under `Tests/Dictation/` or `Tests/Ai/Module/`; they
would be silently excluded from the run.

## Folder layout (main project)

Group files by the subsystem they exercise, not by test kind:

| Folder | Contents |
| :--- | :--- |
| `Tests/Ai/` | App-side agents, sessions, skills, templates, CLI and telemetry. |
| `Tests/Application/` | App shell, lifecycle, settings, updates, startup/tutorial, launch security. |
| `Tests/Backgrounds/` | Desktop background canvas and persistence. |
| `Tests/CanvasView/` | UI-free canvas model: transforms, annotations, zones, camera math. |
| `Tests/Kanban/` | UI-free board validation, dependency DAG, lifecycle and aggregate CRUD. |
| `Tests/Core/` | Window manager, placement, zoom, inertia, projection, frame scheduling. |
| `Tests/Overlays/` | Overview, minimap, search, temporary areas, drawers, agent card UI. |
| `Tests/System/` | Win32 interop, input hooks, screens, desktops, diagnostics. |
| `Tests/Workspace/` | Saved workspace, placeholders, web resources, zone membership. |
| `Tests/TestDoubles/` | Shared fakes and harnesses (`Fake*`, `MockAgentSessionManager`, `WorkspaceHarness`, `NativeMouseInputScope`). |

Module-specific suites stay in `Tests/Ai/Module/` and `Tests/Dictation/`.
Repository-level scripts stay at the `Tests/` root: `run_tests.bat`,
`Test-TeamTelemetry.ps1`, `smoke_test.ahk`, `SMOKE_TEST.md`.

Test classes all use `namespace CanvasDesktop.Tests;`. Moving a file between
folders must not change its namespace.

## Running

```powershell
Tests\run_tests.bat -Configuration Release
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt
```

| Switch | Meaning |
| --- | --- |
| `-Filter <expr>` | Run one VSTest filter instead of the two standard phases |
| `-NoBuild` | Skip the build step (use after a successful build) |
| `-Smoke` | Also run the AutoHotkey smoke test (needs AHK v2 + admin) |
| `-NoSmoke` | Force-disable smoke even when `-Smoke` was given |
| `-NoPrompt` | Fail immediately if Canvas is running instead of prompting |
| `-AllowRunningApp` | Skip the preflight; only for filtered, non-native tests |
| `-ResultsDirectory <path>` | Override the per-run results directory |

Direct `dotnet test` works but bypasses the runner's mutex. An MSBuild preflight
runs before VSTest and prompts when Canvas is running. Skip it only in trusted
automation:

```powershell
dotnet test Tests/CanvasDesktop.Tests.csproj -c Release -p:CanvasSkipTestPreflight=true
```

## Native and desktop categories

These tests create real HWNDs, D3D/DWM thumbnails and inspect the foreground
window. They must never overlap across processes, even in different worktrees.

- `NativeRendering`
- `NativeParking`
- `NativePlacement`
- `NativePreview`

The runner isolates them with:

```text
Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview
```

If you write a custom filter that includes any native category, let it finish
before starting another run. Add `[Trait("Category", "Native…")]` to new native
tests so the runner keeps serializing them.

## Canvas must not be running

Tests fail or become flaky when a Canvas instance is active: global hooks, the
overlay and window manipulation interfere with native assertions. Close it from
the tray menu, or run `CanvasDesktop.exe --exit` for a clean shutdown. A forced
kill bypasses window restoration.

## Fixture and artifact paths

Tests resolve repository content from the test output directory, for example
`Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".agents", ...)`.
`bin/` is not nested per source folder, so moving a `.cs` file into a subfolder
does not change `AppContext.BaseDirectory` and these paths keep working. Never
resolve a path relative to the *source* file (`[CallerFilePath]`) — link the file
into the project instead, as `Tools/PerformanceHarness/PresentationProfile.cs`
does.

Write screenshots and temporary renders under `AppContext.BaseDirectory` or
`TestResults`, never into the source tree.

## Smoke test

`Tests/smoke_test.ahk` is legacy, requires AutoHotkey v2 and administrator
rights, and kills any running Canvas. It is opt-in (`-Smoke`) and must never run
concurrently with anything else.

## CI

`.github/workflows/windows.yml` restores with locked mode, builds Release, runs
`./Tests/Test-TeamTelemetry.ps1`, runs the solution's tests, and publishes the
app. CI runners are isolated, so the preflight skips itself when `CI`,
`TF_BUILD` or `GITHUB_ACTIONS` is set.
