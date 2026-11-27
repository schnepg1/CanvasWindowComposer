using System;
using System.IO;
using System.Text.Json;

namespace CanvasDesktop.Tests;

public sealed class SkillManifestParserTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "CanvasSkillParserTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void TryParseFile_ValidFrontmatterWithInlineTags_ParsesAllFields()
    {
        string skillDir = Path.Combine(_tempDir, "Code Review");
        Directory.CreateDirectory(skillDir);
        string skillMd = Path.Combine(skillDir, "SKILL.md");
        File.WriteAllText(skillMd, """
            ---
            name: Code Reviewer
            description: Reviews git diffs for correctness and safety.
            category: engineering
            tags: [review, diff, "quality"]
            ---

            # Instructions
            Review everything carefully.
            """);

        bool ok = SkillManifestParser.TryParseFile(skillMd, out SkillManifest? manifest, out string? error);

        Assert.True(ok, error);
        Assert.Null(error);
        Assert.NotNull(manifest);
        Assert.Equal("code-review", manifest.Id);
        Assert.Equal("Code Reviewer", manifest.Name);
        Assert.Equal("Reviews git diffs for correctness and safety.", manifest.Description);
        Assert.Equal("engineering", manifest.Category);
        Assert.Equal(["review", "diff", "quality"], manifest.Tags);
        Assert.Equal(SkillOriginKind.Local, manifest.Origin);
        Assert.Equal(Path.GetFullPath(skillDir), manifest.FolderPath);
    }

    [Fact]
    public void TryParseFile_MultilineTagsAndFoldedDescription_ParsesCorrectly()
    {
        string skillDir = Path.Combine(_tempDir, "worktree_developer");
        Directory.CreateDirectory(skillDir);
        string skillMd = Path.Combine(skillDir, "SKILL.md");
        File.WriteAllText(skillMd, """
            ---
            name: worktree-developer
            description: >-
              Worktree Production Developer skill.
              Creates isolated git worktrees and runs tests.
            tags:
              - git
              - testing
              - isolation
            ---
            """);

        bool ok = SkillManifestParser.TryParseFile(skillMd, out SkillManifest? manifest, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(manifest);
        Assert.Equal("worktree-developer", manifest.Id);
        Assert.Equal("Worktree Production Developer skill. Creates isolated git worktrees and runs tests.", manifest.Description);
        Assert.Equal(["git", "testing", "isolation"], manifest.Tags);
    }

    [Fact]
    public void TryParseFile_MissingName_FallsBackToFolderName()
    {
        string skillDir = Path.Combine(_tempDir, "my-helper");
        Directory.CreateDirectory(skillDir);
        string skillMd = Path.Combine(skillDir, "SKILL.md");
        File.WriteAllText(skillMd, """
            ---
            description: Helpful automation skill.
            ---
            """);

        bool ok = SkillManifestParser.TryParseFile(skillMd, out SkillManifest? manifest, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(manifest);
        Assert.Equal("my-helper", manifest.Id);
        Assert.Equal("my-helper", manifest.Name);
    }

    [Theory]
    [InlineData("---\nname: OnlyName\n---\n", "description")]
    [InlineData("No frontmatter here", "frontmatter")]
    [InlineData("---\nname: Unclosed\ndescription: Oops\n", "Unterminated")]
    [InlineData("---\ndescription: Bad tags\ntags: [unclosed\n---\n", "tags")]
    [InlineData("---\ninvalid_line_without_colon\n---\n", "Invalid YAML")]
    public void TryParseContent_MalformedOrIncomplete_ReturnsFalseWithError(string content, string expectedErrorFragment)
    {
        string skillDir = Path.Combine(_tempDir, "bad-skill");
        bool ok = SkillManifestParser.TryParseContent(
            content,
            skillDir,
            SkillOriginKind.Local,
            null,
            null,
            out SkillManifest? manifest,
            out string? error);

        Assert.False(ok);
        Assert.Null(manifest);
        Assert.NotNull(error);
        Assert.Contains(expectedErrorFragment, error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryParseFile_MissingFile_ReturnsFalseWithError()
    {
        string missingPath = Path.Combine(_tempDir, "missing", "SKILL.md");

        bool ok = SkillManifestParser.TryParseFile(missingPath, out SkillManifest? manifest, out string? error);

        Assert.False(ok);
        Assert.Null(manifest);
        Assert.NotNull(error);
    }

    [Fact]
    public void TryParseFile_WithOriginMetadata_PopulatesOriginAndSource()
    {
        string skillDir = Path.Combine(_tempDir, "imported-skill");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: Imported Skill
            description: Imported from codex.
            ---
            """);

        var meta = new SkillOriginMetadata(
            SkillOriginKind.Imported,
            "codex",
            @"C:\Users\Test\.codex\skills\imported-skill",
            "abc123",
            DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(skillDir, SkillManifestParser.OriginMetadataFileName), JsonSerializer.Serialize(meta));

        bool ok = SkillManifestParser.TryParseFile(Path.Combine(skillDir, "SKILL.md"), out SkillManifest? manifest, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(manifest);
        Assert.Equal(SkillOriginKind.Imported, manifest.Origin);
        Assert.Equal("codex", manifest.SourceCli);
        Assert.Equal(@"C:\Users\Test\.codex\skills\imported-skill", manifest.SourcePath);
    }
}
