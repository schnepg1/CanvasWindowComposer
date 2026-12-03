using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

// Keyboard shortcuts and selected-window navigation.
internal sealed partial class OverviewManager
{
    private void HandleKeyDown(OverviewOverlay pass, KeyEventArgs e)
    {
        if (RouteAgentContextKey(e, release: false, isEnterRepeat: pass.IsEnterKeyRepeat)) return;
        if (DesktopHandoffPending)
        {
            if (e.KeyCode == Keys.Escape) OpenDesktopHandoffRecovery(pass);
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (PeekWorking) return;
        if (_peekWindow != null && e.KeyCode == Keys.Enter)
        {
            e.Handled = e.SuppressKeyPress = true;
            if (e.Alt) OpenPeekAtDesktop(); // Hand the preview over to the native app view.
            else _peekEnterPending = true;
            return;
        }
        if (_peekWindow != null && e.KeyCode != Keys.Escape) CloseWindowPeek();
        if (PlacingWebResource)
        {
            if (e.KeyCode == Keys.Escape) HandleEscape();
            else if (_cfg.InputEnabled && e.KeyCode is Keys.Oemplus or Keys.Add or Keys.OemMinus or Keys.Subtract)
            {
                var center = pass.Screen.Bounds;
                double notches = e.KeyCode is Keys.Oemplus or Keys.Add ? 1 : -1;
                ZoomOverview(center.Left + center.Width / 2, center.Top + center.Height / 2, notches);
                _visualFrames.Flush();
                _webResourcePlacement!.RefreshPreview();
            }
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        CancelInertia();
        if (e.KeyCode is not (Keys.Oemplus or Keys.Add or Keys.OemMinus or Keys.Subtract))
            CancelSmoothZoom();
        if (HandleCameraBookmarkKey(pass, e)) return;
        if (TrySkipStartupIntro() || StopTutorialTravel()) { RefreshTourUi();e.SuppressKeyPress = true; e.Handled = true; return; }
        if (!_cfg.InputEnabled) return;
        if (HandleTutorialControlKey(e)) return;

        if (e.KeyCode == Keys.Space && _annotationEditor == null && _composerWindow == null)
        {
            ClearAgentPlugHover();
            ClearAgentContextHover();
            foreach (var p in _passes) p.Cursor = Cursors.Hand;
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (HandleBackgroundKey(e)) return;
        if (e.KeyCode == Keys.Escape)
        {
            HandleEscape();
            e.Handled = true;
            return;
        }

        if (_annotationEditor != null || _shapeEditor != null || _composerWindow != null) return;
        if (HandleInventoryKey(e)) return;
        if (HandleCanvasHistoryKey(e)) return;
        if (e.KeyCode is Keys.Oemplus or Keys.Add or Keys.OemMinus or Keys.Subtract)
        {
            if (!_tools.Active)
            {
                var center = pass.Screen.Bounds;
                double notches = e.KeyCode is Keys.Oemplus or Keys.Add ? 1 : -1;
                ZoomOverview(center.Left + center.Width / 2, center.Top + center.Height / 2, notches);
            }
            e.SuppressKeyPress = true;
            e.Handled = true;
            return;
        }
        if (HandleAnnotationKey(e)) return;
        if (HandleZoneKey(pass, e)) return;
        if (_tools.Active) { e.Handled = true; return; }
        if (_windows.Count == 0) return;

        if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down)
        {
            _windows.SelectNext();
            NavigateToSelected();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up)
        {
            _windows.SelectPrev();
            NavigateToSelected();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter && _windows.SelectedIndex >= 0)
        {
            var entry = _windows.Windows[_windows.SelectedIndex];
            if (!NavigateToWindow(entry.HWnd)) GoToWindow(entry.HWnd, entry.World);
            e.Handled = true;
        }
    }

    private void NavigateToSelected()
    {
        if (_windows.SelectedIndex < 0 || _windows.SelectedIndex >= _windows.Count) return;
        var world = _windows.Windows[_windows.SelectedIndex].World;

        // Center overview camera on selected window (do NOT change zoom)
        _startupIntroLanded = false;
        _camera.CenterOnWorld(world.X, world.Y, world.W, world.H);

        foreach (var p in _passes)
            p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
        ReconcileVisuals();
    }

    private void HandleKeyUp(OverviewOverlay pass, KeyEventArgs e)
    {
        if (RouteAgentContextKey(e, release: true)) return;
        if (DesktopHandoffPending) return;
        if (_peekEnterPending && e.KeyCode == Keys.Enter)
        {
            _peekEnterPending = false;
            if (_peekWindow != null) BeginPeekInteraction();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (PeekWorking) return;
        if (PlacingWebResource) { e.Handled = e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.Space && _annotationEditor == null && _composerWindow == null)
        {
            var pointer = Pointer(pass, new MouseEventArgs(MouseButtons.None, 0, pass.PointToClient(Cursor.Position).X, pass.PointToClient(Cursor.Position).Y, 0));
            pass.Cursor = _tools.CursorAt(pointer) switch
            {
                CanvasCursor.Crosshair => Cursors.Cross,
                CanvasCursor.ResizeNorthWestSouthEast => Cursors.SizeNWSE,
                CanvasCursor.ResizeNorthEastSouthWest => Cursors.SizeNESW,
                CanvasCursor.ResizeNorthSouth => Cursors.SizeNS,
                CanvasCursor.ResizeEastWest => Cursors.SizeWE,
                CanvasCursor.Move => Cursors.SizeAll,
                _ => Cursors.Default
            };
            e.Handled = true;
        }
    }
}
