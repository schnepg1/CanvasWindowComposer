using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

internal sealed record AgentRuntimePass(
    IReadOnlyList<(Guid Card, Rect Bounds)> CardBodies,
    IReadOnlyDictionary<Guid, AgentRuntimeView> Cards,
    IReadOnlyDictionary<Guid, Rect> ResendRects,
    Guid? HoveredResend);

/// <summary>Detached scene data. Images are borrowed immutable snapshots, never owned by painters.</summary>
internal sealed record OverviewAnnotationSnapshot(
    IReadOnlyList<ZoneView> Zones, double CameraX, double CameraY, double Zoom, ScreenRect Screen,
    WorldRect? Preview, bool Drawing, IReadOnlyList<WorldRect> Ghosts,
    IReadOnlyList<PlaceholderAnnotation> Placeholders, bool ShowHints, StartupIntroFrame? Intro, bool ShowIntroTitle, string? ToolHint = null,
    bool ReduceMotion = false, long? Timestamp = null, bool MotionActive = false, Guid? SelectedZoneId = null)
{
    public bool ShowZoneResizeHandles { get; init; } = true;
    /// <summary>The single selected agent card. Only that card shows its resize handles.</summary>
    public Guid? FocusedAgentCard { get; init; }
    public IReadOnlyList<WorldRect> BackgroundOccluders { get; init; } = Array.Empty<WorldRect>();
    public string WindowStats { get; init; } = "Active: 0  ·  Minimized: 0 (auto: 0)";
    public string MinimizationStatus { get; init; } = "Auto-minimize: off";
    public bool SimplifyWindowCardsDuringMotion { get; init; }
    public AgentPlugChromeHit? AgentPlugHover { get; init; }
    public Guid? HoveredBeaconZoneId { get; init; }
    public AgentCableKey? AgentTrayHighlight { get; init; }
    public IReadOnlyDictionary<AgentCableKey, CanvasAnnotation> DockedNotes { get; init; } =
        new Dictionary<AgentCableKey, CanvasAnnotation>();
    public Guid? EditingDockedNote { get; init; }
    public IReadOnlyDictionary<Guid, CanvasRect> VisualAgentCardBounds { get; init; } = new Dictionary<Guid, CanvasRect>();
    public IReadOnlyList<AgentCablePose> AgentCables { get; init; } = [];
    public ImmutableArray<AgentContextCircle> AgentContextCircles { get; init; } = [];
    public (AgentCableKey Key, AgentContextHeader Header)? AgentContextHover { get; init; }
    public AgentContextCircle? AgentContextDraft { get; init; }
    public AgentContextPanelLayout? AgentContextPanel { get; init; }
    public string? AgentContextMessage { get; init; }
    public AgentRuntimePass? AgentRuntime { get; init; }
    public bool ShowIkigai { get; init; }
    public bool HudInfoHovered { get; init; }
    public (Guid ZoneId, WorldRect Bounds)? DraggedBeacon { get; init; }

    public static OverviewAnnotationSnapshot Create(IReadOnlyList<ZoneView> zones,
        double x, double y, double zoom, System.Drawing.Rectangle screen, WorldRect? preview, bool drawing,
        IReadOnlyList<WorldRect>? ghosts = null, IReadOnlyList<PlaceholderAnnotation>? placeholders = null,
        bool showHints = true, StartupIntroFrame? intro = null, bool showIntroTitle = false, string? toolHint = null,
        bool reduceMotion = false, long? timestamp = null, bool motionActive = false, Guid? selectedZoneId = null)
        => new(zones.ToArray(), x, y, zoom, new(screen.X, screen.Y, screen.Width, screen.Height),
            preview, drawing, ghosts?.ToArray() ?? Array.Empty<WorldRect>(),
            placeholders?.ToArray() ?? Array.Empty<PlaceholderAnnotation>(), showHints, intro, showIntroTitle, toolHint,
            reduceMotion, timestamp, motionActive, selectedZoneId);
}

internal readonly record struct OverviewAnnotationContext(
    OverviewAnnotationSnapshot Frame, CanvasViewTransform View, DpiScale Dpi, Size Size)
{
    public long Timestamp { get; init; } = Environment.TickCount64;
    public bool ReduceMotion => Frame.ReduceMotion;
    public bool MotionActive => Frame.MotionActive;

    public Rect Project(WorldRect b)
    {
        var rect = View.WorldToDip(new CanvasRect(b.X, b.Y, b.W, b.H));
        return new(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height));
    }

    public FormattedText Text(string value, double size, Brush brush)
        => new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, Dpi.PixelsPerDip);
}

internal interface IOverviewAnnotationLayer
{
    bool HasAnimatedContent => false;
    void Draw(DrawingContext dc, OverviewAnnotationContext context);
}

/// <summary>
/// One passive WPF surface above DWM: placeholders, areas, optional drawing layers,
/// then screen-space HUD. Native ownership and input stay outside the painters.
/// </summary>
internal sealed class OverviewAnnotationSurface : FrameworkElement
{
    private readonly PlaceholderAnnotationLayer _placeholders = new();
    internal PlaceholderAnnotationLayer Placeholders => _placeholders;
    private readonly ZoneAnnotationLayer _zones = new();
    private readonly OverviewHudLayer _hud = new();
    private IReadOnlyList<IOverviewAnnotationLayer> _drawingLayers = Array.Empty<IOverviewAnnotationLayer>();
    private OverviewAnnotationSnapshot? _frame;
    private readonly System.Windows.Threading.DispatcherTimer? _glowTimer;

    public OverviewAnnotationSurface(bool useSharedAnimationClock = false)
    {
        TextOptions.SetTextHintingMode(this, TextHintingMode.Animated);
        if (useSharedAnimationClock) return;

        _glowTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _glowTimer.Tick += (_, _) =>
        {
            if (!HasAnimatedFrameContent) _glowTimer.Stop();
            InvalidateVisual();
        };
        Unloaded += (_, _) => _glowTimer.Stop();
    }
    private IOverviewAnnotationLayer? _backgroundLayer;
    public void SetBackgroundLayer(IOverviewAnnotationLayer? layer) { _backgroundLayer=layer;InvalidateVisual(); }
    private IOverviewAnnotationLayer? _ikigaiLayer;
    public void SetIkigaiLayer(IOverviewAnnotationLayer? layer) { _ikigaiLayer = layer; InvalidateVisual(); }

    public void SetDrawingLayers(IReadOnlyList<IOverviewAnnotationLayer> layers)
    {
        _drawingLayers = layers.ToArray();
        InvalidateVisual();
    }

    public void Update(OverviewAnnotationSnapshot frame)
    {
        _frame = frame;
        Opacity = frame.Intro?.RevealOpacity ?? 1;
        _placeholders.Clear();
        if (_glowTimer is { } timer)
        {
            if (HasAnimatedFrameContent) timer.Start();
            else timer.Stop();
        }
        InvalidateVisual();
    }

    internal bool HasAnimatedFrameContent
        => Opacity > 0 && _frame is { ReduceMotion: false, MotionActive: false } frame
            && !OverviewZoomDefaults.IsTitleOnlyZoom(frame.Zoom)
            && (frame.Placeholders.Any(p => (p.IsActiveWindow || p.IsMinimizedWindow) && p.Opacity >= 0.99)
                || frame.AgentTrayHighlight != null || _drawingLayers.Any(layer => layer.HasAnimatedContent));

    internal void AdvanceAnimationFrame(long timestamp, IReadOnlyList<AgentCablePose>? cables = null,
        AgentCableKey? trayHighlight = null, ImmutableArray<AgentContextCircle>? contextCircles = null,
        (AgentCableKey Key, AgentContextHeader Header)? contextHover = null)
    {
        if (_frame is not { } frame) return;
        _frame = frame with
        {
            Timestamp = timestamp, AgentCables = cables ?? frame.AgentCables, AgentTrayHighlight = trayHighlight,
            AgentContextCircles = contextCircles ?? frame.AgentContextCircles,
            AgentContextHover = contextCircles.HasValue ? contextHover : frame.AgentContextHover
        };
        InvalidateVisual();
    }

    public void ClearAnimation() => _glowTimer?.Stop();

    public IntPtr HitPlaceholderLabel(int x, int y)
    {
        if (_frame == null) return IntPtr.Zero;
        var dpi = VisualTreeHelper.GetDpi(this);
        var view = View(_frame, dpi);
        var point = view.LocalToDip(new CanvasPoint(x, y));
        var world = view.LocalToWorld(new CanvasPoint(x, y));
        foreach (var label in _placeholders.Labels)
            if (label.Rect.Contains(new Point(point.X, point.Y))
                && (label.Card.Occluders == null || !label.Card.Occluders.Any(b =>
                    world.X >= b.X && world.X < b.X + b.W && world.Y >= b.Y && world.Y < b.Y + b.H)))
                return label.Card.Handle;
        return IntPtr.Zero;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_frame == null) return;
        var trace = CanvasPerformanceEvents.Log;
        bool tracing = trace.IsEnabled();
        long started = tracing ? Stopwatch.GetTimestamp() : 0;
        var dpi = VisualTreeHelper.GetDpi(this);
        var context = new OverviewAnnotationContext(_frame, View(_frame, dpi), dpi, RenderSize) { Timestamp = _frame.Timestamp ?? Environment.TickCount64 };
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        bool titleOnly = OverviewZoomDefaults.IsTitleOnlyZoom(context.View.Zoom);
        _backgroundLayer?.Draw(dc, context);
        if (!titleOnly) _ikigaiLayer?.Draw(dc, context);
        long cardsStarted = tracing ? Stopwatch.GetTimestamp() : 0;
        _placeholders.Draw(dc, context);
        if (tracing)
            trace.Operation("PlaceholderWpfDrawUi", cardsStarted, Stopwatch.GetElapsedTime(cardsStarted).TotalMilliseconds,
                (int)NativeOperationStatus.Succeeded, context.Frame.Placeholders.Count);
        _zones.Draw(dc, context);
        if (!titleOnly)
            foreach (var layer in _drawingLayers) layer.Draw(dc, context);
        _zones.DrawCenteredTitles(dc, context);
        _hud.Draw(dc, context);
        _zones.DrawBeaconTooltip(dc, context);
        AgentContextRadiusOverlay.DrawModal(dc, context);
        dc.Pop();
        if (tracing)
            trace.Operation("OverviewWpfDrawUi", started, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                (int)NativeOperationStatus.Succeeded, context.Frame.Placeholders.Count);
    }

    private static CanvasViewTransform View(OverviewAnnotationSnapshot frame, DpiScale dpi)
        => new(frame.CameraX, frame.CameraY, frame.Zoom,
            new(frame.Screen.X, frame.Screen.Y, frame.Screen.Width, frame.Screen.Height), dpi.DpiScaleX, dpi.DpiScaleY);
}

internal sealed class OverviewHudLayer : IOverviewAnnotationLayer
{
    internal const double InfoButtonDiameter = 36, InfoButtonMargin = 16;
    private static readonly Brush HudFill = FrozenBrush(Color.FromArgb(240, 23, 29, 41));
    private static readonly Brush HudHoverFill = FrozenBrush(Color.FromArgb(250, 34, 52, 68));
    private static readonly Brush TooltipFill = FrozenBrush(Color.FromArgb(248, 16, 22, 31));
    private static readonly Brush GaugeInk = FrozenBrush(Color.FromRgb(165, 235, 224));
    private static readonly Pen HudBorder = FrozenPen(Color.FromArgb(255, 70, 92, 110), 1);
    private static readonly Pen GaugePen = FrozenPen(Color.FromRgb(165, 235, 224), 1.8);
    private static readonly Pen NeedlePen = FrozenPen(Color.FromRgb(234, 196, 135), 1.8);

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness)
    {
        var pen = new Pen(FrozenBrush(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    internal static (double X, double Y) InfoButtonCenter(double dipWidth)
        => (dipWidth - InfoButtonMargin - InfoButtonDiameter / 2, InfoButtonMargin + InfoButtonDiameter / 2);

    internal static bool HitInfoButton(double dipX, double dipY, double dipWidth)
    {
        var (cx, cy) = InfoButtonCenter(dipWidth);
        double dx = dipX - cx, dy = dipY - cy, radius = InfoButtonDiameter / 2;
        return dx * dx + dy * dy <= radius * radius;
    }

    private static Point OnCircle(double cx, double cy, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        return new Point(cx + Math.Cos(radians) * radius, cy + Math.Sin(radians) * radius);
    }

    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        if (context.Frame.Intro is { } intro && context.Frame.ShowIntroTitle)
            StartupIntroTitle.Draw(dc, context.Size, context.Dpi, intro);
        if (!context.Frame.ShowHints) return;

        var (cx, cy) = InfoButtonCenter(context.Size.Width);
        double radius = InfoButtonDiameter / 2;
        bool hovered = context.Frame.HudInfoHovered;
        dc.DrawEllipse(hovered ? HudHoverFill : HudFill, HudBorder, new Point(cx, cy), radius, radius);

        // Speedometer-style performance symbol.
        var arc = new StreamGeometry();
        using (var geometry = arc.Open())
        {
            geometry.BeginFigure(OnCircle(cx, cy, 7.5, 205), false, false);
            geometry.ArcTo(OnCircle(cx, cy, 7.5, 335), new Size(7.5, 7.5), 0, false,
                SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, GaugePen, arc);
        dc.DrawLine(NeedlePen, new Point(cx, cy), OnCircle(cx, cy, 7.2, 305));
        dc.DrawEllipse(GaugeInk, null, new Point(cx, cy), 2, 2);

        if (hovered)
        {
            double maxWidth = Math.Max(180, Math.Min(420, context.Size.Width - 40));
            var stats = context.Text(context.Frame.WindowStats, 12, Brushes.White);
            var status = context.Text(context.Frame.MinimizationStatus, 11.5, GaugeInk);
            stats.MaxTextWidth = maxWidth;
            status.MaxTextWidth = maxWidth;
            double width = Math.Max(stats.Width, status.Width) + 24;
            double height = stats.Height + status.Height + 18;
            double left = Math.Max(12, cx + radius - width);
            double top = cy + radius + 8;
            dc.DrawRoundedRectangle(TooltipFill, HudBorder, new Rect(left, top, width, height), 10, 10);
            dc.DrawText(stats, new Point(left + 12, top + 8));
            dc.DrawText(status, new Point(left + 12, top + 8 + stats.Height));
        }

        if (!string.IsNullOrWhiteSpace(context.Frame.ToolHint))
        {
            var status = context.Text(context.Frame.ToolHint, 13, Brushes.White);
            double y = 62;
            dc.DrawRoundedRectangle(HudFill, null, new Rect(20, y, status.Width + 28, status.Height + 16), 10, 10);
            dc.DrawText(status, new Point(34, y + 8));
        }
    }
}
