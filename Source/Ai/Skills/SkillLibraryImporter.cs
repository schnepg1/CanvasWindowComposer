using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed record SkillImportResult(
    int ImportedCount,
    int UpdatedCount,
    int SkippedCount,
    IReadOnlyList<string> Errors);

internal sealed class SkillLibraryImporter(
    string libraryRoot,
    IReadOnlyList<(string CliName, string RootPath)>? customRoots = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _libraryRoot = Path.GetFullPath(libraryRoot);
    private readonly IReadOnlyList<(string CliName, string RootPath)> _roots = customRoots ?? DefaultExternalRoots();

    public static IReadOnlyList<(string CliName, string RootPath)> DefaultExternalRoots()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
            return Array.Empty<(string, string)>();

        return
        [
            ("codex", Path.Combine(userProfile, ".codex", "skills")),
            ("claude", Path.Combine(userProfile, ".claude", "skills")),
            ("gemini", Path.Combine(userProfile, ".gemini", "skills")),
            ("gemini", Path.Combine(userProfile, ".gemini", "antigravity", "skills")),
            ("agents", Path.Combine(userProfile, ".agents", "skills")),
            ("opencode", Path.Combine(userProfile, ".config", "opencode", "skills"))
        ];
    }

    public Task<SkillImportResult> ImportAllAsync(CancellationToken cancellation = default)
        => Task.Run(() => ImportAll(cancellation), cancellation);

    public SkillManifest? ImportFolder(string sourceDir, string cliName = "drop")
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            return null;

        string normalizedSource = Path.GetFullPath(sourceDir);
        string skillMdPath = Path.Combine(normalizedSource, SkillManifestParser.SkillFileName);
        if (!File.Exists(skillMdPath))
            return null;

        if (!SkillManifestParser.TryParseFile(skillMdPath, out SkillManifest? parsed, out _) || parsed is null)
            return null;

        Directory.CreateDirectory(_libraryRoot);

        // If the folder is already inside the library root, return its parsed manifest directly.
        string libraryPrefix = _libraryRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (normalizedSource.StartsWith(libraryPrefix, StringComparison.OrdinalIgnoreCase))
            return parsed;

        ImportSingleSkill(normalizedSource, cliName, parsed.Id);
        string targetDir = Path.Combine(_libraryRoot, parsed.Id);
        string targetSkillMd = Path.Combine(targetDir, SkillManifestParser.SkillFileName);
        return SkillManifestParser.TryParseFile(targetSkillMd, out SkillManifest? imported, out _)
            ? imported
            : parsed;
    }

    private SkillImportResult ImportAll(CancellationToken cancellation)
    {
        Directory.CreateDirectory(_libraryRoot);

        int imported = 0;
        int updated = 0;
        int skipped = 0;
        var errors = new List<string>();

        foreach (var (cliName, rootPath) in _roots)
        {
            cancellation.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                continue;

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(rootPath);
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to enumerate '{rootPath}' ({cliName}): {ex.Message}");
                continue;
            }

            foreach (string sourceDir in subdirs)
            {
                cancellation.ThrowIfCancellationRequested();

                string skillMdPath = Path.Combine(sourceDir, SkillManifestParser.SkillFileName);
                if (!File.Exists(skillMdPath))
                    continue;

                if (!SkillManifestParser.TryParseFile(skillMdPath, out SkillManifest? manifest, out string? parseError) || manifest is null)
                {
                    errors.Add($"Invalid skill at '{skillMdPath}': {parseError}");
                    continue;
                }

                try
                {
                    ImportOutcome outcome = ImportSingleSkill(sourceDir, cliName, manifest.Id);
                    switch (outcome)
                    {
                        case ImportOutcome.Imported:
                            imported++;
                            break;
                        case ImportOutcome.Updated:
                            updated++;
                            break;
                        case ImportOutcome.Skipped:
                            skipped++;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"Failed to import '{sourceDir}' ({cliName}): {ex.Message}");
                }
            }
        }

        return new SkillImportResult(imported, updated, skipped, errors);
    }

    private enum ImportOutcome { Imported, Updated, Skipped }

    private ImportOutcome ImportSingleSkill(string sourceDir, string cliName, string slug)
    {
        string sourceHash = ComputeDirectoryHash(sourceDir);
        string targetSlug = slug;
        string targetDir = Path.Combine(_libraryRoot, targetSlug);

        if (Directory.Exists(targetDir))
        {
            SkillOriginMetadata? existingMeta = SkillManifestParser.TryReadOriginMetadata(targetDir);
            if (existingMeta is null || existingMeta.Origin == SkillOriginKind.Local)
                return ImportOutcome.Skipped;

            if (string.Equals(existingMeta.ContentHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                return ImportOutcome.Skipped;

            if (string.Equals(existingMeta.SourceCli, cliName, StringComparison.OrdinalIgnoreCase))
            {
                CopySkillDirectory(sourceDir, targetDir, cliName, sourceHash);
                return ImportOutcome.Updated;
            }

            // Collision between different external CLIs with differing content: namespace by CLI.
            string cliSuffix = SkillManifestParser.NormalizeSlug(cliName);
            targetSlug = string.IsNullOrEmpty(cliSuffix) ? $"{slug}--imported" : $"{slug}--{cliSuffix}";
            targetDir = Path.Combine(_libraryRoot, targetSlug);

            if (Directory.Exists(targetDir))
            {
                SkillOriginMetadata? namespacedMeta = SkillManifestParser.TryReadOriginMetadata(targetDir);
                if (namespacedMeta is null || namespacedMeta.Origin == SkillOriginKind.Local)
                    return ImportOutcome.Skipped;

                if (string.Equals(namespacedMeta.ContentHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                    return ImportOutcome.Skipped;

                CopySkillDirectory(sourceDir, targetDir, cliName, sourceHash);
                return ImportOutcome.Updated;
            }
        }

        CopySkillDirectory(sourceDir, targetDir, cliName, sourceHash);
        return ImportOutcome.Imported;
    }

    private static void CopySkillDirectory(string sourceDir, string targetDir, string cliName, string sourceHash)
    {
        string normalizedSource = Path.GetFullPath(sourceDir);
        string tempDir = $"{targetDir}.tmp-{Guid.NewGuid():N}";

        try
        {
            Directory.CreateDirectory(tempDir);

            foreach (string filePath in Directory.EnumerateFiles(normalizedSource, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(filePath);
                if (fileName.Equals(SkillManifestParser.OriginMetadataFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                string relativePath = Path.GetRelativePath(normalizedSource, filePath);
                string destPath = Path.Combine(tempDir, relativePath);
                string? destParent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destParent))
                    Directory.CreateDirectory(destParent);

                File.Copy(filePath, destPath, overwrite: true);
            }

            var originMeta = new SkillOriginMetadata(
                Origin: SkillOriginKind.Imported,
                SourceCli: cliName,
                SourcePath: normalizedSource,
                ContentHash: sourceHash,
                ImportedAtUtc: DateTimeOffset.UtcNow);

            string metaJson = JsonSerializer.Serialize(originMeta, JsonOptions);
            File.WriteAllText(Path.Combine(tempDir, SkillManifestParser.OriginMetadataFileName), metaJson, Encoding.UTF8);

            if (Directory.Exists(targetDir))
                Directory.Delete(targetDir, recursive: true);

            Directory.Move(tempDir, targetDir);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); }
                catch { }
            }
        }
    }

    internal static string ComputeDirectoryHash(string directoryPath)
    {
        string normalizedRoot = Path.GetFullPath(directoryPath);
        List<string> files = Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Equals(SkillManifestParser.OriginMetadataFileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => Path.GetRelativePath(normalizedRoot, f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        using var sha = SHA256.Create();
        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(normalizedRoot, file).Replace('\\', '/');
            byte[] pathBytes = Encoding.UTF8.GetBytes(relative + "\n");
            sha.TransformBlock(pathBytes, 0, pathBytes.Length, null, 0);

            byte[] contentBytes = File.ReadAllBytes(file);
            byte[] lenBytes = BitConverter.GetBytes(contentBytes.Length);
            sha.TransformBlock(lenBytes, 0, lenBytes.Length, null, 0);
            sha.TransformBlock(contentBytes, 0, contentBytes.Length, null, 0);
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }
}
