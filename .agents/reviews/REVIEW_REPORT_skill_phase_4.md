# Code Review Report

- **Task ID**: `skill-plugs-phase4`
- **Branch**: `agent/skill-plugs-phase4` (`77f3f0c..dd17b61`)
- **Target Branch**: `feat/skill-plugs-isolation`
- **Iteration**: `1`
- **Verdict**: `APPROVED`

## Summary
Phase 4 (Isolated Session Materialization & `HerdrSessions` `env` Isolation) is cleanly implemented and conforms to [ARCHITECTURE_PLAN_skill_plugs.md](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/skill_plugs_isolation/.agents/specs/ARCHITECTURE_PLAN_skill_plugs.md).

- `JunctionHelper` safely creates NTFS mount point reparse points using `LibraryImport` (`CreateFileW` with `SafeFileHandle` and `DeviceIoControl` with `FSCTL_SET_REPARSE_POINT`), validates `ushort` buffer lengths with `checked`, disposes handles before cleanup on failure, and unlinks reparse points non-recursively in `DeleteDirectorySafely` without traversing into target skill directories.
- `IsolatedAgentEnvironmentBuilder` materializes per-session isolated config roots for `codex`, `claude`, `gemini`/`agy`, and `opencode`, links skills via junctions (with read-only copy fallback), copies optional credential/config files without touching global skill directories, and cleans up on stop/failure.
- `IAgentSessionManager` and `HerdrSessions.StartAgent` forward `env` in `terminal.run` RPC params only when non-null and non-empty.
- `AgentPromptAssembler` emits `## [SKILLS]` in `AssembleTask` while omitting it from `AssembleContextUpdate`, and `AgentPromptContext.Equals`/`GetHashCode` intentionally exclude `Skills` so skill edits on a running card never trigger `AgentContextAction.Pending`.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | `Source/Ai/Skills/IsolatedAgentEnvironmentBuilder.cs` | 82 | `SweepOrphaned` is implemented and unit-tested, but not yet invoked on `OverviewManager` startup / initial `HerdrSessions` snapshot (Spec §6 Edge Case 2). | Wire `SweepOrphaned` into startup/session reconciliation in a follow-up or during Phase 6 polish. |
| Minor | `Source/Ai/Skills/IsolatedAgentEnvironmentBuilder.cs` | 195-201 | `SanitizeSlug` replaces invalid filename characters, but does not explicitly guard against literal `"."` or `".."` slugs. | Normalize `"."` and `".."` to `"skill"` (or `"_"`) as defense-in-depth against parent-directory resolution. |
| Nit | `Source/Ai/Skills/JunctionHelper.cs` | 23 | `NonNtfsPrefix` constant name is slightly misleading; `\??\` is the NT object manager prefix for NTFS mount point `SubstituteName`. | Rename to `NtObjectPrefix` or `MountPointPrefix` when convenient. |

## Test Verification Assessment
- Targeted Release build & test run executed via `Tools\Run-Tests.ps1 -Configuration Release -Filter "FullyQualifiedName~IsolatedAgentEnvironmentBuilder|FullyQualifiedName~HerdrSessionsLiveTransport|FullyQualifiedName~AgentPromptAssembler|FullyQualifiedName~AgentLiveContextUpdate" -AllowRunningApp`:
  - Build: `0` errors (`CanvasDesktop.slnx -c Release`).
  - `CanvasDesktop.Tests.dll`: **18 passed, 0 failed, 0 skipped** (`TestResults\run-20261127-231015-22976`).
- Coverage adequacy: **SUFFICIENT** (covers NTFS junction creation & target-preserving cleanup, per-CLI env/auth layout, missing profile tolerance, `SweepOrphaned`, `terminal.run` `env` RPC serialization/omission, `[SKILLS]` prompt assembly, and no-live-resend invariant).

## Recommendation & Next Step
- **`APPROVED`**: Proceed to Merger stage to integrate `agent/skill-plugs-phase4` (`dd17b61`) into `feat/skill-plugs-isolation`.
