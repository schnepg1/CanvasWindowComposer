# Architecture Plan: changed-path test selection

## 1. Scope
Teach `Tools/Run-Tests.ps1` to run only the tests reachable from changed paths or from one named area.
Implementation changes only `Tools/Run-Tests.ps1`, `Tools/area-map.psd1`, `Tools/area-overrides.psd1` and the switch table in `Tools/AGENTS.md`. No production code and no file under `Tests/` changes.

## 2. Decision 2 correction: how an area really becomes a VSTest filter
Decision 2 as written cannot work for the main suite. All 276 main-suite files declare `namespace CanvasDesktop.Tests;` (the `Tests/Ai/Module` project also uses it), so `FullyQualifiedName~CanvasDesktop.Tests.Workspace` matches nothing. Only `Tests/Dictation` uses another namespace (`CanvasDesktop.Dictation.Tests`).

Working alternative, same intent (no hand-written class lists, no test edits):
1. Each area lists its test folders in `area-map.psd1`.
2. At run time, enumerate every `*.cs` under those folders (skip `bin/`, `obj/`).
3. Keep files with a line starting with `[Fact]` or `[Theory]` (the only xUnit test attributes in the tree today).
4. Read the file-scoped namespace (`^namespace <name>;`) and the top-level declarations (`^(public|internal)? ... class <Name>` at column 0).
5. Build `FullyQualifiedName~<namespace>.<ClassName>.` for each class (the trailing dot prevents `Foo` from matching `FooBar`).
6. OR those clauses and AND them with the existing category filter.
A class is added to the native selection only when its file matches `Trait\("Category"\s*,\s*"Native` (both spaced and unspaced forms exist). Class names are derived from the tree every run; renames and new files need no map edit.

## 3. `Tools/area-map.psd1`
```powershell
# Area -> source roots and test folders. A changed path maps to an area by walking up to the
# nearest ancestor folder whose name is a key below. Add an area by adding a key with both lists.
@{
    Areas = @{
        Ai          = @{ Source = @('Source/Ai', 'Modules/Ai');      Tests = @('Tests/Ai', 'Tests/Ai/Module') }
        Application = @{ Source = @('Source/Application');           Tests = @('Tests/Application') }
        Artwork     = @{ Source = @('Source/Artwork');               Tests = @('Tests/Workspace') }
        Backgrounds = @{ Source = @('Source/Backgrounds');           Tests = @('Tests/Backgrounds') }
        CanvasView  = @{ Source = @('Modules/CanvasView');           Tests = @('Tests/CanvasView') }
        Core        = @{ Source = @('Source/Core');                  Tests = @('Tests/Core') }
        Dictation   = @{ Source = @('Modules/Dictation');            Tests = @('Tests/Dictation') }
        Kanban      = @{ Source = @('Modules/Kanban');               Tests = @('Tests/Kanban', 'Tests/Workspace') }
        Overlays    = @{ Source = @('Source/Overlays');              Tests = @('Tests/Overlays') }
        System      = @{ Source = @('Source/System');                Tests = @('Tests/System') }
        Workspace   = @{ Source = @('Source/Workspace');             Tests = @('Tests/Workspace') }
    }
}
```
`Artwork` has no dedicated test folder; its guide names `Tests/Workspace`. `Modules/Kanban` is covered by `Tests/Kanban` and Workspace persistence tests. `TestDoubles` is not an area; it is an override below.

## 4. `Tools/area-overrides.psd1`
Checked before the ancestor walk. Key is an exact repo-relative file, or a folder ending in `/`. Value is the area list to add; `'*'` means every area.
```powershell
# Shared code that genuinely carries tests in more than one folder. Add a line only after
# proving the extra folder exercises this file; each line widens test runs.
@{
    # Camera math is the single source for core placement, overlay framing and workspace geometry.
    'Modules/CanvasView/CanvasViewTransform.cs' = @('CanvasView', 'Core', 'Overlays', 'Workspace')
    # Agent-card contracts are asserted by the AI suite and by CanvasView layout tests.
    'Modules/CanvasView/AgentCards/' = @('CanvasView', 'Ai')
    # Telemetry contracts are tested in Tests/Ai/Module/TeamTelemetryTests.cs.
    'Modules/CanvasView/TeamTelemetry.cs' = @('CanvasView', 'Ai')
    'Modules/CanvasView/TeamTelemetryConfig.cs' = @('CanvasView', 'Ai')
    'Modules/CanvasView/TeamTelemetryJson.cs' = @('CanvasView', 'Ai')
    'Modules/CanvasView/WindowsNativeTelemetryProvider.cs' = @('CanvasView', 'Ai')
    # Camera limits are consumed by the overview camera and workspace geometry.
    'Source/Core/Canvas.cs' = @('Core', 'Overlays', 'Workspace')
    # Window enumeration/positioning seam used by core, workspace, overlays and backgrounds.
    'Source/System/IWindowApi.cs' = @('System', 'Core', 'Workspace', 'Overlays', 'Backgrounds')
    'Source/System/Win32WindowApi.cs' = @('System', 'Core', 'Workspace', 'Overlays', 'Backgrounds')
    # Input seams are exercised by the core, overlay and system suites.
    'Source/System/IInputRouter.cs' = @('System', 'Core', 'Overlays')
    'Source/System/Win32InputRouter.cs' = @('System', 'Core', 'Overlays')
    'Source/System/RawMouseInput.cs' = @('System', 'Core', 'Overlays')
    'Source/System/MouseEventRingBuffer.cs' = @('System', 'Core', 'Overlays')
    'Source/System/MouseCurveScaler.cs' = @('System', 'Core', 'Overlays')
    # Display/desktop topology feeds placement, overview and workspace restoration.
    'Source/System/IScreens.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    'Source/System/CachedScreens.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    'Source/System/IVirtualDesktops.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    'Source/System/VirtualDesktopService.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    # Preview capture is exercised by system, canvas-view and background tests.
    'Source/System/DwmThumbnailApi.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    'Source/System/WindowPreviewCapture.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    'Source/System/WindowPreviewCache.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    'Source/System/CachedPreviewWindow.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    # Artwork is verified in Tests/Workspace and drawn by placeholder/shape tests.
    'Source/Artwork/' = @('Artwork', 'Workspace', 'CanvasView')
    # Kanban persistence/adapter tests live in Tests/Workspace.
    'Modules/Kanban/' = @('Kanban', 'Workspace')
    # Shared fakes and harnesses affect every test folder.
    'Tests/TestDoubles/' = '*'
}
```

## 5. Areas and filters
Areas and their test folders (class counts today): Ai=`Tests/Ai`+`Tests/Ai/Module` (64), Application=`Tests/Application` (18), Artwork=`Tests/Workspace` (48), Backgrounds=`Tests/Backgrounds` (7), CanvasView=`Tests/CanvasView` (45), Core=`Tests/Core` (24), Dictation=`Tests/Dictation` (6), Kanban=`Tests/Kanban`+`Tests/Workspace` (50), Overlays=`Tests/Overlays` (45), System=`Tests/System` (16), Workspace=`Tests/Workspace` (48).

Full Core unit filter, one line:
```text
(Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview)&(FullyQualifiedName~CanvasDesktop.Tests.AutomaticParkingNativeTests.|FullyQualifiedName~CanvasDesktop.Tests.AutomaticParkingTests.|FullyQualifiedName~CanvasDesktop.Tests.DesktopHandoffCloseTests.|FullyQualifiedName~CanvasDesktop.Tests.DesktopViewportTests.|FullyQualifiedName~CanvasDesktop.Tests.GesturePreviewPolicyTests.|FullyQualifiedName~CanvasDesktop.Tests.LiveWindowPlacementTests.|FullyQualifiedName~CanvasDesktop.Tests.PanMomentumIntegrationTests.|FullyQualifiedName~CanvasDesktop.Tests.PresentationProfileTests.|FullyQualifiedName~CanvasDesktop.Tests.ProjectionWorkerTests.|FullyQualifiedName~CanvasDesktop.Tests.ResourceOwnershipTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowContextItemTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowManagerDeferredEventTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowManagerDesktopPlacementFenceTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowManagerEventTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowManagerMoveTrackingTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowManagerPlacementTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowManagerTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowNavigationIntegrationTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowNavigationTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowOverheadTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowPlacementNativeTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowPlacementPlannerTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowResizeLayoutTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowSearchServiceTests.)
```
Full Core native filter, one line:
```text
(Category=NativeRendering|Category=NativeParking|Category=NativePlacement|Category=NativePreview)&(FullyQualifiedName~CanvasDesktop.Tests.AutomaticParkingNativeTests.|FullyQualifiedName~CanvasDesktop.Tests.PanMomentumIntegrationTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowNavigationIntegrationTests.|FullyQualifiedName~CanvasDesktop.Tests.WindowPlacementNativeTests.)
```

## 6. Runner changes (`Tools/Run-Tests.ps1`)
Add parameters after `$ResultsDirectory`:
```powershell
[string]$Base,
[switch]$Changed,
[string]$Area
```
Validation, before the mutex: `-Filter` with `-Changed`/`-Area` is an error; `-Changed` with `-Area` is an error; `-Base` without `-Changed` is an error; unknown `-Area` lists known areas. All print to the console and `exit 2`.

Selection functions added below the filter constants:
- `Resolve-ChangedPaths($Base)`: base is `$Base` or `git merge-base HEAD main`; collect `git diff --name-only --no-renames --diff-filter=ACDMRT $base --` plus `git ls-files --others --exclude-standard`; normalise `\` to `/`.
- `Get-PathAreas($Path)`: overrides first (exact file or folder prefix; `*` adds every area), then split on `/` and take the deepest segment that is a key in `Areas`; stop there.
- `Get-AreaSelection($Areas)`: scan the listed test folders, derive qualified class names as in section 2, dedupe, and produce `$unitClasses` and `$nativeClasses`.

Selection runs before mutex/preflight. If `$Changed` and there are no changed files, print and exit 0 without build, preflight or tests. If files exist but no area is selected, print and exit 0 the same way. Otherwise acquire the mutex and run the existing preflight/build exactly as today.

Integration point: keep the `-Filter` branch (current lines 70-75) untouched. Keep the no-argument branch's commands (current lines 80-81 and 87-88) and filter constants untouched; only replace the surrounding `else` body with:
- run unit phase when `$unitClasses.Count -gt 0`, using `--filter "(<unitFilter>)&(<OR of unit class clauses>)"`;
- otherwise print the skip line;
- run native phase when `$nativeClasses.Count -gt 0`, using `--filter "(<nativeFilter>)&(<OR of native class clauses>)"` and the existing `Tests\CanvasDesktop.Tests.csproj` command;
- otherwise print the skip line.
Results directories stay `unit` and `native`. Smoke and final result/exit handling stay unchanged.

Literal selection output:
```text
=== Changed-path selection ===
Base: f3e1b83 (merge-base with main)
Changed: Source/Core/WindowManager.cs -> Core
Changed: docs/README.md -> no area
Selected areas: Core
Selected classes: 24 unit, 4 native
```
With `-Area` the header is `=== Area selection ===` and the line is `Selected area: Core`. A shared override prints:
```text
Changed: Source/System/IWindowApi.cs -> System, Core, Workspace, Overlays, Backgrounds (shared override)
Changed: Tests/TestDoubles/FakeClock.cs -> all areas (shared override)
```
Skips and empty selections:
```text
Skipping unit phase: no unit tests selected.
Skipping native phase: no native tests selected (no selected test class has a Native* trait).
No changed files relative to f3e1b83; nothing to run.
No selected areas: 2 changed file(s) are outside every known area; nothing to run.
```
Config errors:
```text
-Filter cannot be combined with -Changed or -Area.
-Changed and -Area are mutually exclusive.
-Base requires -Changed.
Unknown area 'Foo'. Known areas: Ai, Application, Artwork, Backgrounds, CanvasView, Core, Dictation, Kanban, Overlays, System, Workspace.
Cannot resolve base 'bad-ref'.
Cannot compute merge-base with 'main'; pass -Base <ref>.
```
Exit codes: `0` all requested tests passed or nothing selected; `1` test/build failure as today; `2` selection/configuration error.

Compatibility: when neither `-Changed` nor `-Area` is present, no psd1 is read and no selection function runs. The no-argument path and `-Filter` path keep their exact filters, commands, output and exit codes. `Test-Preflight.ps1` still runs, including its clean `CanvasDesktop.exe --exit` path; native tests remain in one serialized phase under the existing mutex.

## 7. Behaviour matrix
- Path under one area: that area only, with a `Changed: <path> -> <area>` line.
- Path under several areas: union of areas, classes deduped, one unit and one native phase.
- Path outside every area (`docs/`, `Tools/`, root files): `-> no area`; if nothing else maps, `nothing to run`, exit 0.
- Shared code: override areas are added and the line ends in `(shared override)`.
- `Tests/TestDoubles/`: `*` selects every area.
- `-Area <name>`: bypasses git and the changed-path walk; selects exactly that area's mapped test folders and does not consult overrides.

## 8. Edge cases and failure modes
- Base missing or not a commit: exit 2 with the literal message; never silently run the full suite.
- Renames/deletes: `--no-renames` and `--diff-filter=ACDMRT` include the old path, so a deleted file still selects its old area.
- Untracked new files are included; an untracked file with no area does not select tests.
- A selected area with no unit or no native classes skips only that phase.
- Duplicate qualified names occur only for partial classes in one area today (`HerdrSessionsTests`); dedupe handles them. Namespaces are part of the key, so cross-area leakage requires two same-named classes in the same namespace, which the compiler forbids.
- A filter longer than 24,000 characters exits 2 rather than risking the Windows command-line limit; the current all-area worst case is under 18,000.
- Test discovery is source-based. If a test is moved without changing its folder, it remains selected; if an integration assertion lives in another folder and is not in an override, it is deliberately not pulled in.

## 9. Verification
```powershell
Import-PowerShellDataFile Tools/area-map.psd1
Import-PowerShellDataFile Tools/area-overrides.psd1
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Area Dictation -Configuration Release -NoBuild -NoPrompt
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Changed -Base HEAD~1 -Configuration Release -NoBuild -NoPrompt
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Filter "FullyQualifiedName~CanvasDesktop.Tests.WindowManagerTests" -Configuration Release -NoBuild -AllowRunningApp -NoPrompt
```
Inspect the printed `Changed:` lines, selected area/class counts and the full `dotnet test --filter` command. Run the no-argument full suite once after implementation to confirm identical behaviour. All runs go through `Run-Tests.ps1` and its machine-wide mutex.

## 10. Atomic tasks
1. Add `Tools/area-map.psd1` with the 11 areas above and its header comment.
2. Add `Tools/area-overrides.psd1` with the shared entries above and its header comment.
3. Add `-Base`, `-Changed`, `-Area` parameters and conflict/unknown-area validation to `Tools/Run-Tests.ps1`.
4. Add `Resolve-ChangedPaths`, `Get-PathAreas`, `Get-AreaSelection` and class-filter builders.
5. Gate the existing phase block: compute selection before mutex, short-circuit when empty, run only the non-empty phases with combined filters.
6. Add the literal output and exit code 2 paths; keep `-Filter` and no-argument branches byte-for-byte in behaviour.
7. Document the three switches in `Tools/AGENTS.md` and confirm `Tests/` is untouched.
8. Run the verification commands above, including one full no-argument run before merge.

```yaml
status: "PLAN_READY"
task_id: "test_selection"
target_branch: "agent/test-selection"
plan_path: ".agents/specs/ARCHITECTURE_PLAN_test_selection.md"
estimated_tasks: 8
requires_native_tests: true
```
