using System;
using System.Collections.Generic;
using System.Text.Json;

namespace CanvasDesktop.Agent;

internal static class ProviderText
{
    internal static IEnumerable<string> Parts(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text)) yield return text;
            yield break;
        }

        List<JsonElement> items = [];
        if (value.ValueKind == JsonValueKind.Array) items.AddRange(value.EnumerateArray());
        else if (value.ValueKind == JsonValueKind.Object) items.Add(value);
        foreach (JsonElement part in items)
        {
            if (part.ValueKind != JsonValueKind.Object) continue;
            if (part.TryGetProperty("functionCall", out _) || part.TryGetProperty("functionResponse", out _)
                || part.TryGetProperty("tool", out _) || part.TryGetProperty("reasoning", out _)) continue;
            if (part.TryGetProperty("thought", out JsonElement thought) && thought.ValueKind == JsonValueKind.True) continue;
            if (part.TryGetProperty("type", out JsonElement type)
                && (type.ValueKind != JsonValueKind.String || type.GetString() != "text")) continue;
            string text = Field(part, "text");
            if (!string.IsNullOrWhiteSpace(text)) yield return text;
        }
    }

    internal static string Field(JsonElement obj, string key)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out JsonElement property)
            && property.ValueKind == JsonValueKind.String)
        {
            return property.GetString() ?? string.Empty;
        }

        return string.Empty;
    }
}