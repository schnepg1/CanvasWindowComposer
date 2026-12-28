using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CanvasDesktop.Agent;

internal sealed record KanbanSessionLink(
    string? CoreId,
    string? Address,
    ulong? CreatedMilliseconds,
    string? ProfileId);

internal sealed record KanbanAgentLink(
    Guid TaskId,
    Guid ProjectId,
    Guid? AgentCardId,
    KanbanSessionLink? Session,
    string? WorktreePath,
    string? Branch,
    Guid? TemplateId,
    string? Role,
    string? Status,
    string? LastNote,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Versioned sidecar binding Kanban task ids to agent cards / live sessions / linked worktrees.
/// Stored independently of <c>workspace.json</c>; the board task status remains authoritative and
/// the link <see cref="KanbanAgentLink.Status"/> is a free agent/role string, not a Kanban enum.
/// A corrupt or unwritable file is preserved and surfaced via <see cref="Status"/>; it never throws
/// into the named-pipe host or blocks board reads. All access is on the UI thread, with an internal
/// lock gate mirroring <see cref="AgentTemplateStore"/>.
/// </summary>
internal sealed class KanbanAgentLinkStore
{
    private const int Version = 1;
    private const int MaxLinks = 10000;
    private const long MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<Guid, KanbanAgentLink> _byTask = new();
    private readonly Dictionary<Guid, Guid> _cardToTask = new();
    private bool _canSave = true;
    private bool _dirty;

    internal sealed record LinkFile(int Version = 1, KanbanAgentLink[]? Links = null);

    public KanbanAgentLinkStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(AppConfig.ConfigDir, "kanban-agent-links.json")
            : Path.GetFullPath(path);
        LoadFromDisk();
    }

    public string FilePath => _path;

    /// <summary>Load/save warning for diagnostics; null when the file is healthy.</summary>
    public string? Status { get; private set; }

    public IReadOnlyList<KanbanAgentLink> All
    {
        get
        {
            lock (_gate)
                return _byTask.Values.OrderBy(link => link.TaskId).ToList().AsReadOnly();
        }
    }

    public KanbanAgentLink? Get(Guid taskId)
    {
        lock (_gate)
            return _byTask.TryGetValue(taskId, out var link) ? link : null;
    }

    public KanbanAgentLink? GetByCard(Guid agentCardId)
    {
        lock (_gate)
        {
            if (_cardToTask.TryGetValue(agentCardId, out Guid taskId)
                && _byTask.TryGetValue(taskId, out var link))
            {
                return link;
            }
            return null;
        }
    }

    /// <summary>Inserts or replaces the link keyed by <see cref="KanbanAgentLink.TaskId"/> and maintains the card index.</summary>
    public void Upsert(KanbanAgentLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        lock (_gate)
        {
            if (_byTask.TryGetValue(link.TaskId, out var existing)
                && existing.AgentCardId is Guid oldCardId
                && oldCardId != link.AgentCardId)
            {
                _cardToTask.Remove(oldCardId);
            }

            _byTask[link.TaskId] = link;
            if (link.AgentCardId is Guid cardId)
                _cardToTask[cardId] = link.TaskId;
            _dirty = true;
        }
    }

    public bool Remove(Guid taskId)
    {
        lock (_gate)
        {
            if (!_byTask.TryGetValue(taskId, out var existing))
                return false;

            _byTask.Remove(taskId);
            if (existing.AgentCardId is Guid cardId)
                _cardToTask.Remove(cardId);
            _dirty = true;
            return true;
        }
    }

    /// <summary>Atomic temp + replace save. Returns false (and sets <see cref="Status"/>) on IO/parse failure or when a corrupt loaded file must not be overwritten.</summary>
    public bool Save()
    {
        lock (_gate)
        {
            if (!_canSave)
                return false;
            if (!_dirty)
                return true;

            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string tempPath = _path + ".tmp";
            try
            {
                var document = new LinkFile(Version, _byTask.Values.ToArray());
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
                using (var file = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }

                if (File.Exists(_path))
                    File.Replace(tempPath, _path, _path + ".bak");
                else
                    File.Move(tempPath, _path);

                _dirty = false;
                Status = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Status = "Kanban agent links are available for this session but could not be saved: " + ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            if (new FileInfo(_path).Length > MaxFileBytes)
                throw new InvalidDataException("Link file is too large.");

            string json = File.ReadAllText(_path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return;

            var document = JsonSerializer.Deserialize<LinkFile>(json, JsonOptions);
            if (document is null || document.Version != Version || document.Links is null)
                throw new InvalidDataException("Unsupported or invalid Kanban agent links file.");
            if (document.Links.Length > MaxLinks)
                throw new InvalidDataException("Too many Kanban agent links.");

            var taskIds = new HashSet<Guid>();
            foreach (var link in document.Links)
            {
                if (link is null)
                    throw new InvalidDataException("A Kanban agent link entry is missing.");
                if (link.TaskId == Guid.Empty)
                    throw new InvalidDataException("A Kanban agent link is missing its task id.");
                if (!taskIds.Add(link.TaskId))
                    throw new InvalidDataException("Duplicate Kanban agent link task id.");

                _byTask[link.TaskId] = link;
                if (link.AgentCardId is Guid cardId)
                    _cardToTask[cardId] = link.TaskId;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // Preserve the corrupt file on disk: never overwrite it from an empty in-memory set.
            _canSave = false;
            _byTask.Clear();
            _cardToTask.Clear();
            Status = "Kanban agent links could not be loaded. Existing file is preserved: " + ex.Message;
        }
    }
}
