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

    private static void AssertMatchesFullParse(ChatMarkdownSnapshot snapshot)
    {
        var expected = ChatMarkdown.Parse(snapshot.Text);
        Assert.Equal(expected.Count, snapshot.Blocks.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].Kind, snapshot.Blocks[index].Kind);
            Assert.Equal(expected[index].Text, snapshot.Blocks[index].Text);
            Assert.Equal(expected[index].Language, snapshot.Blocks[index].Language);
        }
    }
}
