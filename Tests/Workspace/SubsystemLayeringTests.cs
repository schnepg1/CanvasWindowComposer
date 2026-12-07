using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using CanvasDesktop.Platform;
using Xunit;

namespace CanvasDesktop.Tests;

// Overlays render the workspace; the workspace must not reach back into overlays.
// The platform layer sits under the app shell, and Core models own no UI toolkit.
// Source/GlobalUsings.cs imports every subsystem, so these checks are what keep
// the boundaries honest.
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

    // Geometry value types are allowed; WinForms and GDI resources are not.
    private static readonly Regex UiFramework = new(
        @"\bSystem\.Windows\.Forms\b|\bSystem\.Drawing\.(?:Imaging|Drawing2D|Text)\b|\b(?:Bitmap|Graphics|Image|Icon|Font|Brush|Pen|Control|Form|WindowsFormsSynchronizationContext)\b",
        RegexOptions.Compiled);

    private static readonly Regex TrayAppReference = new(
        @"(?<![A-Za-z0-9_])TrayApp(?![A-Za-z0-9_])",
        RegexOptions.Compiled);

    private static readonly Regex HigherSubsystemNamespace = new(
        @"(?<![A-Za-z0-9_])CanvasDesktop[.](?:Overlays|Workspace|Backgrounds|Application|Artwork)(?![A-Za-z0-9_])",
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
            offenders.AddRange(MatchingLines(file, overlayType));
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

    [Fact]
    public void WorkspaceModelsUseNoUiFramework()
    {
        string[] offenders = FilesUnder("Workspace").SelectMany(file => MatchingLines(file, UiFramework)).ToArray();

        Assert.True(offenders.Length == 0,
            "Source/Workspace models may not use WinForms or GDI resources; put artwork in Source/Artwork:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void CoreModelsUseNoUiFramework()
    {
        string[] offenders = FilesUnder("Core")
            .SelectMany(file => MatchingLines(file, UiFramework))
            .ToArray();

        Assert.True(offenders.Length == 0,
            "Source/Core models may not use WinForms or GDI resources; use a seam in Source/System or Source/Artwork:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // The platform layer must not reach up into the app shell or into higher subsystems.
    // Diagnostics go through the injected IPlatformLog seam instead of TrayApp.Log.
    [Fact]
    public void PlatformLayerStaysBelowTheAppShell()
    {
        string[] platform = FilesUnder("System").ToArray();
        Assert.NotEmpty(platform);
        var offenders = new List<string>();
        foreach (string file in platform)
        {
            offenders.AddRange(MatchingLines(file, TrayAppReference));
            offenders.AddRange(MatchingLines(file, HigherSubsystemNamespace));
        }

        Assert.True(offenders.Count == 0,
            "Source/System must log through IPlatformLog and must not reference the app shell or higher subsystems:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // A new platform service that logs directly would pass the scan above only by accident,
    // so the seam itself is asserted for the services that write diagnostics.
    [Fact]
    public void PlatformServicesAcceptAnInjectedLog()
    {
        Type[] services =
        [
            typeof(RollingWindowDiagnostics),
            typeof(ShellSelectionInputHook),
            typeof(Win32InputRouter),
            typeof(WindowDiagnosticsRecorder),
            typeof(WindowInteractionInputGuard),
            typeof(WindowInteractionMouseHook)
        ];

        foreach (Type service in services)
        {
            bool injectable = service
                .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(ctor => ctor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IPlatformLog)));
            Assert.True(injectable, service.Name + " must accept an IPlatformLog instead of calling TrayApp.Log.");
        }
    }

    [Fact]
    public void PlatformLogRoutesThroughTheInstalledSink()
    {
        var messages = new List<string>();
        try
        {
            PlatformLog.Install(new CapturingLog(messages));
            PlatformLog.Default.Write("probe");

            // Other tests may share the process-wide sink, so assert the probe arrived
            // rather than assuming it is the only message.
            Assert.Contains("probe", messages);
        }
        finally
        {
            PlatformLog.Install(null);
        }

        // The fallback sink must swallow messages rather than throw on a hot path.
        PlatformLog.Default.Write("dropped");
    }

    private sealed class CapturingLog(List<string> messages) : IPlatformLog
    {
        public void Write(string message) => messages.Add(message);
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

    private static IEnumerable<string> MatchingLines(string file, Regex pattern)
    {
        int lineNumber = 0;
        foreach (string line in File.ReadLines(file))
        {
            lineNumber++;
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
            Match match = pattern.Match(line);
            if (match.Success) yield return $"{Relative(file)}:{lineNumber}: {match.Value}";
        }
    }

    private static IEnumerable<string> FilesUnder(string subsystem)
        => Directory.EnumerateFiles(Path.Combine(SourceRoot, subsystem), "*.cs", SearchOption.AllDirectories);

    private static string Relative(string file)
        => Path.GetRelativePath(Path.GetDirectoryName(SourceRoot)!, file)
            .Replace(Path.DirectorySeparatorChar, '/');
}
