# Source/Ai — Agent Guide

App-side agent runtime, Herdr session management, skill library resolution,
agent CLI named-pipe IPC, and DPAPI-encrypted ChatGPT credential storage. Read
[../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `IAgentSessionManager.cs`, `HerdrSessions.cs`, `HerdrTerminalConnection.cs` | Live Herdr terminal session lifecycle and prompt delivery. |
| `AgentCardRuntimeCoordinator.cs`, `AgentPromptAssembler.cs`, `AgentSessionDirectory.cs` | Card runtime coordination, prompt assembly, and session state. |
| `AgentTemplateModels.cs`, `AgentTemplateStore.cs`, `AgentTemplateCardFactory.cs`, `AgentProfile.cs` | Agent templates and profile descriptors. |
| `AiServices.cs`, `WindowsChatGptStore.cs`, `AiConnectionPanel.cs` | Account singleton (`HttpClient` with redirects off) and DPAPI credential storage. |
| `GitWorktreeHelper.cs`, `SubagentPlacementPlanner.cs` | Isolated worktree helpers and subagent card placement. |
| `Cli/` (`CanvasAgentCliDispatcher.cs`, `CanvasAgentCliModels.cs`, `CanvasAgentIpcServer.cs`) | Current-user named-pipe IPC server, dispatcher, and `BundledSkills/canvas-agent-cli/SKILL.md`. |
| `Skills/` (`SkillLibraryService.cs`, `SkillManifestParser.cs`, `SkillInheritanceResolver.cs`, `IsolatedAgentEnvironmentBuilder.cs`, `JunctionHelper.cs`, etc.) | Skill discovery, validation, marketplace/brain providers, and NTFS junction isolation. |

## Namespace

`CanvasDesktop.Agent`. Keep UI-free provider contracts and OAuth/streaming
primitives in `Modules/Ai/` (`CanvasDesktop.Ai`); do not reuse
`CanvasDesktop.Ai` here or names such as `IAgentSessionManager` will collide.

## Rules

- **Credentials stay protected and redirect-free.** `AiServices.Http` sets
  `AllowAutoRedirect = false` so API keys and OAuth tokens are never forwarded
  across origins; `WindowsChatGptStore` encrypts via Windows DPAPI
  (`CryptProtectData`) and zeroes clear buffers in `finally`. Never log tokens
  or persist plaintext secrets in workspace files.
- **IPC is current-user scoped.** `CanvasAgentIpcServer` restricts pipe access
  with current-user `PipeSecurity` and shuts down via cancellation; keep CLI
  models serializable and backwards-compatible with `BundledSkills/canvas-agent-cli/SKILL.md`.
- **Keep `Source/Ai/Skills/` deterministic and bounded.** `SkillLibraryService`
  debounces filesystem watcher refreshes and guards state under locks; keep
  junctions and skill manifest parsing safe against invalid paths.

## Verification

Covered by `Tests/Ai/` in the main test suite (use `Tools\Run-Tests.ps1`).
UI-free provider contract changes belong in `Modules/Ai/` and are tested under
`Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`. See
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
