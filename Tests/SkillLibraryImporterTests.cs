using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CanvasDesktop.Tests;

public sealed class SkillLibraryImporterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "CanvasSkillImporterTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void DefaultExternalRoots_IncludesExpectedCliDirectories()
    {
        var roots = SkillLibraryImporter.DefaultExternalRoots();
        var cliNames = roots.Select(r => r.CliName).ToList();

        Assert.Contains("codex", cliNames);
        Assert.Contains("claude", cliNames);
        Assert.Contains("gemini", cliNames);
        Assert.Contains("agents", cliNames);
        Assert.Contains("opencode", cliNames);
        Assert.Contains(roots, r => r.RootPath.EndsWith(Path.Combine(".gemini", "antigravity", "skills"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ImportAllAsync_ImportsSkillsAndSkipsUnchangedOnSecondRun()
    {
        string libraryRoot = Path.Combine(_tempDir, "library");
        string codexRoot = Path.Combine(_tempDir, "codex-skills");
        WriteSkill(codexRoot, "plan-helper", "Plan Helper", "Helps plan features.", "extra-script.ps1", "Write-Output 'hi'");

        var importer = new SkillLibraryImporter(libraryRoot, [("codex", codexRoot)]);

        SkillImportResult first = await importer.ImportAllAsync();
        Assert.Equal(1, first.ImportedCount);
        Assert.Equal(0, first.UpdatedCount);
        Assert.Equal(0, first.SkippedCount);
        Assert.Empty(first.Errors);

        string importedSkillDir = Path.Combine(libraryRoot, "plan-helper");
        Assert.True(File.Exists(Path.Combine(importedSkillDir, "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(importedSkillDir, "extra-script.ps1")));
        Assert.True(File.Exists(Path.Combine(importedSkillDir, SkillManifestParser.OriginMetadataFileName)));

        // Second run with no changes must skip by content hash.
        SkillImportResult second = await importer.ImportAllAsync();
        Assert.Equal(0, second.ImportedCount);
        Assert.Equal(0, second.UpdatedCount);
        Assert.Equal(1, second.SkippedCount);
        Assert.Empty(second.Errors);
    }

    [Fact]
    public async Task ImportAllAsync_UpdatesSkillWhenSameCliContentChanges()
    {
        string libraryRoot = Path.Combine(_tempDir, "library");
        string claudeRoot = Path.Combine(_tempDir, "claude-skills");
        WriteSkill(claudeRoot, "refactor", "Refactor", "Version 1 description.");

        var importer = new SkillLibraryImporter(libraryRoot, [("claude", claudeRoot)]);
        SkillImportResult first = await importer.ImportAllAsync();
        Assert.Equal(1, first.ImportedCount);

        WriteSkill(claudeRoot, "refactor", "Refactor", "Version 2 description.");
        SkillImportResult second = await importer.ImportAllAsync();
        Assert.Equal(0, second.ImportedCount);
        Assert.Equal(1, second.UpdatedCount);
        Assert.Equal(0, second.SkippedCount);

        Assert.True(SkillManifestParser.TryParseFile(Path.Combine(libraryRoot, "refactor", "SKILL.md"), out SkillManifest? manifest, out _));
        Assert.Equal("Version 2 description.", manifest!.Description);
    }

    [Fact]
    public async Task ImportAllAsync_DeduplicatesIdenticalAndNamespacesConflictingExternalSkills()
    {
        string libraryRoot = Path.Combine(_tempDir, "library");
        string codexRoot = Path.Combine(_tempDir, "codex");
        string claudeRoot = Path.Combine(_tempDir, "claude");

        // Identical skill in both CLIs -> deduplicated (second skipped).
        WriteSkill(codexRoot, "shared-skill", "Shared Skill", "Identical description.");
        WriteSkill(claudeRoot, "shared-skill", "Shared Skill", "Identical description.");

        // Conflicting skill with same slug but different content -> namespaced.
        WriteSkill(codexRoot, "code-review", "Code Review", "Codex review workflow.");
        WriteSkill(claudeRoot, "code-review", "Code Review", "Claude review workflow.");

        var importer = new SkillLibraryImporter(libraryRoot, [("codex", codexRoot), ("claude", claudeRoot)]);
        SkillImportResult result = await importer.ImportAllAsync();

        Assert.Equal(3, result.ImportedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Empty(result.Errors);

        Assert.True(Directory.Exists(Path.Combine(libraryRoot, "shared-skill")));
        Assert.True(Directory.Exists(Path.Combine(libraryRoot, "code-review")));
        Assert.True(Directory.Exists(Path.Combine(libraryRoot, "code-review--claude")));
    }

    [Fact]
    public async Task ImportAllAsync_ProtectsLocallyAuthoredSkillFromOverwrite()
    {
        string libraryRoot = Path.Combine(_tempDir, "library");
        string codexRoot = Path.Combine(_tempDir, "codex");

        // Local skill in library without .canvas-skill-origin.json (Origin == Local).
        WriteSkill(libraryRoot, "my-local", "My Local Skill", "Authored locally in Canvas.");
        WriteSkill(codexRoot, "my-local", "External Overwrite", "Should not overwrite local skill.");

        var importer = new SkillLibraryImporter(libraryRoot, [("codex", codexRoot)]);
        SkillImportResult result = await importer.ImportAllAsync();

        Assert.Equal(0, result.ImportedCount);
        Assert.Equal(1, result.SkippedCount);

        Assert.True(SkillManifestParser.TryParseFile(Path.Combine(libraryRoot, "my-local", "SKILL.md"), out SkillManifest? manifest, out _));
        Assert.Equal("Authored locally in Canvas.", manifest!.Description);
        Assert.Equal(SkillOriginKind.Local, manifest.Origin);
    }

    [Fact]
    public async Task ImportAllAsync_RecordsErrorForInvalidSkillWithoutStoppingOthers()
    {
        string libraryRoot = Path.Combine(_tempDir, "library");
        string geminiRoot = Path.Combine(_tempDir, "gemini");

        string badDir = Path.Combine(geminiRoot, "broken");
        Directory.CreateDirectory(badDir);
        File.WriteAllText(Path.Combine(badDir, "SKILL.md"), "not valid yaml frontmatter");

        WriteSkill(geminiRoot, "valid-skill", "Valid Skill", "Valid description.");

        var importer = new SkillLibraryImporter(libraryRoot, [("gemini", geminiRoot)]);
        SkillImportResult result = await importer.ImportAllAsync();

        Assert.Equal(1, result.ImportedCount);
        Assert.Single(result.Errors);
    }

    private static void WriteSkill(
        string root,
        string slug,
        string name,
        string description,
        string? extraFile = null,
        string? extraContent = null)
    {
        string dir = Path.Combine(root, slug);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"""
            ---
            name: {name}
            description: {description}
            ---
            """);

        if (extraFile is not null && extraContent is not null)
            File.WriteAllText(Path.Combine(dir, extraFile), extraContent);
    }
}
