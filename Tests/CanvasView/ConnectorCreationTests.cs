using System;
using System.IO;
using System.Linq;
using CanvasDesktop;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class ConnectorCreationTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void ConnectingTwoTextCardsThroughTheConnectorHandleIsSafe()
        => WorkspaceViewTests.OnSta(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "connector-notes-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(folder);
                var config = new FakeAppConfig { EnableStartupIntro = false, ReduceStartupMotion = true };
                using var rig = new WorkspaceHarness(new WorkspaceDocument { PlacementPolicyInitialized = true }, config: config);
                rig.Api.AddWindow(new IntPtr(11), 100, 100, 400, 300, pid: 7, title: "Source window");
                rig.Api.AddWindow(new IntPtr(12), 700, 100, 400, 300, pid: 8, title: "Target window");
                rig.Workspace.Start();
                using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config, new FakeScreens());
                overview.AttachZones(rig.Workspace.Zones);
                overview.AttachPlaceholderWorkspace(rig.Workspace);
                overview.AttachAnnotations(rig.Desktops, Path.Combine(folder, "annotations.json"));
                new TeamPodService(rig.Workspace, overview.Annotations!)
                    .CreateMission(rig.Desktops.CurrentDesktopId, "Saved mission", new(0, 0));
                overview.TransitionTo(OverviewMode.Zooming);

                var desktop = rig.Desktops.CurrentDesktopId;
                var left = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                    new(100, 100), new(340, 148), Text: "One");
                var right = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                    new(500, 220), new(740, 268), Text: "Two");
                overview.Annotations!.Put(left);
                overview.Annotations.Put(right);
                overview.SelectAnnotationMode(AnnotationMode.Select);
                overview.Selection.Replace([new(CanvasItemKind.Annotation, left.Id)]);

                var view = new CanvasViewTransform(0, 0, 1.0, new(0, 0, 1920, 1080));
                CanvasPointer Pointer(double x, double y, CanvasPointerButton button = CanvasPointerButton.None)
                    => new(0, new(x, y), button, CanvasModifiers.None, view);

                var tool = overview.ConnectionTool!;
                Assert.NotNull(tool.FindHandleAt(Pointer(340, 124)));
                Assert.True(tool.PointerDown(Pointer(340, 124, CanvasPointerButton.Left)));
                tool.PointerMove(Pointer(500, 244));
                Assert.NotNull(tool.SnapTarget);
                tool.PointerUp(Pointer(500, 244, CanvasPointerButton.Left));

                System.Windows.Forms.Application.DoEvents();
                overview.UnifiedDock!.UpdateLayout();
                System.Windows.Forms.Application.DoEvents();

                var arrow = Assert.Single(overview.Annotations.Items, i => i.Kind == AnnotationKind.Arrow);
                Assert.Equal(left.Id, arrow.SourceId);
                Assert.Equal(right.Id, arrow.TargetId);

                overview.ChangeConnectorRouting(ConnectorRouting.Orthogonal);
                overview.UseSelectedConnectorAsDefault();
                System.Windows.Forms.Application.DoEvents();
                overview.UnifiedDock.UpdateLayout();
                System.Windows.Forms.Application.DoEvents();
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
}
