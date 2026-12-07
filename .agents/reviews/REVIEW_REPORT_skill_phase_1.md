# Code Review Report

- **Task ID**: `skill-plugs-phase1`
- **Branch**: `agent/skill-plugs-phase1` (commit `c2fe984`, diff `6908bec..c2fe984`)
- **Target Branch**: `feat/skill-plugs-isolation`
- **Iteration**: `1`
- **Verdict**: `APPROVED`

## Summary

Phase 1 (**Unified Skill Library & CLI Importer**) cleanly implements all four work packages in `ARCHITECTURE_PLAN_skill_plugs.md` (`1.1`–`1.4`) across 10 files (7 production files, 3 test files; 1521 insertions, 1 deletion).

- `SkillModels.cs` and `SkillManifestParser.cs` implement the passive `SKILL.md` model, slug normalization, YAML frontmatter parsing (inline/multi-line `tags`, folded/literal block scalars, implicit continuations), and non-throwing diagnostic error reporting.
- `AppConfig.cs` adds `SkillLibraryPath` (defaulting to `Path.Combine(ConfigDir, "skills")` with lazy creation via `EnsureSkillLibraryDirectory()`) and `AutoImportExternalSkills` (default `true`), plus INI persistence and `IAppConfig` defaults.
- `SkillLibraryImporter.cs` scans all specified external CLI/IDE roots (`codex`, `claude`, `gemini`, `antigravity`, `agents`, `opencode`), copies skills atomically via a temp directory, writes `.canvas-skill-origin.json`, skips unchanged skills by SHA-256 content hash, protects `Local` skills from overwrite, and namespaces cross-CLI slug collisions (`<slug>--<cli>`).
- `SkillLibraryService.cs`, `ISkillMarketplaceProvider.cs`, and `NullSkillMarketplaceProvider.cs` provide an immutable thread-safe `Skills` snapshot, serialized `RefreshAsync`, debounced `FileSystemWatcher` with clean `Dispose()`, and the marketplace extension point.
- All 19 unit tests in `SkillManifestParserTests`, `SkillLibraryImporterTests`, and `SkillLibraryServiceTests` pass cleanly (`0` failed, `0` skipped).

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | `Source/Ai/Skills/SkillLibraryService.cs` | 102, 169 | If `Dispose()` disposes `_refreshLock` while `RefreshAsync` is in-flight, the `finally` block's `_refreshLock.Release()` can throw `ObjectDisposedException` to an external caller. | Guard `_refreshLock.Release()` in `RefreshAsync` against `ObjectDisposedException` (or track disposal before releasing). |
| Minor | `Source/Ai/Skills/SkillLibraryImporter.cs` | 135 | Both `~/.gemini/skills` and `~/.gemini/antigravity/skills` share `CliName = "gemini"`; if both contain the same slug with different content, the second overwrites the first instead of namespacing. | Consider using a distinct `CliName` (e.g. `"antigravity"`) or checking `SourcePath` equality before treating same-CLI collisions as updates. |
| Minor | `Source/Ai/Skills/SkillLibraryService.cs` | 123–145 | `AddOrUpdateLocalSkillAsync` does not remove an existing `.canvas-skill-origin.json` if overwriting an `Imported` skill, leaving its reported `Origin` as `Imported`. | Delete `OriginMetadataFileName` when authoring/updating a local skill if present. |
| Minor | `Tests/SkillLibraryServiceTests.cs` | 61 | `SkillLibraryService` is tested with `enableWatcher: false`; the debounced `FileSystemWatcher` refresh path is not directly covered by an automated test. | Optionally add a watcher smoke test or keep watcher coverage for Phase 2/6 integration tests. |
| Nit | `Source/Ai/Skills/SkillLibraryImporter.cs` | 173, 216 | `Directory.EnumerateFiles(..., SearchOption.AllDirectories)` follows directory junctions/symlinks without cycle protection. | No action needed unless cyclic links are encountered in external roots. |

## Test Verification Assessment

- **Targeted Unit Tests (`FullyQualifiedName~Skill`)**: PASS — `19` passed, `0` failed, `0` skipped (`205 ms`, `CanvasDesktop.Tests.dll`, `net10.0-windows`, run via `Tools\Run-Tests.ps1 -Configuration Release -NoBuild -AllowRunningApp -Filter "FullyQualifiedName~Skill"`).
- **Native Desktop Tests**: N/A for Phase 1 (`Requires Native Tests: false` per `ARCHITECTURE_PLAN_skill_plugs.md`).
- **Coverage Adequacy**: SUFFICIENT — strong assertions covering frontmatter variants, malformed YAML error paths, hash-based skip/update, cross-CLI deduplication and `--cli` namespacing, local skill protection, `AppConfig` lazy directory creation and INI round-trip, `SkillLibraryService` refresh/events/lookup, and `NullSkillMarketplaceProvider`.

## Recommendation & Next Step

- **Verdict**: `APPROVED` (no Blocker or Major findings).
- Proceed to **Branch Merger** to merge `agent/skill-plugs-phase1` (`c2fe984`) into `feat/skill-plugs-isolation`.
