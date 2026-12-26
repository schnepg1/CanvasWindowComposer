using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class IsolatedAgentEnvironmentBuilderTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "CanvasDesktopTests",
        $"isolated-env-{Guid.NewGuid():N}");

    public void Dispose()
    {
        JunctionHelper.DeleteDirectorySafely(_tempRoot);
    }

    [Fact]
    public void BuildCreatesJunctionsAndCleanupPreservesTargetSkills()
    {
        string sessionsDir = Path.Combine(_tempRoot, "sessions");
        string libraryDir = Path.Combine(_tempRoot, "library");
        string skillDir = Path.Combine(libraryDir, "code-review");
        Directory.CreateDirectory(skillDir);
        string skillMd = Path.Combine(skillDir, "SKILL.md");
        File.WriteAllText(skillMd, "---\nname: Code Review\ndescription: Review code\n---\nBody");

        var skill = new SkillManifest(
            "code-review",
            "Code Review",
            "Review code",
            ["review"],
            null,
            skillDir,
            SkillOriginKind.Local);

        var cardId = Guid.NewGuid();
        var builder = new IsolatedAgentEnvironmentBuilder(sessionsDir, Path.Combine(_tempRoot, "profile"));
        var codex = HerdrSessions.FindAgent("codex");

        var env = builder.Build(cardId, codex, [skill]);

        Assert.Equal(Path.Combine(sessionsDir, cardId.ToString("N")), env.RootPath);
        Assert.Equal(Path.Combine(env.RootPath, ".codex"), env.EnvironmentVariables["CODEX_HOME"]);
        Assert.Single(env.MaterializedSkills);

        string materializedSkill = Path.Combine(env.RootPath, ".codex", "skills", "code-review");
        Assert.True(Directory.Exists(materializedSkill));
        Assert.True(JunctionHelper.IsJunction(materializedSkill));
        Assert.Contains("Review code", File.ReadAllText(Path.Combine(materializedSkill, "SKILL.md")));

        builder.Cleanup(cardId);

        Assert.False(Directory.Exists(env.RootPath));
        Assert.True(Directory.Exists(skillDir));
        Assert.True(File.Exists(skillMd));
    }

    [Theory]
    [InlineData("codex", "CODEX_HOME", ".codex", "auth.json")]
    [InlineData("claude", "CLAUDE_CONFIG_DIR", ".claude", ".credentials.json")]
    [InlineData("gemini", "GEMINI_CLI_HOME", ".gemini", "oauth_creds.json")]
    public void BuildSetsProfileEnvAndCopiesAuthFilesWithoutGlobalSkills(
        string profileId,
        string expectedEnvKey,
        string relativeConfigDir,
        string authFileName)
    {
        string sessionsDir = Path.Combine(_tempRoot, "sessions");
        string userProfile = Path.Combine(_tempRoot, "userprofile");
        string sourceConfigDir = Path.Combine(userProfile, relativeConfigDir);
        string globalSkillDir = Path.Combine(sourceConfigDir, "skills", "global-only");
        Directory.CreateDirectory(globalSkillDir);
        File.WriteAllText(Path.Combine(globalSkillDir, "SKILL.md"), "global");
        File.WriteAllText(Path.Combine(sourceConfigDir, authFileName), "{\"token\":\"abc\"}");

        var cardId = Guid.NewGuid();
        var builder = new IsolatedAgentEnvironmentBuilder(sessionsDir, userProfile);
        var profile = HerdrSessions.FindAgent(profileId);

        var env = builder.Build(cardId, profile, []);

        string expectedHome = Path.Combine(env.RootPath, relativeConfigDir);
        Assert.Equal(expectedHome, env.EnvironmentVariables[expectedEnvKey]);
        if (profileId == "gemini")
        {
            Assert.False(File.Exists(Path.Combine(expectedHome, authFileName)));
            expectedHome = Path.Combine(expectedHome, ".gemini");
        }
        Assert.True(File.Exists(Path.Combine(expectedHome, authFileName)));
        Assert.False(Directory.Exists(Path.Combine(expectedHome, "skills", "global-only")));
    }

    [Fact]
    public void BuildSetsOpenCodeXdgEnvAndCopiesConfigAndAuth()
    {
        string sessionsDir = Path.Combine(_tempRoot, "sessions");
        string userProfile = Path.Combine(_tempRoot, "userprofile");
        string openCodeConfig = Path.Combine(userProfile, ".config", "opencode");
        string openCodeData = Path.Combine(userProfile, ".local", "share", "opencode");
        Directory.CreateDirectory(openCodeConfig);
        Directory.CreateDirectory(openCodeData);
        File.WriteAllText(Path.Combine(openCodeConfig, "opencode.json"), "{}");
        File.WriteAllText(Path.Combine(openCodeData, "auth.json"), "{}");

        var cardId = Guid.NewGuid();
        var builder = new IsolatedAgentEnvironmentBuilder(sessionsDir, userProfile);
        var profile = HerdrSessions.FindAgent("opencode");

        var env = builder.Build(cardId, profile, []);

        Assert.Equal(Path.Combine(env.RootPath, ".config"), env.EnvironmentVariables["XDG_CONFIG_HOME"]);
        Assert.Equal(Path.Combine(env.RootPath, ".local", "share"), env.EnvironmentVariables["XDG_DATA_HOME"]);
        Assert.True(File.Exists(Path.Combine(env.RootPath, ".config", "opencode", "opencode.json")));
        Assert.True(File.Exists(Path.Combine(env.RootPath, ".local", "share", "opencode", "auth.json")));
    }

    [Fact]
    public void BuildSucceedsWhenAuthFilesAndProfileDirAreMissing()
    {
        string sessionsDir = Path.Combine(_tempRoot, "sessions");
        string missingProfile = Path.Combine(_tempRoot, "nonexistent-profile");
        var builder = new IsolatedAgentEnvironmentBuilder(sessionsDir, missingProfile);

        var env = builder.Build(Guid.NewGuid(), HerdrSessions.FindAgent("claude"), []);

        Assert.True(Directory.Exists(env.RootPath));
        Assert.True(env.EnvironmentVariables.ContainsKey("CLAUDE_CONFIG_DIR"));
    }

    [Fact]
    public void SweepOrphanedRemovesOnlyDeadCardDirectories()
    {
        string sessionsDir = Path.Combine(_tempRoot, "sessions");
        var liveCard = Guid.NewGuid();
        var deadCard = Guid.NewGuid();
        var builder = new IsolatedAgentEnvironmentBuilder(sessionsDir, Path.Combine(_tempRoot, "profile"));
        var profile = HerdrSessions.FindAgent("codex");

        var liveEnv = builder.Build(liveCard, profile, []);
        var deadEnv = builder.Build(deadCard, profile, []);

        builder.SweepOrphaned(new HashSet<Guid> { liveCard });

        Assert.True(Directory.Exists(liveEnv.RootPath));
        Assert.False(Directory.Exists(deadEnv.RootPath));
    }
}
