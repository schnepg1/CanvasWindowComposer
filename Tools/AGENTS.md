# Tools — Agent Guide

Developer and release tooling. Read [../AGENTS.md](../AGENTS.md) first.

## Entry points

| Script | Purpose |
| :--- | :--- |
| `Tools/Run-Tests.ps1` | Test runner: fast half plus serialized slow half. |
| `Tools/Test-Preflight.ps1` | Refuses to test while `CanvasDesktop` is running. |
| `Tools/Start-Canvas.ps1` | Builds, publishes to `publish-workspace` and launches. |
| `Tools/Build-InteractionInput.ps1` | Builds the native input helpers with CMake. |
| `Tools/Deployment/Build-Release.ps1` | Velopack packaging, signing and checksums. |
| `Tools/Deployment/Test-Launcher.ps1` | Exercises the launcher in an ephemeral profile. |
| `Tools/Deployment/Test-InstallUpgrade.ps1` | Installer upgrade smoke test. |
| `Tools/PerformanceHarness/` | Presentation/performance comparison harness. |
| `Tools/ZonePreview/` | Standalone zone preview and offscreen render harness; part of `CanvasDesktop.slnx`, so it must keep compiling. |

The root `Start-Canvas.cmd` only translates `--flag` arguments and calls
`Tools/Start-Canvas.ps1`. Keep both sides of that contract in sync, and keep the
script compatible with Windows PowerShell 5.1 — it must run before any .NET 10
build exists.

## Test selection switches

`Tools/Run-Tests.ps1` can run only the tests an edit can affect. The mapping
lives in `Tools/area-map.psd1` (areas) and `Tools/area-overrides.psd1` (shared
code); test class filters are derived from the tree on every run.

| Switch | Meaning |
| :--- | :--- |
| `-Changed` | Run only tests reachable from files changed against `main`. |
| `-Area <name>` | Run only the tests mapped to one named area. |
| `-Base <ref>` | Compare against `<ref>` instead of `main`; requires `-Changed`. |
| `-DryRun` | Print the run plan and exit without taking the mutex or running any test. |
| `-Half All\|Fast\|Slow` | Run both halves (default), only the fast half, or only the slow half. |

Slow categories are `NativeRendering`, `NativeParking`, `NativePlacement`,
`NativePreview` and `Desktop`. `Tools/Run-Tests.ps1` derives both filters from
that one list. `-Half Fast` takes no mutex and runs no preflight, so Canvas may
stay open; `-Half Slow` and the full run keep the machine-wide mutex and require
Canvas to be closed. `-Filter` is a raw single phase and cannot be combined with
`-Half Fast` or `-Half Slow`; `-Smoke` needs the slow half.

## Rules

- **The project file lives at `Source/CanvasDesktop.csproj`.** Launcher, release
  script and CI pass that path. When it moves, update `Tools/Start-Canvas.ps1`,
  `Tools/Deployment/Build-Release.ps1`, `.github/workflows/*.yml`, `LOCAL-SETUP.md`
  and the project references in the same change.
- **Never bypass the mutex.** `Run-Tests.ps1` is the only supported test entry
  point for anything that touches the desktop. Do not add a parallel runner.
- **Never kill by process name.** Stop only a PID you started, or its children.
  `CanvasDesktop.exe --exit` is the graceful shutdown.
- **Publish output is disposable.** `publish-workspace` and `artifacts/` are
  generated; scripts may delete and recreate them, but must never write into the
  source tree.
- **Release signing stays opt-in and checked.** `Build-Release.ps1 -RequireSigning`
  verifies Authenticode status; never weaken that check to make a build pass.
- **Test discovery pins `$env:DOTNET_CLI_UI_LANGUAGE='en-US'` and `$env:VSLANG='1033'` for the child process only** to guarantee English `--list-tests` output; the parser fails loudly if the header is missing or the set is empty.

## Verification

- Launcher: `.\Start-Canvas.cmd --no-launch --no-select`
- Tests: `powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt`
- Harness: `Tools/PerformanceHarness/Compare-Presentation.ps1` (CI runs it with
  few samples; see `.github/workflows/windows.yml`).

See [../Tests/AGENTS.md](../Tests/AGENTS.md) for categories and switches.
