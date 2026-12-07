# Architecture Specification: Skill Plugs, Isolated Agent Environments & Canvas Agent CLI

**Status:** `PLAN_READY`  
**Target Branch:** `feat/skill-plugs-isolation` (branched from `main` at `cf305e8`)  
**Scope:** 6-Phase implementation covering a unified passive skill library, dedicated `Skills` plug with dual assignment, additive `Project -> Team -> Agent` inheritance with opt-outs, per-session `HerdrSessions` `env` isolation via directory junctions, reusable Agent Templates, and the `Canvas Agent CLI` local-IPC foundation.  
**Requires Native Tests:** `false` for Phases 1, 3, 4, 5, 6 (unit/service/IPC tests with `Category!=Native*`); `true` (or WPF/rendering integration verification) for Phase 2 UI/render/drop-zone tests (`AgentPlugTrayRenderingTests`, `AgentCableRenderingTests`, `AgentPlugOverviewIntegrationTests`).

---

## 1. Problem Statement & Architectural Goals

Currently, AI CLI tools (`codex`, `claude`, `gemini`/`agy`, `opencode`) auto-load all globally installed skills from `~/.codex/skills`, `~/.claude/skills`, `~/.gemini/skills`, etc. This causes context bloat, cross-project skill leakage, and inconsistent skill availability across different CLIs.

This specification introduces:
1. **Passive Unified Skill Library & Importer (Phase 1):** A central `SKILL.md` repository under `AppConfig.ConfigDir\skills` (configurable) that is **not** auto-loaded globally, paired with an importer that harvests skills from external CLI/IDE directories and an `ISkillMarketplaceProvider` extension point.
2. **Dedicated `Skills` Plug & Dual Assignment (Phase 2):** A first-class `AgentPlugKind.Skills` plug on `CanvasAnnotation` agent cards with its own socket, color, icon, satellite node, multi-select skill picker, and folder/skill-card Drag & Drop.
3. **Additive Inheritance & Opt-Out Badges (Phase 3):** Hierarchical skill resolution (`Project ∪ Team ∪ Agent`, deduplicated) with explicit `IgnoreProjectSkills` and `IgnoreTeamSkills` opt-out toggles and visible badges.
4. **Isolated Session Materialization (Phase 4):** `IsolatedAgentEnvironmentBuilder` creating lean per-session home/config directories with directory junctions to resolved skills and safely linked auth/credential files, passed via `HerdrSessions.StartAgent(..., env)` to `terminal.run`, plus a `[SKILLS]` launch manifest in `AgentPromptAssembler`.
5. **Reusable Agent Templates (Phase 5):** `agent-templates.json` store separating local canvas cards from explicit "Save as Agent Template" presets.
6. **Canvas Agent CLI Foundation (Phase 6):** Named-pipe local-IPC server and CLI commands (`skill`, `template`, `card`, `team`) plus a bundled `canvas-agent-cli/SKILL.md` so orchestrator agents can programmatically compose teams, templates, cards, and skills on the canvas.

---

## 2. Repository Invariants & Risk Analysis

- **WPF Threading (`OverviewManager`):** File watchers, periodic skill scans, and named-pipe IPC requests run on background threads. All mutations to `AnnotationDocument`, `WorkspaceDocument`, and `_agentRuntimeViews` must marshal onto `_agentRuntimeDispatcher` (`Dispatcher.InvokeAsync`).
- **UI Layering & Modal Guard (`Source/Overlays/Overview/AGENTS.md`):**
  - Any new Skills Picker popup/dropdown window must register with `CanvasLayerCoordinator` under `CanvasLayerTier.ContextPopups` (`50`), use `WS_EX_TOPMOST | WS_EX_NOACTIVATE` if non-activating, and be added to `OverviewManager.HasBlockingModalOrDropdownUi`.
- **Live Context Resend Invariant:** Changing skills on a running card must **not** trigger `AgentContextAction.Pending` ("Kontext geändert · An Agenten nachsenden"). Skills are materialized at process launch; changes take effect on the next session start.
- **Resource & Junction Cleanup:** Per-session isolation directories contain directory junctions to skill folders and links/copies of credential files. Cleanup (`Directory.Delete(sessionDir, recursive: false)` after unlinking junctions, or `DirectoryInfo.Delete(true)` in .NET 9 which safely removes reparse points without deleting junction targets) must be verified with unit tests so target skill folders are **never** deleted.
- **No Global Mutation:** Importer copies/syncs external skills *into* `AppConfig.ConfigDir\skills` (read-only on external sources). Auth/credential linking must never expose secrets in `annotations.json`, `workspace.json`, or logs.

---

## 3. Component & Architecture Impact

### New Files
| Component | Path | Phase |
| :--- | :--- | :---: |
| Skill models & parser | `Source/Ai/Skills/SkillModels.cs`, `Source/Ai/Skills/SkillManifestParser.cs` | 1 |
| Skill library & importer | `Source/Ai/Skills/SkillLibraryService.cs`, `Source/Ai/Skills/SkillLibraryImporter.cs` | 1 |
| Marketplace extension | `Source/Ai/Skills/ISkillMarketplaceProvider.cs`, `Source/Ai/Skills/NullSkillMarketplaceProvider.cs` | 1 |
| Skills picker popup | `Source/Overlays/Overview/AgentSkillsPickerWindow.cs` | 2 |
| Inheritance resolver | `Source/Ai/Skills/SkillInheritanceResolver.cs` | 3 |
| Session env materializer | `Source/Ai/Skills/IsolatedAgentEnvironmentBuilder.cs`, `Source/Ai/Skills/JunctionHelper.cs` | 4 |
| Agent template store | `Source/Ai/AgentTemplateStore.cs`, `Source/Ai/AgentTemplateModels.cs` | 5 |
| IPC server & CLI runner | `Source/Ai/Cli/CanvasAgentIpcServer.cs`, `Source/Ai/Cli/CanvasAgentCliDispatcher.cs` | 6 |
| Bundled skill | `Source/Ai/Cli/BundledSkills/canvas-agent-cli/SKILL.md` | 6 |

### Modified Files
| File | Summary of Changes | Phase |
| :--- | :--- | :---: |
| `Source/Application/AppConfig.cs` | Add `SkillLibraryPath` (default `Path.Combine(ConfigDir, "skills")`) & `AutoImportExternalSkills` | 1 |
| `Modules/CanvasView/AgentCards/AgentPlugModels.cs` | Add `AgentPlugKind.Skills`, `SelectedSkillIds`, `IgnoreProjectSkills`, `IgnoreTeamSkills` on `AgentPlugSlotState` | 2, 3 |
| `Modules/CanvasView/AgentCards/AgentPlugAnimationState.cs` | Expand `AgentPlugAnimationSample` and `Clockwise` from 4 to 5 sockets (`Skills`) | 2 |
| `Source/Overlays/Overview/AgentCardLayout.cs` | Add `Skills` socket entry to `PlugSockets` | 2 |
| `Source/Overlays/Overview/AgentPlugNodeRenderer.cs` | Render `Skills` icon, selected skill count/chips, opt-out badges, and dropdown trigger | 2, 3 |
| `Source/Overlays/Overview/AgentCardController.cs` | Handle `Skills` tray click & folder/skill drop validation | 2 |
| `Source/Overlays/Overview/OverviewManager.AgentPlugs.cs` & `OverviewManager.AgentPlugDocking.cs` | Wire `AgentSkillsPickerWindow`, folder `WorkspaceItem` / skill card drag-drop into `Skills` tray | 2 |
| `Source/Workspace/WorkspaceModels.cs`, `WorkspacePersistence.cs`, `ZoneContracts.cs`, `ZoneHierarchy.cs`, `ZoneWorkspaceWindow.cs` | Add `SkillIds` on Project/Mission `WorkspaceZone` and `IgnoreProjectSkills` on Mission `WorkspaceZone` | 3 |
| `Source/Ai/IAgentSessionManager.cs` & `Source/Ai/HerdrSessions.cs` | Accept `IReadOnlyDictionary<string, string>? env` in `StartAgent` and forward `env` in `terminal.run` RPC | 4 |
| `Source/Ai/AgentPromptAssembler.cs` & `Source/Ai/AgentCardRuntimeCoordinator.cs` | Add `Skills` manifest section to `AssembleTask` without triggering live resend on skill edits | 4 |
| `Source/Overlays/Overview/OverviewManager.AgentRuntime.cs` | Build isolated env via `IsolatedAgentEnvironmentBuilder` on start; clean up on stop | 4 |
| `Source/Overlays/Overview/AgentCardContextMenuBuilder.cs` | Add "Save as Agent Template…" and "New Card from Template" menu hooks | 5 |
| `Source/Application/Program.cs` & `OverviewManager.cs` | Handle `--cli` subcommands and host `CanvasAgentIpcServer` | 6 |

---

## 4. Atomic Phase-by-Phase Implementation Plan

### Phase 1 — Unified Skill Library & CLI Importer

- [ ] **1.1 Define Skill Models & YAML Frontmatter Parser**
  - **Target:** `Source/Ai/Skills/SkillModels.cs`, `Source/Ai/Skills/SkillManifestParser.cs`
  - **Signatures:**
    ```csharp
    internal enum SkillOriginKind { Local, Imported, Bundled, Marketplace }
    internal sealed record SkillManifest(
        string Id,              // Normalized folder slug, e.g. "architect-planning"
        string Name,            // Frontmatter 'name' or folder name fallback
        string Description,     // Frontmatter 'description'
        IReadOnlyList<string> Tags,
        string? Category,
        string FolderPath,      // Absolute path to skill directory in unified library
        SkillOriginKind Origin,
        string? SourceCli = null,
        string? SourcePath = null);
    internal static class SkillManifestParser
    {
        public static bool TryParseFile(string skillMdPath, out SkillManifest? manifest, out string? error);
    }
    ```
  - **Behavior:** Reads `SKILL.md`, extracts `--- ... ---` YAML frontmatter (`name`, `description`, optional `category`, `tags` as inline `[a, b]` or multi-line `- item`), normalizes `Id` from directory name. Malformed files return `false` with a diagnostic error without throwing.
  - **Verification:** `Tests/SkillManifestParserTests.cs` (valid frontmatter, multi-line `tags`, missing `description`, malformed YAML).

- [ ] **1.2 Add Configurable Library Path to `AppConfig`**
  - **Target:** `Source/Application/AppConfig.cs`
  - **Behavior:** Add `SkillLibraryPath` property defaulting to `Path.Combine(AppConfig.ConfigDir, "skills")` and `AutoImportExternalSkills` (default `true`). Ensure directory is created lazily on first access.
  - **Verification:** `Tests/SkillLibraryServiceTests.cs` (custom temp directory override).

- [ ] **1.3 Implement `SkillLibraryImporter` for External CLI & IDE Locations**
  - **Target:** `Source/Ai/Skills/SkillLibraryImporter.cs`
  - **Signatures:**
    ```csharp
    internal sealed record SkillImportResult(int ImportedCount, int UpdatedCount, int SkippedCount, IReadOnlyList<string> Errors);
    internal sealed class SkillLibraryImporter(string libraryRoot, IReadOnlyList<(string CliName, string RootPath)>? customRoots = null)
    {
        public static IReadOnlyList<(string CliName, string RootPath)> DefaultExternalRoots();
        public Task<SkillImportResult> ImportAllAsync(CancellationToken cancellation = default);
    }
    ```
  - **Behavior:** Scans default roots:
    - `codex`: `%USERPROFILE%\.codex\skills`
    - `claude`: `%USERPROFILE%\.claude\skills`
    - `gemini`: `%USERPROFILE%\.gemini\skills`, `%USERPROFILE%\.gemini\antigravity\skills`
    - `agents`: `%USERPROFILE%\.agents\skills`
    - `opencode`: `%USERPROFILE%\.config\opencode\skills`
    For each subfolder containing `SKILL.md`, copies the folder into `<libraryRoot>\<slug>\` and writes `.canvas-skill-origin.json` (`SourceCli`, `SourcePath`, `ContentHash`, `ImportedAtUtc`). Skips unchanged skills by hash; avoids overwriting locally authored skills (`Origin == Local`) unless explicitly forced.
  - **Verification:** `Tests/SkillLibraryImporterTests.cs` (mocked external roots, deduplication, hash-skip on second run, local skill protection).

- [ ] **1.4 Implement `SkillLibraryService` & `ISkillMarketplaceProvider`**
  - **Target:** `Source/Ai/Skills/SkillLibraryService.cs`, `Source/Ai/Skills/ISkillMarketplaceProvider.cs`, `Source/Ai/Skills/NullSkillMarketplaceProvider.cs`
  - **Signatures:**
    ```csharp
    internal interface ISkillMarketplaceProvider
    {
        bool IsAvailable { get; }
        Task<IReadOnlyList<SkillMarketplaceEntry>> SearchAsync(string query, CancellationToken cancellation);
        Task<SkillManifest?> InstallAsync(string entryId, string targetLibraryRoot, CancellationToken cancellation);
    }
    internal sealed class SkillLibraryService : IDisposable
    {
        public IReadOnlyList<SkillManifest> Skills { get; }
        public event Action? Changed;
        public Task RefreshAsync(bool runImport = false, CancellationToken cancellation = default);
        public SkillManifest? FindById(string id);
    }
    ```
  - **Behavior:** Maintains thread-safe immutable snapshot of `Skills`, watches `libraryRoot` with debounced `FileSystemWatcher`, and runs periodic/on-demand `SkillLibraryImporter`.
  - **Verification:** `Tests/SkillLibraryServiceTests.cs` (add/remove skill folder, `FindById`, `Changed` event).

---

### Phase 2 — Dedicated `Skills` Plug & Dual Assignment

- [ ] **2.1 Extend `AgentPlugKind` & `AgentPlugSlotState`**
  - **Target:** `Modules/CanvasView/AgentCards/AgentPlugModels.cs`
  - **Signatures:**
    ```csharp
    public enum AgentPlugKind { Role, Context, KnowledgeBrain, Rules, Skills }

    public sealed record AgentPlugSlotState(
        AgentPlugKind Kind,
        bool Deployed,
        CanvasPoint RelativeOffset,
        Guid? DockedTextCardId = null,
        CanvasPoint? ContextCenter = null,
        double? ContextRadius = null,
        string? SelectedBrainId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        AgentContextSnapshot? FrozenContext = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        ImmutableArray<string>? SelectedSkillIds = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        bool IgnoreProjectSkills = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        bool IgnoreTeamSkills = false);
    ```
  - **Behavior:** `AgentPlugDocking.AcceptsSkills(AgentPlugKind kind)` returns `kind == AgentPlugKind.Skills`. Preserve `Equals`/`GetHashCode` value semantics on `AgentPlugSlotState` (custom `Equals`/`GetHashCode` if `ImmutableArray<string>?` is compared by sequence, or use `EquatableArray`/sequence equality so `AgentCardPlugsState.Equals` remains deterministic!).
  - **Verification:** `Tests/AgentPlugStateTests.cs` (round-trip JSON serialization with `SelectedSkillIds` and opt-out flags; value equality).

- [ ] **2.2 Update `AgentPlugAnimationState` & `AgentCardLayout.PlugSockets`**
  - **Target:** `Modules/CanvasView/AgentCards/AgentPlugAnimationState.cs`, `Source/Overlays/Overview/AgentCardLayout.cs`
  - **Signatures:**
    - `AgentPlugAnimationSample(double Gear, double Role, double Context, double KnowledgeBrain, double Rules, double Skills, bool IsAnimating)`
    - `AgentCardLayout.PlugSockets` adds:
      `new(AgentPlugKind.Skills, "Skills", new(0.65, 1), Color.FromRgb(6, 182, 212))` (and adjust `KnowledgeBrain` normal to `new(-0.45, 1)` or keep `(0, 1)` and place `Skills` at `new(0.75, 1)` so sockets never overlap on compact-minimum width `160px`).
  - **Behavior:** Gear animation fans out all 5 sockets clockwise/counter-clockwise. `AgentCableRenderer` and `AgentPlugRenderer` automatically size `Glows`, `Cores`, `SocketRings`, and `Accents` from `AgentCardLayout.PlugSockets`.
  - **Verification:** `Tests/AgentPlugStateTests.cs`, `Tests/AgentCableRenderingTests.cs`.

- [ ] **2.3 Render `Skills` Satellite Node & Picker Trigger**
  - **Target:** `Source/Overlays/Overview/AgentPlugNodeRenderer.cs`, `Source/Overlays/Overview/AgentSkillsPickerWindow.cs`
  - **Behavior:**
    - Add 5th `Geometry` icon to `AgentPlugNodeRenderer.Icons` (puzzle/spark/wrench-book glyph).
    - When `kind == AgentPlugKind.Skills`, render the tray with active skill summary (e.g. `"3 Skills active"` or `"No skills · Drop or pick"`, plus inherited count and opt-out pills) and a chevron button.
    - Clicking the `Skills` tray opens `AgentSkillsPickerWindow` (registered under `CanvasLayerTier.ContextPopups`, added to `HasBlockingModalOrDropdownUi`), allowing search, multi-select toggle of library skills, "Import External Skills" trigger, and opt-out checkboxes.
  - **Verification:** `Tests/AgentPlugTrayRenderingTests.cs`, `Tests/CanvasLayerCoordinatorTests.cs`.

- [ ] **2.4 Enable Drag & Drop of Folder / Skill Placeholder Cards into `Skills` Tray**
  - **Target:** `Source/Overlays/Overview/OverviewManager.AgentPlugDocking.cs`, `Source/Overlays/Overview/AgentCardController.cs`
  - **Behavior:**
    - Extend `TrayZones` so `AgentPlugKind.Skills` has an active drop `Rect`.
    - When a user drags a folder `WorkspaceItem` (`IsFolder == true` containing a `SKILL.md`) or a `CanvasAnnotation` text/skill placeholder card whose text/metadata resolves to a skill path or slug onto the `Skills` tray, highlight the tray and on drop:
      - If it is a folder containing `SKILL.md` outside the library, import/register it via `SkillLibraryImporter` (or attach by slug if already in library), then add the skill ID to `slot.SelectedSkillIds` and deploy/pulse the `Skills` slot.
  - **Verification:** `Tests/AgentPlugDropZoneTests.cs`, `Tests/AgentPlugOverviewIntegrationTests.cs`.

---

### Phase 3 — Additive Inheritance (`Project -> Team -> Agent`) & Opt-Out Badges

- [ ] **3.1 Extend `WorkspaceZone` & `ZoneView` with Skill Assignments**
  - **Target:** `Source/Workspace/WorkspaceModels.cs`, `Source/Workspace/WorkspacePersistence.cs`, `Source/Workspace/ZoneContracts.cs`, `Source/Workspace/ZoneHierarchy.cs`, `Source/Workspace/ZoneWorkspaceWindow.cs`
  - **Signatures:**
    - `WorkspaceZone`:
      ```csharp
      [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
      public List<string>? SkillIds { get; set; }
      [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
      public bool IgnoreProjectSkills { get; set; }
      ```
    - Mirror `IReadOnlyList<string>? SkillIds` and `bool IgnoreProjectSkills` on `ZoneView` and persist in `WorkspacePersistence`.
    - Add skill multi-select + `IgnoreProjectSkills` toggle in `ZoneWorkspaceWindow` (and zone context menu).
  - **Verification:** `Tests/WorkspacePersistenceTests.cs` (or new `Tests/SkillInheritanceTests.cs`).

- [ ] **3.2 Implement `SkillInheritanceResolver`**
  - **Target:** `Source/Ai/Skills/SkillInheritanceResolver.cs`
  - **Signatures:**
    ```csharp
    [Flags]
    internal enum SkillProvenance { None = 0, Project = 1, Team = 2, Agent = 4 }
    internal sealed record ResolvedSkillEntry(SkillManifest Manifest, SkillProvenance Provenance);
    internal sealed record ResolvedCardSkills(
        IReadOnlyList<ResolvedSkillEntry> ActiveSkills,
        IReadOnlyList<string> SuppressedProjectSkillIds,
        IReadOnlyList<string> SuppressedTeamSkillIds,
        bool IgnoreProjectSkills,
        bool IgnoreTeamSkills);
    internal static class SkillInheritanceResolver
    {
        public static ResolvedCardSkills Resolve(
            CanvasAnnotation card,
            IEnumerable<WorkspaceZone> zones,
            SkillLibraryService library);
    }
    ```
  - **Behavior:**
    - Locates enclosing Project Zone via `AgentCardContext.ProjectAt(zones, card)` and Team/Mission Zone via `card.AgentTaskId` (or spatial containment).
    - Computes `Project ∪ Team ∪ Agent` (case-insensitive deduplication by `Id`, merging `SkillProvenance` flags).
    - Respects `Team.IgnoreProjectSkills || Agent.IgnoreProjectSkills` (suppresses Project layer) and `Agent.IgnoreTeamSkills` (suppresses Team layer), recording suppressed IDs for UI display.
  - **Verification:** `Tests/SkillInheritanceTests.cs` (additive union, deduplication, team-level opt-out, agent-level opt-out of project/team/both).

- [ ] **3.3 Render Opt-Out Badges on `Skills` Satellite Node & Expanded Card**
  - **Target:** `Source/Overlays/Overview/AgentPlugNodeRenderer.cs`, `Source/Overlays/Overview/MissionCardLayer.cs`
  - **Behavior:** When `IgnoreProjectSkills` or `IgnoreTeamSkills` is `true`, render compact warning/muted pill badges (e.g. `No Proj`, `No Team`) inside the `Skills` satellite node header/tray and in the expanded card plug summary.
  - **Verification:** `Tests/AgentPlugTrayRenderingTests.cs`.

---

### Phase 4 — Isolated Session Materialization & `HerdrSessions` `env` Isolation

- [ ] **4.1 Implement `JunctionHelper` & `IsolatedAgentEnvironmentBuilder`**
  - **Target:** `Source/Ai/Skills/JunctionHelper.cs`, `Source/Ai/Skills/IsolatedAgentEnvironmentBuilder.cs`
  - **Signatures:**
    ```csharp
    internal sealed record IsolatedAgentEnvironment(
        string RootPath,
        IReadOnlyDictionary<string, string> EnvironmentVariables,
        IReadOnlyList<SkillManifest> MaterializedSkills);

    internal sealed class IsolatedAgentEnvironmentBuilder(string? sessionsBaseDir = null)
    {
        public IsolatedAgentEnvironment Build(
            Guid cardId,
            AgentProfile profile,
            IReadOnlyList<SkillManifest> resolvedSkills);
        public void Cleanup(Guid cardId);
    }
    ```
  - **Behavior:**
    - Materializes `%TEMP%\CanvasDesktop\agent-sessions\<cardId:N>\` (or configurable `sessionsBaseDir`).
    - Maps CLI profile to isolated config root & env vars:
      - `codex`: `CODEX_HOME=<root>\.codex`; junctions at `<root>\.codex\skills\<slug>`; links/copies `%USERPROFILE%\.codex\auth.json` & `config.toml` (excluding global skills).
      - `claude`: `CLAUDE_CONFIG_DIR=<root>\.claude`; junctions at `<root>\.claude\skills\<slug>`; links/copies `%USERPROFILE%\.claude\.credentials.json` & `settings.json`.
      - `gemini` / `agy`: `GEMINI_CLI_HOME=<root>\.gemini`; junctions at `<root>\.gemini\skills\<slug>`; links/copies `%USERPROFILE%\.gemini\oauth_creds.json`, `google_accounts.json`, `settings.json`.
      - `opencode`: `XDG_CONFIG_HOME=<root>\.config`, `XDG_DATA_HOME=<root>\.local\share`; junctions at `<root>\.config\opencode\skills\<slug>`; links/copies auth/config files.
    - `Cleanup(cardId)` safely removes junctions without recursing into target skill directories, then removes `<root>`.
  - **Verification:** `Tests/IsolatedAgentEnvironmentBuilderTests.cs` (junction creation, target preservation on cleanup, per-CLI env vars, auth file linking without error when missing).

- [ ] **4.2 Extend `IAgentSessionManager` & `HerdrSessions.StartAgent` with `env`**
  - **Target:** `Source/Ai/IAgentSessionManager.cs`, `Source/Ai/HerdrSessions.cs`
  - **Signatures:**
    ```csharp
    Task<HerdrSessions.Terminal> StartAgent(
        AgentProfile agent, string folder, Guid card, CancellationToken cancellation,
        string? prompt = null, IReadOnlyDictionary<string, string>? env = null);
    ```
  - **Behavior:** In `HerdrSessions.StartAgent`, pass `env` (when non-null and non-empty) in the `rpc.Call("terminal.run", new { argv, cwd = folder, name = ..., no_parent = true, keep = false, labels = ..., env })` payload.
  - **Verification:** `Tests/HerdrSessionsTests.cs` (mock `HerdrLineRpc` asserts `env` dictionary is serialized in `terminal.run` params when provided and omitted when null).

- [ ] **4.3 Add `[SKILLS]` Manifest Section to `AgentPromptAssembler` (No Live Resend)**
  - **Target:** `Source/Ai/AgentPromptAssembler.cs`, `Source/Ai/AgentCardRuntimeCoordinator.cs`, `Source/Overlays/Overview/OverviewManager.AgentRuntime.cs`
  - **Signatures:**
    - `AgentPromptContext`: add `IReadOnlyList<SkillManifest>? Skills = null` (excluded from `Equals`/`GetHashCode` or passed via `AgentRuntimeRequest.Skills` so `AgentCardRuntimeCoordinator.Observe` / `Describe` does **not** set `AgentContextAction.Pending` when only skills change).
    - `AgentPromptAssembler.AppendSkills(List<string> sections, IReadOnlyList<SkillManifest>? skills)` emits `## [SKILLS]` with `- <name> (<id>): <description>` and isolated path hint.
  - **Behavior:** Skills manifest is included in `AssembleTask` at launch; `AssembleContextUpdate` does not re-emit skills; `OverviewManager.AgentRuntime.cs` invokes `IsolatedAgentEnvironmentBuilder.Build(...)` on start and `Cleanup(cardId)` on stop.
  - **Verification:** `Tests/AgentPromptAssemblerTests.cs`, `Tests/AgentRuntimeOverviewIntegrationTests.cs` (verify skill change does not trigger `AgentContextAction.Pending`).

---

### Phase 5 — Reusable Agent Templates ("Saved Agents")

- [ ] **5.1 Define `AgentTemplate` & `AgentTemplateStore`**
  - **Target:** `Source/Ai/AgentTemplateModels.cs`, `Source/Ai/AgentTemplateStore.cs`
  - **Signatures:**
    ```csharp
    internal sealed record AgentTemplate(
        Guid Id,
        string Name,
        string ProfileId,
        string? RoleText,
        string? RulesText,
        IReadOnlyList<string> SkillIds,
        bool IgnoreProjectSkills,
        bool IgnoreTeamSkills,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset UpdatedAtUtc);

    internal sealed class AgentTemplateStore(string? path = null)
    {
        public IReadOnlyList<AgentTemplate> Templates { get; }
        public event Action? Changed;
        public AgentTemplate Save(AgentTemplate template);
        public bool Delete(Guid id);
        public AgentTemplate? Find(string nameOrId);
    }
    ```
  - **Behavior:** Persists to `Path.Combine(AppConfig.ConfigDir, "agent-templates.json")` with atomic temp-file write + replace. Canvas agent cards remain local to `annotations.json` and never auto-write to `agent-templates.json`.
  - **Verification:** `Tests/AgentTemplateStoreTests.cs` (CRUD, atomic persistence, lookup by name/id).

- [ ] **5.2 "Save as Agent Template" & Instantiate from Template**
  - **Target:** `Source/Overlays/Overview/AgentCardContextMenuBuilder.cs`, `Source/Overlays/Overview/OverviewManager.Missions.cs`, `Source/Overlays/Overview/OverviewManager.Selection.cs`
  - **Behavior:**
    - Add `"Save as Agent Template…"` to `AgentCardContextMenuBuilder.Build`, prompting for template name and extracting `AgentRole`, docked Role/Rules note text, `Skills` slot `SelectedSkillIds`, and opt-out flags into `AgentTemplateStore`.
    - Add helper `CreateAgentCardFromTemplate(AgentTemplate template, CanvasPoint worldPosition, string? taskId = null)` creating the card, its docked Role/Rules notes, and its `Skills` plug slot.
  - **Verification:** `Tests/AgentCardRefactoringTests.cs` / `Tests/AgentTemplateInstantiationTests.cs`.

---

### Phase 6 — Foundation for `Canvas Agent CLI`

- [ ] **6.1 Named-Pipe Local-IPC Server & Command Dispatcher**
  - **Target:** `Source/Ai/Cli/CanvasAgentIpcServer.cs`, `Source/Ai/Cli/CanvasAgentCliDispatcher.cs`, `Source/Application/Program.cs`, `Source/Overlays/Overview/OverviewManager.cs`
  - **Signatures:**
    ```csharp
    internal sealed record CliCommandRequest(string Command, JsonElement Args);
    internal sealed record CliCommandResponse(bool Ok, object? Data = null, string? Error = null);
    ```
  - **Behavior:**
    - `CanvasAgentIpcServer` listens on named pipe `CanvasDesktop.AgentCli` (current-user ACL) and dispatches commands onto the WPF `Dispatcher`:
      - `skill list` / `skill create --name ... --description ... --body ...` / `skill import`
      - `template list` / `template create ...`
      - `card create --template ... --x ... --y ...` / `card set-skills --card ... --skills ...`
      - `team create --name ... --templates ...`
    - `Program.cs` handles `--cli <subcommand> [args]` (before GUI/single-instance startup) by connecting to the running `CanvasDesktop.AgentCli` pipe, sending JSON request, printing JSON/text response to stdout, and exiting with `0` or non-zero code.
  - **Verification:** `Tests/CanvasAgentCliTests.cs` (in-memory dispatcher + named-pipe round-trip for `skill`, `template`, `card`, `team`).

- [ ] **6.2 Bundle `canvas-agent-cli/SKILL.md`**
  - **Target:** `Source/Ai/Cli/BundledSkills/canvas-agent-cli/SKILL.md`, `Source/Ai/Skills/SkillLibraryService.cs`
  - **Behavior:** Include `canvas-agent-cli/SKILL.md` as content/embedded resource and ensure `SkillLibraryService` seeds/updates it in `AppConfig.ConfigDir\skills\canvas-agent-cli\SKILL.md` on startup with `Origin = SkillOriginKind.Bundled`, documenting all CLI verbs and JSON schemas for orchestrator agents.
  - **Verification:** `Tests/SkillLibraryServiceTests.cs` (bundled skill present and parseable).

---

## 5. Test & Verification Strategy

- **Fast Non-Native Unit & Integration Tests (Phases 1, 3, 4, 5, 6):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -Filter "Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview"
  ```
- **Targeted Phase 2 UI/Rendering Tests:**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -Filter "FullyQualifiedName~AgentPlug|FullyQualifiedName~AgentCable"
  ```
- **Full Suite Gate (before final merge):**
  ```powershell
  Tests\run_tests.bat -Configuration Release
  ```

---

## 6. Edge Cases & Failure Modes

1. **Junction Creation Permissions / Non-NTFS Volumes:** `IsolatedAgentEnvironmentBuilder` must detect non-NTFS or junction failure and fall back to read-only directory copy (logging a warning) rather than failing agent launch.
2. **Stale Session Cleanup:** If `CanvasDesktop` crashes, orphaned directories in `%TEMP%\CanvasDesktop\agent-sessions\` are swept at next startup for any card ID not currently live in `HerdrSessions.ListSessions`.
3. **Deleted Skill Referenced by Card/Zone/Template:** `SkillInheritanceResolver` silently skips missing skill IDs and surfaces a `"Missing skill: <id>"` indicator in the Skills picker rather than crashing `AgentPromptAssembler` or `IsolatedAgentEnvironmentBuilder`.
4. **External Importer Name Collisions:** When two external CLIs define a skill with the same folder slug (e.g. `codex` and `claude` both have `code-review`), keep the first imported copy if identical by hash, or namespace on conflict (`code-review--claude`) and log the collision.
5. **Dual-Screen DPI & Popup Placement:** `AgentSkillsPickerWindow` must clamp to the active monitor's working area and never steal focus from an active terminal or trigger `OverviewManager` dwell previews.
