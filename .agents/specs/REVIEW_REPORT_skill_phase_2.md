# Code Review Report — Phase 2 (Dedicated `Skills` Plug & Dual Assignment)

- **Task ID**: `skill-plugs-phase2`
- **Branch**: `agent/skill-plugs-phase2` (commit `48063ae`, Iteration 1: `e088bab`, Iteration 2 diff: `e088bab..48063ae`)
- **Worktree**: `C:\Users\ESCEHA\.gemini\antigravity\worktrees\CanvasWindowComposer\skill_plugs_phase2`
- **Target Branch**: `feat/skill-plugs-isolation`
- **Iteration**: `2`
- **Verdict**: `APPROVED`

## Summary

Iteration 2 (`48063ae`) resolves all `Major` and `Minor` findings from Iteration 1:
- `AgentSkillsPickerWindow` now implements `IDisposable` with a `_disposing` guard in `OnClosing` so non-disposing closes (`Alt+F4`) hide and preserve the cached window instance, while `OverviewManager.Dispose()` disposes it cleanly.
- `PositionNear` accepts explicit `dpiScaleX` / `dpiScaleY` (passed from `target.Pass.MonitorDpi / 96.0` in `OverviewManager.AgentPlugDocking.cs`) and is invoked both before and after `Show()`, fixing first-open high-DPI placement.
- `ImportExternalSkillsAsync()` no longer uses `.ConfigureAwait(false)` and updates `_isImporting` and UI controls on the WPF `Dispatcher`.
- `AttachDroppedSkill` offloads folder import to `AttachDroppedSkillFolderAsync` via `library.ImportFolderAsync(...)` and marshals `TryAttachSkill` onto `_agentRuntimeDispatcher`.
- `Tests/AgentSkillsPlugTests.cs` adds `CloseWithoutDisposeHidesPickerAndAllowsReopening`, 150% DPI clamping assertions before `Show()`, and `DroppingWorkspaceItemFolderIntoSkillsTrayImportsAndAttachesSkill`.

## Iteration 1 Findings Resolution

| Severity | File | Iteration 1 Issue | Iteration 2 Status |
| :--- | :--- | :--- | :--- |
| Major | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs`, `OverviewManager.AgentPlugs.cs`, `OverviewManager.cs` | `Alt+F4` / `Close()` disposed cached `_skillsPicker` without `Closing` interception | **RESOLVED** (`IDisposable` + `_disposing` + `OnClosing` hide) |
| Major | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs`, `OverviewManager.AgentPlugs.cs`, `OverviewManager.AgentPlugDocking.cs` | `PositionNear` fell back to `1.0` DPI before `Show()` | **RESOLVED** (`dpiScaleX`/`dpiScaleY` from `MonitorDpi / 96.0` + post-`Show` re-position) |
| Minor | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` | `ImportExternalSkillsAsync()` used `.ConfigureAwait(false)` and unused return value | **RESOLVED** (UI-thread continuation, `Task` return) |
| Minor | `Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs` | Synchronous `ImportFolder` on UI thread in `AttachDroppedSkill` | **RESOLVED** (`AttachDroppedSkillFolderAsync` + dispatcher marshal) |
| Minor | `Tests/AgentSkillsPlugTests.cs` | Missing `WorkspaceItem` (`IsFolder == true`) drop test | **RESOLVED** (`DroppingWorkspaceItemFolderIntoSkillsTrayImportsAndAttachesSkill`) |
| Nit | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` | `e.OriginalSource is CheckBox` check in `row.MouseLeftButtonUp` | Accepted as-is (`CheckBox` marks `MouseLeftButtonUp` handled) |

## Test Verification Assessment

- **Targeted Phase 2 & Regression Run** (`TestResults\run-20261127-224306-12148`):
  - **84 passed, 0 failed, 0 skipped** (`outcome=Completed`, `total=84`, `passed=84` in `CanvasDesktop.Tests.dll`).
- **Coverage adequacy**: `SUFFICIENT` (covers state serialization/equality, 5-socket layout & animation, tray rendering, picker lifecycle/filtering/import/150% DPI clamping, layer registration, and both note-based and `WorkspaceItem` folder drag-and-drop).

## Recommendation & Next Step

- **Verdict**: `APPROVED`
- **Next Step**: Proceed to Branch Merger to integrate `agent/skill-plugs-phase2` (`48063ae`) into `feat/skill-plugs-isolation`.
