# Code Review Report

- **Task ID**: `skill-plugs-phase6`
- **Branch**: `agent/skill-plugs-phase6` (`860b046`, base `d3d47d6`)
- **Iteration**: `1`
- **Verdict**: `APPROVED`

## Summary

Phase 6 (`Canvas Agent CLI` Foundation & Bundled `canvas-agent-cli/SKILL.md`) cleanly implements the named-pipe local-IPC server (`CanvasAgentIpcServer` / `CanvasAgentCliClient`), CLI argument parser and command dispatcher (`CanvasAgentCliDispatcher`), `OverviewManager.AgentCli.cs` host with WPF `Dispatcher` marshaling, `--cli` early routing in `Program.cs`, startup/shutdown wiring in `TrayApp.cs` and `OverviewManager.cs`, and bundled `canvas-agent-cli/SKILL.md` seeding via `SkillLibraryService.SeedBundledSkillsAsync`.

All 51 filtered tests in `TestResults\run-20261128-092146-28500` passed (`0` failed), including all 6 tests in `CanvasAgentCliTests` and `SeedBundledSkillsAsync_SeedsCanvasAgentCliWithBundledOriginAndValidManifest` in `SkillLibraryServiceTests`.

## Spec Compliance & Architecture Audit

1. **Models & Dispatcher (`CanvasAgentCliModels.cs`, `CanvasAgentCliDispatcher.cs`)**:
   - `CliCommandRequest(string Command, JsonElement Args)` and `CliCommandResponse(bool Ok, object? Data = null, string? Error = null)` match the Phase 6 specification.
   - All 8 commands (`skill list`, `skill create`, `skill import`, `template list`, `template create`, `card create`, `card set-skills`, `team create`) are supported, with `--help` / `-h` usage output and structured JSON error responses.
2. **Named-Pipe IPC & Security (`CanvasAgentIpcServer.cs`)**:
   - Listens on `CanvasDesktop.AgentCli` using `NamedPipeServerStreamAcl.Create` with `CreateCurrentUserPipeSecurity()`, restricting access to `WindowsIdentity.GetCurrent().User` (`PipeAccessRights.FullControl`).
   - `Dispose()` cancels `_cts`, waits up to 500 ms for `_acceptLoop`, and disposes `_cts`; client connections are disposed in `using (pipe)`.
3. **UI Thread Marshaling & Lifecycle (`OverviewManager.AgentCli.cs`, `TrayApp.cs`, `OverviewManager.cs`, `Program.cs`)**:
   - `OverviewAgentCliHost.RunOnUiAsync` marshals all workspace/annotation/template mutations onto `owner._agentRuntimeDispatcher` via `CheckAccess()` / `InvokeAsync`.
   - `Program.cs` intercepts `--cli` before single-instance/GUI startup, returning `0` on success (`Ok == true` or `--help`) and `1` on parse/IPC/command errors.
   - `TrayApp.cs` starts the IPC server via `_overview.StartAgentCliServer()`, and `OverviewManager.Dispose()` stops it via `StopAgentCliServer()`.
4. **Bundled Skill (`SkillLibraryService.cs`, `OverviewManager.AgentPlugs.cs`, `CanvasDesktop.csproj`, `SKILL.md`)**:
   - `Source\Ai\Cli\BundledSkills\canvas-agent-cli\SKILL.md` is embedded with logical name `CanvasDesktop.BundledSkills.canvas-agent-cli.SKILL.md`.
   - `SeedBundledSkillsAsync` seeds/updates `SKILL.md` and `.origin.json` with `SkillOriginKind.Bundled` and SHA-256 content-hash idempotency, invoked on startup by `InitializeSkillLibraryAsync`.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | `Source/Ai/Cli/CanvasAgentIpcServer.cs` | 126 | `StreamReader.ReadLineAsync` reads an unbounded line length. Mitigated by current-user pipe ACL, but a defensive cap (e.g., 1 MB) would guard against oversized payloads. | Consider adding a bounded line reader in a future hardening pass. |
| Nit | `Source/Overlays/Overview/OverviewManager.AgentPlugs.cs` | 58-63 | `InitializeSkillLibraryAsync` swallows non-disposal exceptions silently. | Consider logging unexpected seeding errors to diagnostics. |

## Test Verification Assessment

- **Targeted Non-Native Run (`TestResults\run-20261128-092146-28500`)**: `PASS` (`51/51` passed, `0` failed), covering `CanvasAgentCliTests` (6/6) and `SkillLibraryServiceTests.SeedBundledSkillsAsync_SeedsCanvasAgentCliWithBundledOriginAndValidManifest`.
- **Coverage adequacy**: `SUFFICIENT` (covers CLI arg parsing, help/error exit codes, in-memory & named-pipe round-trips for `skill`/`template`/`card`/`team`, malformed JSON handling, STA `Dispatcher` marshaling, and bundled skill seeding/idempotency).

## Recommendation & Next Step

- **Verdict**: `APPROVED`
- Proceed to Merger stage to integrate `agent/skill-plugs-phase6` into `feat/skill-plugs-isolation`.
