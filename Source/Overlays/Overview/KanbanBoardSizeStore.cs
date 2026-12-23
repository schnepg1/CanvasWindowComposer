using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CanvasDesktop.Kanban;

namespace CanvasDesktop.Overlays;

/// <summary>Per-project inline Kanban board sizes, saved independently of zones and tasks.</summary>
internal sealed class KanbanBoardSizeStore
{
    internal sealed record Entry(Guid ProjectId, double Width, double Height);
    internal sealed record State(int Version = 1, Entry[]? Boards = null);

    internal const int MaximumBoards = 10000;
    private const double MaximumSize = 100000;
    private readonly string _path;
    private readonly Dictionary<Guid, KanbanInlineSize> _sizes = new();
    private bool _canSave = true;
    private bool _dirty;
    internal string? Status { get; private set; }

    internal KanbanBoardSizeStore(string path)
    {
        _path = path;
        try
        {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Board size file is too large.");
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            if (state is null || state.Version != 1 || state.Boards is null || state.Boards.Length > MaximumBoards
                || state.Boards.Any(entry => entry is null || !Valid(entry.Width, entry.Height))
                || state.Boards.Select(entry => entry.ProjectId).Distinct().Count() != state.Boards.Length)
                throw new InvalidDataException("Unsupported or invalid Kanban board sizes.");
            foreach (var entry in state.Boards)
                _sizes.Add(entry.ProjectId, KanbanInlineLayout.ClampPreferredSize(entry.Width, entry.Height));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _canSave = false;
            Status = "Kanban board sizes could not be loaded. Existing file is preserved: " + ex.Message;
        }
    }

    internal bool TryGet(Guid projectId, out KanbanInlineSize size) => _sizes.TryGetValue(projectId, out size);

    internal bool Set(Guid projectId, KanbanInlineSize size)
    {
        if (!Valid(size.Width, size.Height))
        {
            Status = "Kanban board size could not be saved: invalid size.";
            return false;
        }
        if (_sizes.TryGetValue(projectId, out var existing) && existing == size) return true;
        if (!_sizes.ContainsKey(projectId) && _sizes.Count >= MaximumBoards)
        {
            Status = "Kanban board size capacity reached.";
            return false;
        }
        _sizes[projectId] = size;
        _dirty = true;
        return true;
    }

    internal bool Save()
    {
        if (!_dirty && Status == null) return true;
        if (!_canSave) return false; // The size remains available for this session.
        string temp = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var state = new State(Boards: _sizes.Select(pair => new Entry(pair.Key, pair.Value.Width, pair.Value.Height)).ToArray());
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, new JsonSerializerOptions { WriteIndented = true });
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) { file.Write(bytes); file.Flush(true); }
            if (File.Exists(_path)) File.Replace(temp, _path, _path + ".bak"); else File.Move(temp, _path);
            _dirty = false;
            Status = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Status = "Kanban board size is available for this session but could not be saved: " + ex.Message;
            return false;
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static bool Valid(double width, double height)
        => double.IsFinite(width) && double.IsFinite(height)
            && width >= KanbanInlineLayout.MinimumBoardWidth && height >= KanbanInlineLayout.MinimumBoardHeight
            && width <= MaximumSize && height <= MaximumSize;
}
