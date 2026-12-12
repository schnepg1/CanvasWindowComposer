using CanvasDesktop.Ai;

namespace CanvasDesktop.Tests;

public class ChatIncrementalMarkdownTests
{
    [Fact]
    public void AppendingToAnOpenParagraphReparsesOneBlock()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "First paragraph.");
        Assert.Equal(1, first.RebuiltBlocks);

        var second = ChatIncrementalMarkdown.Parse(first, "First paragraph. More text.");

        Assert.Equal(1, second.RebuiltBlocks);
        Assert.Equal("First paragraph. More text.", Assert.Single(second.Blocks).Text);
    }

    [Fact]
    public void AppendingACompletedParagraphKeepsTheLeadingBlockInstance()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Alpha\n\nBeta\n");
        Assert.Equal(2, first.RebuiltBlocks);

        var second = ChatIncrementalMarkdown.Parse(first, "Alpha\n\nBeta\n\nGamma\n");

        // The trailing block of the old text may still be streaming, so it and the new
        // block are parsed again; the closed leading block is reused.
        Assert.Equal(2, second.RebuiltBlocks);
        Assert.Equal(3, second.Blocks.Count);
        Assert.Same(first.Blocks[0], second.Blocks[0]);
        Assert.Equal("Gamma", second.Blocks[2].Text);
        AssertMatchesFullParse(second);
    }

    [Fact]
    public void ChangingAnEarlierBlockInvalidatesFromThatBlockOnward()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Alpha\n\nBeta\n\nGamma\n");

        var second = ChatIncrementalMarkdown.Parse(first, "Alpha\n\nBeta two\n\nGamma\n");

        Assert.Same(first.Blocks[0], second.Blocks[0]);
        Assert.NotSame(first.Blocks[1], second.Blocks[1]);
        Assert.Equal("Beta two", second.Blocks[1].Text);
        Assert.Equal("Gamma", second.Blocks[2].Text);
        Assert.Equal(2, second.RebuiltBlocks);
        AssertMatchesFullParse(second);
    }

    [Fact]
    public void ClosingACodeFenceReplacesTheOpenBlock()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Intro\n\n```cs\nvar x = 1;\n");
        Assert.Equal(2, first.Blocks.Count);
        Assert.Equal(ChatBlockKind.Code, first.Blocks[1].Kind);
        Assert.Equal("cs", first.Blocks[1].Language);

        var second = ChatIncrementalMarkdown.Parse(first, "Intro\n\n```cs\nvar x = 1;\n```\n");

        Assert.Same(first.Blocks[0], second.Blocks[0]);
        Assert.Equal(1, second.RebuiltBlocks);
        Assert.Equal("var x = 1;", second.Blocks[1].Text);
        AssertMatchesFullParse(second);
    }

    [Fact]
    public void StreamingParagraphIntoAFenceNeverReusesAStaleParagraph()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Alpha\nBeta");

        var second = ChatIncrementalMarkdown.Parse(first, "Alpha\nBeta\n\n```json\n{}\n```\n");

        Assert.Equal(2, second.Blocks.Count);
        Assert.Equal(ChatBlockKind.Code, second.Blocks[1].Kind);
        AssertMatchesFullParse(second);
    }

    [Fact]
    public void LoweringTheTextInvalidatesTheTrailingBlocks()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Alpha\n\nBeta\n\nGamma");

        var second = ChatIncrementalMarkdown.Parse(first, "Alpha\n");

        Assert.Single(second.Blocks);
        AssertMatchesFullParse(second);
    }

    [Fact]
    public void NullAndEmptyTextProduceNoBlocks()
    {
        var empty = ChatIncrementalMarkdown.Parse(null, null);
        Assert.Empty(empty.Blocks);
        Assert.Equal(0, empty.RebuiltBlocks);

        var stillEmpty = ChatIncrementalMarkdown.Parse(empty, null);
        Assert.Empty(stillEmpty.Blocks);
    }

    [Fact]
    public void RepeatingTheSameTextDoesNotRebuild()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Alpha\n\nBeta\n");

        var second = ChatIncrementalMarkdown.Parse(first, "Alpha\n\nBeta\n");

        Assert.Same(first, second);
        Assert.Same(first.Blocks[0], second.Blocks[0]);
    }

    [Theory]
    [MemberData(nameof(Transcripts))]
    public void IncrementalOutputMatchesAFullParseForEveryStep(string transcript)
    {
        ChatMarkdownSnapshot? snapshot = null;
        for (int length = 1; length <= transcript.Length; length++)
        {
            snapshot = ChatIncrementalMarkdown.Parse(snapshot, transcript[..length]);
            AssertMatchesFullParse(snapshot);
            Assert.True(snapshot.RebuiltBlocks <= snapshot.Blocks.Count);
        }
    }

    public static TheoryData<string> Transcripts() => new()
    {
        "Sure. Here is the plan:\n\n1. Read the diff\n2. Run the tests\n\nUse `dotnet build` first.\n",
        "Intro line\n\n```csharp\nvar parser = new Parser();\nparser.Run();\n```\n\nDone.",
        "Status: **running**\n\n- first step\n- second step\n\n> quoted note\n\nFinal answer.\n",
        "Intro\n\n| Name | Value |\n| --- | --- |\n| a | 1 |\n\n## Done\n\n---\n"
    };

    [Fact]
    public void ShrinkingATableHeaderBackIntoAParagraphMatchesAFullParse()
    {
        const string expanded = "ax#`h]* h# hx# h\n| a |\n| -";
        const string shrunk = "ax#`h]* h# hx# h\n| a";

        var snapshot = ChatIncrementalMarkdown.Parse(null, expanded);
        snapshot = ChatIncrementalMarkdown.Parse(snapshot, shrunk);

        Assert.Equal(ChatBlockKind.Paragraph, Assert.Single(snapshot.Blocks).Kind);
        AssertMatchesFullParse(snapshot);
    }

    [Fact]
    public void AStructuralTerminatorIsReparsedInsteadOfReused()
    {
        var first = ChatIncrementalMarkdown.Parse(null, "Alpha\n# Heading");
        Assert.Equal(2, first.Blocks.Count);

        // The heading loses its role, so the paragraph before it must absorb the line again.
        var second = ChatIncrementalMarkdown.Parse(first, "Alpha\n#Heading");

        Assert.Equal(ChatBlockKind.Paragraph, Assert.Single(second.Blocks).Kind);
        Assert.Equal(1, second.RebuiltBlocks);
        AssertMatchesFullParse(second);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void FuzzedMutationsAlwaysMatchAFullParse(int seed)
    {
        var random = new Random(seed);
        string text = FuzzSeeds[seed % FuzzSeeds.Length];
        var snapshot = ChatIncrementalMarkdown.Parse(null, text);
        AssertMatchesFullParse(snapshot);

        for (int step = 0; step < 200; step++)
        {
            text = Mutate(text, random);
            snapshot = ChatIncrementalMarkdown.Parse(snapshot, text);
            AssertMatchesFullParse(snapshot, $"seed {seed} step {step}");
            Assert.True(snapshot.RebuiltBlocks <= snapshot.Blocks.Count);
        }
    }

    private static readonly string[] FuzzSeeds =
    [
        "Alpha\n\nBeta\n\nGamma",
        "Intro\n\n| Name | Value |\n| --- | --- |\n| a | 1 |\n\n## Done",
        "# Title\n\n- one\n- two\n\n> quote\n\n---\n\ntail",
        "```cs\nvar x = 1;\n```\n\nafter",
        "alpha\n| a |\n| - |\n| 1 |",
        "**bold** and `code` and [link](https://example.com)\nline two"
    ];

    private static readonly string[] Fragments =
    [
        "a", "b", " ", "\n", "\n\n", "#", "# h\n", "## h\n", "- i\n", "1. i\n",
        "> q\n", "---\n", "```\n", "```cs\n", "| a |\n", "| - |\n", "| 1 |\n",
        "**b**", "*i*", "`c`", "[l](https://e)", "text\n", "|", "-", "| -", "_x_"
    ];

    private static string Mutate(string text, Random random)
    {
        switch (random.Next(4))
        {
            case 0:
            {
                int at = random.Next(text.Length + 1);
                return text[..at] + Fragments[random.Next(Fragments.Length)] + text[at..];
            }
            case 1:
            {
                if (text.Length == 0) return Fragments[random.Next(Fragments.Length)];
                int start = random.Next(text.Length);
                int length = Math.Min(1 + random.Next(6), text.Length - start);
                return text.Remove(start, length);
            }
            case 2:
            {
                if (text.Length == 0) return Fragments[random.Next(Fragments.Length)];
                int start = random.Next(text.Length);
                int length = Math.Min(1 + random.Next(4), text.Length - start);
                return text[..start] + Fragments[random.Next(Fragments.Length)] + text[(start + length)..];
            }
            default:
                return text[..random.Next(text.Length + 1)];
        }
    }

    private static void AssertMatchesFullParse(ChatMarkdownSnapshot snapshot, string? context = null)
    {
        var expected = ChatMarkdown.Parse(snapshot.Text);
        bool same = expected.Count == snapshot.Blocks.Count;
        if (same)
        {
            for (int index = 0; index < expected.Count; index++)
            {
                if (BlockEquals(expected[index], snapshot.Blocks[index])) continue;
                same = false;
                break;
            }
        }
        if (same) return;
        Assert.Fail($"{context} text: {Escape(snapshot.Text)}\n"
            + $"full ({expected.Count}): {Describe(expected)}\n"
            + $"incremental ({snapshot.Blocks.Count}): {Describe(snapshot.Blocks)}");
    }

    private static bool BlockEquals(ChatBlock expected, ChatBlock actual)
    {
        if (expected.Kind != actual.Kind || expected.Text != actual.Text
            || expected.Language != actual.Language || expected.HeadingLevel != actual.HeadingLevel
            || expected.Ordered != actual.Ordered || expected.Depth != actual.Depth
            || expected.ListNumber != actual.ListNumber) return false;
        if (expected.Table?.Header.Count != actual.Table?.Header.Count) return false;
        if (expected.Table?.Rows.Count != actual.Table?.Rows.Count) return false;
        if (expected.Inlines is not { } expectedInlines) return true;
        if (actual.Inlines is not { } actualInlines) return false;
        return string.Concat(expectedInlines.Select(span => span.Text))
            == string.Concat(actualInlines.Select(span => span.Text));
    }

    private static string Describe(IReadOnlyList<ChatBlock> blocks) =>
        string.Join(" | ", blocks.Select(block => $"{block.Kind}:{Escape(block.Text)}"));

    private static string Escape(string value) => value.Replace("\n", "\\n");
}
