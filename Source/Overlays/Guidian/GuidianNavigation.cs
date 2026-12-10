using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop.Overlays;

internal enum GuidianNavigationAction { Return, FocusBrowser, FocusPlace, OpenBrowser }

/// <summary>
/// Navigation priority: return from a destination, then focus an already open
/// browser showing the configured origin, then a saved place, then open a browser.
/// </summary>
internal sealed class GuidianNavigation
{
    private enum OriginKind { None, Place, Window }

    private Guid _desktop;
    private Guid _place;
    private IntPtr _window;
    private OriginKind _kind;
    private CanvasCamera? _start;
    private WorldRect _bounds;
    private GuidianPlace[] _places = [];
    private object? _flight;
    private bool _returning;

    internal readonly record struct GuidianPlace(Guid Id, WorldRect Bounds);
    internal bool HasPlaces => _places.Length > 0;
    internal IntPtr WindowTarget => _kind == OriginKind.Window ? _window : IntPtr.Zero;

    internal static GuidianNavigationAction Decide(bool canReturn, bool hasOpenBrowser, bool hasPlace)
        => canReturn ? GuidianNavigationAction.Return
            : hasOpenBrowser ? GuidianNavigationAction.FocusBrowser
            : hasPlace ? GuidianNavigationAction.FocusPlace
            : GuidianNavigationAction.OpenBrowser;

    internal static bool Eligible(WorkspaceItem item, Guid desktop, string issuer)
    {
        if (desktop == Guid.Empty || item.DesktopId != desktop || item.Placement != WorkspacePlacement.Deliberate
            || item.Bounds.InInventory || item.Bounds.PinnedToScreen || !WorkspaceGeometry.ValidBounds(item.Bounds)
            || item.WebResource == null) return false;
        return Uri.TryCreate(issuer, UriKind.Absolute, out var origin)
            && Uri.TryCreate(item.WebResource.Url, UriKind.Absolute, out var url)
            && origin.Scheme == Uri.UriSchemeHttps && url.Scheme == Uri.UriSchemeHttps
            && origin.UserInfo.Length == 0 && url.UserInfo.Length == 0
            && string.Equals(origin.IdnHost, url.IdnHost, StringComparison.OrdinalIgnoreCase)
            && origin.Port == url.Port;
    }

    internal void Refresh(IEnumerable<WorkspaceItem> items, Guid desktop, string issuer)
    {
        _places = items.Where(item => Eligible(item, desktop, issuer))
            .Select(item => new GuidianPlace(item.Id, item.Bounds)).ToArray();
        if (_start == null) return;
        if (_desktop != desktop) { Clear(); return; }
        // A tracked window is not a saved place: keep its origin and let the
        // overview refresh its world bounds through RefreshWindowBounds.
        if (_kind != OriginKind.Place) return;
        GuidianPlace? place = _places.Where(item => item.Id == _place).Cast<GuidianPlace?>().FirstOrDefault();
        if (place == null) Clear();
        else _bounds = place.Value.Bounds;
    }

    internal GuidianPlace? Nearest(CanvasCamera camera, ScreenRect viewport)
    {
        double x = camera.X + (viewport.X + viewport.Width / 2.0) / camera.Zoom;
        double y = camera.Y + (viewport.Y + viewport.Height / 2.0) / camera.Zoom;
        GuidianPlace? nearest = null;
        double best = double.PositiveInfinity;
        foreach (var item in _places)
        {
            double dx = item.Bounds.X + item.Bounds.W / 2 - x;
            double dy = item.Bounds.Y + item.Bounds.H / 2 - y;
            double distance = dx * dx + dy * dy;
            if (nearest == null || distance < best || (distance == best && item.Id.CompareTo(nearest.Value.Id) < 0))
            { nearest = item; best = distance; }
        }
        return nearest;
    }

    internal void Clear()
    {
        _start = null;
        _place = Guid.Empty;
        _window = IntPtr.Zero;
        _kind = OriginKind.None;
        _desktop = Guid.Empty;
    }

    internal bool CanReturn(CanvasCamera camera, ScreenRect viewport)
    {
        if (_start == null || !double.IsFinite(camera.Zoom) || camera.Zoom <= 0
            || viewport.Width <= 0 || viewport.Height <= 0) return false;
        // Window navigation lands at desktop zoom through GoToWindow (the overview
        // closes), so the fitted-zoom envelope used for saved places does not apply;
        // center proximity alone still proves the user is at the destination.
        if (_kind != OriginKind.Window)
        {
            double fittedZoom = ZoneGeometry.Fit(_bounds, viewport).Zoom;
            if (camera.Zoom < fittedZoom * 0.5 || camera.Zoom > fittedZoom * 2) return false;
        }

        // The place should remain near the middle of the visible screen, even after
        // modest panning or zooming. Compare viewport centers, not camera origins:
        // a zoom around the cursor changes the origin without moving the place.
        double centerX = camera.X + (viewport.X + viewport.Width / 2.0) / camera.Zoom;
        double centerY = camera.Y + (viewport.Y + viewport.Height / 2.0) / camera.Zoom;
        double placeX = _bounds.X + _bounds.W / 2;
        double placeY = _bounds.Y + _bounds.H / 2;
        return Math.Abs(centerX - placeX) * camera.Zoom <= viewport.Width * 0.35
            && Math.Abs(centerY - placeY) * camera.Zoom <= viewport.Height * 0.35;
    }

    internal CanvasCamera? StartingCamera => _start;

    internal bool IsFlightActive(object? currentFlight)
    {
        if (_flight != null && !ReferenceEquals(_flight, currentFlight))
            EndFlight(_flight, completed: false);
        return _flight != null;
    }

    internal void TrackFlight(object? flight, bool returning)
    {
        _flight = flight;
        _returning = returning;
        // Reduced motion completes synchronously before NavigateToCamera returns.
        if (flight == null && returning) Clear();
    }

    internal void EndFlight(object? flight, bool completed)
    {
        if (_flight == null || !ReferenceEquals(_flight, flight)) return;
        bool clearOrigin = completed && _returning;
        _flight = null;
        _returning = false;
        if (clearOrigin) Clear();
    }

    internal CanvasCamera BeginFocus(GuidianPlace place, Guid desktop, CanvasCamera current, ScreenRect viewport)
    {
        _start = current;
        _desktop = desktop;
        _kind = OriginKind.Place;
        _window = IntPtr.Zero;
        _place = place.Id;
        _bounds = place.Bounds;
        var fit = ZoneGeometry.Fit(place.Bounds, viewport);
        return new CanvasCamera(fit.X, fit.Y, fit.Zoom);
    }

    /// <summary>
    /// Records the origin for an automatically found browser window. The caller
    /// lands through NavigateToWindow, so the returned camera is not used; only
    /// the start camera and live world bounds are needed for the Return action.
    /// </summary>
    internal void BeginWindowFocus(IntPtr window, WorldRect bounds, Guid desktop, CanvasCamera current)
    {
        _start = current;
        _desktop = desktop;
        _kind = OriginKind.Window;
        _window = window;
        _place = Guid.Empty;
        _bounds = bounds;
    }

    /// <summary>
    /// Keeps a window origin aligned with its live world rect (moves, resizes,
    /// display changes). A cleared desktop or vanished window drops the origin.
    /// </summary>
    internal void RefreshWindowBounds(IntPtr window, WorldRect? bounds, Guid desktop)
    {
        if (_start == null || _kind != OriginKind.Window || _window != window) return;
        if (_desktop != desktop || bounds is not { } current) { Clear(); return; }
        _bounds = current;
    }
}
