using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CanvasDesktop.Agent;

internal static class SkillManifestParser
{
    internal const string SkillFileName = "SKILL.md";
    internal const string OriginMetadataFileName = ".canvas-skill-origin.json";

    private static readonly JsonSerializerOptions OriginJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static bool TryParseFile(string skillMdPath, out SkillManifest? manifest, out string? error)
    {
        manifest = null;
        error = null;

        if (string.IsNullOrWhiteSpace(skillMdPath))
        {
            error = "Skill file path is empty.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(skillMdPath);
        }
        catch (Exception ex)
        {
            error = $"Invalid skill file path: {ex.Message}";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            error = $"Skill file not found: '{fullPath}'.";
            return false;
        }

        string content;
        try
        {
            content = File.ReadAllText(fullPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            error = $"Failed to read skill file: {ex.Message}";
            return false;
        }

        string folderPath = Path.GetDirectoryName(fullPath) ?? fullPath;
        SkillOriginMetadata? originMeta = TryReadOriginMetadata(folderPath);

        SkillOriginKind origin = originMeta?.Origin ?? SkillOriginKind.Local;
        return TryParseContent(
            content,
            folderPath,
            origin,
            originMeta?.SourceCli,
            originMeta?.SourcePath,
            out manifest,
            out error);
    }

    public static bool TryParseContent(
        string content,
        string folderPath,
        SkillOriginKind origin,
        string? sourceCli,
        string? sourcePath,
        out SkillManifest? manifest,
        out string? error)
    {
        manifest = null;
        error = null;

        if (string.IsNullOrWhiteSpace(folderPath))
        {
            error = "Skill folder path is empty.";
            return false;
        }

        string normalizedFolder = Path.GetFullPath(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string rawFolderName = Path.GetFileName(normalizedFolder);
        string slug = NormalizeSlug(rawFolderName);
        if (string.IsNullOrEmpty(slug))
        {
            error = $"Cannot derive a valid skill id from folder '{rawFolderName}'.";
            return false;
        }

        if (!TryExtractFrontmatter(content, out List<string>? frontmatterLines, out error))
            return false;

        if (!TryParseFrontmatterFields(frontmatterLines!, out string? name, out string? description, out string? category, out List<string> tags, out error))
            return false;

        if (string.IsNullOrWhiteSpace(description))
        {
            error = "Missing required 'description' in YAML frontmatter.";
            return false;
        }

        string resolvedName = string.IsNullOrWhiteSpace(name) ? rawFolderName : name.Trim();
        string? resolvedCategory = string.IsNullOrWhiteSpace(category) ? null : category.Trim();

        manifest = new SkillManifest(
            Id: slug,
            Name: resolvedName,
            Description: description.Trim(),
            Tags: tags,
            Category: resolvedCategory,
            FolderPath: normalizedFolder,
            Origin: origin,
            SourceCli: sourceCli,
            SourcePath: sourcePath);

        return true;
    }

    public static string NormalizeSlug(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        var sb = new StringBuilder(rawName.Length);
        bool lastWasHyphen = false;

        foreach (char ch in rawName.Trim().ToLowerInvariant())
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
                lastWasHyphen = false;
            }
            else if (!lastWasHyphen && sb.Length > 0)
            {
                sb.Append('-');
                lastWasHyphen = true;
            }
        }

        while (sb.Length > 0 && sb[^1] == '-')
            sb.Length--;

        return sb.ToString();
    }

    internal static SkillOriginMetadata? TryReadOriginMetadata(string folderPath)
    {
        string metaPath = Path.Combine(folderPath, OriginMetadataFileName);
        if (!File.Exists(metaPath))
            return null;

        try
        {
            string json = File.ReadAllText(metaPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<SkillOriginMetadata>(json, OriginJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryExtractFrontmatter(string content, out List<string>? lines, out string? error)
    {
        lines = null;
        error = null;

        if (string.IsNullOrEmpty(content))
        {
            error = "Missing YAML frontmatter delimited by '---'.";
            return false;
        }

        string trimmedBom = content.TrimStart('\uFEFF');
        using var reader = new StringReader(trimmedBom);

        string? firstLine;
        do
        {
            firstLine = reader.ReadLine();
            if (firstLine is null)
            {
                error = "Missing YAML frontmatter delimited by '---'.";
                return false;
            }
        }
        while (string.IsNullOrWhiteSpace(firstLine));

        if (!firstLine.Trim().Equals("---", StringComparison.Ordinal))
        {
            error = "Missing YAML frontmatter delimited by '---'.";
            return false;
        }

        var collected = new List<string>();
        string? line;
        bool closed = false;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Trim().Equals("---", StringComparison.Ordinal))
            {
                closed = true;
                break;
            }

            collected.Add(line);
        }

        if (!closed)
        {
            error = "Unterminated YAML frontmatter: closing '---' not found.";
            return false;
        }

        lines = collected;
        return true;
    }

    private static bool TryParseFrontmatterFields(
        List<string> lines,
        out string? name,
        out string? description,
        out string? category,
        out List<string> tags,
        out string? error)
    {
        name = null;
        description = null;
        category = null;
        tags = new List<string>();
        error = null;

        int i = 0;
        while (i < lines.Count)
        {
            string raw = lines[i];
            string trimmed = raw.Trim();

            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                i++;
                continue;
            }

            if (char.IsWhiteSpace(raw[0]))
            {
                error = $"Unexpected indented line in YAML frontmatter: '{trimmed}'.";
                return false;
            }

            int colon = raw.IndexOf(':');
            if (colon <= 0)
            {
                error = $"Invalid YAML frontmatter line (expected 'key: value'): '{trimmed}'.";
                return false;
            }

            string key = raw[..colon].Trim().ToLowerInvariant();
            string rest = raw[(colon + 1)..].Trim();
            i++;

            if (key == "tags")
            {
                if (!TryParseTags(rest, lines, ref i, tags, out error))
                    return false;
                continue;
            }

            string value;
            if (IsBlockScalarIndicator(rest))
            {
                bool folded = rest[0] == '>';
                value = ReadBlockScalar(lines, ref i, folded);
            }
            else if (string.IsNullOrEmpty(rest))
            {
                // Check if multiline indented scalar follows without explicit > or |
                value = ReadImplicitContinuation(lines, ref i);
            }
            else
            {
                value = Unquote(rest);
                // Handle unquoted multi-line continuation lines if indented
                string continuation = ReadImplicitContinuation(lines, ref i);
                if (!string.IsNullOrEmpty(continuation))
                    value = string.IsNullOrEmpty(value) ? continuation : $"{value} {continuation}";
            }

            switch (key)
            {
                case "name":
                    name = value;
                    break;
                case "description":
                    description = value;
                    break;
                case "category":
                    category = value;
                    break;
            }
        }

        return true;
    }

    private static bool TryParseTags(string rest, List<string> lines, ref int index, List<string> tags, out string? error)
    {
        error = null;

        if (!string.IsNullOrEmpty(rest))
        {
            if (rest.StartsWith('['))
            {
                if (!rest.EndsWith(']'))
                {
                    error = "Malformed inline YAML array for 'tags': missing closing ']'.";
                    return false;
                }

                string inner = rest[1..^1];
                foreach (string part in inner.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string cleaned = Unquote(part);
                    if (!string.IsNullOrWhiteSpace(cleaned) && !tags.Contains(cleaned, StringComparer.OrdinalIgnoreCase))
                        tags.Add(cleaned);
                }

                return true;
            }

            foreach (string part in rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string cleaned = Unquote(part);
                if (!string.IsNullOrWhiteSpace(cleaned) && !tags.Contains(cleaned, StringComparer.OrdinalIgnoreCase))
                    tags.Add(cleaned);
            }

            return true;
        }

        while (index < lines.Count)
        {
            string raw = lines[index];
            string trimmed = raw.Trim();

            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                index++;
                continue;
            }

            if (!char.IsWhiteSpace(raw[0]) && !trimmed.StartsWith('-'))
                break;

            if (!trimmed.StartsWith('-'))
                break;

            string item = Unquote(trimmed[1..].Trim());
            if (!string.IsNullOrWhiteSpace(item) && !tags.Contains(item, StringComparer.OrdinalIgnoreCase))
                tags.Add(item);

            index++;
        }

        return true;
    }

    private static bool IsBlockScalarIndicator(string rest)
        => rest is ">" or ">-" or ">+" or "|" or "|-" or "|+";

    private static string ReadBlockScalar(List<string> lines, ref int index, bool folded)
    {
        var collected = new List<string>();
        while (index < lines.Count)
        {
            string raw = lines[index];
            if (string.IsNullOrWhiteSpace(raw))
            {
                collected.Add(string.Empty);
                index++;
                continue;
            }

            if (!char.IsWhiteSpace(raw[0]))
                break;

            collected.Add(raw.Trim());
            index++;
        }

        while (collected.Count > 0 && string.IsNullOrEmpty(collected[^1]))
            collected.RemoveAt(collected.Count - 1);

        if (collected.Count == 0)
            return string.Empty;

        return folded
            ? string.Join(" ", collected.FindAll(l => !string.IsNullOrEmpty(l)))
            : string.Join("\n", collected);
    }

    private static string ReadImplicitContinuation(List<string> lines, ref int index)
    {
        var parts = new List<string>();
        while (index < lines.Count)
        {
            string raw = lines[index];
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed))
                break;
            if (!char.IsWhiteSpace(raw[0]) || trimmed.StartsWith('-'))
                break;

            parts.Add(trimmed);
            index++;
        }

        return parts.Count == 0 ? string.Empty : string.Join(" ", parts);
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2)
        {
            char first = value[0];
            char last = value[^1];
            if ((first == '"' && last == '"') || (first == '\'' && last == '\''))
                return value[1..^1].Trim();
        }

        return value.Trim();
    }
}
