using System;
using System.IO;
using System.Threading.Tasks;

namespace CanvasDesktop.Tests;

public sealed class SkillLibraryServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "CanvasSkillServiceTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void AppConfig_SkillLibraryPath_DefaultsAndSupportsOverride()
    {
        Assert.Equal(Path.Combine(AppConfig.ConfigDir, "skills"), AppConfig.DefaultSkillLibraryPath);

        string configDir = Path.Combine(_tempDir, "cfg");
        using var config = new AppConfig(directory: configDir);

        // Default is relative to configDir without eagerly creating the directory.
        string expectedDefault = Path.Combine(configDir, "skills");
        Assert.Equal(expectedDefault, config.SkillLibraryPath);
        Assert.False(Directory.Exists(expectedDefault));
        Assert.True(config.AutoImportExternalSkills);

        string ensured = config.EnsureSkillLibraryDirectory();
        Assert.Equal(expectedDefault, ensured);
        Assert.True(Directory.Exists(expectedDefault));

        string customLibrary = Path.Combine(_tempDir, "custom-skills");
        config.SetSkillLibraryPath(customLibrary);
        config.SetAutoImportExternalSkills(false);
        config.Load();

        Assert.Equal(Path.GetFullPath(customLibrary), config.SkillLibraryPath);
        Assert.False(config.AutoImportExternalSkills);
    }

    [Fact]
    public async Task RefreshAsync_WithImportAndLocalAdd_UpdatesSkillsAndFiresChanged()
    {
        string libraryRoot = Path.Combine(_tempDir, "library");
        string externalRoot = Path.Combine(_tempDir, "external");
        string extSkillDir = Path.Combine(externalRoot, "ext-one");
        Directory.CreateDirectory(extSkillDir);
        File.WriteAllText(Path.Combine(extSkillDir, "SKILL.md"), """
            ---
            name: External One
            description: Imported from external CLI.
            ---
            """);

        var importer = new SkillLibraryImporter(libraryRoot, [("codex", externalRoot)]);
        using var service = new SkillLibraryService(libraryRoot, importer, enableWatcher: false);

        int changedCount = 0;
        service.Changed += () => changedCount++;

        await service.RefreshAsync(runImport: true);

        Assert.Equal(1, changedCount);
        Assert.Single(service.Skills);
        Assert.NotNull(service.FindById("ext-one"));
        Assert.NotNull(service.FindById("EXT-ONE"));

        // Add local skill and verify event & lookup.
        SkillManifest created = await service.AddOrUpdateLocalSkillAsync(
            "Local Helper",
            "Local Helper",
            "Locally authored skill.",
            "# Body",
            tags: ["local", "utility"],
            category: "productivity");

        Assert.Equal("local-helper", created.Id);
        Assert.Equal(SkillOriginKind.Local, created.Origin);
        Assert.Equal(2, changedCount);
        Assert.Equal(2, service.Skills.Count);

        // Remove folder and refresh.
        Directory.Delete(Path.Combine(libraryRoot, "ext-one"), recursive: true);
        await service.RefreshAsync(runImport: false);

        Assert.Equal(3, changedCount);
        Assert.Single(service.Skills);
        Assert.Null(service.FindById("ext-one"));
    }

    [Fact]
    public async Task NullSkillMarketplaceProvider_ReturnsUnavailableAndEmptyResults()
    {
        ISkillMarketplaceProvider provider = new NullSkillMarketplaceProvider();

        Assert.False(provider.IsAvailable);
        Assert.Empty(await provider.SearchAsync("review"));
        Assert.Null(await provider.InstallAsync("some-id", _tempDir));
    }

    [Fact]
    public async Task SeedBundledSkillsAsync_SeedsCanvasAgentCliWithBundledOriginAndValidManifest()
    {
        string libraryRoot = Path.Combine(_tempDir, "bundled-library");
        using var service = new SkillLibraryService(libraryRoot, enableWatcher: false);

        bool seededFirst = await service.SeedBundledSkillsAsync();
        Assert.True(seededFirst);

        SkillManifest? bundled = service.FindById("canvas-agent-cli");
        Assert.NotNull(bundled);
        Assert.Equal(SkillOriginKind.Bundled, bundled!.Origin);
        Assert.Equal("Canvas Agent CLI", bundled.Name);
        Assert.False(string.IsNullOrWhiteSpace(bundled.Description));

        string skillMd = await File.ReadAllTextAsync(Path.Combine(bundled.FolderPath, "SKILL.md"));
        Assert.Contains("skill list", skillMd);
        Assert.Contains("skill create", skillMd);
        Assert.Contains("template list", skillMd);
        Assert.Contains("template create", skillMd);
        Assert.Contains("card create", skillMd);
        Assert.Contains("card set-skills", skillMd);
        Assert.Contains("team create", skillMd);

        // Second seed is a no-op when content hash matches.
        bool seededSecond = await service.SeedBundledSkillsAsync();
        Assert.False(seededSecond);
    }
}
