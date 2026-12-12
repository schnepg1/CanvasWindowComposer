using CanvasDesktop.Ai;

namespace CanvasDesktop.Tests;

public class ChatFileChangeTests
{
    [Fact]
    public void UnifiedDiffCountsEveryFileAndHunk()
    {
        const string text = """
            diff --git a/src/App.cs b/src/App.cs
            --- a/src/App.cs
            +++ b/src/App.cs
            @@ -1,2 +1,3 @@
             context line
            -removed line
            +added line
            +added again
            diff --git a/src/Other.cs b/src/Other.cs
            --- a/src/Other.cs
            +++ b/src/Other.cs
            @@ -5 +5 @@
            -gone
            """;

        var files = ChatFileChanges.Parse(text);

        Assert.Equal(2, files.Count);
        Assert.Equal("src/App.cs", files[0].Path);
        Assert.Equal(2, files[0].Insertions);
        Assert.Equal(1, files[0].Deletions);
        Assert.Equal("src/Other.cs", files[1].Path);
        Assert.Equal(0, files[1].Insertions);
        Assert.Equal(1, files[1].Deletions);
        Assert.Contains("+added line", files[0].DiffText);
    }

    [Fact]
    public void CodexPatchSectionsAreCounted()
    {
        const string text = """
            *** Begin Patch
            *** Update File: src/Program.cs
            @@
            -var x = 1;
            +var x = 2;
            +var y = 3;
            *** End Patch
            """;

        var files = ChatFileChanges.Parse(text);

        var file = Assert.Single(files);
        Assert.Equal("src/Program.cs", file.Path);
        Assert.Equal(2, file.Insertions);
        Assert.Equal(1, file.Deletions);
    }

    [Fact]
    public void TextWithoutADiffYieldsNoFiles()
    {
        Assert.Empty(ChatFileChanges.Parse(null));
        Assert.Empty(ChatFileChanges.Parse(""));
        Assert.Empty(ChatFileChanges.Parse("ran the build\nall good\n"));
    }

    [Fact]
    public void PathsAreNormalizedToForwardSlashes()
    {
        const string text = """
            --- a/src\App.cs
            +++ b/src\App.cs
            @@ -1 +1 @@
            -old
            +new
            """;

        var file = Assert.Single(ChatFileChanges.Parse(text));
        Assert.Equal("src/App.cs", file.Path);
    }

    [Fact]
    public void ParsingIsBounded()
    {
        var text = new System.Text.StringBuilder();
        for (int index = 0; index < 60; index++)
        {
            text.Append("diff --git a/f").Append(index).Append(".txt b/f").Append(index).Append(".txt\n");
            text.Append("@@ -1 +1 @@\n-old\n+new\n");
        }

        var files = ChatFileChanges.Parse(text.ToString());

        Assert.Equal(32, files.Count);
        Assert.All(files, file => Assert.True(file.DiffText.Length <= 20_000));
    }
}
