using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal readonly record struct AgentCardLayout(Rect Card)
{
    public const double MaximumTelemetryWidth = 248;
    public const double SocketRadius = 7;
    private const double SocketTravel = 10;

    /// <summary>
    /// Layout scale of this card box. Rows, paddings and text sizes multiply by it, so a larger
    /// card shows larger text instead of more empty space.
    /// </summary>
    public double Scale => AgentCardScale.ForSize(Card.Width, Card.Height);

    public static IReadOnlyList<AgentPlugSocket> PlugSockets { get; } = Array.AsReadOnly<AgentPlugSocket>(
    [
        new(AgentPlugKind.Role, "Role", new(0, -1), Color.FromRgb(245, 158, 11)),
        new(AgentPlugKind.Context, "Context", new(1, 0), Color.FromRgb(16, 185, 129)),
        new(AgentPlugKind.KnowledgeBrain, "Knowledge Brain", new(0, 1), Color.FromRgb(139, 92, 246)),
        new(AgentPlugKind.Rules, "Rules & Prohibitions", new(-1, 0), Color.FromRgb(239, 68, 68)),
        new(AgentPlugKind.Skills, "Skills", new(0.75, 1), Color.FromRgb(6, 182, 212))
    ]);

    public static bool IsCompact(CanvasRect worldBounds) => worldBounds.Height <= AgentCardPlugsState.CompactCardWorldHeight;
    public static bool IsVisible(CanvasRect dipBounds) => dipBounds.Width >= 6 && dipBounds.Height >= 4;

    public static AgentCardLayout FromDip(CanvasRect bounds) =>
        new(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));

    public bool HasCardControls => Card.Width >= 160 && Card.Height >= 50;
    public Rect? PlugGearRect => HasCardControls ? new Rect(Card.Left - 6, Card.Top - 16, 24, 24) : null;

    public Point SocketAnchor(AgentPlugSocket socket) => new(
        Card.Left + Card.Width * (1 + socket.Normal.X) / 2,
        Card.Top + Card.Height * (1 + socket.Normal.Y) / 2);

    public static CanvasPoint SocketWorldAnchor(CanvasRect card, AgentPlugKind kind)
    {
        var normal = PlugSockets[(int)kind].Normal;
        return new(card.X + card.Width * (1 + normal.X) / 2, card.Y + card.Height * (1 + normal.Y) / 2);
    }

    public Point SocketCenter(AgentPlugSocket socket, double progress) =>
        SocketAnchor(socket) + socket.Normal * (SocketTravel * progress);

    public Rect SocketRect(AgentPlugSocket socket, double progress)
    {
        var center = SocketCenter(socket, progress);
        return new(center.X - SocketRadius, center.Y - SocketRadius, 2 * SocketRadius, 2 * SocketRadius);
    }

    public Rect PlugVisualBounds(Rect gear, AgentPlugAnimationSample sample)
    {
        var bounds = Rect.Union(Card, gear);
        foreach (var socket in PlugSockets)
        {
            double progress = sample.Socket(socket.Kind);
            if (progress > 0) bounds.Union(SocketRect(socket, progress));
        }
        return bounds;
    }

    public Rect? AvatarRect => HasCardControls
        ? new Rect(Card.X + 10 * Scale, Card.Y + 10 * Scale, 26 * Scale, 26 * Scale)
        : null;
    public Rect? CloseRect => HasCardControls
        ? new Rect(Card.Right - 30 * Scale, Card.Y + 12 * Scale, 20 * Scale, 20 * Scale)
        : null;
    public Rect? PlayStopRect => HasCardControls
        ? new Rect(Card.Right - 82 * Scale, Card.Y + 11 * Scale, 48 * Scale, 22 * Scale)
        : null;
    public Rect? TitleRect => HasCardControls
        ? new Rect(Card.X + 42 * Scale, Card.Y + 12 * Scale, Math.Max(10, Card.Width - 132 * Scale), 20 * Scale)
        : null;
    public Rect? TelemetryRect => HasCardControls && Card.Height >= 75 * Scale
        ? new Rect(Card.X + 10 * Scale, Card.Y + 42 * Scale,
            Math.Min(MaximumTelemetryWidth * Scale, Card.Width - 20 * Scale), 24 * Scale)
        : null;
    public Rect? ContextResendRect(bool compact, IReadOnlyList<Rect> terminalOccluders)
    {
        if (compact || TelemetryRect is not { } rect) return null;
        foreach (var occluder in terminalOccluders)
            if (rect.IntersectsWith(occluder)) return null;
        return rect;
    }
    public Rect? EnvironmentRect => HasCardControls && Card.Height >= 105 * Scale
        ? new Rect(Card.X + 10 * Scale, Card.Y + 72 * Scale,
            Math.Min(Card.Width - 20 * Scale, 256 * Scale), 22 * Scale)
        : null;
    public Rect? ConsoleToggleRect => HasCardControls && Card.Height >= 135 * Scale
        ? new Rect(Card.X + 10 * Scale, Card.Bottom - 34 * Scale, Math.Max(20, Card.Width - 20 * Scale), 26 * Scale)
        : null;
    public Rect? TerminalDrawerRect => HasCardControls && Card.Height >= 180 * Scale
        ? new Rect(Card.X + 10 * Scale, Card.Y + 102 * Scale,
            Math.Max(20, Card.Width - 20 * Scale), Math.Max(10, Card.Height - 146 * Scale))
        : null;
}

internal readonly record struct AgentPlugSocket(AgentPlugKind Kind, string Label, Vector Normal, Color Color);

// A null socket identifies the gear badge.
internal readonly record struct AgentPlugChromeHit(Guid CardId, AgentPlugKind? Socket)
{
    public bool IsGear => Socket == null;
}

internal static class MissionCardLayout
{
    // Native terminal placement retains its established world-space geometry and follows the
    // card's own layout scale, so the overlay always covers the drawer the card draws.
    public static CanvasRect TerminalDrawerRect(CanvasRect card)
    {
        double scale = AgentCardScale.ForBounds(card);
        return new(card.X + 10 * scale, card.Y + 108 * scale,
            Math.Max(20, card.Width - 20 * scale), Math.Max(10, card.Height - 150 * scale));
    }
}
