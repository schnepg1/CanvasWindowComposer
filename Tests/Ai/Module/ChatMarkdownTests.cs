using CanvasDesktop.Ai;

namespace CanvasDesktop.Tests;

public class ChatMarkdownTests
{
    [Fact]
    public void HeadingsCarryTheirLevel()
    {
        var blocks = ChatMarkdown.Parse("# Title\n\n### Smaller\n\n####### not a heading");

        Assert.Equal(ChatBlockKind.Heading, blocks[0].Kind);
        Assert.Equal(1, blocks[0].HeadingLevel);
        Assert.Equal("Title", blocks[0].Text);
        Assert.Equal(3, blocks[1].HeadingLevel);
        Assert.Equal("Smaller", blocks[1].Text);
        Assert.Equal(ChatBlockKind.Paragraph, blocks[2].Kind);
        Assert.Equal("####### not a heading", blocks[2].Text);
    }

    [Fact]
    public void ListItemsCarryOrderingNumberAndDepth()
    {
        var blocks = ChatMarkdown.Parse("- first\n  - nested\n\n1. one\n2. two");

        Assert.Equal(4, blocks.Count);
        Assert.All(blocks, block => Assert.Equal(ChatBlockKind.List, block.Kind));
        Assert.False(blocks[0].Ordered);
        Assert.Equal(0, blocks[0].Depth);
        Assert.Equal("nested", blocks[1].Text);
        Assert.Equal(1, blocks[1].Depth);
        Assert.True(blocks[2].Ordered);
        Assert.Equal(1, blocks[2].ListNumber);
        Assert.Equal(2, blocks[3].ListNumber);
    }

    [Fact]
    public void BoldItalicCodeAndLinkAreSpansThatRebuildTheText()
    {
        const string text = "**bold** and *italic* and `code` and [site](https://example.com)";

        var spans = Assert.Single(ChatMarkdown.Parse(text)).Inlines!;

        Assert.Contains(spans, span => span.Text == "bold" && span.IsBold);
        Assert.Contains(spans, span => span.Text == "italic" && span.IsItalic);
        Assert.Contains(spans, span => span.Text == "code" && span.IsCode);
        Assert.Contains(spans, span => span.Text == "site" && span.LinkHref == "https://example.com");
        Assert.Equal(text.Replace("**", "").Replace("*", "").Replace("`", "").Replace("[site](https://example.com)", "site"),
            string.Concat(spans.Select(span => span.Text)));
    }

    [Fact]
    public void LinkWithAnUnsafeSchemeStaysPlainText()
    {
        var spans = Assert.Single(ChatMarkdown.Parse("[click](javascript:alert(1))")).Inlines!;

        Assert.DoesNotContain(spans, span => span.LinkHref is not null);
        Assert.Equal("[click](javascript:alert(1))", string.Concat(spans.Select(span => span.Text)));
    }

    [Fact]
    public void LinkLabelKeepsItsEmphasis()
    {
        var spans = Assert.Single(ChatMarkdown.Parse("[**bold** label](https://example.com)")).Inlines!;

        Assert.Contains(spans, span => span.Text == "bold" && span.IsBold && span.LinkHref == "https://example.com");
        Assert.Contains(spans, span => span.Text == " label" && span.LinkHref == "https://example.com");
    }

    [Fact]
    public void LinkWithWhitespaceInTheHrefStaysPlainText()
    {
        var spans = Assert.Single(ChatMarkdown.Parse("[a](https://exa mple.com)")).Inlines!;

        Assert.DoesNotContain(spans, span => span.LinkHref is not null);
    }

    [Fact]
    public void UnbalancedSyntaxDegradesToParagraphText()
    {
        const string text = "**unclosed and *also and `tick";

        var block = Assert.Single(ChatMarkdown.Parse(text));

        Assert.Equal(ChatBlockKind.Paragraph, block.Kind);
        Assert.Equal(text, string.Concat(block.Inlines!.Select(span => span.Text)));
    }

    [Fact]
    public void TableKeepsHeaderAndRows()
    {
        var block = Assert.Single(ChatMarkdown.Parse("| Name | Value |\n| --- | --- |\n| a | 1 |\n| b | 2 |"));

        Assert.Equal(ChatBlockKind.Table, block.Kind);
        Assert.NotNull(block.Table);
        Assert.Equal(["Name", "Value"], block.Table!.Header.Select(cell => cell.Text));
        Assert.Equal(2, block.Table.Rows.Count);
        Assert.Equal(["b", "2"], block.Table.Rows[1].Cells.Select(cell => cell.Text));
    }

    [Fact]
    public void TableColumnsAreCapped()
    {
        string header = "| " + string.Join(" | ", Enumerable.Range(0, 20).Select(index => "c" + index)) + " |";
        string separator = "| " + string.Join(" | ", Enumerable.Range(0, 20).Select(_ => "---")) + " |";

        var block = Assert.Single(ChatMarkdown.Parse(header + "\n" + separator + "\n"));

        Assert.Equal(ChatMarkdown.MaximumTableColumns, block.Table!.Header.Count);
    }

    [Fact]
    public void QuoteLinesMergeIntoOneBlock()
    {
        var block = Assert.Single(ChatMarkdown.Parse("> first\n> second"));

        Assert.Equal(ChatBlockKind.Quote, block.Kind);
        Assert.Equal("first\nsecond", block.Text);
    }

    [Fact]
    public void HorizontalRuleIsItsOwnBlock()
    {
        var blocks = ChatMarkdown.Parse("above\n\n---\n\nbelow");

        Assert.Equal(3, blocks.Count);
        Assert.Equal(ChatBlockKind.Rule, blocks[1].Kind);
    }

    [Fact]
    public void MarkdownInsideACodeFenceStaysCode()
    {
        var block = Assert.Single(ChatMarkdown.Parse("```\n# not a heading\n- not a list\n```"));

        Assert.Equal(ChatBlockKind.Code, block.Kind);
        Assert.Equal("# not a heading\n- not a list", block.Text);
    }

    [Fact]
    public void MalformedInputNeverThrows()
    {
        foreach (var text in new[] { "```", "| a |", ">", "---", "*", "[]()", "[a](", "**", "#" })
        {
            var blocks = ChatMarkdown.Parse(text);
            Assert.NotNull(blocks);
        }
    }

    [Fact]
    public void ToPlainTextFlattensMarkupAndKeepsCode()
    {
        const string markdown = "## Plan\n\n- **one**\n- two\n\n> note\n\n```cs\nvar x = 1;\n```";

        string text = ChatMarkdown.ToPlainText(ChatMarkdown.Parse(markdown));

        Assert.Equal("Plan\n\n- one\n- two\n\n> note\n\nvar x = 1;", text);
    }
}
