using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FormsTimer = System.Windows.Forms.Timer;

namespace CanvasDesktop.Overlays;

/// <summary>A tool window in physical screen space: it travels with the camera, never with canvas geometry.</summary>
internal sealed class BackpackWindow : CanvasPanelWindow, IDisposable
{
    public BackpackPanel Panel { get; } = new();
    private ScreenRect _work, _lastPosition;
    private readonly FormsTimer _timer = new() { Interval = 25 };
    private long _arrivalUntil, _pulseStarted;
    private bool _canvasVisible, _disposing;

    public BackpackWindow(ScreenRect work)
    {
        _work = work;
        Title = "Canvas Backpack";
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        Content = Panel; Panel.Margin = new Thickness(3);
        Panel.Drag.DraggingChanged += _ => ApplyLayout();
        Closing += (_, e) =>
        {
            if (_disposing) return;
            e.Cancel = true;
            CloseRequested?.Invoke();
        };
        _timer.Tick += (_, _) =>
        {
            double elapsed = (Environment.TickCount64 - _pulseStarted) / 650.0;
            double scale = elapsed is >= 0 and <= 1 ? 1 + .015 * Math.Sin(elapsed * Math.PI) : 1;
            Panel.RenderTransformOrigin = new Point(.5, .5); Panel.RenderTransform = new ScaleTransform(scale, scale);
            ApplyVisibility();
            if (elapsed > 1 && Environment.TickCount64 > _arrivalUntil) _timer.Stop();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = (HWND)new WindowInteropHelper(this).Handle;
        int style = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        // Clear WS_EX_NOACTIVATE (0x08000000) so mouse clicks activate and grant keyboard focus for search typing.
        PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, style & ~0x08000000);

        var source = HwndSource.FromHwnd((IntPtr)handle);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x0021;
        const int MA_ACTIVATE = 1;
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)MA_ACTIVATE;
        }
        return IntPtr.Zero;
    }

    public event Action? CloseRequested;

    public ScreenRect ScreenBounds
    {
        get
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero && PInvoke.GetWindowRect((HWND)handle, out var rect))
                return new(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
            return new(_work.Left + (_work.Width - (int)Width) / 2, _work.Top, (int)Width, (int)Height);
        }
    }

    public bool ContainsScreenPoint(double x, double y)
    {
        if (!IsVisible) return false;
        var b = ScreenBounds; return x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom;
    }

    public void Present(bool open, bool canvasVisible, ScreenRect work, bool activate = false)
    {
        _work = work; _canvasVisible = canvasVisible;
        Panel.SetOpen(open);
        ApplyLayout();
        if (open && activate) { Activate(); Panel.FocusSearch(); }
    }

    private void ApplyLayout()
    {
        bool expanded = Panel.IsOpen && !Panel.Drag.IsDragging;
        Width = expanded ? 450 : 264;
        Height = expanded ? Math.Min(650, Math.Max(340, _work.Height / Math.Max(1, VisualTreeHelper.GetDpi(this).DpiScaleY) - 150)) : 78;
        Panel.SetAvailableHeight(Height - 6);
        ApplyVisibility(); Position();
    }

    public void NotifyArrival()
    {
        if (!Panel.IsOpen) return;
        _arrivalUntil = Environment.TickCount64 + 8000; _pulseStarted = Environment.TickCount64;
        _timer.Start(); ApplyVisibility(); Position();
    }

    private void ApplyVisibility()
    {
        if (_disposing) return;
        // Closed, the backpack is only the symbol tile under the agents drawer rail.
        bool visible = Panel.IsOpen;
        if (visible && !IsVisible) Show();
        else if (!visible && IsVisible) Hide();
    }

    public void RaiseWithoutActivation()
    {
        if (!IsVisible) return;
        var handle = new WindowInteropHelper(this).Handle;
        CanvasZOrder.PlaceAtCeiling(handle, ShouldClampBelowTaskbar);
    }

    private void Position()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || _disposing || !IsVisible) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Ceiling(Width * dpi.DpiScaleX), height = (int)Math.Ceiling(Height * dpi.DpiScaleY);
        int left = _work.Left + (_work.Width - width) / 2;
        var newPosition = new ScreenRect(left, _work.Top, width, height);
        if (_lastPosition == newPosition) return;
        if (Panel.IsContextMenuOpen) return;
        _lastPosition = newPosition;
        CanvasZOrder.PlaceAtCeiling(handle, ShouldClampBelowTaskbar,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER,
            left, _work.Top, width, height);
    }

    public void Dispose() { if (_disposing) return; _disposing = true; Panel.Drag.Cancel(); _timer.Dispose(); Close(); }
}
