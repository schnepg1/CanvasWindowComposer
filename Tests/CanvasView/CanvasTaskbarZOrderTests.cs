using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using CanvasDesktop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class CanvasTaskbarZOrderTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void CanvasSurfacesPanelsAndMinimapStayBelowTaskbarAcrossActivationPanelRaiseAndConfigToggle()
        => WorkspaceViewTests.OnSta(() =>
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            Assert.NotEqual(IntPtr.Zero, taskbar);
            Assert.True(IsWindowVisible(taskbar), "Expected Shell_TrayWnd to be visible on desktop.");
            Assert.True(CanvasZOrder.IsTopmostWindow(taskbar), "Expected Shell_TrayWnd to have WS_EX_TOPMOST.");

            string tempDir = Path.Combine(Path.GetTempPath(), "canvas-zorder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false, ShowTaskbarInCanvas = true };
                var desktops = new FakeVirtualDesktops();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config, dwm: new FakeDwmThumbnailApi());
                using var stateCache = new DesktopStateCache(canvas, wm, overview, desktops);
                overview.AttachAnnotations(desktops, Path.Combine(tempDir, "annotations.json"), stateCache);
                using var minimap = new MinimapOverlay(canvas, input, stateCache, overview: overview);

                overview.TransitionTo(OverviewMode.Zooming);
                minimap.NotifyCanvasChanged();
                Application.DoEvents();

                var passHandle = overview.MonitorHandles[0];
                var pass = (OverviewOverlay)Control.FromHandle(passHandle)!;
                var annotations = (OverviewAnnotationWindow)typeof(OverviewOverlay)
                    .GetField("_annotations", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pass)!;
                var annotationsHandle = new WindowInteropHelper(annotations).Handle;
                var zoomControls = pass.ZoomControls;
                var dock = overview.UnifiedDock;
                Assert.NotNull(dock);
                Assert.True(dock!.IsDockVisible);
                var dockHandle = new WindowInteropHelper(dock).Handle;
                Assert.NotEqual(IntPtr.Zero, dockHandle);
                Assert.True(IsWindowVisible(dockHandle));
                Assert.True(minimap.Visible);
                var minimapHandle = minimap.Handle;

                void AssertAllBelowTaskbarsAndOrdered()
                {
                    var taskbars = CollectVisibleTopmostTaskbars();
                    Assert.Contains(taskbar, taskbars);

                    Assert.True(CanvasZOrder.IsTopmostWindow(passHandle));
                    Assert.True(CanvasZOrder.IsTopmostWindow(annotationsHandle));
                    Assert.True(CanvasZOrder.IsTopmostWindow(dockHandle));
                    Assert.True(CanvasZOrder.IsTopmostWindow(minimapHandle));

                    foreach (var tb in taskbars)
                    {
                        Assert.True(CanvasZOrder.IsWindowAbove(tb, passHandle), "OverviewOverlay must be below taskbar.");
                        Assert.True(CanvasZOrder.IsWindowAbove(tb, annotationsHandle), "OverviewAnnotationWindow must be below taskbar.");
                        if (zoomControls is { Visible: true, IsHandleCreated: true })
                            Assert.True(CanvasZOrder.IsWindowAbove(tb, zoomControls.Handle), "CanvasZoomControls must be below taskbar.");
                        Assert.True(CanvasZOrder.IsWindowAbove(tb, dockHandle), "UnifiedDockWindow must be below taskbar.");
                        Assert.True(CanvasZOrder.IsWindowAbove(tb, minimapHandle), "MinimapOverlay must be below taskbar.");
                    }

                    Assert.True(CanvasZOrder.IsWindowAbove(annotationsHandle, passHandle), "OverviewAnnotationWindow must be above OverviewOverlay.");
                    Assert.True(CanvasZOrder.IsWindowAbove(dockHandle, passHandle), "UnifiedDockWindow must be above OverviewOverlay.");
                    Assert.True(CanvasZOrder.IsWindowAbove(dockHandle, annotationsHandle), "UnifiedDockWindow must be above OverviewAnnotationWindow.");
                    Assert.True(CanvasZOrder.IsWindowAbove(minimapHandle, dockHandle), "MinimapOverlay must be above UnifiedDockWindow.");
                    Assert.True(CanvasZOrder.IsWindowAbove(minimapHandle, passHandle), "MinimapOverlay must be above OverviewOverlay.");
                }

                // 1. Initial entry into Zooming with ShowTaskbarInCanvas = true.
                AssertAllBelowTaskbarsAndOrdered();

                // 2. Activate OverviewOverlay and raise Canvas panels; must remain strictly below taskbar.
                pass.Activate();
                Application.DoEvents();
                InvokeRaiseCanvasPanels(overview);
                Application.DoEvents();
                AssertAllBelowTaskbarsAndOrdered();

                // 3. Toggle ShowTaskbarInCanvas = false -> Canvas surfaces move above Shell_TrayWnd.
                config.ShowTaskbarInCanvas = false;
                overview.RefreshConfig();
                Application.DoEvents();
                Assert.True(CanvasZOrder.IsWindowAbove(passHandle, taskbar), "OverviewOverlay must be above Shell_TrayWnd when ShowTaskbarInCanvas is false.");
                Assert.True(CanvasZOrder.IsWindowAbove(dockHandle, taskbar), "UnifiedDockWindow must be above Shell_TrayWnd when ShowTaskbarInCanvas is false.");
                Assert.True(CanvasZOrder.IsWindowAbove(minimapHandle, taskbar), "MinimapOverlay must be above Shell_TrayWnd when ShowTaskbarInCanvas is false.");

                // 4. Toggle ShowTaskbarInCanvas = true -> everything returns strictly below taskbar.
                config.ShowTaskbarInCanvas = true;
                overview.RefreshConfig();
                Application.DoEvents();
                AssertAllBelowTaskbarsAndOrdered();
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void NestedCanvasModalKeepsTheEditorAboveIndependentDockAndMinimapRaises()
        => WorkspaceViewTests.OnSta(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "canvas-modal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false, ShowTaskbarInCanvas = true };
                var desktops = new FakeVirtualDesktops();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config, dwm: new FakeDwmThumbnailApi());
                using var stateCache = new DesktopStateCache(canvas, wm, overview, desktops);
                overview.AttachAnnotations(desktops, Path.Combine(tempDir, "annotations.json"), stateCache);
                using var minimap = new MinimapOverlay(canvas, input, stateCache, overview: overview);
                overview.TransitionTo(OverviewMode.Zooming);
                minimap.NotifyCanvasChanged();
                var dock = overview.UnifiedDock!;
                int originalPriorityCount = CanvasZOrder.ActivePriorityPopupCount;

                var board = new System.Windows.Window { Width = 900, Height = 640 };
                var editor = new System.Windows.Window { Width = 780, Height = 1800, MinHeight = 1200 };
                var dispatcher = Dispatcher.CurrentDispatcher;
                Exception? failure = null;
                dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    try
                    {
                        var boardHandle = new WindowInteropHelper(board).Handle;
                        editor.Owner = board;
                        dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                        {
                            try
                            {
                                IntPtr handle = new WindowInteropHelper(editor).Handle;
                                overview.LayerCoordinator.RaiseAll();
                                dock.RaiseWithoutActivation();
                                minimap.NotifyCanvasChanged();
                                CanvasZOrder.PlaceAtCeiling(minimap.Handle, clampBelowTaskbar: true);
                                Assert.True(CanvasZOrder.IsWindowAbove(handle, boardHandle));
                                Assert.True(CanvasZOrder.IsWindowAbove(handle, new WindowInteropHelper(dock).Handle));
                                Assert.True(CanvasZOrder.IsWindowAbove(handle, minimap.Handle));
                                Assert.True(CanvasZOrder.IsWindowAbove(FindWindow("Shell_TrayWnd", null), handle));

                                var work = Screen.FromHandle(handle).WorkingArea;
                                void AssertFitsWorkArea(string state, bool maximized = false)
                                {
                                    Assert.True(PInvoke.GetWindowRect((HWND)handle, out var rect));
                                    var bounds = Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom);
                                    if (maximized)
                                    {
                                        // Windows extends the invisible resize frame past the maximized window's visible edges.
                                        PInvoke.DwmFlush();
                                        var inset = new Win32WindowApi().GetFrameInset(handle);
                                        bounds = Rectangle.FromLTRB(bounds.Left + inset.left, bounds.Top + inset.top,
                                            bounds.Right - inset.right, bounds.Bottom - inset.bottom);
                                    }
                                    Assert.True(work.Contains(bounds), $"{state} modal bounds {bounds} exceed work area {work}.");
                                }

                                AssertFitsWorkArea("Initial");
                                editor.WindowState = System.Windows.WindowState.Maximized;
                                AssertFitsWorkArea("Maximized", maximized: true);
                                editor.WindowState = System.Windows.WindowState.Normal;
                                AssertFitsWorkArea("Restored");

                                // A native resize request would otherwise run under the taskbar.
                                PInvoke.SetWindowPos((HWND)handle, HWND.Null, work.Left, work.Top + 40,
                                    work.Width, work.Height + 200, SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
                                AssertFitsWorkArea("Resized");
                            }
                            catch (Exception ex) { failure = ex; }
                            finally { editor.DialogResult = false; }
                        }));
                        overview.ShowCanvasModal(editor);
                        if (failure != null) return;
                        dock.RaiseWithoutActivation();
                        Assert.True(CanvasZOrder.IsWindowAbove(boardHandle, new WindowInteropHelper(dock).Handle));
                        Assert.Equal(originalPriorityCount + 1, CanvasZOrder.ActivePriorityPopupCount);
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { board.DialogResult = false; }
                }));

                overview.ShowKanbanDialog(board);
                Assert.Null(failure);
                Assert.Equal(originalPriorityCount, CanvasZOrder.ActivePriorityPopupCount);
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void ShellTrayPopupShownBelowCanvasTriggersReanchorBelowPopup()
        => WorkspaceViewTests.OnSta(() =>
        {
            const string popupClass = "TopLevelWindowForOverflowXamlIsland";
            WindowProc procedure = DefWindowProc;
            var instance = GetModuleHandle(null);
            var definition = new WindowClass
            {
                Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
                Instance = instance,
                Name = popupClass
            };
            bool registered = RegisterClass(ref definition) != 0;
            IntPtr popup = IntPtr.Zero;
            string tempDir = Path.Combine(Path.GetTempPath(), "canvas-zorder-popup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                const uint wsPopupVisible = 0x90000000;
                const uint wsExTopmostToolNoActivate = 0x08000088;
                popup = CreateWindowEx(wsExTopmostToolNoActivate, popupClass, "Test overflow popup", wsPopupVisible,
                    -30000, -30000, 320, 200, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, popup);
                Assert.True(IsWindowVisible(popup));
                Assert.True(CanvasZOrder.IsTopmostWindow(popup));

                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false, ShowTaskbarInCanvas = true };
                var desktops = new FakeVirtualDesktops();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config, dwm: new FakeDwmThumbnailApi());
                using var stateCache = new DesktopStateCache(canvas, wm, overview, desktops);
                overview.AttachAnnotations(desktops, Path.Combine(tempDir, "annotations.json"), stateCache);
                using var minimap = new MinimapOverlay(canvas, input, stateCache, overview: overview);

                overview.TransitionTo(OverviewMode.Zooming);
                minimap.NotifyCanvasChanged();
                Application.DoEvents();

                var passHandle = overview.MonitorHandles[0];
                var dockHandle = new WindowInteropHelper(overview.UnifiedDock!).Handle;
                var minimapHandle = minimap.Handle;

                var previews = (OverviewTaskbarPreviews)typeof(OverviewManager)
                    .GetField("_taskbarPreviews", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overview)!;
                var callback = (WINEVENTPROC)typeof(OverviewTaskbarPreviews)
                    .GetField("_callback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(previews)!;

                // Case A: Place the shell tray popup BELOW OverviewOverlay, then simulate EVENT_OBJECT_SHOW.
                Assert.True(SetWindowPos(popup, passHandle, 0, 0, 0, 0, 0x0013)); // SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE
                Assert.True(CanvasZOrder.IsWindowAbove(passHandle, popup));

                callback(default, PInvoke.EVENT_OBJECT_SHOW, (HWND)popup, (int)OBJECT_IDENTIFIER.OBJID_WINDOW, 0, 0, 0);
                Application.DoEvents();

                Assert.True(CanvasZOrder.IsWindowAbove(popup, passHandle), "OverviewOverlay must re-anchor below shell tray popup.");
                Assert.True(CanvasZOrder.IsWindowAbove(popup, dockHandle), "UnifiedDockWindow must re-anchor below shell tray popup.");
                Assert.True(CanvasZOrder.IsWindowAbove(popup, minimapHandle), "MinimapOverlay must re-anchor below shell tray popup.");
                Assert.True(CanvasZOrder.IsWindowAbove(minimapHandle, dockHandle));
                Assert.True(CanvasZOrder.IsWindowAbove(dockHandle, passHandle));

                // Case B: Place the shell tray popup BELOW ONLY MinimapOverlay (above UnifiedDock and OverviewOverlay).
                Assert.True(SetWindowPos(popup, minimapHandle, 0, 0, 0, 0, 0x0013));
                Assert.True(CanvasZOrder.IsWindowAbove(minimapHandle, popup));
                Assert.False(CanvasZOrder.IsWindowAbove(passHandle, popup));

                callback(default, PInvoke.EVENT_OBJECT_SHOW, (HWND)popup, (int)OBJECT_IDENTIFIER.OBJID_WINDOW, 0, 0, 0);
                Application.DoEvents();

                Assert.True(CanvasZOrder.IsWindowAbove(popup, minimapHandle), "MinimapOverlay alone above popup must also re-anchor below popup.");
                Assert.True(CanvasZOrder.IsWindowAbove(popup, dockHandle));
                Assert.True(CanvasZOrder.IsWindowAbove(popup, passHandle));
            }
            finally
            {
                if (popup != IntPtr.Zero) DestroyWindow(popup);
                if (registered) UnregisterClass(popupClass, instance);
                GC.KeepAlive(procedure);
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void RegisteredPriorityTrayMenuStaysAboveCanvasAndMinimapEvenWhenTaskbarHidden()
        => WorkspaceViewTests.OnSta(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "canvas-zorder-menu-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false, ShowTaskbarInCanvas = false };
                var desktops = new FakeVirtualDesktops();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config, dwm: new FakeDwmThumbnailApi());
                using var stateCache = new DesktopStateCache(canvas, wm, overview, desktops);
                overview.AttachAnnotations(desktops, Path.Combine(tempDir, "annotations.json"), stateCache);
                using var minimap = new MinimapOverlay(canvas, input, stateCache, overview: overview);

                overview.TransitionTo(OverviewMode.Zooming);
                minimap.NotifyCanvasChanged();
                Application.DoEvents();

                var passHandle = overview.MonitorHandles[0];
                var dockHandle = new WindowInteropHelper(overview.UnifiedDock!).Handle;
                var minimapHandle = minimap.Handle;

                using var menu = new ContextMenuStrip();
                var sub = new ToolStripMenuItem("Submenu");
                sub.DropDownItems.Add("Child");
                menu.Items.Add("Settings");
                menu.Items.Add(sub);
                CanvasZOrder.RegisterPriorityMenu(menu);

                menu.Show(new Point(40, 40));
                Application.DoEvents();

                Assert.True(menu.Visible);
                Assert.True(CanvasZOrder.ActivePriorityPopupCount >= 1);
                IntPtr menuHandle = menu.Handle;

                InvokeRaiseCanvasPanels(overview);
                minimap.NotifyCanvasChanged();
                Application.DoEvents();

                Assert.True(CanvasZOrder.IsWindowAbove(menuHandle, passHandle), "Registered tray menu must stay above OverviewOverlay.");
                Assert.True(CanvasZOrder.IsWindowAbove(menuHandle, dockHandle), "Registered tray menu must stay above UnifiedDockWindow.");
                Assert.True(CanvasZOrder.IsWindowAbove(menuHandle, minimapHandle), "Registered tray menu must stay above MinimapOverlay.");

                menu.Close();
                Application.DoEvents();
                Assert.Equal(0, CanvasZOrder.ActivePriorityPopupCount);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "NativeRendering")]
    public void DockMenuStaysAboveCanvasAfterOverviewRefresh(bool showTaskbar)
        => WorkspaceViewTests.OnSta(() =>
        {
            var canvas = new Canvas();
            var api = new FakeWindowApi();
            var input = new FakeInputRouter();
            var config = new FakeAppConfig { EnableStartupIntro = false, ShowTaskbarInCanvas = showTaskbar };
            using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
            using var overview = new OverviewManager(canvas, wm, api, input, config, dwm: new FakeDwmThumbnailApi());
            overview.AttachAnnotations(new FakeVirtualDesktops(), Path.Combine(Path.GetTempPath(), $"canvas-zorder-{Guid.NewGuid()}", "annotations.json"));
            overview.TransitionTo(OverviewMode.Zooming);

            var dock = Assert.IsType<UnifiedDockWindow>(overview.UnifiedDock);
            var menu = Assert.IsType<System.Windows.Controls.ContextMenu>(dock.Panel.OpenMoreMenu());
            Application.DoEvents();
            var popup = Assert.IsType<HwndSource>(System.Windows.PresentationSource.FromVisual(menu));
            var dockHandle = new WindowInteropHelper(dock).Handle;
            Assert.Equal(1, CanvasZOrder.ActivePriorityPopupCount);

            overview.RefreshConfig();
            Application.DoEvents();

            Assert.True(menu.IsOpen);
            Assert.True(CanvasZOrder.IsWindowAbove(popup.Handle, overview.MonitorHandles[0]), "The dock menu must stay above the canvas.");
            Assert.True(CanvasZOrder.IsWindowAbove(popup.Handle, dockHandle), "The dock menu must stay above the dock.");

            dock.Panel.CloseDropDowns();
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return CanvasZOrder.ActivePriorityPopupCount == 0;
            }, TimeSpan.FromSeconds(2)), "The priority popup must be removed after the WPF menu finishes closing.");
        });

    private static void InvokeRaiseCanvasPanels(OverviewManager overview)
        => typeof(OverviewManager)
            .GetMethod("RaiseCanvasPanels", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overview, null);

    private static List<IntPtr> CollectVisibleTopmostTaskbars()
    {
        var list = new List<IntPtr>();
        HWND cur = PInvoke.GetWindow(PInvoke.GetDesktopWindow(), GET_WINDOW_CMD.GW_CHILD);
        Span<char> className = stackalloc char[128];
        for (int i = 0; !cur.IsNull && i < 512; i++)
        {
            int ex = PInvoke.GetWindowLong(cur, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            if ((ex & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) == 0) break;
            if (PInvoke.IsWindowVisible(cur))
            {
                int len = PInvoke.GetClassName(cur, className);
                if (len > 0 && CanvasZOrder.IsTaskbarClass(className[..len]))
                    list.Add(cur);
            }
            cur = PInvoke.GetWindow(cur, GET_WINDOW_CMD.GW_HWNDNEXT);
        }
        return list;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public IntPtr Procedure;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClass(ref WindowClass definition);
    [DllImport("user32.dll", EntryPoint = "UnregisterClassW", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string name, IntPtr instance);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
}
