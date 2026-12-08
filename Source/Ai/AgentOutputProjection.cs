using System;
using System.Security.Cryptography;
using System.Text;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Agent;

/// <summary>Builds a generated answer note without mutating document or user edits.</summary>
internal static class AgentOutputProjection
{
    internal sealed record Result(CanvasAnnotation Owner, CanvasAnnotation Output, CanvasAnnotation? Detached);

    internal static Result Project(CanvasAnnotation owner, CanvasAnnotation? existing, string text, long sequence, bool priorSession,
        string? fullKey = null, bool provisional = false)
    {
        CanvasAnnotation? detached = null;
        if (existing != null && existing.AgentOutputTextHash != Hash(existing.Text))
        {
            detached = existing with { AgentOutputOwnerId = null, AgentOutputTextHash = null };
            existing = null;
        }
        if (priorSession) text = "[Earlier Codex session]\n\n" + text;
        if (provisional) text = "[Provisional answer — Codex may continue]\n\n" + text;
        const string truncated = "\n\n[Preview shortened. Right-click and choose Open full answer.]";
        if (text.Length > AnnotationDocument.MaximumTextLength)
            text = text[..(AnnotationDocument.MaximumTextLength - truncated.Length)] + truncated;
        var bounds = owner.Bounds;
        var output = existing ?? new CanvasAnnotation(Guid.NewGuid(), owner.DesktopId, AnnotationKind.Text,
            new(bounds.Right + 32, bounds.Y), new(bounds.Right + 352, bounds.Y + 180), Text: text, FontSize: 14);
        output = output with { Text = text, AgentOutputOwnerId = owner.Id, AgentOutputTextHash = Hash(text),
            AgentOutputFullKey = fullKey, AgentOutputFullCardId = fullKey == null ? null : owner.Id };
        return new(owner with { AgentOutputCardId = output.Id, AgentOutputSequence = sequence }, output, detached);
    }

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
