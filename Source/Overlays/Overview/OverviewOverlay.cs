using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

/// <summary>
/// One per monitor: a borderless form + D3D11 swap chain. Thumbnail state
/// for the pass lives in the shared <see cref="OverviewThumbnails"/>.
/// </summary>
internal sealed class OverviewOverlay : Form
{
    private const float StandardDpi = 96f;
    private readonly bool _useSharedAnnotationClock;
    private int? _monitorDpi;

    public Screen Screen { get; }
    public int OriginX { get { return Screen.Bounds.X; } }
    public int OriginY { get { return Screen.Bounds.Y; } }
    internal int MonitorDpi => _monitorDpi ?? DeviceDpi;
    internal event Action? MonitorDpiChanged;
    internal Func<bool>? IgnoreSecondaryPointerButtons;

    public GridRenderer? Grid { get; private set; }
    private OverviewAnnotationWindow? _annotations;
    internal OverviewAnnotationSurface? AnnotationSurface => _annotations?.Surface;
    private IOverviewAnnotationLayer? _backgroundLayer;
    public void SetBackgroundLayer(IOverviewAnnotationLayer? layer) { _backgroundLayer=layer;_annotations?.SetBackgroundLayer(layer); }
    private IOverviewAnnotationLayer? _ikigaiLayer;
    public void SetIkigaiLayer(IOverviewAnnotationLayer? layer) { _ikigaiLayer = layer; _annotations?.SetIkigaiLayer(layer); }
    private bool _showTaskbar;
    private readonly OverviewTaskbarRegion _taskbarRegion = new();
    private Rectangle[] _taskbarPreviews = Array.Empty<Rectangle>();

    public void SetTaskbarPreviews(Rectangle[] previews)
    {
        _taskbarPreviews = previews;
        SetTaskbarVisible(_showTaskbar);
    }

    public void SetTaskbarVisible(bool visible)
    {
        _showTaskbar = visible;
        _taskbarRegion.Apply(Handle, Bounds, Screen.WorkingArea, visible, _taskbarPreviews);
        _annotations?.SetTaskbarVisible(Screen.WorkingArea, visible, _taskbarPreviews);
    }
    internal bool ClampBelowTaskbar => _showTaskbar;
    internal IReadOnlyList<Rectangle> TaskbarPreviewCutouts => _showTaskbar ? _taskbarPreviews : [];

    internal bool IsOutsideTaskbarRegion(int screenX, int screenY) =>
        !_taskbarRegion.ContainsLocalPoint(screenX - Bounds.Left, screenY - Bounds.Top);

    internal bool IsAnySurfaceAbove(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        if (IsHandleCreated && Visible && CanvasZOrder.IsWindowAbove(Handle, window))
            return true;
        if (_annotations is { IsVisible: true } && CanvasZOrder.IsWindowAbove(_annotations.WindowHandle, window))
            return true;
        if (_desktopHandoffRecovery is { Visible: true, IsDisposed: false, IsHandleCreated: true }
            && CanvasZOrder.IsWindowAbove(_desktopHandoffRecovery.Handle, window))
            return true;
        return false;
    }

    internal void RaiseOwnedChrome(bool clampBelowTaskbar)
    {
        _annotations?.RaiseWithoutActivation(clampBelowTaskbar);
        _desktopHandoffRecovery?.RaiseWithoutActivation(clampBelowTaskbar);
    }

    private DesktopHandoffRecoveryWindow? _desktopHandoffRecovery;

    internal void ShowDesktopHandoffRecovery(Action recover)
    {
        _desktopHandoffRecovery ??= new DesktopHandoffRecoveryWindow(recover) { ClampBelowTaskbar = () => _showTaskbar };
        _desktopHandoffRecovery.ShowFor(this);
    }

    internal void ShowDesktopHandoffRecoveryMap(Action recover, DesktopHandoffRecoveryMap map)
    {
        _desktopHandoffRecovery ??= new DesktopHandoffRecoveryWindow(recover) { ClampBelowTaskbar = () => _showTaskbar };
        _desktopHandoffRecovery.ShowMap(this, map);
    }

    internal CanvasCamera? DesktopHandoffRecoveryCamera => _desktopHandoffRecovery?.RecoveryCamera;

    internal void HideDesktopHandoffRecovery()
    {
        _desktopHandoffRecovery?.Dispose();
        _desktopHandoffRecovery = null;
    }

    private System.Collections.Generic.IReadOnlyList<IOverviewAnnotationLayer> _drawingLayers = Array.Empty<IOverviewAnnotationLayer>();

    public void SetDrawingLayers(System.Collections.Generic.IReadOnlyList<IOverviewAnnotationLayer> layers)
    {
        _drawingLayers = layers;
        _annotations?.SetDrawingLayers(layers);
    }

    public void ShowAnnotations(OverviewAnnotationSnapshot frame)
    {
        StageAnnotations(frame);
        PrepareAnnotations();
        FlushAnnotations();
    }

    internal AgentRuntimePass? AgentRuntimeFrame { get; private set; }

    public void StageAnnotations(OverviewAnnotationSnapshot frame)
    {
        AgentRuntimeFrame = frame.AgentRuntime;
        if (_annotations == null)
        {
            _annotations = new OverviewAnnotationWindow(Handle, useSharedAnimationClock: _useSharedAnnotationClock);
            _annotations.SetDrawingLayers(_drawingLayers);
            _annotations.SetBackgroundLayer(_backgroundLayer);
            _annotations.SetIkigaiLayer(_ikigaiLayer);
            _annotations.SetTaskbarVisible(Screen.WorkingArea, _showTaskbar, _taskbarPreviews);
        }
        _annotations.StageUpdate(frame);
    }

    public void PrepareAnnotations() => _annotations?.PrepareFrame();
    public void FlushAnnotations() => _annotations?.FlushFrame();

    public void SetIntroOpacity(double opacity)
    {
        if (!IsHandleCreated || IsDisposed) return;
        PInvoke.SetLayeredWindowAttributes((HWND)Handle, new COLORREF(0),
            (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
    }

    public IntPtr HitPlaceholderLabel(int x, int y) => _annotations?.HitPlaceholderLabel(x, y) ?? IntPtr.Zero;

    public void HideZones()
    {
        AgentRuntimeFrame = null;
        _annotations?.Clear();
        _annotations?.Hide();
    }

    // Input forwarding callbacks (set by OverviewOverlay coordinator)
    public Action<OverviewOverlay, KeyEventArgs>? OnKey;
    public Action<OverviewOverlay, KeyEventArgs>? OnKeyReleased;
    internal bool IsEnterKeyRepeat { get; private set; }
    public Action<OverviewOverlay, MouseEventArgs>? OnMouseButtonDown;
    public Action<OverviewOverlay, MouseEventArgs>? OnMouseMoved;
    public Action<OverviewOverlay, MouseEventArgs>? OnMouseButtonUp;
    public delegate void OverviewWheelHandler(OverviewOverlay sender, int x, int y, int delta, bool horizontal, bool control, bool shift, bool isTouchpad = false);
    public OverviewWheelHandler? OnWheel;
    public Action<OverviewOverlay, int, int, double>? OnGestureZoom;
    private ulong _lastGestureDistance;
    public Action<OverviewOverlay, MouseEventArgs>? OnMouseDoubleClicked;
    public Action<OverviewOverlay>? OnCaptureLost;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool WindowInteractionActive { get; set; }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_TOOLWINDOW (0x80): keep out of Alt-Tab / taskbar.
            // No WS_EX_LAYERED — Win10+ accepts WS_EX_TRANSPARENT alone for
            // cross-process click-through, so we skip the layered-window
            // compositing path. Click-through is toggled in SetClickThrough.
            // WS_EX_NOREDIRECTIONBITMAP was tried and broke DWM thumbnail
            // compositing (we're the destination of DwmRegisterThumbnail and
            // DWM needs the redirection surface to draw into).
            cp.ExStyle |= 0x80;
            return cp;
        }
    }

    public OverviewOverlay(Screen screen, bool useSharedAnnotationClock = false)
    {
        _useSharedAnnotationClock = useSharedAnnotationClock;
        Text = "Canvas overview";
        Screen = screen;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(15, 15, 15);
        DoubleBuffered = true;
        KeyPreview = true;

        KeyDown += (s, e) => OnKey?.Invoke(this, e);
        KeyUp += (s, e) => OnKeyReleased?.Invoke(this, e);
        MouseDown += (s, e) => OnMouseButtonDown?.Invoke(this, e);
        MouseMove += (s, e) => OnMouseMoved?.Invoke(this, e);
        MouseUp += (s, e) => OnMouseButtonUp?.Invoke(this, e);
        MouseDoubleClick += (s, e) => OnMouseDoubleClicked?.Invoke(this, e);
        MouseCaptureChanged += (_, _) => { if (!Capture) OnCaptureLost?.Invoke(this); };
    }

    /// <summary>Ensure HWND and swap chain are created, sized to the monitor.</summary>
    public void Warmup(bool preferFlip = false)
    {
        var b = Screen.Bounds;
        Location = new Point(b.X, b.Y);
        Size = new Size(b.Width, b.Height);

        _ = Handle; // force HWND creation

        if (Grid == null)
        {
            Grid = new GridRenderer(preferFlip);
            if (!Grid.Initialize(Handle, b.Width, b.Height))
            {
                Grid.Dispose(); Grid = null;
                return;
            }
            using (var g = CreateGraphics())
                Grid.SetDpiScale(g.DpiX / StandardDpi);
            Grid.StartThread();
        }
    }

    public void SetClickThrough(bool enable)
    {
        if (!IsHandleCreated) return;
        HWND h = (HWND)Handle;
        int ex = PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        int flag = (int)WINDOW_EX_STYLE.WS_EX_TRANSPARENT;
        int updated = enable ? (ex | flag) : (ex & ~flag);
        if (updated == ex) return;
        // HTTRANSPARENT only cascades within the same thread (per MSDN), so it
        // can't pass clicks to other apps' windows. WS_EX_TRANSPARENT does, via
        // DWM's input-routing layer.
        PInvoke.SetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, updated);
        PInvoke.SetWindowPos(h, HWND.Null, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Apply mode-dependent ex-style flags in a single round-trip:
    /// <para>
    /// <c>WS_EX_LAYERED</c> prevents Windows DWM and modern graphics runtimes (Chromium, Edge, WPF/Direct3D)
    /// from applying background occlusion throttling (~1 FPS) to the source app while the canvas overlay is active.
    /// Toggled via DWM occlusion bypass during panning, startup animations, window interaction, and PeekWorking ("Work here").
    /// </para>
    /// <para>
    /// <c>WS_EX_NOACTIVATE</c> prevents the overview overlay form from becoming foreground.
    /// </para>
    /// </summary>
    public void SetModeStyle(bool layered, bool noActivate)
    {
        if (!IsHandleCreated) return;
        HWND h = (HWND)Handle;
        int ex = PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        int layeredFlag = (int)WINDOW_EX_STYLE.WS_EX_LAYERED;
        int noActivateFlag = (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        int updated = ex;
        updated = layered    ? (updated | layeredFlag)    : (updated & ~layeredFlag);
        updated = noActivate ? (updated | noActivateFlag) : (updated & ~noActivateFlag);
        if (updated == ex) return;

        bool layeredJustAdded = (ex & layeredFlag) == 0 && layered;
        PInvoke.SetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, updated);
        if (layeredJustAdded)
        {
            // Without SetLayeredWindowAttributes after adding WS_EX_LAYERED the
            // window paints as fully transparent until attributes are set.
            PInvoke.SetLayeredWindowAttributes(h, new COLORREF(0), 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        }
        PInvoke.SetWindowPos(h, HWND.Null, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Grid?.RequestFrame();
    }

    protected override bool ProcessKeyEventArgs(ref Message message)
    {
        const int keyDown = 0x0100, systemKeyDown = 0x0104;
        const long previousKeyState = 1L << 30;
        // WinForms KeyEventArgs omit the native previous-state bit.
        bool previous = IsEnterKeyRepeat;
        IsEnterKeyRepeat = message.Msg is keyDown or systemKeyDown
            && message.WParam.ToInt64() == (long)Keys.Enter
            && (message.LParam.ToInt64() & previousKeyState) != 0;
        try { return base.ProcessKeyEventArgs(ref message); }
        finally { IsEnterKeyRepeat = previous; }
    }

    protected override void WndProc(ref Message m)
    {
        // WinForms releases native capture after any mouse-up, including a secondary button.
        if (m.Msg is (>= 0x204 and <= 0x209) or (>= 0x20B and <= 0x20D)
            && IgnoreSecondaryPointerButtons?.Invoke() == true)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == CanvasZOrder.WM_WINDOWPOSCHANGING)
        {
            CanvasZOrder.ClampWindowPosChanging(Handle, m.LParam, _showTaskbar);
            KeepOwnedChromeAbovePass(m.LParam);
        }
        if (WindowInteractionActive && m.Msg == 0x21) // WM_MOUSEACTIVATE
        {
            m.Result = (IntPtr)3; // MA_NOACTIVATE: leave real typing/shortcuts with the source app.
            return;
        }
        if (m.Msg == NativeInputInterop.WM_GESTURE)
        {
            if (HandleGestureMessage(ref m))
            {
                m.Result = IntPtr.Zero;
                return;
            }
        }
        if (m.Msg is OverviewNavigationInput.MouseWheelMessage or OverviewNavigationInput.MouseHorizontalWheelMessage)
        {
            var wheel = OverviewNavigationInput.DecodeWheel(m.Msg, m.WParam, m.LParam);
            var client = PointToClient(new Point(wheel.ScreenX, wheel.ScreenY));
            bool isTouchpad = false;
            try
            {
                if (NativeInputInterop.GetCurrentInputMessageSource(out var source))
                {
                    isTouchpad = source.deviceType == NativeInputInterop.INPUT_MESSAGE_DEVICE_TYPE.IMDT_TOUCHPAD;
                }
            }
            catch
            {
                // Fallback gracefully on environments where GetCurrentInputMessageSource is unsupported
            }
            OnWheel?.Invoke(this, client.X, client.Y, wheel.Delta, wheel.Horizontal, wheel.Control, wheel.Shift, isTouchpad);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == (int)PInvoke.WM_DPICHANGED)
        {
            // lParam points to a RECT with the suggested new window rect at the new DPI
            var rect = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(m.LParam);
            int w = rect.right - rect.left;
            int h = rect.bottom - rect.top;

            // Extract DPI from wParam (low word = X DPI, high word = Y DPI)
            int dpi = (int)((ulong)m.WParam.ToInt64() & 0xFFFF);

            PInvoke.SetWindowPos((HWND)Handle, HWND.Null, rect.left, rect.top, w, h,
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

            _monitorDpi = dpi;
            Grid?.Resize(w, h);
            Grid?.SetDpiScale(dpi / StandardDpi);
            MonitorDpiChanged?.Invoke();

            m.Result = IntPtr.Zero;
            return;
        }

        base.WndProc(ref m);
        if (m.Msg == 0x1A && IsHandleCreated) // WM_SETTINGCHANGE: taskbar position / auto-hide.
            SetTaskbarVisible(_showTaskbar);
    }

    /// <summary>
    /// The overview form is opaque. A top-most request from WinForms or Windows can
    /// otherwise insert it just below a priority menu but above the WPF annotation
    /// window, hiding zones and agent cards until another layer raise repairs the order.
    /// </summary>
    private unsafe void KeepOwnedChromeAbovePass(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero || CanvasZOrder.IsPositioning(Handle)) return;
        if (_annotations is not { IsVisible: true } annotations) return;
        IntPtr chrome = annotations.WindowHandle;
        if (chrome == IntPtr.Zero || !CanvasZOrder.IsTopmostWindow(Handle)) return;

        var wp = (CanvasZOrder.WindowPos*)lParam;
        const uint skipFlags = (uint)(SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_HIDEWINDOW);
        if ((wp->flags & skipFlags) != 0) return;
        if (wp->hwndInsertAfter == chrome) return;
        // This pass must stay below its annotation surface. Inserting after the
        // annotation keeps any priority menu, dock or taskbar above both.
        wp->hwndInsertAfter = chrome;
    }

    internal bool OwnedChromeNeedsRaise
        => _annotations is { IsVisible: true } annotations
            && annotations.WindowHandle != IntPtr.Zero
            && CanvasZOrder.IsWindowAbove(Handle, annotations.WindowHandle);

    private bool HandleGestureMessage(ref Message m)
    {
        var gi = new NativeInputInterop.GESTUREINFO();
        gi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeInputInterop.GESTUREINFO>();
        if (!NativeInputInterop.GetGestureInfo(m.LParam, ref gi))
            return false;

        if (gi.dwID == NativeInputInterop.GID_ZOOM)
        {
            try
            {
                var client = PointToClient(new Point(gi.ptsLocation.x, gi.ptsLocation.y));
                if ((gi.dwFlags & NativeInputInterop.GF_BEGIN) != 0)
                {
                    _lastGestureDistance = gi.ullArguments;
                }
                else if (_lastGestureDistance != 0 && gi.ullArguments != 0)
                {
                    double currentDist = gi.ullArguments;
                    double ratio = (currentDist - _lastGestureDistance) / (double)_lastGestureDistance;
                    double notches = ratio / OverviewCamera.ZoomStep;
                    if (Math.Abs(notches) > 0.0001)
                    {
                        OnGestureZoom?.Invoke(this, client.X, client.Y, notches);
                        _lastGestureDistance = gi.ullArguments;
                    }
                }

                if ((gi.dwFlags & NativeInputInterop.GF_END) != 0)
                {
                    _lastGestureDistance = 0;
                }
            }
            finally
            {
                NativeInputInterop.CloseGestureInfoHandle(m.LParam);
            }
            return true;
        }

        return false;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _desktopHandoffRecovery?.Dispose();
            _desktopHandoffRecovery = null;
            _annotations?.Close();
            _annotations = null;
            var grid = Grid;
            Grid = null;
            try { grid?.Dispose(); }
            finally { base.Dispose(disposing); }
            return;
        }
        base.Dispose(disposing);
    }
}
