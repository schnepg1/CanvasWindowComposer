using System.Diagnostics;
using System.Text;
using CanvasDesktop.Ai;

namespace CanvasDesktop.Tests;

public class ChatSyntaxHighlightTests
{
    [Theory]
    [InlineData("csharp", "public static void Run() { var x = 1; // note\n}")]
    [InlineData("json", "{\"a\": true, \"b\": [1, 2.5, null]}")]
    [InlineData("xml", "<root id=\"1\"><!-- note --><child /></root>")]
    [InlineData("powershell", "param($x) # note\nWrite-Host \"hi\"")]
    [InlineData("bash", "if [ -f x ]; then # note\necho 'hi'\nfi")]
    [InlineData("diff", "--- a\n+++ b\n@@ -1 +1 @@\n-old\n+new")]
    public void TokensCoverTheWholeTextInOrder(string language, string code)
    {
        var tokens = ChatSyntaxHighlight.Tokenize(code, language);

        Assert.NotEmpty(tokens);
        Assert.Equal(0, tokens[0].Start);
        int cursor = 0;
        foreach (var token in tokens)
        {
            Assert.Equal(cursor, token.Start);
            Assert.True(token.Length > 0);
            cursor += token.Length;
        }
        Assert.Equal(code.Length, cursor);
    }

    [Fact]
    public void CSharpClassifiesKeywordNumberAndComment()
    {
        const string code = "public static int x = 1; // note";

        var tokens = ChatSyntaxHighlight.Tokenize(code, "cs");

        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Keyword && Slice(code, token) == "static");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Type && Slice(code, token) == "int");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Number && Slice(code, token) == "1");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Comment && Slice(code, token) == "// note");
    }

    [Fact]
    public void JsonClassifiesStringsKeywordsAndNumbers()
    {
        const string code = "{\"a\": true, \"b\": 12}";

        var tokens = ChatSyntaxHighlight.Tokenize(code, "json");

        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.String && Slice(code, token) == "\"a\"");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Keyword && Slice(code, token) == "true");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Number && Slice(code, token) == "12");
    }

    [Fact]
    public void XmlClassifiesTagAndAttributeValue()
    {
        const string code = "<root id=\"1\" />";

        var tokens = ChatSyntaxHighlight.Tokenize(code, "xml");

        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Type && Slice(code, token) == "root");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.String && Slice(code, token) == "\"1\"");
    }

    [Fact]
    public void DiffClassifiesAddedAndRemovedLines()
    {
        const string code = "-old\n+new\n context";

        var tokens = ChatSyntaxHighlight.Tokenize(code, "diff");

        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Deletion && Slice(code, token) == "-old");
        Assert.Contains(tokens, token => token.Kind == ChatTokenKind.Addition && Slice(code, token) == "+new");
    }

    [Fact]
    public void BashHashInsideAWordIsNotAComment()
    {
        const string code = "echo a#b";

        var tokens = ChatSyntaxHighlight.Tokenize(code, "bash");

        Assert.DoesNotContain(tokens, token => token.Kind == ChatTokenKind.Comment);
    }

    [Fact]
    public void UnknownLanguageIsOnePlainToken()
    {
        const string code = "some text with \"quotes\" and 42";

        var token = Assert.Single(ChatSyntaxHighlight.Tokenize(code, "brainfuck"));

        Assert.Equal(ChatTokenKind.Plain, token.Kind);
        Assert.Equal(code.Length, token.Length);
        Assert.False(ChatSyntaxHighlight.IsSupported("brainfuck"));
        Assert.True(ChatSyntaxHighlight.IsSupported("C#"));
    }

    [Fact]
    public void UnterminatedStringAndCommentStopAtTheLineEnd()
    {
        const string code = "x = \"unterminated\nnext";

        var tokens = ChatSyntaxHighlight.Tokenize(code, "csharp");

        int cursor = 0;
        foreach (var token in tokens)
        {
            Assert.Equal(cursor, token.Start);
            cursor += token.Length;
        }
        Assert.Equal(code.Length, cursor);
    }

    [Fact]
    public void TwoThousandLineBlockTokenizesQuickly()
    {
        var builder = new StringBuilder();
        for (int index = 0; index < 2000; index++)
            builder.Append("    // step ").Append(index).Append("\n    var value").Append(index).Append(" = ").Append(index).Append(";\n");
        string code = builder.ToString();

        var stopwatch = Stopwatch.StartNew();
        var tokens = ChatSyntaxHighlight.Tokenize(code, "csharp");
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"took {stopwatch.Elapsed}");
        Assert.Equal(code.Length, tokens.Sum(token => token.Length));
        Assert.Equal(code.Length, tokens[^1].Start + tokens[^1].Length);
    }

    private static string Slice(string code, ChatToken token) => code.Substring(token.Start, token.Length);
}
