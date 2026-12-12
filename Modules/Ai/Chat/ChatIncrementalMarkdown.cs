using System;
using System.Collections.Generic;

namespace CanvasDesktop.Ai;

/// <summary>
/// One parsed transcript text plus the block list it produced. The snapshot keeps the
/// normalized text, each block's source span, whether the block was closed and what ended
/// it, so the next delta can reuse the completed blocks instead of parsing the whole text.
/// </summary>
public sealed class ChatMarkdownSnapshot
{
    internal ChatMarkdownSnapshot(string text, IReadOnlyList<ChatBlock> blocks,
        int[] starts, int[] ends, bool[] closed, ChatBlockTerminator[] terminators, int rebuiltBlocks)
    {
        Text = text;
        Blocks = blocks;
        Starts = starts;
        Ends = ends;
        Closed = closed;
        Terminators = terminators;
        RebuiltBlocks = rebuiltBlocks;
    }

    /// <summary>The normalized (LF only) text this snapshot was parsed from.</summary>
    public string Text { get; }

    public IReadOnlyList<ChatBlock> Blocks { get; }

    /// <summary>Number of blocks the last <see cref="ChatIncrementalMarkdown.Parse"/> call produced.</summary>
    public int RebuiltBlocks { get; }

    internal int[] Starts { get; }

    internal int[] Ends { get; }

    internal bool[] Closed { get; }

    internal ChatBlockTerminator[] Terminators { get; }
}

/// <summary>
/// Append-only Markdown parser for streaming transcript entries. A delta reuses every
/// closed leading block whose terminator is stable and re-parses only the text from the
/// first unsafe or changed block onward, so the result always equals a full parse and a
/// 120 ms tick never re-parses a closed block.
/// </summary>
public static class ChatIncrementalMarkdown
{
    /// <summary>Parses <paramref name="text"/> and reuses the unchanged blocks of <paramref name="previous"/>.</summary>
    public static ChatMarkdownSnapshot Parse(ChatMarkdownSnapshot? previous, string? text)
    {
        string normalized = Normalize(text);
        // A refresh whose text did not change must not touch the parser at all: the pane
        // calls this on every 120 ms tick while an entry is streaming.
        if (previous is not null && previous.Text == normalized) return previous;

        if (previous is null || previous.Text.Length == 0) return Full(normalized);

        int prefix = CommonPrefixLength(previous.Text, normalized);
        int cut = LineStartAt(normalized, prefix);

        int firstInvalid = previous.Blocks.Count;
        for (int index = 0; index < previous.Blocks.Count; index++)
        {
            if (CanReuse(previous, index, cut)) continue;
            firstInvalid = index;
            break;
        }

        if (firstInvalid == 0) return Full(normalized);

        int fragmentStart = firstInvalid == previous.Blocks.Count
            ? cut
            : Math.Min(cut, previous.Starts[firstInvalid]);

        var spans = ChatMarkdown.ParseSpans(normalized, fragmentStart);
        int count = firstInvalid + spans.Count;
        var blocks = new List<ChatBlock>(count);
        var starts = new int[count];
        var ends = new int[count];
        var closed = new bool[count];
        var terminators = new ChatBlockTerminator[count];
        for (int index = 0; index < firstInvalid; index++)
        {
            blocks.Add(previous.Blocks[index]);
            starts[index] = previous.Starts[index];
            ends[index] = previous.Ends[index];
            closed[index] = previous.Closed[index];
            terminators[index] = previous.Terminators[index];
        }
        for (int index = 0; index < spans.Count; index++)
        {
            var span = spans[index];
            int target = firstInvalid + index;
            blocks.Add(span.Block);
            starts[target] = span.Start;
            ends[target] = span.End;
            closed[target] = span.Closed;
            terminators[target] = span.Terminator;
        }
        // The reused boundary was closed in the old text. It stays closed only when the new
        // text still has content after the terminator; otherwise it is the open tail now.
        if (firstInvalid > 0 && ends[firstInvalid - 1] >= normalized.Length)
        {
            closed[firstInvalid - 1] = false;
            terminators[firstInvalid - 1] = ChatBlockTerminator.None;
        }
        return new ChatMarkdownSnapshot(normalized, blocks, starts, ends, closed, terminators, spans.Count);
    }

    /// <summary>
    /// A block may be reused only when it is closed, it ends at or before the divergence, and
    /// its terminator is still a boundary in the new text. A blank line and a fence are always
    /// boundaries; a structural line is not, because it can lose its role when the text
    /// shrinks (a table header whose separator is removed, for example), and the preceding
    /// paragraph then has to absorb it again.
    /// </summary>
    private static bool CanReuse(ChatMarkdownSnapshot previous, int index, int cut)
    {
        // The strict comparison keeps the block's own terminator line inside the unchanged
        // prefix. With "<=" a blank line that the new text removed could still be reused.
        if (!previous.Closed[index] || previous.Ends[index] >= cut) return false;
        if (previous.Blocks[index].Kind is not (ChatBlockKind.Paragraph or ChatBlockKind.Quote)) return true;
        return previous.Terminators[index] is ChatBlockTerminator.BlankLine or ChatBlockTerminator.Fence;
    }

    private static ChatMarkdownSnapshot Full(string text)
    {
        var spans = ChatMarkdown.ParseSpans(text);
        var blocks = new ChatBlock[spans.Count];
        var starts = new int[spans.Count];
        var ends = new int[spans.Count];
        var closed = new bool[spans.Count];
        var terminators = new ChatBlockTerminator[spans.Count];
        for (int index = 0; index < spans.Count; index++)
        {
            blocks[index] = spans[index].Block;
            starts[index] = spans[index].Start;
            ends[index] = spans[index].End;
            closed[index] = spans[index].Closed;
            terminators[index] = spans[index].Terminator;
        }
        return new ChatMarkdownSnapshot(text, blocks, starts, ends, closed, terminators, spans.Count);
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        bool needsNormalize = false;
        foreach (char c in text)
        {
            if (c != '\r') continue;
            needsNormalize = true;
            break;
        }
        return needsNormalize ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;
    }

    private static int CommonPrefixLength(string left, string right)
    {
        int limit = Math.Min(left.Length, right.Length);
        int index = 0;
        while (index < limit && left[index] == right[index]) index++;
        return index;
    }

    /// <summary>The first character of the line that contains <paramref name="offset"/>.</summary>
    private static int LineStartAt(string text, int offset)
    {
        if (text.Length == 0) return 0;
        int capped = Math.Clamp(offset, 0, text.Length);
        if (capped == 0) return 0;
        int newline = text.LastIndexOf('\n', capped - 1);
        return newline < 0 ? 0 : newline + 1;
    }
}
