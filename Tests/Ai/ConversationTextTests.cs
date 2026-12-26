using System;
using System.Linq;
using System.Text.Json;
using CanvasDesktop.Agent;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Checks the transcript rendering: the safe Markdown transcript, the extractive brief and
/// the provider part extraction that feeds them.
/// </summary>
public sealed class ConversationTextTests
{
    [Fact]
    public void MarkdownEscapesTitleAndSourceIndentsMultilineAndSkipsToolRoles()
    {
        string markdown = ConversationText.Markdown(
            "Title <b>& \"x\"",
            "Src <a>",
            [
                new ConversationLine("user", "line1\r\nline2"),
                new ConversationLine("tool", "ignored"),
            ]);

        Assert.Contains("# Title &lt;b&gt;&amp; &quot;x&quot;", markdown);
        Assert.Contains("*Source:* Src &lt;a&gt;", markdown);
        Assert.Contains("## User", markdown);
        Assert.Contains("    line1\n    line2", markdown);
        Assert.DoesNotContain("ignored", markdown);
        Assert.DoesNotContain("## tool", markdown);
    }

    [Fact]
    public void BriefOmitsDuplicateUserIgnoresSystemAndCutsBetweenSurrogateHalves()
    {
        string brief = ConversationText.Brief(
            [
                new ConversationLine("user", "\U0001F600 smile"),
                new ConversationLine("system", "sys note"),
                new ConversationLine("user", "\U0001F600 smile"),
            ],
            7);

        Assert.Equal("User: ", brief);
        Assert.Equal("User: hello · Assistant: world", ConversationText.Brief(
            [new("user", "hello"), new("system", "private"), new("user", "hello"),
             new("assistant", "world"), new("tool", "private")], 500));
    }

    [Fact]
    public void PartsIgnoresMalformedTypeToolThoughtFunctionCallAndReasoning()
    {
        using JsonDocument document = JsonDocument.Parse("""
            [
              {"type": "text", "text": "keep"},
              {"type": 42, "text": "bad"},
              {"type": "tool", "text": "tooled"},
              {"type": "text", "text": "mused", "thought": true},
              {"type": "text", "text": "called", "functionCall": {"name": "x"}},
              {"type": "text", "text": "why", "reasoning": "hmm"}
            ]
            """);

        Assert.Equal(new[] { "keep" }, ProviderText.Parts(document.RootElement).ToArray());
    }

    [Fact]
    public void PartsReturnsTextForStringArrayAndSingleObject()
    {
        using JsonDocument stringDoc = JsonDocument.Parse("\"plain\"");
        Assert.Equal(new[] { "plain" }, ProviderText.Parts(stringDoc.RootElement).ToArray());

        using JsonDocument arrayDoc = JsonDocument.Parse("""[{"type":"text","text":"a"},{"text":"b"}]""");
        Assert.Equal(new[] { "a", "b" }, ProviderText.Parts(arrayDoc.RootElement).ToArray());

        using JsonDocument objectDoc = JsonDocument.Parse("""{"text":"solo"}""");
        Assert.Equal(new[] { "solo" }, ProviderText.Parts(objectDoc.RootElement).ToArray());
    }
}
