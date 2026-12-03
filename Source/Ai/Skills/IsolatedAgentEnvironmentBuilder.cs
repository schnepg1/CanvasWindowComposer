using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace CanvasDesktop.Agent;

internal sealed record IsolatedAgentEnvironment(
    string RootPath,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    IReadOnlyList<SkillManifest> MaterializedSkills);

/// <summary>
/// Materializes lean per-session isolated home/config directories with directory junctions
/// to resolved active skills and safely copied auth/credential files for each supported CLI.
/// </summary>
internal sealed class IsolatedAgentEnvironmentBuilder(string? sessionsBaseDir = null, string? userProfileDir = null)
{
    private readonly string _sessionsBaseDir = string.IsNullOrWhiteSpace(sessionsBaseDir)
        ? Path.Combine(Path.GetTempPath(), "CanvasDesktop", "agent-sessions")
        : sessionsBaseDir;

    private readonly string _userProfileDir = string.IsNullOrWhiteSpace(userProfileDir)
        ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        : userProfileDir;

    public string GetSessionRoot(Guid cardId) => Path.Combine(_sessionsBaseDir, cardId.ToString("N"));

    public IsolatedAgentEnvironment Build(
        Guid cardId,
        AgentProfile profile,
        IReadOnlyList<SkillManifest> resolvedSkills)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(resolvedSkills);

        string rootPath = GetSessionRoot(cardId);
        Cleanup(cardId);
        Directory.CreateDirectory(rootPath);

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var materialized = new List<SkillManifest>();

        string? skillsTargetDir = PrepareProfileLayout(profile.Id, rootPath, env);
        if (skillsTargetDir != null)
        {
            Directory.CreateDirectory(skillsTargetDir);
            var usedSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var skill in resolvedSkills)
            {
                if (string.IsNullOrWhiteSpace(skill.FolderPath) || !Directory.Exists(skill.FolderPath))
                    continue;

                string slug = SanitizeSlug(skill.Id);
                if (!usedSlugs.Add(slug))
                    continue;

                string linkPath = Path.Combine(skillsTargetDir, slug);
                if (!JunctionHelper.TryCreateJunction(linkPath, skill.FolderPath, out var error))
                {
                    Trace.TraceWarning(
                        $"CanvasDesktop: Failed to create junction '{linkPath}' -> '{skill.FolderPath}' ({error}). Falling back to read-only copy.");
                    CopyDirectoryReadOnly(skill.FolderPath, linkPath);
                }

                materialized.Add(skill);
            }
        }

        return new IsolatedAgentEnvironment(rootPath, env, materialized);
    }

    public void Cleanup(Guid cardId)
    {
        string rootPath = GetSessionRoot(cardId);
        TryDeleteSafely(rootPath);
    }

    /// <summary>
    /// Removes orphaned session directories left behind by prior crashes for cards no longer live.
    /// </summary>
    public void SweepOrphaned(IReadOnlySet<Guid> liveCardIds)
    {
        ArgumentNullException.ThrowIfNull(liveCardIds);
        if (!Directory.Exists(_sessionsBaseDir))
            return;

        foreach (string dir in Directory.GetDirectories(_sessionsBaseDir))
        {
            string name = Path.GetFileName(dir);
            if (Guid.TryParseExact(name, "N", out var cardId) && !liveCardIds.Contains(cardId))
            {
                TryDeleteSafely(dir);
            }
        }
    }

    private string? PrepareProfileLayout(string profileId, string rootPath, Dictionary<string, string> env)
    {
        switch (profileId.ToLowerInvariant())
        {
            case "codex":
            {
                string codexHome = Path.Combine(rootPath, ".codex");
                Directory.CreateDirectory(codexHome);
                env["CODEX_HOME"] = codexHome;
                CopyOptionalFiles(
                    Path.Combine(_userProfileDir, ".codex"),
                    codexHome,
                    "auth.json", "config.toml");
                return Path.Combine(codexHome, "skills");
            }
            case "claude":
            {
                string claudeDir = Path.Combine(rootPath, ".claude");
                Directory.CreateDirectory(claudeDir);
                env["CLAUDE_CONFIG_DIR"] = claudeDir;
                CopyOptionalFiles(
                    Path.Combine(_userProfileDir, ".claude"),
                    claudeDir,
                    ".credentials.json", "settings.json");
                return Path.Combine(claudeDir, "skills");
            }
            case "gemini":
            case "agy":
            {
                string geminiHome = Path.Combine(rootPath, ".gemini");
                Directory.CreateDirectory(geminiHome);
                env["GEMINI_CLI_HOME"] = geminiHome;
                CopyOptionalFiles(
                    Path.Combine(_userProfileDir, ".gemini"),
                    geminiHome,
                    "oauth_creds.json", "google_accounts.json", "settings.json");
                return Path.Combine(geminiHome, "skills");
            }
            case "opencode":
            {
                string xdgConfig = Path.Combine(rootPath, ".config");
                string xdgData = Path.Combine(rootPath, ".local", "share");
                string openCodeConfig = Path.Combine(xdgConfig, "opencode");
                string openCodeData = Path.Combine(xdgData, "opencode");
                Directory.CreateDirectory(openCodeConfig);
                Directory.CreateDirectory(openCodeData);
                env["XDG_CONFIG_HOME"] = xdgConfig;
                env["XDG_DATA_HOME"] = xdgData;
                CopyOptionalFiles(
                    Path.Combine(_userProfileDir, ".config", "opencode"),
                    openCodeConfig,
                    "opencode.json", "opencode.jsonc", "config.json");
                CopyOptionalFiles(
                    Path.Combine(_userProfileDir, ".local", "share", "opencode"),
                    openCodeData,
                    "auth.json");
                return Path.Combine(openCodeConfig, "skills");
            }
            default:
                return null;
        }
    }

    private static void CopyOptionalFiles(string sourceDir, string targetDir, params string[] fileNames)
    {
        if (!Directory.Exists(sourceDir))
            return;

        foreach (string fileName in fileNames)
        {
            string source = Path.Combine(sourceDir, fileName);
            if (!File.Exists(source))
                continue;

            string dest = Path.Combine(targetDir, fileName);
            File.Copy(source, dest, overwrite: true);
        }
    }

    private static void CopyDirectoryReadOnly(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
            File.SetAttributes(destFile, FileAttributes.ReadOnly);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                continue;
            CopyDirectoryReadOnly(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
        }
    }

    private static string SanitizeSlug(string id)
    {
        string trimmed = id.Trim();
        foreach (char invalid in Path.GetInvalidFileNameChars())
            trimmed = trimmed.Replace(invalid, '_');
        return string.IsNullOrWhiteSpace(trimmed) ? "skill" : trimmed;
    }

    private static void TryDeleteSafely(string path)
    {
        try
        {
            JunctionHelper.DeleteDirectorySafely(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"CanvasDesktop: Failed to clean up isolated session directory '{path}': {ex.Message}");
        }
    }
}
