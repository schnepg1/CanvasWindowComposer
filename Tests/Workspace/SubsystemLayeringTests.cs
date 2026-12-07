using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CanvasDesktop.Tests;

// Overlays render the workspace; the workspace must not reach back into overlays.
// Source/GlobalUsings.cs imports every subsystem, so these checks are what keep
// the boundary honest.
public class SubsystemLayeringTests
{
    private const string Modifiers = "(?:(?:sealed|abstract|static|partial|readonly|unsafe|new)[ ]+)*";
    private const string Kinds = "(?:class|record(?:[ ]+(?:class|struct))?|struct|enum|interface|delegate)";

    private static readonly Regex TopLevelType = new(
        $"^(?:public|internal)[ ]+{Modifiers}{Kinds}[ ]+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled);

    private static readonly Regex NestedType = new(
        $"^[ ]+(?:public|internal)[ ]+{Modifiers}{Kinds}[ ]+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled);

    private static string SourceRoot => Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Source"));

    [Fact]
    public void WorkspaceDoesNotReferenceOverlayTypes()
    {
        string[] overlayTypes = FilesUnder("Overlays")
            .SelectMany(OverlayTypeReferences)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(overlayTypes);

        var overlayType = new Regex(
            $@"(?<![A-Za-z0-9_])(?:{string.Join("|", overlayTypes)})(?![A-Za-z0-9_])",
            RegexOptions.Compiled);
        string[] workspace = FilesUnder("Workspace").ToArray();
        Assert.NotEmpty(workspace);
        var offenders = new List<string>();
        foreach (string file in workspace)
        {
            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                Match match = overlayType.Match(line);
                if (match.Success) offenders.Add($"{Relative(file)}:{lineNumber}: {match.Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Source/Workspace may not use Source/Overlays types:" + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void WorkspaceDoesNotImportOverlayNamespace()
    {
        string[] workspace = FilesUnder("Workspace").ToArray();
        Assert.NotEmpty(workspace);
        string[] offenders = workspace
            .Where(file => File.ReadLines(file).Any(
                line => line.Contains("CanvasDesktop.Overlays", StringComparison.Ordinal)))
            .Select(Relative)
            .ToArray();

        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("Core")]
    [InlineData("System")]
    public void LowerLayersDoNotReferenceOverlayTypes(string subsystem)
    {
        string[] types = FilesUnder("Overlays").SelectMany(OverlayTypeReferences)
            .Distinct(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(types);
        var pattern = new Regex($@"(?<![A-Za-z0-9_])(?:{string.Join("|", types)})(?![A-Za-z0-9_])");
        var offenders = new List<string>();
        foreach (string file in FilesUnder(subsystem))
        {
            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                Match match = pattern.Match(line);
                if (match.Success) offenders.Add($"{Relative(file)}:{lineNumber}: {match.Value}");
            }
        }
        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("Core")]
    [InlineData("Workspace")]
    public void ModelsDoNotImportWindowsUiOrDrawing(string subsystem)
    {
        // Value geometry from System.Drawing.Primitives is allowed; UI and GDI resources are not.
        var forbidden = new Regex(@"\bSystem\.Windows\.Forms\b|\bSystem\.Drawing\.(?:Imaging|Drawing2D|Text)\b|\b(?:Bitmap|Graphics|Image|Icon|Font|Brush|Pen|Control|Form|WindowsFormsSynchronizationContext)\b");
        var offenders = FilesUnder(subsystem).Where(file => File.ReadLines(file).Any(line =>
            !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && forbidden.IsMatch(line)))
            .Select(Relative).ToArray();
        Assert.Empty(offenders);
    }

    [Fact]
    public void PlatformDoesNotDependOnTrayApp()
    {
        var pattern = new Regex(@"\bTrayApp\b");
        string[] offenders = FilesUnder("System").Where(file => File.ReadLines(file).Any(line =>
            !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && pattern.IsMatch(line)))
            .Select(Relative).ToArray();
        Assert.Empty(offenders);
    }

    // Nested types are only reachable as Outer.Nested from another file, and a
    // bare name would also match unrelated workspace types such as Point or State.
    private static IEnumerable<string> OverlayTypeReferences(string file)
    {
        string? outer = null;
        foreach (string line in File.ReadLines(file))
        {
            Match top = TopLevelType.Match(line);
            if (top.Success)
            {
                outer = top.Groups[1].Value;
                yield return outer;
                continue;
            }

            Match nested = NestedType.Match(line);
            if (!nested.Success) continue;
            string name = nested.Groups[1].Value;
            yield return outer is null ? name : outer + "[ ]*[.][ ]*" + name;
        }
    }

    private static IEnumerable<string> FilesUnder(string subsystem)
        => Directory.EnumerateFiles(Path.Combine(SourceRoot, subsystem), "*.cs", SearchOption.AllDirectories);

    private static string Relative(string file)
        => Path.GetRelativePath(Path.GetDirectoryName(SourceRoot)!, file)
            .Replace(Path.DirectorySeparatorChar, '/');
}
