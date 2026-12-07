# Architecture Plan: Decouple Telemetry & Team Pod Contracts

- **Task ID**: `decouple_telemetry_and_pod_contracts`
- **Base Branch / Commit**: `project_structure_maintainability_audit` (`a4f3c90`)
- **Status**: `PLAN_READY`
- **Requires Native Tests**: `false` (pure managed module/resource refactoring; run full `Tools/Run-Tests.ps1` suite before merge per repo policy)

---

## 1. Problem Statement & Scope

Two structural coupling issues remain in the team telemetry and team-pod subsystem:

1. **Production resource coupled to `.agents/`**:
   `Modules/CanvasView/CanvasDesktop.CanvasView.csproj` currently embeds `../../.agents/teams/team_architecture_cvl.json` as `LogicalName="CanvasDesktop.TeamPod.json"`. That forces a production `net10.0` library (`CanvasDesktop.CanvasView`) to reach outside its module boundary into `.agents/` developer/agent-rig configuration at build time.
2. **Platform-neutral telemetry runtime trapped in `Source/Workspace/` (`net10.0-windows`)**:
   `Source/Workspace/TeamTelemetryConfig.cs` and `Source/Workspace/WindowsNativeTelemetryProvider.cs` live in `Source/Workspace/`, which compiles only inside `Source/CanvasDesktop.csproj` (`net10.0-windows`, WPF/WinForms/WinExe). Consequently, `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj` (`net10.0`) cannot reference `Source/CanvasDesktop.csproj` and instead links those two `.cs` files directly via `<Compile Include="../../../Source/Workspace/..." Link="..." />`. This duplicates compiled types across assemblies and blurs the boundary between persisted workspace state (`Source/Workspace/`) and UI-free AI/telemetry runtime services (`Modules/Ai/`).

### Goals
- Make `Modules/CanvasView` self-contained by owning its shipped pod layout JSON resource inside `Modules/CanvasView/Resources/TeamPod.json` while preserving the manifest logical name `CanvasDesktop.TeamPod.json`.
- Preserve `.agents/teams/team_architecture_cvl.json`, `.agents/teams/teams.yaml` (`telemetry.cvl_template` override path), `TeamTelemetryConfig.DefaultCvlTemplate`, and all existing tests (`VisualizationLanguageTests`, `TelemetryTests`, `TeamTelemetryTests`).
- Move `TeamTelemetryConfig.cs` and `WindowsNativeTelemetryProvider.cs` out of `Source/Workspace/` into `Modules/Ai/` (`net10.0`, `namespace CanvasDesktop.Ai`), eliminating all `<Compile Include=... Link=... />` source linking in `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`.
- Preserve `Directory.Build.props` locked-mode NuGet integrity (no new NuGet packages, no `packages.lock.json` churn, no `.slnx` changes).

### Non-Goals
- Renaming `WindowsNativeTelemetryProvider` or altering the `state.json` / `teams.yaml` / `TeamPod.json` schemas.
- Moving `TeamPodService.cs` or `AiOperationsSectorManager.cs` out of `Source/Workspace/` (both orchestrate `WorkspaceService` and `AnnotationDocument` persistence, which genuinely belong in `Source/Workspace/`).
- Changing `Tools/PerformanceHarness/PresentationProfile.cs` linking in `Tests/CanvasDesktop.Tests.csproj`.

---

## 2. Architectural Design Decisions

### 2.1 Resource & Asset Placement (`Modules/CanvasView`)
- **Decision**: Copy `.agents/teams/team_architecture_cvl.json` to `Modules/CanvasView/Resources/TeamPod.json` and update `Modules/CanvasView/CanvasDesktop.CanvasView.csproj` to:
  ```xml
  <EmbeddedResource Include="Resources/TeamPod.json" LogicalName="CanvasDesktop.TeamPod.json" />
  ```
- **Guard in `Modules/CanvasView/TeamPodLayout.cs`**: Keep `TeamPodLayout.Create(Guid desktop, string taskId, CanvasPoint anchor)` signature unchanged; replace the bare `!` on `GetManifestResourceStream("CanvasDesktop.TeamPod.json")` with an explicit `InvalidOperationException` guard if missing.
- **Preserving `.agents/teams/` compatibility**:
  - Keep `.agents/teams/team_architecture_cvl.json` in place so `.agents/teams/teams.yaml` (`cvl_template: ".agents/teams/team_architecture_cvl.json"`), `TeamTelemetryConfig.DefaultCvlTemplate`, `Tests/Ai/TelemetryTests.cs`, and `Tests/CanvasView/VisualizationLanguageTests.cs` remain intact and green.
  - Production `TeamPodLayout.Create(...)` loads the module-owned `CanvasDesktop.TeamPod.json` embedded resource and has zero compile-time or runtime dependency on `.agents/`.

### 2.2 Module Placement (`Modules/Ai` vs `Modules/CanvasView` vs New Module)
- **Decision**: Move `TeamTelemetryConfig.cs` and `WindowsNativeTelemetryProvider.cs` from `Source/Workspace/` to `Modules/Ai/` (`CanvasDesktop.Ai.csproj`).
- **Rationale**:
  - `Modules/CanvasView/` (`AGENTS.md`) enforces *"Pure functions where possible"* and *"No ambient state."* Pure contracts and parsers (`ITeamTelemetryProvider`, `TeamTelemetrySnapshot`, `TeamTelemetryJson`, `TeamPodLayout`) stay in `Modules/CanvasView/`.
  - `Modules/Ai/` (`net10.0`) already owns platform-neutral runtime/I/O implementations of pure contracts (`OpenAiCanvasComposerProvider`, `LoopbackOAuthBrowser`, `BoundedHttp`), already has `<ProjectReference Include="../CanvasView/CanvasDesktop.CanvasView.csproj" />`, is already referenced by both `Source/CanvasDesktop.csproj` and `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`, and is imported globally in `Source/GlobalUsings.cs` (`global using CanvasDesktop.Ai;`).
  - Moving these two BCL-only files into `Modules/Ai/` avoids creating a new `.csproj` and keeps every `packages.lock.json` file valid under `dotnet restore CanvasDesktop.slnx --locked-mode`.
  - Both files already compile under `net10.0` today (proven by `CanvasDesktop.Ai.Tests.csproj`).

### 2.3 Namespace & Visibility Design
- **Namespace**: Change `namespace CanvasDesktop.Workspace;` to `namespace CanvasDesktop.Ai;` in both moved files, matching `Modules/Ai/AGENTS.md` (*"Namespace is `CanvasDesktop.Ai`"*).
- **Visibility**:
  - `TeamTelemetryConfig`: remains `public sealed record TeamTelemetryConfig(...)`.
  - `WindowsNativeTelemetryProvider`: promote from `internal sealed class` to `public sealed class WindowsNativeTelemetryProvider : ITeamTelemetryProvider` (consistent with `OpenAiCanvasComposerProvider` and `LoopbackOAuthBrowser` in `Modules/Ai/`), allowing `Source/Overlays/Overview/OverviewManager.Annotations.cs` (`CanvasDesktop.csproj`) to instantiate it without granting `InternalsVisibleTo` to the host executable.
  - `CheckHardwareAndState()`: keep `internal void CheckHardwareAndState()` as an internal deterministic test seam, and add `<InternalsVisibleTo Include="CanvasDesktop.Tests" />` alongside `<InternalsVisibleTo Include="CanvasDesktop.Ai.Tests" />` in `Modules/Ai/CanvasDesktop.Ai.csproj`.
- **Test Imports**:
  - `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`: remove the two `<Compile Include="../../../Source/Workspace/..." Link="..." />` items and replace `<Using Include="CanvasDesktop.Workspace" />` with `<Using Include="CanvasDesktop.Ai" />`.
  - `Tests/Ai/TelemetryTests.cs` & `Tests/CanvasView/VisualizationLanguageTests.cs` (`CanvasDesktop.Tests.csproj`): add `using CanvasDesktop.Ai;` (matching `CanvasComposerOverviewTests.cs` and `ChatGptCredentialStorageTests.cs`).
  - `Source/Overlays/Overview/OverviewManager.Annotations.cs`: requires **no code edit** because `Source/GlobalUsings.cs` already includes `global using CanvasDesktop.Ai;`.

---

## 3. Component & File Impact Manifest

| File | Action | Purpose |
| :--- | :--- | :--- |
| `Modules/CanvasView/Resources/TeamPod.json` | **Create** | Module-owned copy of canonical CVL pod template (previously embedded from `../../.agents/teams/team_architecture_cvl.json`). |
| `Modules/CanvasView/CanvasDesktop.CanvasView.csproj` | **Modify** | Embed `Resources/TeamPod.json` with `LogicalName="CanvasDesktop.TeamPod.json"` instead of `../../.agents/teams/team_architecture_cvl.json`. |
| `Modules/CanvasView/TeamPodLayout.cs` | **Modify** | Add explicit `InvalidOperationException` null-stream guard when loading `CanvasDesktop.TeamPod.json`. |
| `Modules/Ai/TeamTelemetryConfig.cs` | **Create (Move)** | Moved from `Source/Workspace/TeamTelemetryConfig.cs`; change namespace to `CanvasDesktop.Ai`. |
| `Modules/Ai/WindowsNativeTelemetryProvider.cs` | **Create (Move)** | Moved from `Source/Workspace/WindowsNativeTelemetryProvider.cs`; change namespace to `CanvasDesktop.Ai` and class visibility to `public sealed class`. |
| `Source/Workspace/TeamTelemetryConfig.cs` | **Delete** | Removed after move to `Modules/Ai/`. |
| `Source/Workspace/WindowsNativeTelemetryProvider.cs` | **Delete** | Removed after move to `Modules/Ai/`. |
| `Modules/Ai/CanvasDesktop.Ai.csproj` | **Modify** | Add `<InternalsVisibleTo Include="CanvasDesktop.Tests" />`. |
| `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj` | **Modify** | Remove linked `Source/Workspace` `<Compile Include>` entries; replace `<Using Include="CanvasDesktop.Workspace" />` with `<Using Include="CanvasDesktop.Ai" />`. |
| `Tests/Ai/Module/TeamTelemetryTests.cs` | **Modify** | Add verification that `WindowsNativeTelemetryProvider`/`TeamTelemetryConfig` resolve from `CanvasDesktop.Ai` assembly and `TeamPodLayout` embeds `CanvasDesktop.TeamPod.json` cleanly. |
| `Tests/Ai/TelemetryTests.cs` | **Modify** | Add `using CanvasDesktop.Ai;`. |
| `Tests/CanvasView/VisualizationLanguageTests.cs` | **Modify** | Add `using CanvasDesktop.Ai;`. |
| `Modules/Ai/AGENTS.md` | **Modify** | Update contents table & verification note (owns `TeamTelemetryConfig.cs`, `WindowsNativeTelemetryProvider.cs`; remove stale "compiles two `Source/Workspace` telemetry files by link"). |
| `Modules/CanvasView/AGENTS.md` | **Modify** | Note module-owned `Resources/TeamPod.json` embedded resource. |
| `Tests/AGENTS.md` | **Modify** | Update `CanvasDesktop.Ai.Tests.csproj` description (remove stale "Compiles two `Source/Workspace` telemetry files by link"). |
| `.agents/README.md` | **Modify** | Update line 221 note on `team_architecture_cvl.json` (agent-rig CVL override template; production default lives in `Modules/CanvasView/Resources/TeamPod.json`). |

---

## 4. Atomic Implementation Checklist

Execute sequentially inside an isolated git worktree (`..\CanvasWindowComposer-<task>` on `agent/<task>`):

- [ ] **Task 1: Own Pod Template Resource in `Modules/CanvasView`**
  - **Files**: `Modules/CanvasView/Resources/TeamPod.json` (new), `Modules/CanvasView/CanvasDesktop.CanvasView.csproj`, `Modules/CanvasView/TeamPodLayout.cs`
  - **Changes**:
    - Copy `.agents/teams/team_architecture_cvl.json` verbatim to `Modules/CanvasView/Resources/TeamPod.json`.
    - Update `CanvasDesktop.CanvasView.csproj` line 8 to `<EmbeddedResource Include="Resources/TeamPod.json" LogicalName="CanvasDesktop.TeamPod.json" />`.
    - In `TeamPodLayout.Create(Guid desktop, string taskId, CanvasPoint anchor)`, replace `GetManifestResourceStream("CanvasDesktop.TeamPod.json")!` with `?? throw new InvalidOperationException("Embedded resource 'CanvasDesktop.TeamPod.json' was not found.")`.
  - **Verification**: `TeamPodLayout.Create(...)` produces the exact 7 role cards, 9 curved arrows, and 3 background zones without touching `.agents/`.

- [ ] **Task 2: Move Telemetry Config & Provider to `Modules/Ai`**
  - **Files**: `Modules/Ai/TeamTelemetryConfig.cs` (from `Source/Workspace/TeamTelemetryConfig.cs`), `Modules/Ai/WindowsNativeTelemetryProvider.cs` (from `Source/Workspace/WindowsNativeTelemetryProvider.cs`), `Modules/Ai/CanvasDesktop.Ai.csproj`
  - **Signature / Visibility Changes**:
    - `Modules/Ai/TeamTelemetryConfig.cs`: `namespace CanvasDesktop.Ai;`, keep `public sealed record TeamTelemetryConfig(...)` and all constants/methods unchanged (`DefaultCvlTemplate = ".agents/teams/team_architecture_cvl.json"` preserved).
    - `Modules/Ai/WindowsNativeTelemetryProvider.cs`: `namespace CanvasDesktop.Ai;`, `public sealed class WindowsNativeTelemetryProvider : ITeamTelemetryProvider`, keep `internal void CheckHardwareAndState()` internal and all public signatures/constants unchanged.
    - `Modules/Ai/CanvasDesktop.Ai.csproj`: add `<InternalsVisibleTo Include="CanvasDesktop.Tests" />` next to `<InternalsVisibleTo Include="CanvasDesktop.Ai.Tests" />`.
    - Delete `Source/Workspace/TeamTelemetryConfig.cs` and `Source/Workspace/WindowsNativeTelemetryProvider.cs`.
  - **Verification**: `dotnet build Modules/Ai/CanvasDesktop.Ai.csproj -c Release` compiles cleanly on `net10.0`.

- [ ] **Task 3: Unlink `Tests/Ai/Module` & Update Test Imports**
  - **Files**: `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`, `Tests/Ai/TelemetryTests.cs`, `Tests/CanvasView/VisualizationLanguageTests.cs`
  - **Changes**:
    - In `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`: remove lines 10–11 (`<Compile Include="../../../Source/Workspace/..." Link="..." />`), replace `<Using Include="CanvasDesktop.Workspace" />` with `<Using Include="CanvasDesktop.Ai" />`.
    - In `Tests/Ai/TelemetryTests.cs` and `Tests/CanvasView/VisualizationLanguageTests.cs`: add `using CanvasDesktop.Ai;`.
  - **Verification**: `dotnet restore CanvasDesktop.slnx --locked-mode` and `dotnet build CanvasDesktop.slnx -c Release --no-restore` succeed with zero warnings/errors.

- [ ] **Task 4: Add Module Boundary & Resource Regression Tests**
  - **Files**: `Tests/Ai/Module/TeamTelemetryTests.cs`
  - **Changes**:
    - Add a `[Fact]` confirming `typeof(TeamPodLayout).Assembly.GetManifestResourceStream("CanvasDesktop.TeamPod.json")` is non-null and non-empty.
    - Add a `[Fact]` confirming `typeof(WindowsNativeTelemetryProvider).Assembly == typeof(ICanvasComposerProvider).Assembly` and `typeof(TeamTelemetryConfig).Assembly == typeof(ICanvasComposerProvider).Assembly` (proving `CanvasDesktop.Ai.Tests` exercises the compiled `CanvasDesktop.Ai` module rather than linked copies).
    - Optionally confirm `TeamTelemetryConfig.ParseYaml(...)` works in `CanvasDesktop.Ai.Tests`.
  - **Verification**: Filtered module & telemetry tests pass.

- [ ] **Task 5: Update Subsystem & Rig Documentation**
  - **Files**: `Modules/Ai/AGENTS.md`, `Modules/CanvasView/AGENTS.md`, `Tests/AGENTS.md`, `.agents/README.md`
  - **Changes**:
    - Update `Modules/Ai/AGENTS.md` table and Verification section to document `TeamTelemetryConfig.cs` and `WindowsNativeTelemetryProvider.cs` and remove the stale linked-files note.
    - Update `Modules/CanvasView/AGENTS.md` to list `Resources/TeamPod.json` alongside `TeamPodLayout.cs`.
    - Update `Tests/AGENTS.md` line 11 (`CanvasDesktop.Ai.Tests.csproj`) to remove the stale linked-files note.
    - Update `.agents/README.md` line 221 to clarify `team_architecture_cvl.json` is the agent-rig override/reference template while `Modules/CanvasView/Resources/TeamPod.json` holds the embedded runtime default.

---

## 5. Verification Strategy

1. **Preflight**: Ensure no `CanvasDesktop.exe` instance is running (`CanvasDesktop.exe --exit` if needed).
2. **Locked-Mode Restore & Solution Build**:
   ```powershell
   dotnet restore CanvasDesktop.slnx --locked-mode
   dotnet build CanvasDesktop.slnx -c Release --no-restore
   ```
3. **PowerShell Team Telemetry Script Verification**:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File Tests\Test-TeamTelemetry.ps1
   ```
4. **Targeted Fast Unit Verification** (`CanvasDesktop.Ai.Tests` + telemetry/CVL/layering tests):
   ```powershell
   dotnet test Tests\Ai\Module\CanvasDesktop.Ai.Tests.csproj -c Release --no-build
   powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt -Filter "FullyQualifiedName~TelemetryTests|FullyQualifiedName~VisualizationLanguageTests|FullyQualifiedName~SubsystemLayeringTests|FullyQualifiedName~TeamPodTests"
   ```
   *(Note: `TeamPodTests.PodMoveIncludesConnectorsAndUndoRestoresFrameAndCardsTogether` has `[Trait("Category", "NativeRendering")]`, so run via `Tools/Run-Tests.ps1` under the machine-wide mutex.)*
5. **Full Serialized Solution Verification (Mandatory Before Review/Merge)**:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt
   ```
   Confirm both the unit phase (`Category!=Native*`, across `CanvasDesktop.slnx` including `CanvasDesktop.Ai.Tests`) and the native phase (`Category=Native*`) pass.

---

## 6. Risks, Constraints & Edge Cases

1. **Global Usings & Namespace Collision Check**:
   - `Source/GlobalUsings.cs` already imports `global using CanvasDesktop.Ai;` and `global using CanvasDesktop.Workspace;`. Moving `TeamTelemetryConfig` and `WindowsNativeTelemetryProvider` from `CanvasDesktop.Workspace` to `CanvasDesktop.Ai` causes no ambiguity in `Source/` as long as the originals in `Source/Workspace/` are deleted.
   - `Tests/CanvasDesktop.Tests.csproj` does **not** globally import `CanvasDesktop.Ai`; therefore `using CanvasDesktop.Ai;` must be added to `Tests/Ai/TelemetryTests.cs` and `Tests/CanvasView/VisualizationLanguageTests.cs`. Avoid adding a global `<Using Include="CanvasDesktop.Ai" />` to `Tests/CanvasDesktop.Tests.csproj` unless checked for symbol collisions with `CanvasDesktop.Agent`.
2. **Locked-Mode NuGet Restore (`packages.lock.json`)**:
   - `Directory.Build.props` enforces `RestorePackagesWithLockFile=true` and CI runs `dotnet restore CanvasDesktop.slnx --locked-mode`. Because `Modules/Ai/CanvasDesktop.Ai.csproj` already references `CanvasDesktop.CanvasView.csproj` and `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj` already references `CanvasDesktop.Ai.csproj`, no package or project reference graph changes occur and no `packages.lock.json` edits should be required.
3. **WPF/WinForms Contamination Guard (`Modules/Ai` & `Modules/CanvasView`)**:
   - Both `Modules/Ai` and `Modules/CanvasView` target `net10.0`. Do not introduce `System.Windows`, `System.Windows.Forms`, `Windows.Win32`, or `Source/` references into either module.
4. **Template Drift Between `Resources/TeamPod.json` and `.agents/teams/team_architecture_cvl.json`**:
   - Both files will coexist intentionally (runtime default vs `.agents` workspace override referenced by `teams.yaml` and `VisualizationLanguageTests.cs`). Keep them identical in this task; if future schema edits change default role card IDs (`orch`, `arch`, `dev`, `rev`, `mrg`, `res`, `cln`), update `Modules/CanvasView/Resources/TeamPod.json` and `TeamPodLayout.cs` together.
5. **Worktree Isolation**:
   - Implement and test inside a dedicated git worktree (`..\CanvasWindowComposer-<task>`), never in the primary checkout, and serialize native/full test runs via `Tools/Run-Tests.ps1`.
