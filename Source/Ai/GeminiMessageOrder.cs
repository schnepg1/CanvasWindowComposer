using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop.Agent;

internal sealed class GeminiMessageOrder
{
    private readonly List<string> _items = new();
    private readonly HashSet<string> _set = new();

    internal IReadOnlyList<string> Ids => _items;

    internal void Add(string id)
    {
        if (_set.Add(id))
            _items.Add(id);
    }

    internal void Rewind(string id)
    {
        int index = _items.IndexOf(id);
        if (index < 0)
        {
            Clear();
            return;
        }
        for (int i = index; i < _items.Count; i++)
            _set.Remove(_items[i]);
        _items.RemoveRange(index, _items.Count - index);
    }

    internal void Remove(IEnumerable<string> ids)
    {
        foreach (string id in ids)
        {
            if (_set.Remove(id))
                _items.Remove(id);
        }
    }

    internal void MoveToEnd(IEnumerable<string> ids)
    {
        foreach (string id in ids.Distinct())
        {
            if (_set.Contains(id))
            {
                _items.Remove(id);
                _items.Add(id);
            }
        }
    }

    internal void Clear()
    {
        _items.Clear();
        _set.Clear();
    }
}