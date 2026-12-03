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
    private static readonly Regex DeclaredType = new(
        @"^(?:public|internal)[ ]+(?:(?:sealed|abstract|static|partial|readonly|unsafe)[ ]+)*(?:class|record(?:[ ]+(?:class|struct))?|struct|enum|interface)[ ]+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled);

    private static string SourceRoot => Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Source"));

    [Fact]
    public void WorkspaceDoesNotReferenceOverlayTypes()
    {
        string[] overlayTypes = FilesUnder("Overlays")
            .SelectMany(file => File.ReadLines(file).Select(line => DeclaredType.Match(line)))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(overlayTypes);

        var overlayType = new Regex(
            $@"(?<![A-Za-z0-9_])(?:{string.Join("|", overlayTypes)})(?![A-Za-z0-9_])",
            RegexOptions.Compiled);
        var offenders = new List<string>();
        foreach (string file in FilesUnder("Workspace"))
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
        string[] offenders = FilesUnder("Workspace")
            .Where(file => File.ReadLines(file).Any(
                line => line.Contains("CanvasDesktop.Overlays", StringComparison.Ordinal)))
            .Select(Relative)
            .ToArray();

        Assert.Empty(offenders);
    }

    private static IEnumerable<string> FilesUnder(string subsystem)
        => Directory.EnumerateFiles(Path.Combine(SourceRoot, subsystem), "*.cs", SearchOption.AllDirectories);

    private static string Relative(string file)
        => Path.GetRelativePath(Path.GetDirectoryName(SourceRoot)!, file)
            .Replace(Path.DirectorySeparatorChar, '/');
}
