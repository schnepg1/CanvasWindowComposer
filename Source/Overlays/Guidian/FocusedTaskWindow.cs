using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Passive screen-space card anchored to the top-left of the canvas work area. It never activates
/// and is only visible while the canvas is in its zoomed workspace mode.
/// </summary>
internal sealed class FocusedTaskWindow : CanvasPanelWindow, IDisposable
{
    public FocusedTaskPanel Panel { get; } = new();

    private ScreenRect _work, _bounds;
    private bool _disposing, _canvasVisible;

    /// <summary>Re-raises panels that must stay above the focus pill after every raise.</summary>
    internal Action? AfterRaise { get; set; }

    public FocusedTaskWindow(ScreenRect work)
    {
        _work = work;
        Title = "Canvas focused task";
        Content = Panel;
        SizeToContent = SizeToContent.WidthAndHeight;
        Closing += (_, e) =>
        {
            if (_disposing) return;
            e.Cancel = true;
            Hide();
        };
        Panel.LayoutUpdated += (_, _) =>
        {
            if (IsVisible && !_disposing) Position();
        };
    }

    public void Present(bool canvasVisible, ScreenRect work)
    {
        if (_disposing) return;
        if (work != default) _work = work;
        _canvasVisible = canvasVisible;
        if (!_canvasVisible)
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();
        Position();
        RaiseWithoutActivation();
    }

    public void Update(FocusedTaskState state)
    {
        if (_disposing) return;
        Panel.Update(state);
    }

    public void RaiseWithoutActivation()
    {
        if (_disposing || !_canvasVisible || !IsVisible) return;
        // The layer coordinator raises panels from WinEvent callbacks on other threads, and WPF
        // windows may only be touched by the thread that owns them.
        if (!Dispatcher.CheckAccess())
        {
            try { Dispatcher.BeginInvoke((Action)RaiseWithoutActivation); }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { }
            return;
        }
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (handle == IntPtr.Zero) return;
        CanvasZOrder.PlaceAtCeiling(handle, ShouldClampBelowTaskbar);
        AfterRaise?.Invoke();
    }

    private void Position()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (handle == IntPtr.Zero || _disposing || !_canvasVisible) return;

        Panel.Measure(new Size(Math.Max(120, _work.Width), Math.Max(60, _work.Height)));
        Size desired = Panel.DesiredSize;
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Ceiling((desired.Width > 0 ? Math.Min(320, desired.Width) : 280) * dpi.DpiScaleX);
        int height = (int)Math.Ceiling((desired.Height > 0 ? desired.Height : 44) * dpi.DpiScaleY);
        int left = _work.Left + (int)Math.Round(16 * dpi.DpiScaleX);
        int top = _work.Top + (int)Math.Round(16 * dpi.DpiScaleY);

        var bounds = new ScreenRect(left, top, width, height);
        if (_bounds == bounds) return;
        _bounds = bounds;
        CanvasZOrder.PlaceAtCeiling(handle, ShouldClampBelowTaskbar,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW,
            left, top, width, height);
        AfterRaise?.Invoke();
    }

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        try { Close(); }
        catch (InvalidOperationException) { }
    }
}
