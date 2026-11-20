using System;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal readonly record struct AgentCardLayout(Rect Card)
{
    public const double MaximumTelemetryWidth = 248;

    public static bool IsCompact(CanvasRect worldBounds) => worldBounds.Height <= 60;
    public static bool IsVisible(CanvasRect dipBounds) => dipBounds.Width >= 6 && dipBounds.Height >= 4;

    public static AgentCardLayout FromDip(CanvasRect bounds) =>
        new(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));

    public bool HasCardControls => Card.Width >= 160 && Card.Height >= 50;

    public Rect? AvatarRect => HasCardControls ? new Rect(Card.X + 10, Card.Y + 10, 26, 26) : null;
    public Rect? CloseRect => HasCardControls ? new Rect(Card.Right - 30, Card.Y + 12, 20, 20) : null;
    public Rect? PlayStopRect => HasCardControls ? new Rect(Card.Right - 82, Card.Y + 11, 48, 22) : null;
    public Rect? TitleRect => HasCardControls
        ? new Rect(Card.X + 42, Card.Y + 12, Math.Max(10, Card.Width - 132), 20)
        : null;
    public Rect? TelemetryRect => HasCardControls && Card.Height >= 75
        ? new Rect(Card.X + 10, Card.Y + 42, Math.Min(MaximumTelemetryWidth, Card.Width - 20), 24)
        : null;
    public Rect? EnvironmentRect => HasCardControls && Card.Height >= 105
        ? new Rect(Card.X + 10, Card.Y + 72, Math.Min(Card.Width - 20, 256), 22)
        : null;
    public Rect? ConsoleToggleRect => HasCardControls && Card.Height >= 135
        ? new Rect(Card.X + 10, Card.Bottom - 34, Math.Max(20, Card.Width - 20), 26)
        : null;
    public Rect? TerminalDrawerRect => HasCardControls && Card.Height >= 180
        ? new Rect(Card.X + 10, Card.Y + 102, Math.Max(20, Card.Width - 20), Math.Max(10, Card.Height - 146))
        : null;
}

internal static class MissionCardLayout
{
    // Native terminal placement retains its established world-space geometry.
    public static CanvasRect TerminalDrawerRect(CanvasRect card) =>
        new(card.X + 10, card.Y + 108, Math.Max(20, card.Width - 20), Math.Max(10, card.Height - 150));
}
