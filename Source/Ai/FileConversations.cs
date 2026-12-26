using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using static CanvasDesktop.Agent.ProviderText;
using static CanvasDesktop.Agent.AgentConversationStore;

namespace CanvasDesktop.Agent;

/// <summary>Read only primary chat records from a card's isolated CLI home.</summary>
internal static class FileConversations
{
    private static IEnumerable<string> Files(string home, string profile)
    {
        bool claude = profile == "claude";
        var root = SafePath(home, claude ? "projects" : @".gemini\tmp");
        if (!Directory.Exists(root)) yield break;
        foreach (var path in Directory.EnumerateDirectories(root))
        {
            var dir = SafePath(root, Path.GetFileName(path));
            if (!claude) dir = SafePath(dir, "chats");
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, claude ? "*.jsonl" : "session-*.json*"))
            {
                if (claude && !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out _)) continue;
                if (Path.GetExtension(file) is ".json" or ".jsonl")
                    yield return SafePath(dir, Path.GetFileName(file));
            }
        }
    }

    internal static void Import(string source, string destination, string profile)
    {
        foreach (string file in Files(source, profile))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    internal static AgentConversation[] List(string home, string profile, string folder, CancellationToken token)
    {
        var entries = new List<AgentConversation>();
        foreach (var file in Files(home, profile))
        {
            token.ThrowIfCancellationRequested();
            var entry = Parse(file, profile, folder, null, token);
            if (entry != null) entries.Add(entry);
        }
        return entries.OrderByDescending(c => c.UpdatedAt).DistinctBy(c => c.SessionId).ToArray();
    }

    internal static IReadOnlyList<ConversationLine> Read(string home, string profile, string folder, string id, CancellationToken token)
    {
        foreach (var file in Files(home, profile).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            token.ThrowIfCancellationRequested();
            if (profile == "claude" && !Path.GetFileNameWithoutExtension(file).Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
            var lines = new List<ConversationLine>();
            if (Parse(file, profile, folder, lines, token)?.SessionId == id) return lines;
        }
        return [];
    }

    private static AgentConversation? Parse(string file, string profile, string folder,
        List<ConversationLine>? lines, CancellationToken token)
    {
        bool claude = profile == "claude";
        string project = Normalize(folder);
        GeminiReplay? replay = claude ? null : new();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(project)));
        string id = claude ? Path.GetFileNameWithoutExtension(file) : "";
        bool matched = false;
        string? title = null;
        int chars = 0;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        bool legacy = Path.GetExtension(file) == ".json";
        if (legacy && stream.Length > 32 * 1024 * 1024) return null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            string? row = legacy ? reader.ReadToEnd() : reader.ReadLine();
            if (row == null || legacy && row.Length == 0) break;
            if (string.IsNullOrWhiteSpace(row)) continue;
            if (row.Length > 8 * 1024 * 1024 && !legacy) return null;
            try
            {
                using var doc = JsonDocument.Parse(row);
                var item = doc.RootElement;
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (claude)
                {
                    if (Field(item, "cwd") is { Length: > 0 } cwd)
                    {
                        if (!Path.IsPathFullyQualified(cwd) ||
                            !Normalize(cwd).Equals(project, StringComparison.OrdinalIgnoreCase)) return null;
                        matched = true;
                    }
                    if (Field(item, "sessionId") is { Length: > 0 } sid && !sid.Equals(id, StringComparison.OrdinalIgnoreCase)) return null;
                    if (Flag(item, "isSidechain") || Flag(item, "isMeta") || item.TryGetProperty("toolUseResult", out _)) continue;
                    if (Field(item, "customTitle") is { Length: > 0 } name) title = name;
                    if (item.TryGetProperty("message", out var message)) Add(message, Field(item, "type"));
                }
                else
                {
                    if (Field(item, "projectHash") is { Length: > 0 } projectHash)
                    {
                        if (!projectHash.Equals(hash, StringComparison.OrdinalIgnoreCase) || Field(item, "kind") == "subagent") return null;
                        id = Field(item, "sessionId");
                        matched = true;
                    }
                    if (item.TryGetProperty("$set", out var set))
                    {
                        if (Field(set, "sessionId") is { Length: > 0 } newId) id = newId;
                        if (Field(set, "projectHash") is { Length: > 0 } newHash &&
                            !newHash.Equals(hash, StringComparison.OrdinalIgnoreCase)) return null;
                    }
                    replay!.Apply(item);
                }
            }
            catch (JsonException) { return null; } // Never skip an unreadable edit and expose stale text.
            if (legacy) break;
        }
        if (replay != null)
        {
            title = replay.Lines.FirstOrDefault(l => l.Role == "User")?.Text;
            lines?.AddRange(replay.Lines);
        }
        if (!matched || title == null || !Guid.TryParseExact(id, "D", out var guid) || guid == Guid.Empty) return null;
        title = title.ReplaceLineEndings(" ").Trim();
        return new(guid.ToString("D"), title[..Math.Min(title.Length, 160)], File.GetLastWriteTimeUtc(file));

        void Add(JsonElement item, string kind)
        {
            if (kind is not ("user" or "assistant" or "gemini") || item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("content", out var content)) return;
            token.ThrowIfCancellationRequested();
            if (lines == null && title != null) return;
            var text = string.Join("\n", Parts(content));
            if (text.Length == 0) return;
            if (kind == "user") title ??= text;
            if (lines == null) return;
            chars += text.Length;
            if (chars > 16 * 1024 * 1024) throw new IOException("Conversation exceeds the viewer limit.");
            lines.Add(new(kind == "user" ? "User" : "Assistant", text));
        }
    }

    private static bool Flag(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
}
