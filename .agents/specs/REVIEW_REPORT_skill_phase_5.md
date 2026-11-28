# Code Review Report

- **Task ID**: `skill-plugs-phase5`
- **Branch**: `agent/skill-plugs-phase5` (commit `1b641f1`, diff `f884b82..1b641f1`)
- **Target Branch**: `feat/skill-plugs-isolation`
- **Iteration**: `1`
- **Verdict**: `APPROVED`

## Summary
Phase 5 (**Reusable Agent Templates / "Saved Agents"**) is cleanly implemented and fully compliant with `ARCHITECTURE_PLAN_skill_plugs.md` (§4 Phase 5).

Key verified components:
- **`AgentTemplateModels.cs` & `AgentTemplateStore.cs`**: `AgentTemplate` record implements case-insensitive sequence equality on `SkillIds` and deterministic `GetHashCode`. `AgentTemplateStore` persists to `Path.Combine(AppConfig.ConfigDir, "agent-templates.json")` using a lock (`_gate`) for thread-safe in-memory state, invokes `Changed` outside the lock, writes atomically via unique `.tmp` + `File.Replace`/`File.Move` with `finally` cleanup, and provides `ExtractFromCard` without ever auto-writing local canvas cards to the global template store.
- **`AgentTemplateCardFactory.cs`**: `BuildCardBatch` materializes the agent card, optional docked `Role`/`Rules` text notes (`DockedTextCardId`), and `AgentPlugKind.Skills` slot (`SelectedSkillIds`, `IgnoreProjectSkills`, `IgnoreTeamSkills`) with `AgentCardPlugsState(Expanded: true, ...)`.
- **`TeamPodService.cs`**: Refactored `AddAgent` and added `AddAgentFromTemplate` over shared `AddAgentCore`, using `annotations.ApplyBatch(..., Resize)` so card creation, docked notes, and mission zone resizing participate atomically in `AnnotationDocument` Undo/Redo.
- **UI & Context Menu Integration**: `AgentCardContextMenuBuilder.cs`, `OverviewManager.WindowMenus.cs`, `OverviewManager.Missions.cs`, and `MissionControlWindow.cs` expose `"Save as Agent Template…"`, `"New Card from Template"`, and Mission Control `"Add from Template"`, with UI callbacks marshaled onto `pass.BeginInvoke` and guarded by `!_disposed`.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Nit | `Tests/AgentTemplateInstantiationTests.cs` | 234–258 | Unused private helper methods `FindVisualChild<T>` and `FindVisualChildren<T>` (tests use `WorkspaceViewTests.Descendants`). | Remove unused helpers in a future cleanup. |
| Nit | `Source/Overlays/Overview/AgentCardContextMenuBuilder.cs` | 47 | `new ToolStripMenuItem(template.Name)` does not escape `&` characters (WinForms mnemonic interpretation). | Escape `&` as `&&` if template names commonly contain ampersands. |

## Test Verification Assessment
- Phase 5 tests (`Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt -Filter "FullyQualifiedName~AgentTemplate"`): **PASS** (8/8 passed in `CanvasDesktop.Tests.dll`, 0 failed, 0 skipped).
- Programmer's latest filtered run (`TestResults\run-20261127-232144-25736`): **PASS** (71/71 passed, 0 failed).
- Coverage adequacy: **SUFFICIENT** (covers atomic persistence, concurrent writes, local-card non-pollution, card batch instantiation, `SkillInheritanceResolver` opt-out interaction, `TeamPodService` Undo, context menu wiring, and `MissionControlWindow` template action).

## Recommendation & Next Step
- **`APPROVED`**: Branch `agent/skill-plugs-phase5` (`1b641f1`) is cleared for merge into `feat/skill-plugs-isolation`.
