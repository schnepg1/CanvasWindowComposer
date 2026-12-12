using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Ai;

public enum ChatBlockKind
{
    Paragraph,
    Code,
    Heading,
    List,
    Table,
    Quote,
    Rule
}

/// <summary>One run of inline text. A link carries its href; the view decides how to open it.</summary>
public sealed record ChatInlineSpan(
    string Text,
    bool IsCode,
    bool IsBold = false,
    bool IsItalic = false,
    string? LinkHref = null);

public sealed record ChatTableRow(IReadOnlyList<ChatInlineSpan> Cells);

public sealed record ChatTable(IReadOnlyList<ChatInlineSpan> Header, IReadOnlyList<ChatTableRow> Rows);

public sealed record ChatBlock(
    ChatBlockKind Kind,
    string Text,
    string? Language = null,
    IReadOnlyList<ChatInlineSpan>? Inlines = null,
    int HeadingLevel = 0,
    bool Ordered = false,
    int Depth = 0,
    int ListNumber = 0,
    ChatTable? Table = null);

/// <summary>What ended a block. Only a blank line or a fence is a stable boundary.</summary>
/// <remarks>
/// A paragraph or quote ended by a structural line (heading, list, table, rule) may absorb
/// that line again when the text shrinks, because the line can lose its role.
/// </remarks>
internal enum ChatBlockTerminator
{
    None = 0,
    BlankLine = 1,
    Fence = 2,
    Structural = 3
}

/// <summary>Where a parsed block sits in the source text, so an incremental parse can reuse it.</summary>
/// <remarks>
/// <see cref="Closed"/> is false when the text ended while the block could still grow.
/// <see cref="End"/> includes the line terminator of a closed block.
/// </remarks>
internal readonly record struct ChatBlockSpan(
    ChatBlock Block,
    int Start,
    int End,
    bool Closed,
    ChatBlockTerminator Terminator);

/// <summary>
/// Dependency-free transcript markup: paragraphs, headings, lists, quotes, rules, tables,
/// fenced code, inline code, emphasis and links. The parser is bounded and never throws on
/// malformed input; unbalanced syntax degrades to plain paragraph text.
/// </summary>
public static class ChatMarkdown
{
    internal const int MaximumBlocks = 4_000;
    internal const int MaximumTableColumns = 12;
    internal const int MaximumTableRows = 200;
    internal const int MaximumInlineSpans = 2_000;
    internal const int MaximumInlineLength = 16_384;
    private const int MaximumListDepth = 3;

    public static IReadOnlyList<ChatBlock> Parse(string? markdown)
    {
        var spans = ParseSpans(markdown);
        if (spans.Count == 0) return [];
        var blocks = new ChatBlock[spans.Count];
        for (int index = 0; index < spans.Count; index++) blocks[index] = spans[index].Block;
        return blocks;
    }

    /// <summary>
    /// Flattens the block model into the plain text the Copy actions write. Markup is
    /// removed, but code blocks keep their exact source text.
    /// </summary>
    public static string ToPlainText(IReadOnlyList<ChatBlock>? blocks)
    {
        if (blocks is null || blocks.Count == 0) return "";
        var output = new StringBuilder();
        ChatBlockKind? previous = null;
        foreach (var block in blocks)
        {
            if (output.Length > 0 && !(previous == ChatBlockKind.List && block.Kind == ChatBlockKind.List))
                output.Append("\n\n");
            else if (output.Length > 0)
                output.Append('\n');
            output.Append(BlockText(block));
            previous = block.Kind;
        }
        return output.ToString();
    }

    private static string BlockText(ChatBlock block) => block.Kind switch
    {
        ChatBlockKind.Code => block.Text,
        ChatBlockKind.Rule => "---",
        ChatBlockKind.Table when block.Table is { } table => TableText(table),
        ChatBlockKind.List => (block.Ordered ? block.ListNumber + ". " : "- ") + InlineText(block),
        ChatBlockKind.Quote => "> " + InlineText(block),
        _ => InlineText(block)
    };

    private static string TableText(ChatTable table)
    {
        var output = new StringBuilder();
        AppendRow(table.Header);
        foreach (var row in table.Rows)
        {
            output.Append('\n');
            AppendRow(row.Cells);
        }
        return output.ToString();

        void AppendRow(IReadOnlyList<ChatInlineSpan> cells)
        {
            for (int index = 0; index < cells.Count; index++)
            {
                if (index > 0) output.Append(" | ");
                output.Append(cells[index].Text);
            }
        }
    }

    internal static string InlineText(ChatBlock block)
    {
        if (block.Inlines is not { Count: > 0 } inlines) return block.Text;
        var text = new StringBuilder();
        foreach (var span in inlines) text.Append(span.Text);
        return text.ToString();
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
        var quote = new StringBuilder();
        int paragraphStart = -1;
        int paragraphEnd = -1;
        int quoteStart = -1;
        int quoteEnd = -1;
        int codeStart = -1;
        string? language = null;
        bool inCode = false;

        int position = startOffset;
        while (position < text.Length && spans.Count < MaximumBlocks)
        {
            int newline = text.IndexOf('\n', position);
            int lineEnd = newline < 0 ? text.Length : newline;
            bool closed = newline >= 0;
            string line = text[position..lineEnd];
            string trimmedStart = line.TrimStart();
            string trimmed = line.Trim();

            if (inCode)
            {
                if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
                {
                    AddCode(lineEnd, ChatBlockTerminator.Fence);
                    inCode = false;
                    language = null;
                }
                else
                {
                    code.Append(line).Append('\n');
                }
                position = lineEnd + 1;
                continue;
            }

            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph(ChatBlockTerminator.Fence);
                FlushQuote(ChatBlockTerminator.Fence);
                inCode = true;
                codeStart = position;
                code.Clear();
                language = trimmedStart.Length > 3 ? trimmedStart[3..].Trim() : null;
                if (language?.Length == 0) language = null;
                position = lineEnd + 1;
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushParagraph(ChatBlockTerminator.BlankLine);
                FlushQuote(ChatBlockTerminator.BlankLine);
                position = lineEnd + 1;
                continue;
            }

            if (TryHeading(trimmed, out int level, out string headingText))
            {
                FlushParagraph(ChatBlockTerminator.Structural);
                FlushQuote(ChatBlockTerminator.Structural);
                AddSingle(new ChatBlock(ChatBlockKind.Heading, headingText, null,
                    ParseInline(headingText), HeadingLevel: level), position, lineEnd, closed);
                position = lineEnd + 1;
                continue;
            }

            if (IsRule(trimmed))
            {
                FlushParagraph(ChatBlockTerminator.Structural);
                FlushQuote(ChatBlockTerminator.Structural);
                AddSingle(new ChatBlock(ChatBlockKind.Rule, ""), position, lineEnd, closed);
                position = lineEnd + 1;
                continue;
            }

            if (IsQuoteLine(trimmedStart))
            {
                FlushParagraph(ChatBlockTerminator.Structural);
                if (quoteStart < 0) quoteStart = position;
                quote.Append(trimmedStart.Length > 1 ? trimmedStart[1..].TrimStart(' ') : "").Append('\n');
                quoteEnd = lineEnd;
                position = lineEnd + 1;
                continue;
            }

            if (TryTable(text, position, lineEnd, trimmed, out var table, out int tableEnd, out bool tableClosed))
            {
                FlushParagraph(ChatBlockTerminator.Structural);
                FlushQuote(ChatBlockTerminator.Structural);
                AddSingle(new ChatBlock(ChatBlockKind.Table, "", null, null, Table: table), position, tableEnd, tableClosed);
                position = tableEnd + 1;
                continue;
            }

            if (TryListItem(line, out bool ordered, out int depth, out int number, out string itemText))
            {
                FlushParagraph(ChatBlockTerminator.Structural);
                FlushQuote(ChatBlockTerminator.Structural);
                AddSingle(new ChatBlock(ChatBlockKind.List, itemText, null, ParseInline(itemText),
                    Ordered: ordered, Depth: depth, ListNumber: number), position, lineEnd, closed);
                position = lineEnd + 1;
                continue;
            }

            FlushQuote(ChatBlockTerminator.Structural);
            if (paragraphStart < 0) paragraphStart = position;
            paragraph.Append(line).Append('\n');
            paragraphEnd = lineEnd;
            position = lineEnd + 1;
        }

        if (inCode) AddCode(text.Length, ChatBlockTerminator.None);
        FlushParagraph(ChatBlockTerminator.None);
        FlushQuote(ChatBlockTerminator.None);
        return spans;

        void AddSingle(ChatBlock block, int start, int end, bool closed)
        {
            if (spans.Count >= MaximumBlocks) return;
            var terminator = closed ? ChatBlockTerminator.Structural : ChatBlockTerminator.None;
            spans.Add(new ChatBlockSpan(block, start,
                closed && end < text.Length ? end + 1 : end, closed, terminator));
        }

        void AddCode(int lineEnd, ChatBlockTerminator terminator)
        {
            if (spans.Count >= MaximumBlocks) return;
            bool closed = terminator != ChatBlockTerminator.None;
            string body = code.ToString().TrimEnd('\n');
            code.Clear();
            int end = closed && lineEnd < text.Length ? lineEnd + 1 : lineEnd;
            spans.Add(new ChatBlockSpan(new ChatBlock(ChatBlockKind.Code, body, language),
                codeStart < 0 ? 0 : codeStart, Math.Max(end, 0), closed, terminator));
            codeStart = -1;
        }

        void FlushParagraph(ChatBlockTerminator terminator)
        {
            if (paragraph.Length == 0) return;
            bool closed = terminator != ChatBlockTerminator.None;
            string body = paragraph.ToString().TrimEnd('\n');
            int start = paragraphStart < 0 ? 0 : paragraphStart;
            int contentEnd = paragraphEnd < 0 ? start + body.Length : paragraphEnd;
            paragraph.Clear();
            paragraphStart = -1;
            paragraphEnd = -1;
            if (body.Length == 0) return;
            if (spans.Count >= MaximumBlocks) return;
            int end = closed && contentEnd < text.Length ? contentEnd + 1 : contentEnd;
            spans.Add(new ChatBlockSpan(
                new ChatBlock(ChatBlockKind.Paragraph, body, null, ParseInline(body)),
                start, end, closed, terminator));
        }

        void FlushQuote(ChatBlockTerminator terminator)
        {
            if (quote.Length == 0) return;
            bool closed = terminator != ChatBlockTerminator.None;
            string body = quote.ToString().TrimEnd('\n');
            int start = quoteStart < 0 ? 0 : quoteStart;
            int contentEnd = quoteEnd < 0 ? start + body.Length : quoteEnd;
            quote.Clear();
            quoteStart = -1;
            quoteEnd = -1;
            if (body.Length == 0) return;
            if (spans.Count >= MaximumBlocks) return;
            int end = closed && contentEnd < text.Length ? contentEnd + 1 : contentEnd;
            spans.Add(new ChatBlockSpan(
                new ChatBlock(ChatBlockKind.Quote, body, null, ParseInline(body)),
                start, end, closed, terminator));
        }
    }

    private static bool TryHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        text = "";
        int index = 0;
        while (index < trimmed.Length && index < 6 && trimmed[index] == '#') index++;
        if (index == 0) return false;
        if (index >= trimmed.Length || trimmed[index] != ' ') return false;
        level = index;
        text = trimmed[(index + 1)..].Trim();
        return text.Length > 0;
    }

    private static bool IsRule(string trimmed)
    {
        if (trimmed.Length < 3) return false;
        char marker = trimmed[0];
        if (marker is not ('-' or '*' or '_')) return false;
        int count = 0;
        foreach (char c in trimmed)
        {
            if (c == marker) count++;
            else if (c != ' ') return false;
        }
        return count >= 3;
    }

    private static bool IsQuoteLine(string trimmedStart) =>
        trimmedStart.Length > 0 && trimmedStart[0] == '>';

    private static bool TryListItem(string line, out bool ordered, out int depth, out int number, out string text)
    {
        ordered = false;
        depth = 0;
        number = 0;
        text = "";
        int indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent++;
        depth = Math.Min(MaximumListDepth, indent / 2);
        if (indent >= line.Length) return false;

        char marker = line[indent];
        if (marker is '-' or '*' or '+')
        {
            if (indent + 1 >= line.Length || line[indent + 1] != ' ') return false;
            string body = line[(indent + 2)..].Trim();
            if (body.Length == 0) return false;
            text = body;
            return true;
        }

        int digits = indent;
        while (digits < line.Length && char.IsAsciiDigit(line[digits])) digits++;
        if (digits == indent || digits - indent > 3) return false;
        if (digits + 1 >= line.Length || (line[digits] != '.' && line[digits] != ')') || line[digits + 1] != ' ')
            return false;
        if (!int.TryParse(line[indent..digits], out number)) number = 0;
        string orderedBody = line[(digits + 2)..].Trim();
        if (orderedBody.Length == 0) return false;
        ordered = true;
        text = orderedBody;
        return true;
    }

    private static bool TryTable(string text, int position, int lineEnd, string line,
        out ChatTable table, out int tableEnd, out bool tableClosed)
    {
        table = null!;
        tableEnd = lineEnd;
        tableClosed = false;
        if (!line.Contains('|')) return false;
        if (lineEnd >= text.Length) return false;

        int separatorStart = lineEnd + 1;
        int separatorEnd = text.IndexOf('\n', separatorStart);
        if (separatorEnd < 0) separatorEnd = text.Length;
        if (!IsTableSeparator(text[separatorStart..separatorEnd])) return false;

        var header = SplitRow(line);
        if (header.Count == 0) return false;

        var rows = new List<ChatTableRow>();
        int cursor = separatorEnd < text.Length ? separatorEnd + 1 : text.Length;
        tableEnd = separatorEnd;
        tableClosed = false;
        while (cursor < text.Length && rows.Count < MaximumTableRows)
        {
            int rowEnd = text.IndexOf('\n', cursor);
            if (rowEnd < 0) rowEnd = text.Length;
            string rowLine = text[cursor..rowEnd];
            if (rowLine.Trim().Length == 0 || !rowLine.Contains('|'))
            {
                // A real line ended the table, so no further row can extend it.
                tableClosed = true;
                break;
            }
            var cells = SplitRow(rowLine);
            if (cells.Count == 0)
            {
                tableClosed = true;
                break;
            }
            while (cells.Count < header.Count) cells.Add(new ChatInlineSpan("", false));
            if (cells.Count > header.Count) cells.RemoveRange(header.Count, cells.Count - header.Count);
            rows.Add(new ChatTableRow(cells));
            tableEnd = rowEnd;
            cursor = rowEnd + 1;
        }
        // A table that stops at the end of the text can still grow with the next delta.
        if (cursor >= text.Length) tableClosed = false;
        if (rows.Count >= MaximumTableRows) tableClosed = true;

        table = new ChatTable(header, rows);
        return true;
    }

    private static bool IsTableSeparator(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length < 3) return false;
        int dashes = 0;
        foreach (char c in trimmed)
        {
            if (c == '-') dashes++;
            else if (c is not ('|' or ':' or ' ')) return false;
        }
        return dashes >= 1;
    }

    private static List<ChatInlineSpan> SplitRow(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];
        var cells = new List<ChatInlineSpan>();
        foreach (var cell in trimmed.Split('|'))
        {
            if (cells.Count >= MaximumTableColumns) break;
            string value = cell.Trim();
            cells.Add(new ChatInlineSpan(value, false));
        }
        // Table cells carry markup-free text: the table is a layout grid, not rich text.
        return cells;
    }

    private static IReadOnlyList<ChatInlineSpan> ParseInline(string text)
    {
        var spans = new List<ChatInlineSpan>();
        if (text.Length == 0) return [new ChatInlineSpan("", false)];
        if (text.Length > MaximumInlineLength) return [new ChatInlineSpan(text, false)];
        ParseInlineRange(text, 0, text.Length, spans, bold: false, italic: false, depth: 0);
        return spans.Count == 0 ? [new ChatInlineSpan(text, false)] : spans;
    }

    private static void ParseInlineRange(string text, int start, int end, List<ChatInlineSpan> spans,
        bool bold, bool italic, int depth)
    {
        var plain = new StringBuilder();
        if (depth > 4 || start >= end) return;

        int index = start;
        while (index < end)
        {
            if (spans.Count >= MaximumInlineSpans)
            {
                plain.Append(text[index..end]);
                break;
            }

            char current = text[index];
            if (current == '`')
            {
                int close = text.IndexOf('`', index + 1);
                if (close > index + 1 && close < end)
                {
                    AddPlain(spans, plain.ToString(), bold, italic);
                    plain.Clear();
                    spans.Add(new ChatInlineSpan(text[(index + 1)..close], true, bold, italic));
                    index = close + 1;
                    continue;
                }
                plain.Append(current);
                index++;
                continue;
            }

            if (current is '*' or '_')
            {
                bool isBold = index + 1 < end && text[index + 1] == current;
                int markerLength = isBold ? 2 : 1;
                string marker = new(current, markerLength);
                // A single underscore inside a word is part of the word, not emphasis.
                bool insideWord = current == '_' && index > 0 && char.IsLetterOrDigit(text[index - 1]);
                int close = insideWord
                    ? -1
                    : text.IndexOf(marker, index + markerLength, StringComparison.Ordinal);
                if (close > index + markerLength && close < end)
                {
                    AddPlain(spans, plain.ToString(), bold, italic);
                    plain.Clear();
                    ParseInlineRange(text, index + markerLength, close, spans,
                        bold || isBold, italic || !isBold, depth + 1);
                    index = close + markerLength;
                    continue;
                }
                // Unbalanced markers stay literal; a doubled marker is not split into two.
                plain.Append(marker);
                index += markerLength;
                continue;
            }

            if (current == '[')
            {
                int labelEnd = text.IndexOf(']', index + 1);
                if (labelEnd > 0 && labelEnd + 1 < end && text[labelEnd + 1] == '(')
                {
                    int hrefEnd = text.IndexOf(')', labelEnd + 2);
                    if (hrefEnd > labelEnd + 2 && hrefEnd < end)
                    {
                        string href = text[(labelEnd + 2)..hrefEnd].Trim();
                        if (IsSafeLink(href))
                        {
                            AddPlain(spans, plain.ToString(), bold, italic);
                            plain.Clear();
                            // The label can carry emphasis, so parse it and tag every span.
                            var label = new List<ChatInlineSpan>();
                            ParseInlineRange(text, index + 1, labelEnd, label, bold, italic, depth + 1);
                            if (label.Count == 0)
                                label.Add(new ChatInlineSpan(text[(index + 1)..labelEnd], false, bold, italic));
                            foreach (var labelSpan in label) spans.Add(labelSpan with { LinkHref = href });
                            index = hrefEnd + 1;
                            continue;
                        }
                    }
                }
                plain.Append(current);
                index++;
                continue;
            }

            plain.Append(current);
            index++;
        }

        AddPlain(spans, plain.ToString(), bold, italic);
    }

    /// <summary>
    /// Only web and mail links are offered; anything else, and any href with whitespace that
    /// <see cref="Uri.TryCreate(string?, UriKind, out Uri)"/> would accept but the click could
    /// not follow, stays plain text.
    /// </summary>
    private static bool IsSafeLink(string href)
    {
        if (href.Length == 0) return false;
        foreach (char c in href)
        {
            if (char.IsWhiteSpace(c)) return false;
        }
        return href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddPlain(List<ChatInlineSpan> spans, string text, bool bold, bool italic)
    {
        if (text.Length == 0) return;
        if (spans.Count > 0 && spans[^1] is { IsCode: false, LinkHref: null } previous
            && previous.IsBold == bold && previous.IsItalic == italic)
        {
            spans[^1] = previous with { Text = previous.Text + text };
            return;
        }
        spans.Add(new ChatInlineSpan(text, false, bold, italic));
    }
}
