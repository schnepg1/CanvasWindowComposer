using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Owns the mission control window instance: creation, the AI-teams flag transitions
/// that follow its lifetime, which card currently has an expanded terminal, and the
/// anchoring of that terminal to the monitor underneath the card. Window content
/// (mission index, mission, agent) stays with <see cref="OverviewManager"/>.
/// </summary>
internal sealed class MissionWindowHost
{
    private readonly Func<IntPtr> _owner;
    private readonly IAgentSessionManager _sessions;
    private readonly Func<IEnumerable<MissionAgentCard>> _cards;
    private readonly Func<IReadOnlyList<OverviewOverlay>> _passes;
    private readonly Func<ScreenRect> _primaryWorkingArea;
    private readonly Func<bool> _clampBelowTaskbar;
    private readonly Action<bool> _aiTeamsActiveChanged;
    private readonly Action _transitionToHidden;
    private readonly Action<CanvasCamera> _navigate;
    private readonly Action _closed;

    private bool _terminalWasAnchored;

    internal MissionWindowHost(Func<IntPtr> owner,
        IAgentSessionManager sessions,
        Func<IEnumerable<MissionAgentCard>> cards,
        Func<IReadOnlyList<OverviewOverlay>> passes,
        Func<ScreenRect> primaryWorkingArea,
        Func<bool> clampBelowTaskbar,
        Action<bool> aiTeamsActiveChanged,
        Action transitionToHidden,
        Action<CanvasCamera> navigate,
        Action closed)
    {
        _owner = owner;
        _sessions = sessions;
        _cards = cards;
        _passes = passes;
        _primaryWorkingArea = primaryWorkingArea;
        _clampBelowTaskbar = clampBelowTaskbar;
        _aiTeamsActiveChanged = aiTeamsActiveChanged;
        _transitionToHidden = transitionToHidden;
        _navigate = navigate;
        _closed = closed;
    }

    internal MissionControlWindow? Window { get; private set; }

    /// <summary>The card whose terminal drawer is expanded in the window.</summary>
    internal Guid? TerminalCard { get; set; }

    /// <summary>Replaces any open window with a fresh, presentable one.</summary>
    internal MissionControlWindow Create()
    {
        Close();
        var window = new MissionControlWindow(_owner(), _sessions);
        CanvasZOrder.AttachWpfClampHook(window, _clampBelowTaskbar);
        Window = window;
        _aiTeamsActiveChanged(true);
        window.ExternalTerminalOpened += _transitionToHidden;
        window.Closed += (_, _) =>
        {
            Window = null;
            TerminalCard = null;
            _terminalWasAnchored = false;
            _aiTeamsActiveChanged(false);
            _closed();
        };
        return window;
    }

    internal bool Close()
    {
        if (Window == null) return false;
        Window.Close();
        return true;
    }

    /// <summary>
    /// Keeps the expanded terminal inside the monitor that shows most of its card,
    /// or closes the window when the card has scrolled off the canvas.
    /// </summary>
    internal void Position(CanvasCamera camera, bool layoutChanged = false)
    {
        if (Window is not { IsVisible: true } window || !window.HasExpandedTerminal && !layoutChanged
            || TerminalCard is not { } id) return;
        bool collapse = !window.HasExpandedTerminal;
        var card = _cards().FirstOrDefault(item => item.Id == id);
        if (card == null) { Close(); return; }
        var bounds = card.Bounds;
        double left = (bounds.X - camera.X) * camera.Zoom;
        double top = (bounds.Y - camera.Y) * camera.Zoom;
        double width = bounds.Width * camera.Zoom;
        double height = bounds.Height * camera.Zoom;
        var pass = _passes().Where(p => p.Visible).Select(p =>
        {
            var area = p.Screen.WorkingArea;
            double intersection = Math.Max(0, Math.Min(left + width, area.Right) - Math.Max(left, area.Left))
                * Math.Max(0, Math.Min(top + height, area.Bottom) - Math.Max(top, area.Top));
            return (Pass: p, Area: area, Intersection: intersection);
        }).OrderByDescending(p => p.Intersection).FirstOrDefault();
        if (pass.Pass == null) return;
        if (pass.Intersection == 0)
        {
            if (_terminalWasAnchored && !collapse) { Close(); return; }
            if (layoutChanged && !collapse)
            {
                var area = _primaryWorkingArea();
                var center = CanvasSelection.Center(bounds);
                _navigate(new CanvasCamera(center.X - (area.Left + area.Width / 2.0) / camera.Zoom,
                    center.Y - (area.Top + area.Height / 2.0) / camera.Zoom, camera.Zoom));
            }
            return;
        }
        _terminalWasAnchored = !collapse;
        double dpi = pass.Pass.DeviceDpi / 96.0;
        int w = Math.Min(pass.Area.Width, (int)Math.Round((collapse ? 460 : 760) * dpi));
        int h = Math.Min(pass.Area.Height, (int)Math.Round((collapse ? 475 : 560) * dpi));
        int x = (int)Math.Clamp(left, pass.Area.Left, pass.Area.Right - w);
        int y = (int)Math.Clamp(top, pass.Area.Top, pass.Area.Bottom - h);
        var hwnd = (HWND)new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (PInvoke.GetWindowRect(hwnd, out var current) && current.left == x && current.top == y
            && current.right == x + w && current.bottom == y + h) return;
        PInvoke.SetWindowPos(hwnd, default, x, y, w, h,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
    }
}
