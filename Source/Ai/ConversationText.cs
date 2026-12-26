using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Agent;

internal sealed record ConversationLine(string Role, string Text);

/// <summary>Renders conversation history for read-only display. No file IO.</summary>
internal static class ConversationText
{
    private const int ExcerptLength = 240;

    internal static string Markdown(string title, string source, IReadOnlyList<ConversationLine>? lines)
    {
        StringBuilder builder = new();
        builder.Append("# ").Append(EscapeInline(title)).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(source)) builder.Append("*Source:* ").Append(EscapeInline(source)).Append("\n\n");
        if (lines is not null)
        {
            foreach (ConversationLine line in lines)
            {
                if (!TryRole(line.Role, out string label)) continue;
                builder.Append("## ").Append(label).Append("\n\n");
                foreach (string row in (line.Text ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
                {
                    builder.Append("    ").Append(row).Append('\n');
                }
                builder.Append('\n');
            }
        }
        return builder.ToString().TrimEnd() + "\n";
    }

    internal static string Brief(IReadOnlyList<ConversationLine>? lines, int limit)
    {
        if (limit <= 0 || lines is null || lines.Count == 0) return string.Empty;
        List<string> seen = [];
        List<string> parts = [];
        Add(parts, seen, lines, fromStart: true, wantUser: true);
        Add(parts, seen, lines, fromStart: false, wantUser: true);
        Add(parts, seen, lines, fromStart: false, wantUser: false);
        return parts.Count == 0 ? string.Empty : Truncate(string.Join(" \u00B7 ", parts), limit);
    }

    private static void Add(List<string> parts, List<string> seen, IReadOnlyList<ConversationLine> lines, bool fromStart, bool wantUser)
    {
        int start = fromStart ? 0 : lines.Count - 1;
        int step = fromStart ? 1 : -1;
        string label = string.Empty;
        string text = string.Empty;
        for (int i = start; fromStart ? i < lines.Count : i >= 0; i += step)
        {
            if (TryRole(lines[i].Role, out string role) && (role == "User") == wantUser)
            {
                label = role;
                text = (lines[i].Text ?? string.Empty).Trim();
                break;
            }
        }
        if (text.Length == 0 || seen.Contains(text)) return;
        seen.Add(text);
        parts.Add(label + ": " + Truncate(text, ExcerptLength));
    }

    private static bool TryRole(string? role, out string label)
    {
        string trimmed = (role ?? string.Empty).Trim();
        if (string.Equals(trimmed, "user", StringComparison.OrdinalIgnoreCase)) { label = "User"; return true; }
        if (string.Equals(trimmed, "assistant", StringComparison.OrdinalIgnoreCase)) { label = "Assistant"; return true; }
        label = string.Empty;
        return false;
    }

    private static string EscapeInline(string? text)
    {
        string cleaned = (text ?? string.Empty).ReplaceLineEndings(" ");
        StringBuilder builder = new(cleaned.Length);
        foreach (char c in cleaned)
        {
            if (c is '&' or '<' or '>' or '"' or '\'' or '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '!' or '|')
            {
                builder.Append(c switch
                {
                    '&' => "&amp;", '<' => "&lt;", '>' => "&gt;",
                    '"' => "&quot;", '\'' => "&#39;", _ => "\\" + c
                });
            }
            else builder.Append(c);
        }
        return builder.ToString();
    }

    private static string Truncate(string text, int limit)
    {
        if (limit <= 0) return string.Empty;
        if (text.Length <= limit) return text;
        int end = limit;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end];
    }
}