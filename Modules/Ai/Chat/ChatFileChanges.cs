using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Ai;

/// <summary>One changed file with its line counts and the diff text that produced them.</summary>
public sealed record ChatFileChange(
    string Path,
    int Insertions,
    int Deletions,
    string DiffText);

/// <summary>
/// Reads the changed files out of tool output: unified diffs (<c>diff --git</c>, <c>---</c>/
/// <c>+++</c> with <c>@@</c> hunks) and Codex-style <c>*** Begin Patch</c> sections. The
/// parser is a single bounded pass and never throws on malformed input; anything it does not
/// recognise yields no files, and the caller then shows no strip.
/// </summary>
public static class ChatFileChanges
{
    internal const int MaximumFiles = 32;
    internal const int MaximumDiffChars = 20_000;
    internal const int MaximumPathLength = 400;

    public static IReadOnlyList<ChatFileChange> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var files = new List<ChatFileChange>();
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        string? path = null;
        var diff = new StringBuilder();
        int insertions = 0;
        int deletions = 0;
        bool inHunk = false;
        bool inPatch = false;

        void Flush()
        {
            if (path is null) return;
            if (insertions > 0 || deletions > 0)
            {
                var change = new ChatFileChange(path, insertions, deletions, Trim(diff));
                if (map.TryGetValue(path, out int existing))
                {
                    var previous = files[existing];
                    files[existing] = previous with
                    {
                        Insertions = previous.Insertions + insertions,
                        Deletions = previous.Deletions + deletions
                    };
                }
                else if (files.Count < MaximumFiles)
                {
                    map[path] = files.Count;
                    files.Add(change);
                }
            }
            path = null;
            insertions = 0;
            deletions = 0;
            inHunk = false;
            diff.Clear();
        }

        foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine;
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                inPatch = false;
                path = NormalizePath(ExtractGitPath(line));
                continue;
            }

            if (line.StartsWith("*** Begin Patch", StringComparison.Ordinal)
                || line.StartsWith("*** End Patch", StringComparison.Ordinal))
            {
                Flush();
                inPatch = line.StartsWith("*** Begin", StringComparison.Ordinal);
                continue;
            }

            if (inPatch && TryPatchHeader(line, out string patchPath))
            {
                Flush();
                path = NormalizePath(patchPath);
                inHunk = true;
                continue;
            }

            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                // A new file section starts; the following +++ line names the real path.
                if (inHunk) Flush();
                continue;
            }

            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                string target = NormalizePath(line[4..].Trim());
                if (target.Length > 0 && target != "/dev/null")
                {
                    if (inHunk && path is not null) Flush();
                    path = target;
                    inHunk = true;
                }
                continue;
            }

            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                inHunk = true;
                Append(diff, line);
                continue;
            }

            if (!inHunk || path is null)
            {
                if (!inPatch && path is not null && !line.StartsWith('+') && !line.StartsWith('-'))
                    inHunk = false;
                continue;
            }

            if (line.Length == 0)
            {
                Append(diff, line);
                continue;
            }

            if (line[0] == '+')
            {
                insertions++;
                Append(diff, line);
            }
            else if (line[0] == '-')
            {
                deletions++;
                Append(diff, line);
            }
            else
            {
                Append(diff, line);
            }
        }

        Flush();
        return files;

        static void Append(StringBuilder target, string line)
        {
            if (target.Length >= MaximumDiffChars) return;
            int room = MaximumDiffChars - target.Length;
            target.Append(line.Length <= room ? line : line[..Math.Max(0, room)]).Append('\n');
        }
    }

    private static string Trim(StringBuilder builder) => builder.ToString().TrimEnd('\n');

    private static bool TryPatchHeader(string line, out string path)
    {
        path = "";
        foreach (string marker in PatchHeaders)
        {
            if (!line.StartsWith(marker, StringComparison.Ordinal)) continue;
            path = line[marker.Length..].Trim();
            return path.Length > 0;
        }
        return false;
    }

    private static readonly string[] PatchHeaders =
        ["*** Update File: ", "*** Add File: ", "*** Delete File: ", "*** Move to: "];

    private static string ExtractGitPath(string line)
    {
        // "diff --git a/src/App.cs b/src/App.cs" — the b/ side is the writable path.
        int marker = line.LastIndexOf(" b/", StringComparison.Ordinal);
        return marker >= 0 ? line[(marker + 3)..] : line[(line.IndexOf("a/", StringComparison.Ordinal) + 2)..];
    }

    private static string NormalizePath(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.StartsWith("b/", StringComparison.Ordinal)) trimmed = trimmed[2..];
        else if (trimmed.StartsWith("a/", StringComparison.Ordinal)) trimmed = trimmed[2..];
        trimmed = trimmed.Replace('\\', '/');
        while (trimmed.StartsWith("./", StringComparison.Ordinal)) trimmed = trimmed[2..];
        if (trimmed.Length > MaximumPathLength) trimmed = trimmed[..MaximumPathLength];
        return trimmed;
    }
}
