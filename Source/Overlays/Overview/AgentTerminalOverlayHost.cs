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
    private readonly Func<IAgentSessionManager> _sessions;
    private readonly CanvasLayerCoordinator _layers;
    private readonly Func<Guid, CanvasAnnotation?> _card;
    private readonly Func<IReadOnlyList<OverviewOverlay>> _passes;
    private readonly Func<CanvasCamera> _camera;
    private readonly Func<bool> _clampBelowTaskbar;
    private readonly Func<bool> _isDisposed;
    private readonly Func<bool> _cardsVisible;
    private readonly Func<ScreenRect?>? _dockBounds;
    private readonly Action<Guid> _collapse;
    private readonly Action<Guid> _dock;
    private readonly Action<Guid, AgentConsoleMode> _setMode;
    private readonly Func<Guid, string, bool>? _fork;
    private readonly Action<Guid>? _inspect;
    private readonly Action<Guid, AgentCardTranscriptSummary>? _summary;
    private readonly Func<Guid, HerdrSessions.Terminal?>? _observedTerminal;

    private readonly Dictionary<Guid, AgentTerminalOverlayWindow> _open = new();

    internal AgentTerminalOverlayHost(Func<IAgentSessionManager> sessions,
        CanvasLayerCoordinator layers,
        Func<Guid, CanvasAnnotation?> card,
        Func<IReadOnlyList<OverviewOverlay>> passes,
        Func<CanvasCamera> camera,
        Func<bool> clampBelowTaskbar,
        Func<bool> isDisposed,
        Action<Guid> collapse,
        Action<Guid, AgentConsoleMode> setMode,
        Func<Guid, string, bool>? fork = null,
        Action<Guid>? inspect = null,
        Action<Guid, AgentCardTranscriptSummary>? summary = null,
        Func<Guid, HerdrSessions.Terminal?>? observedTerminal = null,
        Action<Guid>? dock = null,
        Func<bool>? cardsVisible = null,
        Func<ScreenRect?>? dockBounds = null)
    {
        _sessions = sessions;
        _layers = layers;
        _card = card;
        _passes = passes;
        _camera = camera;
        _clampBelowTaskbar = clampBelowTaskbar;
        _isDisposed = isDisposed;
        _cardsVisible = cardsVisible ?? (() => true);
        _dockBounds = dockBounds;
        _collapse = collapse;
        _dock = dock ?? collapse;
        _setMode = setMode;
        _fork = fork;
        _inspect = inspect;
        _summary = summary;
        _observedTerminal = observedTerminal;
    }

    internal IReadOnlyDictionary<Guid, AgentTerminalOverlayWindow> Open => _open;

    internal bool TryGet(Guid cardId, out AgentTerminalOverlayWindow overlay) =>
        _open.TryGetValue(cardId, out overlay!);

    internal AgentTerminalOverlayWindow? Show(Guid cardId)
    {
        if (_isDisposed() || !_cardsVisible()) return null;
        var card = _card(cardId);
        if (card == null) return null;

        if (_open.TryGetValue(cardId, out var existing))
        {
            if (existing.Mode != card.AgentConsoleMode)
            {
                existing.SetMode(card.AgentConsoleMode);
                _ = existing.Attach(observe: false);
            }
            Place(existing, card);
            FocusVisible(existing);
            return existing;
        }

        var sessions = _sessions();
        var profile = sessions.FindAgent(card.AgentRole);
        var overlay = new AgentTerminalOverlayWindow(sessions, cardId, profile,
            onCollapse: () => _collapse(cardId),
            mode: card.AgentConsoleMode,
            workingFolder: card.AgentWorkingFolder,
            fork: transcript => ForkChat(cardId, transcript),
            // A popped-out drawer docks back into Mission Control through the manager.
            // The draft was already saved on the last composer change, so the docked
            // pane opens with exactly what the user typed here.
            onDock: _inspect is { } inspect
                ? () =>
                {
                    if (_open.TryGetValue(cardId, out var docked) && docked.ConsolePane is AgentChatPane chat)
                        chat.SaveDraft();
                    inspect(cardId);
                    _dock(cardId);
                }
                : null)
        {
            ClampBelowTaskbar = _clampBelowTaskbar,
            DockBounds = _dockBounds
        };
        overlay.ObservedTerminal = _observedTerminal is { } observedTerminal ? () => observedTerminal(cardId) : null;
        overlay.IsVisibleChanged += (_, _) =>
        {
            if (overlay.IsVisible) _layers.RaiseAbove(CanvasLayerTier.AgentTerminal);
        };
        overlay.Activated += (_, _) => _layers.RaiseAbove(CanvasLayerTier.AgentTerminal);
        overlay.ModeChangeRequested += mode => _setMode(cardId, mode);
        if (_summary is { } publish)
            overlay.TranscriptSummaryChanged += summary => publish(cardId, summary);
        _open[cardId] = overlay;
        Register(cardId, overlay);

        // Assign ownership before placement. Only the drawer layout may make a window visible.
        if (PrimaryPass() is { IsHandleCreated: true } pass) overlay.SetOwner(pass.Handle);
        Place(overlay, card);
        _ = overlay.Attach(observe: false);
        FocusVisible(overlay);
        return overlay;
    }

    private bool ForkChat(Guid cardId, string transcript) =>
        _fork is { } fork && fork(cardId, transcript);

    internal void Close(Guid cardId)
    {
        if (_open.Remove(cardId, out var overlay))
        {
            Unregister(cardId);
            overlay.Dispose();
        }
    }

    private static void FocusVisible(AgentTerminalOverlayWindow overlay)
    {
        if (!overlay.IsVisible) return;
        overlay.Activate();
        overlay.Focus();
    }

    internal void Focus(Guid cardId)
    {
        Show(cardId);
    }

    internal void HideAll()
    {
        foreach (var overlay in _open.Values) overlay.HideOverlay();
    }

    /// <summary>Swaps an open drawer to the requested presentation and reattaches it.</summary>
    internal void SetMode(Guid cardId, AgentConsoleMode mode)
    {
        if (_isDisposed() || !_open.TryGetValue(cardId, out var overlay)) return;
        if (overlay.Mode == mode) return;
        overlay.SetMode(mode);
        _ = overlay.Attach(observe: false);
    }

    /// <summary>Re-applies the current terminal font size to every open console.</summary>
    internal void ApplyFontScale()
    {
        foreach (var overlay in _open.Values) overlay.ApplyFontScale();
    }

    /// <summary>Re-reads live agent state into every open drawer header.</summary>
    internal void ApplyAgentStates()
    {
        foreach (var overlay in _open.Values) overlay.RefreshAgentState();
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
    internal void UpdatePlacement(IReadOnlyDictionary<Guid, CanvasRect>? previews = null)
    {
        if (_isDisposed() || _open.Count == 0) return;

        if (!_cardsVisible())
        {
            HideAll();
            return;
        }

        var monitors = _passes().Select(TerminalPlacement.FromPass).ToArray();
        var camera = _camera();

        List<Guid>? toRemove = null;
        foreach (var (cardId, overlay) in _open.ToArray())
        {
            var card = _card(cardId);
            if (card == null || TerminalPlacement.CardTooShortToDraw(card.A.Y, card.B.Y))
            {
                (toRemove ??= new()).Add(cardId);
                continue;
            }

            var bounds = previews != null && previews.TryGetValue(cardId, out var preview) ? preview : card.Bounds;
            Place(overlay, bounds, camera, monitors);
        }

        if (toRemove != null)
        {
            foreach (var id in toRemove) Close(id);
        }
    }

    private OverviewOverlay? PrimaryPass() =>
        _passes().FirstOrDefault(p => p.Screen.Primary) ?? _passes().FirstOrDefault();

    private void Place(AgentTerminalOverlayWindow overlay, CanvasAnnotation card) =>
        Place(overlay, card.Bounds, _camera(), _passes().Select(TerminalPlacement.FromPass).ToArray());

    internal double ExpansionDpi(CanvasRect bounds, bool flyToPrimary)
    {
        var monitors = _passes().Select(TerminalPlacement.FromPass).ToArray();
        var monitor = flyToPrimary ? TerminalPlacement.PrimaryPlacement(monitors)
            : MonitorForCard(bounds, _camera(), monitors);
        return monitor.DeviceDpi / 96.0;
    }

    private static PlacementMonitor MonitorForCard(CanvasRect bounds, CanvasCamera camera,
        IReadOnlyList<PlacementMonitor> monitors)
    {
        int index = TerminalPlacement.MonitorFor((bounds.X - camera.X) * camera.Zoom,
            (bounds.Y - camera.Y) * camera.Zoom, bounds.Width * camera.Zoom, bounds.Height * camera.Zoom, monitors);
        return index >= 0 ? monitors[index] : TerminalPlacement.NoMonitor;
    }

    private static void Place(AgentTerminalOverlayWindow overlay, CanvasRect bounds,
        CanvasCamera camera, IReadOnlyList<PlacementMonitor> monitors)
    {
        var monitor = MonitorForCard(bounds, camera, monitors);
        var area = monitor.WorkingArea;
        double dpi = monitor.DeviceDpi / 96.0;
        var transform = new CanvasViewTransform(camera.X, camera.Y, camera.Zoom,
            new CanvasRect(monitor.Bounds.X, monitor.Bounds.Y, monitor.Bounds.Width, monitor.Bounds.Height), dpi, dpi);
        overlay.UpdatePlacement(transform, bounds, dpi, dpi,
            new System.Drawing.Rectangle(area.X, area.Y, area.Width, area.Height));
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
