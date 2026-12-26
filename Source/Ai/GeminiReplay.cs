using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static CanvasDesktop.Agent.ProviderText;

namespace CanvasDesktop.Agent;

/// <summary>Apply Gemini's JSONL edits before deriving even the title or a search hit.</summary>
internal sealed class GeminiReplay
{
    private readonly GeminiMessageOrder _order = new();
    private readonly Dictionary<string, ConversationLine> _items = new(StringComparer.Ordinal);
    private int _anonymous;
    private long _total;
    internal IEnumerable<ConversationLine> Lines => _order.Ids.Where(_items.ContainsKey)
        .Select(id => _items[id]).Where(line => line.Text.Length != 0);

    internal void Apply(JsonElement row)
    {
        if (row.TryGetProperty("$rewindTo", out var rewind))
        {
            if (rewind.ValueKind != JsonValueKind.String) throw new JsonException();
            _order.Rewind(rewind.GetString()!);
            Prune();
        }
        else if (row.TryGetProperty("$patch", out var patch))
        {
            if (patch.ValueKind != JsonValueKind.Object) throw new JsonException();
            Update(patch);
            if (patch.TryGetProperty("updates", out var updates))
                foreach (var update in ArrayOf(updates)) Update(update);
            if (patch.TryGetProperty("removeIds", out var removed))
            {
                _order.Remove(Keys(removed));
                Prune();
            }
            if (patch.TryGetProperty("orderIds", out var order)) _order.MoveToEnd(Keys(order));
        }
        else
        {
            if (row.TryGetProperty("$set", out var set)) row = set;
            if (row.ValueKind != JsonValueKind.Object) throw new JsonException();
            if (row.TryGetProperty("messages", out var messages))
            {
                _items.Clear();
                _order.Clear();
                foreach (var msg in ArrayOf(messages)) Append(msg);
            }
            else Append(row);
        }
    }

    private static JsonElement.ArrayEnumerator ArrayOf(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw new JsonException();

    private static IEnumerable<string> Keys(JsonElement value) =>
        ArrayOf(value).Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!);

    private void Prune()
    {
        var retained = _order.Ids.ToHashSet(StringComparer.Ordinal);
        foreach (var id in _items.Keys.Where(k => !retained.Contains(k)).ToArray()) _items.Remove(id);
    }

    private void Append(JsonElement row)
    {
        var type = Field(row, "type");
        if (type.Length == 0) return;
        var id = Field(row, "id");
        if (id.Length == 0) id = "\0" + ++_anonymous;
        _order.Add(id);
        if (type is not ("user" or "gemini")) { _items.Remove(id); return; }
        _items[id] = new(type == "user" ? "User" : "Assistant",
            row.TryGetProperty("content", out var content) ? Text(content) : "");
    }

    private void Update(JsonElement patch)
    {
        var id = Field(patch, "id");
        if (_items.TryGetValue(id, out var item) && patch.TryGetProperty("content", out var content))
            _items[id] = item with { Text = Text(content) };
    }

    private string Text(JsonElement content)
    {
        string text = string.Join("\n", Parts(content));
        _total += text.Length;
        if (_total > 16 * 1024 * 1024) throw new IOException("Session exceeds the reader limit.");
        return text;
    }
}
