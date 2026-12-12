using System;
using System.Collections.Generic;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Keeps an unsent composer draft and the sent-prompt history per agent card, so switching
/// between the Chat and Terminal presentations does not lose text. It is process-local: a
/// draft never touches the workspace file.
/// </summary>
internal static class AgentChatDraftStore
{
    internal sealed record Draft(string Text, IReadOnlyList<string> History);

    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, Draft> Drafts = [];

    internal static Draft? Get(Guid cardId)
    {
        lock (Gate)
        {
            return Drafts.TryGetValue(cardId, out var draft) ? draft : null;
        }
    }

    internal static void Save(Guid cardId, string? text, IReadOnlyList<string>? history)
    {
        lock (Gate)
        {
            string value = text ?? "";
            var prompts = history is null ? new List<string>() : new List<string>(history);
            if (value.Length == 0 && prompts.Count == 0)
            {
                Drafts.Remove(cardId);
                return;
            }
            Drafts[cardId] = new Draft(value, prompts.AsReadOnly());
        }
    }

    /// <summary>Drops the draft of one card. The sent-prompt history goes with it.</summary>
    internal static void Clear(Guid cardId)
    {
        lock (Gate) Drafts.Remove(cardId);
    }
}
