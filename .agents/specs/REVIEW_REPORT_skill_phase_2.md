# Code Review Report — Phase 2 (Dedicated `Skills` Plug & Dual Assignment)

- **Task ID**: `skill-plugs-phase2`
- **Branch**: `agent/skill-plugs-phase2` (commit `e088bab`, diff `1d055d1..e088bab`)
- **Worktree**: `C:\Users\ESCEHA\.gemini\antigravity\worktrees\CanvasWindowComposer\skill_plugs_phase2`
- **Target Branch**: `feat/skill-plugs-isolation`
- **Iteration**: `1`
- **Verdict**: `CHANGES_REQUESTED`

## Summary

Phase 2 cleanly introduces `AgentPlugKind.Skills` as a first-class plug separate from `KnowledgeBrain`, expands `AgentCardLayout.PlugSockets` and `AgentPlugAnimationState` to 5 sockets without overlap at `160px`, implements `AgentPlugNodeRenderer.DrawSkillsTray`, wires `AgentSkillsPickerWindow` into `CanvasLayerCoordinator` (`CanvasLayerTier.ContextPopups`) and `OverviewManager.HasBlockingModalOrDropdownUi`, and adds folder/skill placeholder drag-and-drop onto the `Skills` tray.

However, two WPF window lifecycle and DPI placement issues in `AgentSkillsPickerWindow` / `OverviewManager.AgentPlugs.cs` must be resolved before merge:
1. `AgentSkillsPickerWindow` does not intercept `Closing` (unlike `BackpackWindow` and `UnifiedDockWindow`), so closing it via `Alt+F4` disposes the cached `_skillsPicker` instance and causes `InvalidOperationException` on the next `OpenSkillsPicker` call.
2. `AgentSkillsPickerWindow.PositionNear` is called before `Show()` while `PresentationSource.FromVisual(this)` is still `null`, causing it to fall back to `1.0` DPI on first open on high-DPI displays.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Major | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` / `Source/Overlays/Overview/OverviewManager.AgentPlugs.cs` | 204-208, 254-275 | `OverviewManager` caches `_skillsPicker` and reuses it via `Show()` / `Hide()`, but `AgentSkillsPickerWindow` does not cancel `Closing` when not disposing (unlike `BackpackWindow` / `UnifiedDockWindow`). Pressing `Alt+F4` while the picker is active closes and disposes the `Window`, causing `_skillsPicker.Show()` to throw `InvalidOperationException` on subsequent clicks. | Add a `_allowClose` / `_disposing` guard and handle `Closing` in `AgentSkillsPickerWindow` (`if (!_allowClose) { e.Cancel = true; CloseRequested?.Invoke(); }`), and add a `DisposeForShutdown()` / `AllowClose()` path called from `OverviewManager.Dispose()`. |
| Major | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` / `Source/Overlays/Overview/OverviewManager.AgentPlugs.cs` | 237-260, 272-273 | `OpenSkillsPicker` calls `PositionNear(anchorScreenPx, workingArea)` *before* `_skillsPicker.Show()`. On first open, `PresentationSource.FromVisual(this)` is `null`, so `dpiX` and `dpiY` default to `1.0` instead of the monitor's DPI scale, mispositioning the popup on >100% DPI screens (violating Spec §6.5). | Show (or ensure source initialization) before `PositionNear`, or resolve DPI from `CanvasPanelOwner` / `VisualTreeHelper.GetDpi` / `PInvoke.GetDpiForWindow(owner)` before positioning. |
| Minor | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` | 270-296 | `ImportExternalSkillsAsync()` uses `.ConfigureAwait(false)`, resuming on a thread-pool thread where `_isImporting = false` is mutated without synchronization while `Deactivated` reads it on the UI thread; the `Task<SkillImportResult?>` return value is also always `null`. | Remove `.ConfigureAwait(false)` so `await _library.RefreshAsync(runImport: true)` resumes on the WPF `Dispatcher`, eliminating the cross-thread write and redundant `Dispatcher.InvokeAsync` calls; return `Task` if the result is unused. |
| Minor | `Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs` | 318-329 | `AttachDroppedSkill` runs `importer.ImportFolder(skillPathOrSlug)` synchronously on the UI thread and fires-and-forgets `_ = library.RefreshAsync(runImport: false);` without observing exceptions. | Keep UI responsive / log any refresh failure, or marshal folder copy off the UI thread if large skill folders are dropped. |
| Minor | `Tests/AgentSkillsPlugTests.cs` | 270-351 | Integration test covers dropping a `CanvasAnnotation` note with a folder path, which exercises `ResolveSkillSourceFromText`, but does not test dropping a `CanvasItemKind.Window` folder `WorkspaceItem` (`IsFolder == true`) handled in `TrayDragSource`. | Add a test case for dropping a `WorkspaceItem` (`IsFolder == true`) onto the `Skills` tray. |
| Nit | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` | 429-433 | `if (e.OriginalSource is CheckBox) return;` in `row.MouseLeftButtonUp` would not match inner `Border`/`Path` elements of a `CheckBox` template (only avoided today because `CheckBox` marks `MouseLeftButtonUp` handled). | Remove or walk visual ancestors if needed, or rely on `CheckBox` handling. |

## Test Verification Assessment

- **Build**: `CanvasDesktop.slnx` Release binaries present and current for commit `e088bab`.
- **Targeted Phase 2 run** (`Tools\Run-Tests.ps1 -Configuration Release -NoBuild -Filter "FullyQualifiedName~AgentPlug|FullyQualifiedName~AgentCable|FullyQualifiedName~AgentSkillsPlug"`):
  - **88 passed, 3 failed** (total 91 in `CanvasDesktop.Tests.dll`).
  - All new/updated Phase 2 tests (`AgentPlugStateTests`, `AgentPlugAnimationTests`, `AgentPlugTrayRenderingTests`, `AgentCableRenderingTests`, `AgentSkillsPlugTests`) **passed**.
  - The 3 failures were in `AgentPlugLayoutTests.SurfaceKeepsOutsideChromeAndClipsToViewport` (an existing DPI-sensitive `RenderTargetBitmap` test using hardcoded 96 DPI on a non-96 DPI host, untouched by `e088bab`).
- **Coverage adequacy**: Good unit and integration coverage for state serialization/equality, 5-socket animation/layout, tray rendering, picker filtering/import/clamping, layer registration, and note/folder-path drop; missing a `WorkspaceItem` folder drop test.

## Recommendation & Next Step

- **Verdict**: `CHANGES_REQUESTED`
- **Next Step**: Programmer should fix the two `Major` items in `AgentSkillsPickerWindow` / `OverviewManager.AgentPlugs.cs` (intercept `Closing` to hide instead of disposing, and fix first-open DPI calculation in `PositionNear`), plus address the `Minor` items if convenient, then re-run targeted tests for re-review.
