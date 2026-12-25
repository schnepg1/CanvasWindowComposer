using System;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private int _canvasModalDepth;

    internal bool? ShowCanvasModal(Window dialog)
    {
        if (CurrentMode == OverviewMode.Hidden) return dialog.ShowDialog();

        var interop = new WindowInteropHelper(dialog);
        if (interop.Owner == IntPtr.Zero) interop.Owner = CanvasPanelOwner;
        dialog.ShowInTaskbar = false;
        dialog.Topmost = true;

        var hwnd = interop.EnsureHandle();
        var source = HwndSource.FromHwnd(hwnd);
        var ownerScreen = interop.Owner != IntPtr.Zero ? Screen.FromHandle(interop.Owner) : Screen.FromHandle(hwnd);
        var workArea = ownerScreen.WorkingArea;
        var dpiWindow = (HWND)(interop.Owner != IntPtr.Zero ? interop.Owner : hwnd);
        uint dpi = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393) ? PInvoke.GetDpiForWindow(dpiWindow) : 96;
        double scale = dpi > 0 ? dpi / 96.0 : 1;
        dialog.MinWidth = Math.Min(dialog.MinWidth, workArea.Width / scale);
        dialog.MinHeight = Math.Min(dialog.MinHeight, workArea.Height / scale);

        const SET_WINDOW_POS_FLAGS preserveOwner =
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER;
        string layer = $"CanvasModal:{hwnd}";
        var centeredAt = PInvoke.GetWindowRect((HWND)interop.Owner, out var ownerRect)
            ? Rectangle.FromLTRB(ownerRect.left, ownerRect.top, ownerRect.right, ownerRect.bottom)
            : workArea;
        var width = (int)Math.Ceiling(dialog.Width * scale);
        var height = (int)Math.Ceiling(dialog.Height * scale);
        var initial = FitCanvasModal(new Rectangle(
            centeredAt.Left + (centeredAt.Width - width) / 2,
            centeredAt.Top + (centeredAt.Height - height) / 2, width, height), workArea);

        CanvasZOrder.RegisterModalWindow(hwnd);
        _canvasModalDepth++;
        try
        {
            source?.AddHook(OnWindowMessage);
            dialog.Loaded += RaiseModalLayers;
            _layerCoordinator.Register(CanvasLayerTier.ModalDialogs, layer, Raise, () => dialog.IsVisible);
            CanvasZOrder.PlaceAtCeiling(hwnd, ShouldClampCanvasPanelsBelowTaskbar, preserveOwner,
                initial.X, initial.Y, initial.Width, initial.Height);
            return dialog.ShowDialog();
        }
        finally
        {
            _layerCoordinator.Unregister(layer);
            CanvasZOrder.UnregisterModalWindow(hwnd);
            _canvasModalDepth--;
            dialog.Loaded -= RaiseModalLayers;
            if (source is { IsDisposed: false }) source.RemoveHook(OnWindowMessage);
            // Returning activation to an owner can reorder the remaining modal.
            if (_canvasModalDepth > 0) _layerCoordinator.RaiseAbove(CanvasLayerTier.ContextPopups);
        }

        void Raise() => CanvasZOrder.PlaceAtCeiling(hwnd, ShouldClampCanvasPanelsBelowTaskbar,
            preserveOwner | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOMOVE);

        void RaiseModalLayers(object sender, RoutedEventArgs args) =>
            _layerCoordinator.RaiseAbove(CanvasLayerTier.ContextPopups);

        IntPtr OnWindowMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == CanvasZOrder.WM_WINDOWPOSCHANGING)
            {
                CanvasZOrder.ClampWindowPosChanging(handle, lParam, ShouldClampCanvasPanelsBelowTaskbar);
                if (dialog.WindowState != System.Windows.WindowState.Minimized) ConstrainModalPosition(handle, lParam);
            }
            return IntPtr.Zero;
        }
    }

    private static unsafe void ConstrainModalPosition(IntPtr hwnd, IntPtr lParam)
    {
        var position = (CanvasZOrder.WindowPos*)lParam;
        const uint noMove = (uint)SET_WINDOW_POS_FLAGS.SWP_NOMOVE;
        const uint noSize = (uint)SET_WINDOW_POS_FLAGS.SWP_NOSIZE;
        if (position == null || (position->flags & (noMove | noSize)) == (noMove | noSize)
            || (position->flags & (uint)SET_WINDOW_POS_FLAGS.SWP_HIDEWINDOW) != 0
            || !PInvoke.GetWindowRect((HWND)hwnd, out var current)) return;

        bool move = (position->flags & noMove) == 0;
        bool size = (position->flags & noSize) == 0;
        var proposed = new Rectangle(move ? position->x : current.left, move ? position->y : current.top,
            size ? position->cx : current.right - current.left, size ? position->cy : current.bottom - current.top);
        if (proposed.Width <= 0 || proposed.Height <= 0) return;

        // The native proposal already uses physical screen coordinates, including during
        // per-monitor DPI changes and maximize. Pick the monitor the window is moving to.
        var fitted = FitCanvasModal(proposed, Screen.FromRectangle(proposed).WorkingArea);
        if (fitted.Location != proposed.Location)
        {
            position->flags &= ~noMove;
            position->x = fitted.X;
            position->y = fitted.Y;
        }
        if (fitted.Size != proposed.Size)
        {
            position->flags &= ~noSize;
            position->cx = fitted.Width;
            position->cy = fitted.Height;
        }
    }

    private static Rectangle FitCanvasModal(Rectangle proposed, Rectangle workArea)
    {
        int width = Math.Min(proposed.Width, workArea.Width);
        int height = Math.Min(proposed.Height, workArea.Height);
        int x = Math.Clamp(proposed.X, workArea.Left, workArea.Right - width);
        int y = Math.Clamp(proposed.Y, workArea.Top, workArea.Bottom - height);
        return new Rectangle(x, y, width, height);
    }
}
