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
/// Where a parsed block sits in the source text, so an incremental parse can reuse it.
/// <see cref="Closed"/> is false when the text ended while the block was still open.
/// </summary>
internal readonly record struct ChatBlockSpan(ChatBlock Block, int Start, int End, bool Closed);

/// <summary>
/// Minimal transcript markup: fenced code blocks, inline code spans and paragraphs.
/// No HTML, links or third-party Markdown is parsed. The parser is bounded and never
/// throws on malformed input; it stops once <see cref="MaximumBlocks"/> is reached.
/// </summary>
public static class ChatMarkdown
{
    internal const int MaximumBlocks = 4_000;

    public static IReadOnlyList<ChatBlock> Parse(string? markdown)
    {
        var spans = ParseSpans(markdown);
        if (spans.Count == 0) return [];
        var blocks = new ChatBlock[spans.Count];
        for (int index = 0; index < spans.Count; index++) blocks[index] = spans[index].Block;
        return blocks;
    }

    /// <summary>
    /// Parses <paramref name="markdown"/> into blocks with their source spans. When
    /// <paramref name="startOffset"/> is above zero the text must already be normalized
    /// (LF line endings), so spans stay valid for the caller's buffer.
    /// </summary>
    internal static List<ChatBlockSpan> ParseSpans(string? markdown, int startOffset = 0)
    {
        var spans = new List<ChatBlockSpan>();
        if (string.IsNullOrEmpty(markdown)) return spans;
        string text = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        if (startOffset < 0) startOffset = 0;
        if (startOffset >= text.Length) return spans;

        var paragraph = new StringBuilder();
        var code = new StringBuilder();
        int paragraphStart = -1;
        int paragraphEnd = -1;
        int codeStart = -1;
        string? language = null;
        bool inCode = false;

        int position = startOffset;
        while (position <= text.Length)
        {
            // A trailing line feed must not read as a blank line: that would close the last
            // paragraph and break block reuse for a plain streaming append.
            if (position >= text.Length) break;
            int newline = text.IndexOf('\n', position);
            int lineEnd = newline < 0 ? text.Length : newline;
            string line = text[position..lineEnd];
            string trimmedStart = line.TrimStart();

            if (inCode)
            {
                if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
                {
                    AddCode(lineEnd, closed: true);
                    inCode = false;
                    language = null;
                }
                else
                {
                    code.Append(line).Append('\n');
                }
            }
            else if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph(closed: true);
                inCode = true;
                codeStart = position;
                code.Clear();
                language = trimmedStart.Length > 3 ? trimmedStart[3..].Trim() : null;
                if (language?.Length == 0) language = null;
            }
            else if (line.Trim().Length == 0)
            {
                FlushParagraph(closed: true);
            }
            else
            {
                if (paragraphStart < 0) paragraphStart = position;
                paragraph.Append(line).Append('\n');
                paragraphEnd = lineEnd;
            }

            if (newline < 0) break;
            position = newline + 1;
        }

        if (inCode) AddCode(text.Length, closed: false);
        FlushParagraph(closed: false);
        return spans;

        void AddCode(int lineEnd, bool closed)
        {
            if (spans.Count >= MaximumBlocks) return;
            string body = code.ToString().TrimEnd('\n');
            code.Clear();
            int end = closed && lineEnd < text.Length ? lineEnd + 1 : lineEnd;
            spans.Add(new ChatBlockSpan(new ChatBlock(ChatBlockKind.Code, body, language),
                codeStart < 0 ? 0 : codeStart, Math.Max(end, 0), closed));
            codeStart = -1;
        }

        void FlushParagraph(bool closed)
        {
            if (paragraph.Length == 0) return;
            string body = paragraph.ToString().TrimEnd('\n');
            int start = paragraphStart < 0 ? 0 : paragraphStart;
            int contentEnd = paragraphEnd < 0 ? start + body.Length : paragraphEnd;
            int end = closed && contentEnd < text.Length ? contentEnd + 1 : contentEnd;
            paragraph.Clear();
            paragraphStart = -1;
            paragraphEnd = -1;
            if (body.Length == 0) return;
            if (spans.Count >= MaximumBlocks) return;
            spans.Add(new ChatBlockSpan(
                new ChatBlock(ChatBlockKind.Paragraph, body, null, ParseInline(body)), start, end, closed));
        }
    }

    /// <summary>
    /// Flattens the block model into the plain text the Copy actions write. Markup is
    /// removed, but code blocks keep their exact source text.
    /// </summary>
    public static string ToPlainText(IReadOnlyList<ChatBlock>? blocks)
    {
        if (blocks is null || blocks.Count == 0) return "";
        var output = new StringBuilder();
        foreach (var block in blocks)
        {
            if (output.Length > 0) output.Append("\n\n");
            output.Append(block.Kind == ChatBlockKind.Code ? block.Text : InlineText(block));
        }
        return output.ToString();
    }

    internal static string InlineText(ChatBlock block)
    {
        if (block.Inlines is not { Count: > 0 } inlines) return block.Text;
        var text = new StringBuilder();
        foreach (var span in inlines) text.Append(span.Text);
        return text.ToString();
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
