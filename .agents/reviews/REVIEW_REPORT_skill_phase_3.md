# Code Review Report — Phase 3: Additive Inheritance & Opt-Out Badges

- **Task ID**: `skill-plugs-phase3`
- **Branch**: `agent/skill-plugs-phase3` (commit `51c4388`, diff `b981280..51c4388`)
- **Target Branch**: `feat/skill-plugs-isolation`
- **Iteration**: `1`
- **Verdict**: `APPROVED`

## Summary
Phase 3 cleanly implements additive skill inheritance (`Project ∪ Team ∪ Agent` with case-insensitive deduplication and `SkillProvenance` flags), Mission/Project skill assignment & persistence, opt-out toggles (`IgnoreProjectSkills`, `IgnoreTeamSkills`), and `No Proj` / `No Team` opt-out badges on both the `Skills` satellite node and expanded agent cards.

All 10 targeted Phase 3 tests (`SkillInheritanceTests` and `AgentPlugTrayRenderingTests`) built cleanly and passed in Release configuration (`Tools\Run-Tests.ps1`). No Blocker or Major issues were found.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | `Source/Workspace/ZoneSkillsWindow.cs` | 106–111 | `OnLibraryChanged` marshals `Refresh` via `Dispatcher.BeginInvoke`; if the window closes while a `BeginInvoke` callback is queued, `Refresh` could run on a closed window (safe today since controls remain non-null, but adding a `_closed` guard is cleaner). | Optional: guard `Refresh()` with an early return if `_closed` is set. |
| Nit | `Source/Workspace/ZoneWorkspaceWindow.cs` | 325 | Spec 3.1 mentioned adding skill assignment to `ZoneWorkspaceWindow` "(and zone context menu)"; the `ZoneWorkspaceWindow` + `ZoneSkillsWindow` UI is implemented, while canvas zone context menu entry is omitted. | Optional: add a zone context menu shortcut if desired in a follow-up. |

## Audit Details
1. **Spec Compliance**:
   - `Source/Ai/Skills/SkillInheritanceResolver.cs`: Implements `SkillProvenance` (`[Flags]`), `ResolvedSkillEntry`, `ResolvedCardSkills`, and `SkillInheritanceResolver.Resolve` with `ArgumentNullException` guards, `AgentCardContext.ProjectAt` + `FindTeamZone` (`AgentTaskId` match with spatial fallback), additive union with provenance merging, `IgnoreProjectSkills` / `IgnoreTeamSkills` suppression tracking, and graceful skipping of missing skills.
   - `Source/Workspace/*`: `WorkspaceZone`, `ZoneView`, `WorkspacePersistence`, `ZoneHierarchy`, `IZoneCommands`, and `ZoneService.SetSkills` properly normalize/deduplicate `SkillIds`, restrict `IgnoreProjectSkills` to `IsMission` zones, and round-trip cleanly.
   - `Source/Workspace/ZoneSkillsWindow.cs` & `ZoneWorkspaceWindow.cs`: Provide filtering, multi-select, missing-skill visibility, and team-level `IgnoreProjectSkills` toggle.
   - `Source/Overlays/Overview/*`: `AgentPlugNodeRenderer`, `AgentCardChromeRenderer`, `MissionCardLayer`, `OverviewManager.AgentPlugs.cs`, and `OverviewManager.Annotations.cs` wire `ResolveCardSkills` and render `No Proj` / `No Team` badges and gear tooltip summaries without overlapping card text.
2. **WPF & Threading Safety**:
   - `ZoneSkillsWindow` marshals `SkillLibraryService.Changed` onto `Dispatcher` via `Dispatcher.BeginInvoke` and unsubscribes both `_zones.Changed` and `_library.Changed` on `Closed`.
   - `ZoneWorkspaceWindow.ChooseSkills()` sets `Owner = this` only when invoked from an already-shown window, matching `ZoneMembersWindow`.
   - `ZoneWorkspaceWindow` guards `Refresh()` updates to `_ignoreProjectSkillsBox` with `_updatingSkillsUi` to prevent feedback loops.
3. **Repository Cleanliness**:
   - Working tree on `agent/skill-plugs-phase3` is clean; no build artifacts or temporary files committed.

## Test Verification Assessment
- Targeted Phase 3 tests (`FullyQualifiedName~SkillInheritanceTests|FullyQualifiedName~AgentPlugTrayRenderingTests`, Release): **PASS** (`10/10` passed, `0` failed, `0` skipped in `CanvasDesktop.Tests.dll`, run `run-20261127-225811-3532`).
- Coverage adequacy: **SUFFICIENT** (covers additive union, provenance flags, deduplication, team-level and agent-level opt-outs, missing skill resilience, `ZoneService` + `WorkspacePersistence` round-trip, and `Skills` node + expanded card opt-out badge rendering).

## Recommendation & Next Step
- **Verdict: `APPROVED`**. Branch `agent/skill-plugs-phase3` (`51c4388`) is cleared for integration into `feat/skill-plugs-isolation`.
