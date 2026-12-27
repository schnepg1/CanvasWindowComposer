using CanvasDesktop;
using CanvasDesktop.CanvasView;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class OverviewToolIntegrationTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership()
        => WorkspaceViewTests.OnSta(() =>
        {
            Assert.True(GridRenderer.CompileShaders());
            using var source = new Form();
            var canvas = new Canvas(); var api = new FakeWindowApi(); var input = new FakeInputRouter();
            var config = new FakeAppConfig { EnableStartupIntro = false };
            api.AddWindow(source.Handle, 100, 100, 400, 300);
            canvas.SetWindow(source.Handle, 100, 100, 400, 300);
            using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
            using var overview = new OverviewManager(canvas, wm, api, input, config);
            overview.TransitionTo(OverviewMode.Zooming);
            var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
            int x = 150 - pass.OriginX, y = 150 - pass.OriginY;
            pass.OnMouseButtonDown!(pass, new(MouseButtons.Left, 1, x, y, 0));
            pass.OnMouseButtonUp!(pass, new(MouseButtons.Left, 1, x, y, 0));
            pass.OnMouseButtonDown!(pass, new(MouseButtons.Left, 2, x, y, 0));
            pass.OnMouseDoubleClicked!(pass, new(MouseButtons.Left, 2, x, y, 0));
            Assert.Equal(OverviewMode.Hidden, overview.CurrentMode);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void RightClickingCanvasPlaceholderCardOpensItsSavedPlaceMenu()
        => WorkspaceViewTests.OnSta(() =>
        {
            Assert.True(GridRenderer.CompileShaders());
            var config = new FakeAppConfig { EnableStartupIntro = false };
            var item = new WorkspaceItem
            {
                Title = "Editor", ExecutablePath = @"C:\Apps\Editor.exe",
                Bounds = new WorldRect { X = 100, Y = 100, W = 400, H = 300 }
            };
            using var rig = new WorkspaceHarness(new WorkspaceDocument { Items = [item] }, config: config,
                placeholders: new WinFormsPlaceholderFactory());
            rig.Workspace.Start();
            var card = Assert.IsType<PlaceholderForm>(Control.FromHandle(
                Assert.Single(rig.Workspace.GetPlaceholderTitles()).Key));
            rig.Api.AddWindow(card.Handle, 100, 100, 400, 300, pid: (uint)Environment.ProcessId, manageable: false);
            using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config);
            overview.AttachPlaceholderWorkspace(rig.Workspace);
            overview.AttachAnnotations(rig.Desktops, System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"canvas-zorder-{Guid.NewGuid()}", "annotations.json"));
            overview.TransitionTo(OverviewMode.Zooming);
            var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
            var native = new Win32WindowInteractionApi();
            Assert.True(native.Activate(pass.Handle));
            Application.DoEvents();
            var annotationWindow = Assert.IsType<System.Windows.Interop.HwndSource>(
                System.Windows.PresentationSource.FromVisual(pass.AnnotationSurface!));
            Assert.True(CanvasZOrder.IsWindowAbove(annotationWindow.Handle, pass.Handle));

            var menu = Assert.IsType<WorkspaceContextMenu>(card.ContextMenuStrip);
            using var observer = new MenuRaiseObserver();
            // This handler runs before Canvas registers its own Opened handler.
            menu.Opened += (_, _) => observer.AssignHandle(menu.Handle);
            pass.OnMouseButtonDown!(pass, new(MouseButtons.Right, 1, 300, 250, 0));
            Assert.True(menu.Visible);
            Assert.Equal(0, observer.TopmostRequests);
            Assert.Equal(1, CanvasZOrder.ActivePriorityPopupCount);
            Assert.Equal((HWND)pass.Handle, PInvoke.GetForegroundWindow());
            Assert.True(CanvasZOrder.IsWindowAbove(menu.Handle, annotationWindow.Handle));
            Assert.True(CanvasZOrder.IsWindowAbove(annotationWindow.Handle, pass.Handle));

            // A stray top-most request while the menu is open must not put the opaque
            // overview pass above the WPF annotation layer, which would hide zones and cards.
            PInvoke.SetWindowPos((HWND)pass.Handle, (HWND)CanvasZOrder.HwndTopmost, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            Application.DoEvents();
            Assert.True(CanvasZOrder.IsWindowAbove(annotationWindow.Handle, pass.Handle));
            Assert.True(CanvasZOrder.IsWindowAbove(menu.Handle, annotationWindow.Handle));

            pass.OnMouseButtonUp!(pass, new(MouseButtons.Right, 1, 300, 250, 0));
            overview.RefreshConfig();
            Application.DoEvents();
            Assert.True(menu.Visible);
            Assert.True(CanvasZOrder.IsWindowAbove(menu.Handle, annotationWindow.Handle));
            Assert.True(CanvasZOrder.IsWindowAbove(annotationWindow.Handle, pass.Handle));
            Assert.Contains(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text == "Rename…");
            menu.Close();
            Assert.Equal(0, CanvasZOrder.ActivePriorityPopupCount);
        });

    private sealed class MenuRaiseObserver : NativeWindow, IDisposable
    {
        public int TopmostRequests { get; private set; }

        protected override void WndProc(ref Message message)
        {
            // WINDOWPOS starts with hwnd followed by hwndInsertAfter.
            if (message.Msg == CanvasZOrder.WM_WINDOWPOSCHANGING
                && Marshal.ReadIntPtr(message.LParam, IntPtr.Size) == CanvasZOrder.HwndTopmost)
                TopmostRequests++;

            base.WndProc(ref message);
        }

        public void Dispose() => ReleaseHandle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "NativeRendering")]
    public void RightClickingSavedLivePreviewOffersRenameAndStaysAboveCanvas(bool showTaskbar)
        => WorkspaceViewTests.OnSta(() =>
        {
            using var source = new Form();
            var config = new FakeAppConfig { EnableStartupIntro = false, ShowTaskbarInCanvas = showTaskbar };
            var item = new WorkspaceItem { Title = "Editor", ExecutablePath = @"C:\Apps\Editor.exe",
                Bounds = new WorldRect { X = 100, Y = 100, W = 400, H = 300 } };
            using var rig = new WorkspaceHarness(new WorkspaceDocument { Items = [item] }, config: config);
            rig.Api.AddWindow(source.Handle, 100, 100, 400, 300, title: item.Title);
            rig.Workspace.Start(); Assert.True(rig.Workspace.IsOpen(item));
            using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config);
            overview.AttachPlaceholderWorkspace(rig.Workspace);
            overview.AttachAnnotations(rig.Desktops, System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"canvas-zorder-{Guid.NewGuid()}", "annotations.json"));
            overview.TransitionTo(OverviewMode.Zooming);
            var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
            var native = new Win32WindowInteractionApi();
            Assert.True(native.Activate(pass.Handle), "The test overview must have native foreground focus.");
            Application.DoEvents();
            Assert.Equal((HWND)pass.Handle, PInvoke.GetForegroundWindow());

            int deactivated = 0;
            pass.Deactivate += (_, _) => deactivated++;
            const uint rightButtonDown = 0x0204, rightButtonUp = 0x0205;
            const uint rightButtonFlag = 0x0002;
            var location = (LPARAM)(300 | (250 << 16));
            Assert.True(PInvoke.PostMessage((HWND)pass.Handle, rightButtonDown, rightButtonFlag, location));
            Application.DoEvents();
            var field = typeof(OverviewManager).GetField("_windowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var menu = Assert.IsType<WorkspaceContextMenu>(field.GetValue(overview));
            Assert.True(menu.Visible);
            int closed = 0;
            menu.Closed += (_, _) => closed++;
            int released = 0;
            pass.MouseUp += (_, args) => { if (args.Button == MouseButtons.Right) released++; };
            Assert.True(PInvoke.PostMessage((HWND)pass.Handle, rightButtonUp, 0, location));
            Application.DoEvents();
            Assert.Equal(1, released);
            Assert.True(menu.Visible);
            Assert.Empty(rig.Workspace.GetPlaceholderTitles());
            overview.RefreshConfig();
            Application.DoEvents();
            Assert.Equal(0, closed);
            Assert.Equal(0, deactivated);
            Assert.Equal((HWND)pass.Handle, PInvoke.GetForegroundWindow());
            Assert.True(menu.Visible);
            Assert.True(CanvasZOrder.IsTopmostWindow(pass.Handle));
            Assert.True(CanvasZOrder.IsWindowAbove(menu.Handle, pass.Handle), "The menu must stay above the canvas after a layer raise.");
            var dock = Assert.IsType<UnifiedDockWindow>(overview.UnifiedDock);
            var dockHandle = new System.Windows.Interop.WindowInteropHelper(dock).Handle;
            Assert.True(CanvasZOrder.IsWindowAbove(menu.Handle, dockHandle), "The menu must stay above the dock after a layer raise.");
            Assert.Equal(1, CanvasZOrder.ActivePriorityPopupCount);
            Assert.Contains(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text == "Rename…");

            source.Show();
            Assert.True(native.Activate(source.Handle), "The source window must take native foreground focus.");
            Application.DoEvents();
            Assert.Equal((HWND)source.Handle, PInvoke.GetForegroundWindow());
            Assert.Equal(1, deactivated);
            Assert.Equal(1, closed);
            Assert.False(menu.Visible);
            Assert.Equal(0, CanvasZOrder.ActivePriorityPopupCount);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void RightClickingCanvasProjectAreaHeaderOpensContextMenuWithChooseProjectFolder()
        => WorkspaceViewTests.OnSta(() =>
        {
            var config = new FakeAppConfig { EnableStartupIntro = false };
            var zone = new WorkspaceZone
            {
                Name = "Test Project",
                Bounds = new WorldRect { X = 200, Y = 300, W = 800, H = 600 }
            };
            using var rig = new WorkspaceHarness(new WorkspaceDocument { Zones = [zone] }, config: config);
            rig.Workspace.Start();

            using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config);
            overview.AttachPlaceholderWorkspace(rig.Workspace);
            overview.AttachZones(rig.Workspace.Zones);
            overview.TransitionTo(OverviewMode.Zooming);

            string targetFolder = System.IO.Path.GetTempPath();
            overview.ProjectFolderPickerOverride = _ => targetFolder;

            var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
            var b = pass.Screen.Bounds;
            double dpi = pass.DeviceDpi / 96.0;
            var view = new CanvasViewTransform(overview.Camera.X, overview.Camera.Y, overview.Camera.Zoom,
                new(b.X, b.Y, b.Width, b.Height), dpi, dpi);
            var label = ZoneLabelLayout.Get(zone.Bounds, view);
            Assert.NotNull(label);
            int clickX = (int)(label.Value.X + label.Value.Width / 2);
            int clickY = (int)(label.Value.Y + label.Value.Height / 2);

            pass.OnMouseButtonDown!(pass, new MouseEventArgs(MouseButtons.Right, 1, clickX, clickY, 0));

            var field = typeof(OverviewManager).GetField("_annotationContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var menu = Assert.IsType<ContextMenuStrip>(field.GetValue(overview));
            Assert.True(menu.Visible);

            var items = menu.Items.OfType<ToolStripMenuItem>().ToArray();
            var chooseFolderItem = Assert.Single(items, i => i.Text == "Choose project folder…");
            Assert.Contains(items, i => i.Text == "Put in backpack");
            Assert.Contains(items, i => i.Text == "Delete area…");

            chooseFolderItem.PerformClick();
            Application.DoEvents();

            Assert.Equal(System.IO.Path.TrimEndingDirectorySeparator(targetFolder), zone.ProjectFolderPath);
            var item = Assert.Single(rig.Workspace.Document.Items);
            Assert.Equal(item.Id, Assert.Single(zone.ItemIds));

            Assert.False(menu.Visible);
            Assert.False(overview.CloseActiveMenus());
        });

    [Fact]
    public void ProjectMenuReportsTheAssignedFolderAndOffersToChangeIt()
        => WorkspaceViewTests.OnSta(() =>
        {
            var zone = new ZoneView(Guid.NewGuid(), "Project", "#4B7BEC", new WorldRect { X = 0, Y = 0, W = 800, H = 600 });
            int chosen = 0;

            using (var unassigned = new ContextMenuStrip())
            {
                OverviewManager.AddProjectFolderItems(unassigned, zone, () => chosen++);
                var items = unassigned.Items.OfType<ToolStripMenuItem>().ToArray();
                Assert.DoesNotContain(items, i => i.Text!.StartsWith("Folder: "));
                Assert.Single(items, i => i.Text == "Choose project folder…").PerformClick();
            }
            Assert.Equal(1, chosen);

            zone = zone with { ProjectFolderPath = @"C:\Coding\Projects\CanvasWindowComposer" };
            using var menu = new ContextMenuStrip();
            OverviewManager.AddProjectFolderItems(menu, zone, () => chosen++);
            var info = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text!.StartsWith("Folder: "));
            Assert.False(info.Enabled);
            Assert.Equal(zone.ProjectFolderPath, info.ToolTipText);
            Assert.Equal($"Folder: {zone.ProjectFolderPath}", info.Text);
            Assert.DoesNotContain(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text == "Choose project folder…");
            Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text == "Change project folder…").PerformClick();
            Assert.Equal(2, chosen);

            string deep = @"C:\" + string.Join('\\', Enumerable.Repeat("a-fairly-long-folder-name", 6));
            string fitted = OverviewManager.FitProjectFolderMenuText(deep);
            Assert.Equal(72, fitted.Length);
            Assert.StartsWith(deep[..35], fitted);
            Assert.EndsWith(deep[^36..], fitted);
            Assert.Contains("…", fitted);
        });

    [Theory]
    [InlineData(ZoneDeleteMode.BorderOnly)]
    [InlineData(ZoneDeleteMode.Everything)]
    [Trait("Category", "NativeRendering")]
    public void RightClickingCanvasProjectAreaHeaderDeleteAreaExecutesSelectedMode(ZoneDeleteMode mode)
        => WorkspaceViewTests.OnSta(() =>
        {
            var config = new FakeAppConfig { EnableStartupIntro = false };
            var zone = new WorkspaceZone
            {
                Name = "Project To Delete",
                Bounds = new WorldRect { X = 200, Y = 300, W = 800, H = 600 }
            };
            var item = new WorkspaceItem
            {
                Title = "Contained App",
                ExecutablePath = @"C:\Apps\App.exe",
                Bounds = new WorldRect { X = 250, Y = 350, W = 300, H = 200 }
            };
            using var rig = new WorkspaceHarness(new WorkspaceDocument { Zones = [zone], Items = [item] }, config: config);
            rig.Workspace.Start();
            zone.ItemIds.Add(item.Id);

            var annotFolder = Path.Combine(Path.GetTempPath(), "zone-delete-overview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(annotFolder);
            try
            {
                using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config);
                overview.AttachPlaceholderWorkspace(rig.Workspace);
                overview.AttachZones(rig.Workspace.Zones);
                overview.AttachAnnotations(rig.Desktops, Path.Combine(annotFolder, "annotations.json"));
                var note = new CanvasAnnotation(
                    Guid.NewGuid(),
                    rig.Workspace.Zones.DesktopId,
                    AnnotationKind.Text,
                    new CanvasPoint(250, 350),
                    new CanvasPoint(450, 450),
                    Text: "Contained Note"
                );
                overview.Annotations!.Put(note);
                overview.TransitionTo(OverviewMode.Zooming);

                overview.ConfirmDeleteZoneOverride = _ => mode;

                var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
                var b = pass.Screen.Bounds;
                double dpi = pass.DeviceDpi / 96.0;
                var view = new CanvasViewTransform(overview.Camera.X, overview.Camera.Y, overview.Camera.Zoom,
                    new(b.X, b.Y, b.Width, b.Height), dpi, dpi);
                var label = ZoneLabelLayout.Get(zone.Bounds, view);
                Assert.NotNull(label);
                int clickX = (int)(label.Value.X + label.Value.Width / 2);
                int clickY = (int)(label.Value.Y + label.Value.Height / 2);

                pass.OnMouseButtonDown!(pass, new MouseEventArgs(MouseButtons.Right, 1, clickX, clickY, 0));

                var field = typeof(OverviewManager).GetField("_annotationContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var menu = Assert.IsType<ContextMenuStrip>(field.GetValue(overview));
                var deleteItem = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text == "Delete area…");

                deleteItem.PerformClick();
                Application.DoEvents();

                Assert.DoesNotContain(rig.Workspace.Zones.Items, z => z.Id == zone.Id);
                if (mode == ZoneDeleteMode.Everything)
                {
                    Assert.DoesNotContain(rig.Workspace.Document.Items, i => i.Id == item.Id);
                    Assert.DoesNotContain(overview.Annotations!.Items, a => a.Id == note.Id);
                }
                else
                {
                    Assert.Contains(rig.Workspace.Document.Items, i => i.Id == item.Id);
                    Assert.Contains(overview.Annotations!.Items, a => a.Id == note.Id);
                }
            }
            finally
            {
                try { Directory.Delete(annotFolder, true); } catch { }
            }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void RightClickingCanvasProjectAreaHeaderDeleteAreaCancelKeepsEverything()
        => WorkspaceViewTests.OnSta(() =>
        {
            var config = new FakeAppConfig { EnableStartupIntro = false };
            var zone = new WorkspaceZone
            {
                Name = "Canceled Delete Project",
                Bounds = new WorldRect { X = 200, Y = 300, W = 800, H = 600 }
            };
            var item = new WorkspaceItem
            {
                Title = "Kept App",
                ExecutablePath = @"C:\Apps\App.exe",
                Bounds = new WorldRect { X = 250, Y = 350, W = 300, H = 200 }
            };
            using var rig = new WorkspaceHarness(new WorkspaceDocument { Zones = [zone], Items = [item] }, config: config);
            rig.Workspace.Start();
            zone.ItemIds.Add(item.Id);

            using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config);
            overview.AttachPlaceholderWorkspace(rig.Workspace);
            overview.AttachZones(rig.Workspace.Zones);
            overview.TransitionTo(OverviewMode.Zooming);

            overview.ConfirmDeleteZoneOverride = _ => null;

            var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
            var b = pass.Screen.Bounds;
            double dpi = pass.DeviceDpi / 96.0;
            var view = new CanvasViewTransform(overview.Camera.X, overview.Camera.Y, overview.Camera.Zoom,
                new(b.X, b.Y, b.Width, b.Height), dpi, dpi);
            var label = ZoneLabelLayout.Get(zone.Bounds, view);
            Assert.NotNull(label);
            int clickX = (int)(label.Value.X + label.Value.Width / 2);
            int clickY = (int)(label.Value.Y + label.Value.Height / 2);

            pass.OnMouseButtonDown!(pass, new MouseEventArgs(MouseButtons.Right, 1, clickX, clickY, 0));

            var field = typeof(OverviewManager).GetField("_annotationContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var menu = Assert.IsType<ContextMenuStrip>(field.GetValue(overview));
            var deleteItem = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), i => i.Text == "Delete area…");

            deleteItem.PerformClick();
            Application.DoEvents();

            Assert.Contains(rig.Workspace.Zones.Items, z => z.Id == zone.Id);
            Assert.Contains(rig.Workspace.Document.Items, i => i.Id == item.Id);
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Trait("Category", "NativeRendering")]
    public void LocalAndGlobalEscapeCancelArmedOrCapturedZoneBeforeClosing(bool global, bool dragging)
        => WorkspaceViewTests.OnSta(() =>
        {
            Assert.True(GridRenderer.CompileShaders());
            var canvas = new Canvas(); var api = new FakeWindowApi(); var input = new FakeInputRouter();
            var config = new FakeAppConfig { EnableStartupIntro = false };
            using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
            using var overview = new OverviewManager(canvas, wm, api, input, config);
            var desktop = Guid.NewGuid();
            overview.AttachZones(new ZoneService(new WorkspaceDocument(), () => desktop, () => true));
            int commits = 0; overview.ZoneDrawn += _ => commits++;
            overview.BeginZone();
            var pass = (OverviewOverlay)Control.FromHandle(overview.MonitorHandles[0])!;
            if (dragging) pass.OnMouseButtonDown!(pass, new(MouseButtons.Left, 1, 200, 200, 0));
            void Escape()
            {
                if (global) input.RaiseEscPressed();
                else pass.OnKey!(pass, new(Keys.Escape));
            }
            Escape();
            Assert.Equal(OverviewMode.Zooming, overview.CurrentMode);
            Assert.False(pass.Capture);
            pass.OnMouseButtonUp!(pass, new(MouseButtons.Left, 1, 400, 400, 0));
            Assert.Equal(0, commits);
            Escape();
            Assert.Equal(OverviewMode.Hidden, overview.CurrentMode);
        });
}
