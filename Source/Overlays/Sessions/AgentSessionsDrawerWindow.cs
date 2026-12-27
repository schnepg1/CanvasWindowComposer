using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FormsTimer = System.Windows.Forms.Timer;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Left screen-edge host for the agent sessions drawer. Only the visible rail occupies
/// screen space while folded, so the canvas stays clickable beside it.
/// </summary>
internal sealed class AgentSessionsDrawerWindow : CanvasPanelWindow, IDisposable
{
    private readonly FormsTimer _timer = new() { Interval = 20 };
    private ScreenRect _work, _bounds;
    private bool _disposing, _reduceMotion, _canvasVisible;
    private double _progress, _from, _target;
    private long _animationStarted;

    internal AgentSessionsDrawerState State { get; } = new();
    public AgentSessionsDrawerPanel Panel { get; } = new();

    /// <summary>Raised when the drawer opens so the host can re-read Herdr sessions.</summary>
    public event Action? RefreshRequested;

    internal event Action? CoverageChanged;
    internal bool CoversCanvas => State.IsOpen || _progress > 0;

    public AgentSessionsDrawerWindow(ScreenRect work)
    {
        _work = work;
        Title = "Canvas agent sessions";
        Width = AgentSessionsDrawerPanel.RailWidth;
        Height = AgentSessionsDrawerPanel.FoldedHeight;
        Content = new Grid { ClipToBounds = true, Children = { Panel } };

        Panel.ToggleRequested += Toggle;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !State.IsOpen) return;
            // Escape clears an active filter first, then folds the drawer.
            if (!Panel.ClearFilter()) ClosePeek();
            e.Handled = true;
        };
        Closing += (_, e) => { if (!_disposing) { e.Cancel = true; ClosePeek(); } };
        _timer.Tick += (_, _) => Advance(Environment.TickCount64);
    }

    public ScreenRect ScreenBounds => _bounds;

    public void Toggle()
    {
        if (_disposing) return;
        bool covered = CoversCanvas;
        if (State.IsOpen) State.Close();
        else
        {
            State.Open();
            RefreshRequested?.Invoke();
        }
        Animate();
        if (!covered && CoversCanvas) CoverageChanged?.Invoke();
    }

    public void ClosePeek()
    {
        if (_disposing) return;
        State.Close();
        Animate();
    }

    /// <summary>Shows the rail only while the canvas is in its zoomed workspace mode.</summary>
    public void Present(bool canvasVisible, ScreenRect work, bool reduceMotion)
    {
        if (_disposing) return;
        _work = work;
        _reduceMotion = reduceMotion;
        _canvasVisible = canvasVisible;
        if (!canvasVisible)
        {
            State.Close();
            _progress = _from = _target = 0;
            _timer.Stop();
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();
        Position();
        Animate();
    }

    public void RaiseWithoutActivation()
    {
        if (!IsVisible || _disposing) return;
        CanvasZOrder.PlaceAtCeiling(new WindowInteropHelper(this).Handle, ShouldClampBelowTaskbar);
    }

    private void Animate()
    {
        Advance(Environment.TickCount64);
        if (State.IsOpen || _progress > 0) _timer.Start();
    }

    internal void Advance(long now)
    {
        Panel.SetExpanded(State.IsOpen);
        double target = State.IsOpen ? 1 : 0;
        if (_target != target)
        {
            _from = _progress;
            _target = target;
            _animationStarted = now;
        }
        double t = _reduceMotion ? 1 : Math.Clamp((now - _animationStarted) / 240.0, 0, 1);
        bool covered = CoversCanvas;
        _progress = _from + (_target - _from) * (1 - Math.Pow(1 - t, 3));
        double width = AgentSessionsDrawerPanel.RailWidth + AgentSessionsDrawerPanel.PanelWidth * _progress;
        if (Math.Abs(Width - width) > 0.01) Width = width;
        Position();
        if (State.IsOpen || _progress > 0) return;
        _timer.Stop();
        if (covered) CoverageChanged?.Invoke();
    }

    private void Position()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || _disposing || !_canvasVisible) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double panelHeight = Math.Min(620, Math.Max(240, _work.Height / dpi.DpiScaleY - 40));
        SetHeight(Panel, panelHeight);
        SetHeight(this, State.IsOpen || _progress > 0 ? panelHeight : Math.Min(AgentSessionsDrawerPanel.FoldedHeight, panelHeight));
        int width = (int)Math.Ceiling(Width * dpi.DpiScaleX);
        int height = Math.Min(_work.Height, (int)Math.Ceiling(Height * dpi.DpiScaleY));
        int top = Math.Clamp(_work.Top + (int)Math.Round(190 * dpi.DpiScaleY), _work.Top,
            Math.Max(_work.Top, _work.Bottom - height));
        var bounds = new ScreenRect(_work.Left, top, width, height);
        if (_bounds == bounds) return;
        _bounds = bounds;
        CanvasZOrder.PlaceAtCeiling(handle, ShouldClampBelowTaskbar,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER,
            bounds.X, bounds.Y, width, height);
    }

    /// <summary>Height writes invalidate layout, so unchanged and unset (NaN) values are skipped.</summary>
    private static void SetHeight(FrameworkElement element, double value)
    {
        if (double.IsNaN(element.Height) || Math.Abs(element.Height - value) > 0.5) element.Height = value;
    }

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        _timer.Dispose();
        Close();
    }
}