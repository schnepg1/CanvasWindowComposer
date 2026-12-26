using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed record HistoryCard(Guid CardId, string CardTitle, string ProfileId);
internal sealed record HistoryEntry(HistoryCard Card, AgentConversation Conversation, bool Pinned, bool Archived,
    string? MatchPreview = null);

internal sealed class HistoryResults : List<HistoryEntry>
{
    internal bool IsPartial { get; set; }
}

/// <summary>Local display preferences only. The provider owns the messages and thread identity.</summary>
internal sealed class ProjectHistoryStore
{
    private readonly AgentConversationStore _store;
    private readonly string _metadata;
    private static readonly object WriteGate = new();

    private sealed record Preferences([property: JsonRequired] string? Title, [property: JsonRequired] bool Pinned,
        [property: JsonRequired] bool Archived);

    internal ProjectHistoryStore() : this(new AgentConversationStore(),
        Path.Combine(Path.GetDirectoryName(AgentConversationStore.DefaultRoot)!, "ConversationPreferences")) { }

    internal ProjectHistoryStore(AgentConversationStore store, string metadata)
    {
        _store = store;
        _metadata = metadata;
    }

    internal Task<IReadOnlyList<HistoryEntry>> SearchAsync(string folder, IReadOnlyList<HistoryCard> cards,
        string query, bool archived, CancellationToken cancellation = default) =>
        Task.Run<IReadOnlyList<HistoryEntry>>(async () =>
        {
            string project = Project(folder);
            string term = query.Trim();
            var results = new List<HistoryEntry>();
            bool partial = false;
            foreach (var card in cards.DistinctBy(c => (c.CardId, c.ProfileId)))
            {
                cancellation.ThrowIfCancellationRequested();
                IReadOnlyList<AgentConversation> conversations;
                try { conversations = await _store.ReadAsync(card.CardId, card.ProfileId, project, cancellation).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    partial = true;
                    continue;
                }
                foreach (var conversation in conversations)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Preferences prefs;
                    try { prefs = Read(FileName(project, card, conversation.SessionId)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        partial = true;
                        continue;
                    }
                    if (prefs.Archived != archived) continue;
                    var display = conversation with { Title = prefs.Title ?? conversation.Title };
                    string? preview = null;
                    if (!conversation.SessionId.Equals(term, StringComparison.Ordinal) &&
                        !display.Title.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                        !card.CardTitle.Contains(term, StringComparison.OrdinalIgnoreCase))
                    {
                        try { preview = MatchMessage(project, card, conversation.SessionId, term, cancellation); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            partial = true;
                            continue;
                        }
                        if (preview == null) continue;
                    }
                    results.Add(new(card, display, prefs.Pinned, prefs.Archived, preview));
                }
            }
            var ordered = new HistoryResults { IsPartial = partial };
            ordered.AddRange(results.OrderByDescending(e => e.Pinned).ThenByDescending(e => e.Conversation.UpdatedAt)
                .ThenBy(e => e.Card.CardId).ThenBy(e => e.Card.ProfileId, StringComparer.Ordinal)
                .ThenBy(e => e.Conversation.SessionId, StringComparer.Ordinal));
            return ordered;
        }, cancellation);

    internal Task UpdateAsync(string folder, HistoryEntry entry, string? title, bool pinned, bool archived,
        CancellationToken cancellation = default) => Task.Run(async () =>
    {
        string project = Project(folder);
        var card = entry.Card;
        var id = entry.Conversation.SessionId;
        string? cleaned = title == null ? null : Clean(title);
        if (cleaned?.Length is 0 or > 160) throw new ArgumentException("Choose a title of 1–160 characters.", nameof(title));
        var current = await _store.ReadAsync(card.CardId, card.ProfileId, project, cancellation).ConfigureAwait(false);
        if (!current.Any(c => c.SessionId == id)) throw new IOException("The conversation is no longer available in this project.");
        lock (WriteGate)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = FileName(project, card, id);
            var prior = Read(path);
            var next = new Preferences(cleaned ?? prior.Title, pinned, archived);
            Directory.CreateDirectory(_metadata);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, next);
                    stream.Flush(true);
                }
                cancellation.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
    }, cancellation);

    private static string Project(string path) => Path.IsPathFullyQualified(path)
        ? AgentConversationStore.Normalize(path)
        : throw new ArgumentException("An absolute project path is required.", nameof(path));

    private string FileName(string project, HistoryCard card, string id)
    {
        string key = $"{project.ToUpperInvariant()}\0{card.CardId:N}\0{card.ProfileId}\0{id}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return AgentConversationStore.SafePath(_metadata, hash + ".json");
    }

    private static Preferences Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 8192) throw new JsonException();
            var prefs = JsonSerializer.Deserialize<Preferences>(stream) ?? throw new JsonException();
            if (prefs.Title is { } title && (title.Length is 0 or > 160 || title != Clean(title))) throw new JsonException();
            return prefs;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(null, false, false); }
        catch (JsonException e) { throw new IOException("Invalid conversation preferences.", e); }
    }

    private static string Clean(string text) => new string(text.Select(c =>
        char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c).ToArray()).Trim();

    // Only fetch messages for an already project-filtered parent thread. Never follow stored rollout paths.
    private string? MatchMessage(string project, HistoryCard card, string id, string term, CancellationToken cancellation)
    {
        bool codex = card.ProfileId == "codex";
        string home = _store.FindHome(card.CardId, card.ProfileId);
        if (card.ProfileId is "claude" or "gemini")
            return FileConversations.Read(home, card.ProfileId, project, id, cancellation)
                .Select(line => Snippet(line.Text, term)).FirstOrDefault(hit => hit != null);
        string file = Path.Combine(home, codex ? "thread_history_1.sqlite" : "opencode.db");
        if (!File.Exists(file)) return null;
        AgentConversationStore.CheckDatabase(file);
        string sql = codex
            ? "SELECT item_type,item_json FROM thread_items WHERE thread_id=?1 AND item_type IN ('userMessage','agentMessage') AND length(item_json)<=1048576"
            : "SELECT 'part',data FROM part WHERE session_id=?1 AND length(data)<=1048576";
        string? preview = null;
        ConversationDatabase.Query(file, sql, row =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (preview != null) return;
            try
            {
                using var json = JsonDocument.Parse(ConversationDatabase.Text(row, 1));
                var item = json.RootElement;
                if (item.ValueKind != JsonValueKind.Object) return;
                string kind = ConversationDatabase.Text(row, 0);
                if (kind == "part" && Field(item, "type") != "text") return;
                if (kind == "userMessage")
                {
                    if (!item.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) return;
                    foreach (var part in parts.EnumerateArray())
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (part.ValueKind != JsonValueKind.Object || Field(part, "type") != "text") continue;
                        preview = Snippet(Field(part, "text"), term);
                        if (preview != null) break;
                    }
                }
                else preview = Snippet(Field(item, "text"), term);
            }
            catch (JsonException) { /* Skip a malformed message without hiding the rest of the thread. */ }
        }, id);
        return preview;
    }

    internal Task<IReadOnlyList<ConversationLine>> TranscriptAsync(string folder, HistoryEntry entry, CancellationToken token) =>
        Task.Run<IReadOnlyList<ConversationLine>>(async () =>
        {
            var card = entry.Card;
            string id = entry.Conversation.SessionId;
            var project = Project(folder);
            var index = await _store.ReadAsync(card.CardId, card.ProfileId, project, token).ConfigureAwait(false);
            if (!index.Any(item => item.SessionId == id))
                throw new IOException("The conversation is no longer available for this project.");
            string home = _store.FindHome(card.CardId, card.ProfileId);
            if (card.ProfileId is "claude" or "gemini")
                return FileConversations.Read(home, card.ProfileId, project, id, token);

            bool codex = card.ProfileId == "codex";
            string file = Path.Combine(home, codex ? "thread_history_1.sqlite" : "opencode.db");
            AgentConversationStore.CheckDatabase(file);
            var lines = new List<ConversationLine>();
            int total = 0;
            // Read only ordinary text. Tool calls, reasoning and system records must never be handed off.
            string sql = codex
                ? "SELECT item_type,item_json FROM thread_items WHERE thread_id=?1 AND item_type IN ('userMessage','agentMessage') ORDER BY rollout_ordinal"
                : "SELECT m.data,p.data FROM part p JOIN message m ON m.id=p.message_id AND m.session_id=p.session_id WHERE p.session_id=?1 ORDER BY p.time_created,p.id";
            ConversationDatabase.Query(file, sql, row =>
            {
                token.ThrowIfCancellationRequested();
                string kind = ConversationDatabase.Text(row, 0);
                using var doc = JsonDocument.Parse(ConversationDatabase.Text(row, 1));
                var item = doc.RootElement;
                if (item.ValueKind != JsonValueKind.Object) return;
                bool user;
                if (codex)
                {
                    user = kind == "userMessage";
                    if (user && !item.TryGetProperty("content", out item)) return;
                }
                else
                {
                    if (Field(item, "type") != "text" || item.TryGetProperty("synthetic", out var flag) &&
                        flag.ValueKind == JsonValueKind.True) return;
                    using var message = JsonDocument.Parse(kind);
                    var role = ProviderText.Field(message.RootElement, "role");
                    if (role is not ("user" or "assistant")) return;
                    user = role == "user";
                }
                var text = codex && !user ? Field(item, "text") : string.Join("\n", ProviderText.Parts(item));
                if (string.IsNullOrWhiteSpace(text)) return;
                total += text.Length;
                if (total > 16 * 1024 * 1024) throw new IOException("Conversation exceeds the viewer limit.");
                lines.Add(new(user ? "User" : "Assistant", text));
            }, id);
            return lines;
        }, token);

    private static string Field(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static string? Snippet(string text, string term)
    {
        int match = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (match < 0) return null;
        int start = Math.Max(0, match - 40);
        int end = Math.Min(text.Length, start + 140);
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end++;
        return (start > 0 ? "…" : "") + Clean(text[start..end]) + (end < text.Length ? "…" : "");
    }
}
