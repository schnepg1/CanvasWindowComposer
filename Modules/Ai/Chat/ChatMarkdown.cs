using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Ai;

public enum ChatBlockKind
{
    Paragraph,
    Code
}

public sealed record ChatInlineSpan(string Text, bool IsCode);

public sealed record ChatBlock(
    ChatBlockKind Kind,
    string Text,
    string? Language = null,
    IReadOnlyList<ChatInlineSpan>? Inlines = null);

/// <summary>
/// Minimal transcript markup: fenced code blocks, inline code spans and line breaks.
/// No HTML, links or third-party Markdown is parsed.
/// </summary>
public static class ChatMarkdown
{
    public static IReadOnlyList<ChatBlock> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return [];
        var blocks = new List<ChatBlock>();
        var paragraph = new StringBuilder();
        var code = new StringBuilder();
        string? language = null;
        bool inCode = false;

        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    FlushParagraph();
                    inCode = true;
                    language = trimmed.Length > 3 ? trimmed[3..].Trim() : null;
                    code.Clear();
                }
                else
                {
                    blocks.Add(new ChatBlock(ChatBlockKind.Code, code.ToString().TrimEnd('\n'), language));
                    inCode = false;
                    language = null;
                }
                continue;
            }

            if (inCode) code.Append(line).Append('\n');
            else paragraph.Append(line).Append('\n');
        }

        if (inCode) blocks.Add(new ChatBlock(ChatBlockKind.Code, code.ToString().TrimEnd('\n'), language));
        FlushParagraph();
        return blocks;

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            string text = paragraph.ToString().TrimEnd('\n');
            paragraph.Clear();
            if (text.Length == 0) return;
            blocks.Add(new ChatBlock(ChatBlockKind.Paragraph, text, null, ParseInline(text)));
        }
    }

    private static IReadOnlyList<ChatInlineSpan> ParseInline(string text)
    {
        var spans = new List<ChatInlineSpan>();
        int index = 0;
        while (index < text.Length)
        {
            int start = text.IndexOf('`', index);
            if (start < 0)
            {
                spans.Add(new ChatInlineSpan(text[index..], false));
                break;
            }
            if (start > index) spans.Add(new ChatInlineSpan(text[index..start], false));
            int end = text.IndexOf('`', start + 1);
            if (end < 0)
            {
                spans.Add(new ChatInlineSpan(text[start..], false));
                break;
            }
            spans.Add(new ChatInlineSpan(text[(start + 1)..end], true));
            index = end + 1;
        }
        return spans;
    }
}
