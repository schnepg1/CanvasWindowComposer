namespace CanvasDesktop.Overlays;

/// <summary>Normalizes Windows wheel messages, including precision touchpad scroll and pinch.</summary>
internal static class OverviewNavigationInput
{
    public const int MouseWheelMessage = 0x020A;
    public const int MouseHorizontalWheelMessage = 0x020E;
    private const double WheelDelta = 120.0;

    public static (int ScreenX, int ScreenY, int Delta, bool Horizontal, bool Control, bool Shift) DecodeWheel(
        int message, nint wParam, nint lParam)
    {
        long word = wParam;
        long position = lParam;
        return (unchecked((short)(position & 0xffff)),
            unchecked((short)((position >> 16) & 0xffff)),
            unchecked((short)((word >> 16) & 0xffff)),
            message == MouseHorizontalWheelMessage,
            (word & 0x0008) != 0,
            (word & 0x0004) != 0);
    }

    // Preserve fractional deltas for smooth wheel and touchpad input.
    public static (double PanX, double PanY, double ZoomNotches) TranslateWheel(
        int delta, bool horizontal, bool control, bool shift = false, bool isTouchpad = false)
    {
        if (isTouchpad)
        {
            // Touchpad input:
            // - Pinch gesture is sent as Ctrl+wheel -> Zoom
            // - 2-finger horizontal scroll -> Pan X
            // - 2-finger vertical scroll -> Pan Y
            if (control) return (0, 0, delta / WheelDelta);
            if (horizontal || shift) return (delta, 0, 0);
            return (0, delta, 0);
        }

        // Physical mouse input / synthetic fallback:
        // - Shift+wheel or horizontal tilt -> Pan X
        // - Ctrl+wheel -> Pan Y (the canvas-navigation modifier)
        // - Bare wheel -> Zoom (canvas overview default)
        if (horizontal || shift) return (delta, 0, 0);
        return control ? (0, delta, 0) : (0, 0, delta / WheelDelta);
    }
}
