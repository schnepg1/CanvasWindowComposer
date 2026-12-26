using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed record AgentConversation(string SessionId, string Title, DateTimeOffset UpdatedAt);

/// <summary>Each card owns its providers' native stores, independent of the lifetime of a terminal.</summary>
internal sealed class AgentConversationStore(string? sessionsBaseDir = null, string? legacyBaseDir = null,
    string? recoveryBaseDir = null)
{
    internal static readonly string DefaultRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasDesktop", "AgentConversations");

    private readonly string _root = sessionsBaseDir ?? DefaultRoot;
    private readonly string? _legacy = legacyBaseDir ?? (sessionsBaseDir == null
        ? Path.Combine(Path.GetTempPath(), "CanvasDesktop", "agent-sessions") : null);
    private readonly string? _recovery = recoveryBaseDir ?? (sessionsBaseDir == null
        ? Path.Combine(Path.GetDirectoryName(DefaultRoot)!, "AgentConversationRecovery") : null);

    public static Task<IReadOnlyList<AgentConversation>> ListAsync(Guid cardId, string profileId, string folder,
        CancellationToken cancellation = default) => new AgentConversationStore().ReadAsync(cardId, profileId, folder, cancellation);

    internal Task<IReadOnlyList<AgentConversation>> ReadAsync(Guid cardId, string profileId, string folder,
        CancellationToken cancellation = default) =>
        Task.Run<IReadOnlyList<AgentConversation>>(() =>
        {
            if (!Supports(profileId) || !Path.IsPathFullyQualified(folder)) return [];
            string home = FindHome(cardId, profileId);
            if (profileId is "claude" or "gemini")
                return FileConversations.List(home, profileId, folder, cancellation);
            string file = Path.Combine(home, Index(profileId));
            if (!File.Exists(file)) return [];
            CheckDatabase(file);
            bool codex = profileId == "codex";
            string sql = codex
                ? "SELECT id, substr(title,1,160), updated_at, cwd FROM threads WHERE archived=0 AND agent_path IS NULL ORDER BY updated_at DESC"
                : "SELECT id, substr(title,1,160), time_updated, directory FROM session WHERE parent_id IS NULL AND time_archived IS NULL ORDER BY time_updated DESC";
            var found = new List<AgentConversation>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string project = Normalize(folder);
            ConversationDatabase.Query(file, sql, statement =>
            {
                cancellation.ThrowIfCancellationRequested();
                string path = ConversationDatabase.Text(statement, 3);
                if (!Path.IsPathFullyQualified(path)) return;
                try { if (!string.Equals(Normalize(path), project, StringComparison.OrdinalIgnoreCase)) return; }
                catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return; }
                string id = ConversationDatabase.Text(statement, 0);
                if (!ValidId(id, codex) || !seen.Add(id)) return;
                string title = ConversationDatabase.Text(statement, 1).Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (!long.TryParse(ConversationDatabase.Text(statement, 2), out long time)) return;
                if (!codex) time /= 1000;
                if (time is < 0 or > 253402300799) return;
                found.Add(new(id, title.Length == 0 ? "Untitled conversation" : title, DateTimeOffset.FromUnixTimeSeconds(time)));
            });
            return found;
        }, cancellation);

    private static bool ValidId(string id, bool codex) => codex
        ? Guid.TryParseExact(id, "D", out _) && id.Length == 36
        : id.StartsWith("ses_", StringComparison.Ordinal) && id.Length is > 4 and <= 128 && id[4..].All(char.IsAsciiLetterOrDigit);

    internal static string Normalize(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static bool Supports(string profile) => profile is "codex" or "opencode" or "claude" or "gemini";
    private static string Index(string profile) => profile switch
    {
        "codex" => "state_5.sqlite", "claude" => "projects", "gemini" => @".gemini\tmp", _ => "opencode.db"
    };

    private static string Home(string root, Guid id, string profile) =>
        SafePath(root, Path.Combine(id.ToString("N"), profile switch
        {
            "codex" => ".codex", "claude" => ".claude", "gemini" => ".gemini",
            "opencode" => @".local\share\opencode", _ => throw new ArgumentException("Unsupported provider.")
        }));

    internal string FindHome(Guid id, string profile)
    {
        string destination = Home(_root, id, profile);
        if (Directory.Exists(destination)) return destination;
        foreach (var root in new[] { _legacy, _recovery })
        {
            if (root == null) continue;
            string source = Home(root, id, profile);
            if (Path.Exists(SafePath(source, Index(profile)))) return source;
        }
        return destination;
    }

    // Only called by Build after the coordinator has verified that no terminal owns this card.
    // Copy complete stopped SQLite databases (including any uncheckpointed WAL) to a staging
    // directory. Never patch an original database or publish a half-imported profile.
    internal void Import(Guid card, string profile)
    {
        if (!Supports(profile)) return;
        string source = FindHome(card, profile);
        string destination = Home(_root, card, profile);
        if (source == destination) return;
        string staging = destination + ".import-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            if (profile is "claude" or "gemini")
            {
                FileConversations.Import(source, staging, profile);
                Directory.Move(staging, destination);
                return;
            }
            foreach (string file in Directory.EnumerateFiles(source))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith("-shm", StringComparison.Ordinal)) continue;
                bool history = profile == "codex"
                    ? name is "session_index.jsonl" or "history.jsonl" ||
                        name.Contains(".sqlite", StringComparison.Ordinal) && !name.StartsWith("logs_", StringComparison.Ordinal)
                    : name.StartsWith("opencode.db", StringComparison.Ordinal);
                if (history) File.Copy(SafePath(source, name), Path.Combine(staging, name));
            }
            foreach (string name in profile == "codex"
                ? new[] { "sessions", "archived_sessions" } : new[] { "storage", "tool-output" })
            {
                string dir = SafePath(source, name);
                if (Directory.Exists(dir)) CopyTree(dir, Path.Combine(staging, name));
            }
            if (profile == "codex")
                ConversationDatabase.RebaseCodexIndex(Path.Combine(staging, Index(profile)), destination);
            Directory.Move(staging, destination);
        }
        finally { JunctionHelper.DeleteDirectorySafely(staging); }
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string item in Directory.EnumerateFileSystemEntries(source))
        {
            string name = Path.GetFileName(item);
            string path = SafePath(source, name);
            string target = Path.Combine(destination, name);
            if (Directory.Exists(path)) CopyTree(path, target);
            else File.Copy(path, target);
        }
    }

    internal static void CheckDatabase(string file)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            SafePath(Path.GetDirectoryName(file)!, Path.GetFileName(file) + suffix);
    }

    internal static string SafePath(string root, string relative)
    {
        Check(root);
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            root = Path.Combine(root, part);
            Check(root);
        }
        return root;

        static void Check(string path)
        {
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Unexpected link in conversation storage.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
