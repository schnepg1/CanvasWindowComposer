using System;
using System.Collections.Generic;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Owns the per-card agent terminal overlays: opening and disposing them, their entry in
/// the shared layer stack, and their placement over the card they belong to. Extracted
/// from <see cref="OverviewManager"/> so the overlay dictionary and the layer names stop
/// being shared partial state.
/// </summary>
internal sealed class AgentTerminalOverlayHost
{
    private readonly IAgentSessionManager _sessions;
    private readonly CanvasLayerCoordinator _layers;
    private readonly Func<Guid, CanvasAnnotation?> _card;
    private readonly Func<IReadOnlyList<OverviewOverlay>> _passes;
    private readonly Func<CanvasCamera> _camera;
    private readonly Func<bool> _clampBelowTaskbar;
    private readonly Func<bool> _isDisposed;
    private readonly Action<Guid> _collapse;

    private readonly Dictionary<Guid, AgentTerminalOverlayWindow> _open = new();

    internal AgentTerminalOverlayHost(IAgentSessionManager sessions,
        CanvasLayerCoordinator layers,
        Func<Guid, CanvasAnnotation?> card,
        Func<IReadOnlyList<OverviewOverlay>> passes,
        Func<CanvasCamera> camera,
        Func<bool> clampBelowTaskbar,
        Func<bool> isDisposed,
        Action<Guid> collapse)
    {
        _sessions = sessions;
        _layers = layers;
        _card = card;
        _passes = passes;
        _camera = camera;
        _clampBelowTaskbar = clampBelowTaskbar;
        _isDisposed = isDisposed;
        _collapse = collapse;
    }

    internal IReadOnlyDictionary<Guid, AgentTerminalOverlayWindow> Open => _open;

    internal bool TryGet(Guid cardId, out AgentTerminalOverlayWindow overlay) =>
        _open.TryGetValue(cardId, out overlay!);

    internal AgentTerminalOverlayWindow? Show(Guid cardId, CanvasAnnotation? card = null)
    {
        if (_isDisposed()) return null;
        card ??= _card(cardId);
        if (card == null) return null;

        if (_open.TryGetValue(cardId, out var existing))
        {
            Place(existing, card);
            existing.Show();
            existing.Activate();
            existing.Focus();
            return existing;
        }

        var profile = _sessions.FindAgent(card.AgentRole);
        var overlay = new AgentTerminalOverlayWindow(_sessions, cardId, profile, onCollapse: () => _collapse(cardId))
        {
            ClampBelowTaskbar = _clampBelowTaskbar
        };
        _open[cardId] = overlay;
        Register(cardId, overlay);

        var pass = PrimaryPass();
        if (pass != null && pass.IsHandleCreated) overlay.Show(pass);
        else overlay.Show();

        Place(overlay, card);
        _ = overlay.Attach(observe: false);
        overlay.Activate();
        overlay.Focus();
        return overlay;
    }

    internal void Close(Guid cardId)
    {
        if (_open.Remove(cardId, out var overlay))
        {
            Unregister(cardId);
            overlay.Dispose();
        }
    }

    internal void Focus(Guid cardId)
    {
        if (_isDisposed()) return;
        if (_open.TryGetValue(cardId, out var overlay))
        {
            overlay.Activate();
            overlay.Focus();
        }
        else
        {
            Show(cardId);
        }
    }

    internal void CloseAll()
    {
        var overlays = _open.ToArray();
        _open.Clear();
        foreach (var (cardId, overlay) in overlays)
        {
            Unregister(cardId);
            overlay.Dispose();
        }
    }

    /// <summary>
    /// Re-applies the camera transform to every open overlay and drops the ones whose
    /// card collapsed or disappeared.
    /// </summary>
    internal void UpdatePlacement()
    {
        if (_isDisposed() || _open.Count == 0) return;

        var camera = _camera();
        var pass = PrimaryPass();
        double dpiX = (pass?.DeviceDpi ?? 96.0) / 96.0;
        double dpiY = (pass?.DeviceDpi ?? 96.0) / 96.0;
        var monitorBounds = pass != null ? pass.Screen.Bounds : new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var workingArea = pass != null ? pass.Screen.WorkingArea : monitorBounds;
        var transform = new CanvasViewTransform(camera.X, camera.Y, camera.Zoom,
            new CanvasRect(monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height), dpiX, dpiY);

        List<Guid>? toRemove = null;
        foreach (var (cardId, overlay) in _open.ToArray())
        {
            var card = _card(cardId);
            if (card == null || Math.Abs(card.B.Y - card.A.Y) < 180)
            {
                (toRemove ??= new()).Add(cardId);
                continue;
            }

            overlay.UpdatePlacement(transform, card.Bounds, dpiX, dpiY, workingArea);
        }

        if (toRemove != null)
        {
            foreach (var id in toRemove) Close(id);
        }
    }

    private OverviewOverlay? PrimaryPass() =>
        _passes().FirstOrDefault(p => p.Screen.Primary) ?? _passes().FirstOrDefault();

    private void Place(AgentTerminalOverlayWindow overlay, CanvasAnnotation card)
    {
        var camera = _camera();
        var pass = PrimaryPass();
        double dpiX = (pass?.DeviceDpi ?? 96.0) / 96.0;
        double dpiY = (pass?.DeviceDpi ?? 96.0) / 96.0;
        var monitorBounds = pass != null ? pass.Screen.Bounds : new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var workingArea = pass != null ? pass.Screen.WorkingArea : monitorBounds;
        var transform = new CanvasViewTransform(camera.X, camera.Y, camera.Zoom,
            new CanvasRect(monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height), dpiX, dpiY);

        overlay.UpdatePlacement(transform, card.Bounds, dpiX, dpiY, workingArea);
    }

    private static string LayerName(Guid cardId) => $"AgentTerminal:{cardId:N}";

    /// <summary>
    /// Registers the console drawer with the shared layer stack so it participates in the
    /// same topmost raise order as every other canvas panel instead of fighting for z-order.
    /// </summary>
    private void Register(Guid cardId, AgentTerminalOverlayWindow overlay) =>
        _layers.Register(CanvasLayerTier.AgentTerminal, LayerName(cardId),
            overlay.RaiseWithoutActivation,
            () => !overlay.IsDisposed && !overlay.IsClosing && overlay.IsVisible);

    private void Unregister(Guid cardId) => _layers.Unregister(LayerName(cardId));
}
