using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.AgentPlugRenderer;

namespace CanvasDesktop;

internal static class AgentPlugNodeRenderer
{
    public const double Width = 228, Height = 84;
    private static readonly Brush Fill = Freeze(new SolidColorBrush(Color.FromRgb(25, 28, 39)));
    private static readonly Brush Text = Freeze(new SolidColorBrush(Color.FromRgb(225, 231, 243)));
    private static readonly Brush Disabled = Freeze(new SolidColorBrush(Color.FromRgb(147, 152, 167)));
    private static readonly Pen Outline = Freeze(new Pen(Disabled, 1));
    private static readonly Pen Dashed = Freeze(new Pen(Disabled, 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen[] Accents = AgentCardLayout.PlugSockets
        .Select(socket => Freeze(new Pen(Freeze(new SolidColorBrush(socket.Color)), 1.5))).ToArray();
    private static readonly Geometry[] Icons =
    [
        Icon("M 3,16 L 8,10 M 7,12 C 8,4 13,1 18,2 C 18,7 14,12 7,12 M 10,9 L 15,5 M 2,18 L 15,18 Q 19,18 18,14 L 12,14"),
        Icon("M 2,3 H 18 V 17 H 2 Z M 6,6 H 14 V 13 H 6 Z M 10,4 V 8"),
        Icon("M 10,4 C 8,-1 3,1 3,5 C -1,6 0,11 2,12 C 1,17 7,20 10,16 C 13,20 19,17 18,12 C 20,11 21,6 17,5 C 17,1 12,-1 10,4 Z M 10,4 V 16 M 3,5 Q 7,5 7,9 M 17,5 Q 13,5 13,9 M 2,12 Q 5,10 7,13 M 18,12 Q 15,10 13,13"),
        Icon("M 10,1 A 9,9 0 1 1 9.99,1 Z M 4,4 L 16,16")
    ];
    private static readonly Geometry Search = Icon("M 7,1 A 6,6 0 1 1 6.99,1 Z M 11,11 L 18,18");
    private static readonly Geometry Chevron = Icon("M 0,0 L 4,4 L 8,0");

    public static Rect Bounds(Point anchor) => new(anchor - new Vector(5, 5), new Size(Width + 6, Height + 6));

    public static void Draw(DrawingContext dc, OverviewAnnotationContext context, AgentPlugKind kind, Point anchor, double opacity)
    {
        if (opacity <= 0) return;
        var accent = Accents[(int)kind];
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(anchor.X, anchor.Y));
        dc.DrawRoundedRectangle(Fill, accent, new Rect(0, 0, Width, Height), 8, 8);
        dc.DrawEllipse(accent.Brush, null, new Point(), 4, 4);
        DrawIcon(dc, Icons[(int)kind], accent, 14, 12);
        var title = kind == AgentPlugKind.Rules ? "Rules" : AgentCardLayout.PlugSockets[(int)kind].Label;
        dc.DrawText(context.Text(title, 14, Text), new Point(43, 13));
        var tile = new Rect(14, 41, Width - 28, 30);
        if (kind == AgentPlugKind.KnowledgeBrain)
        {
            dc.DrawRoundedRectangle(null, Outline, tile, 4, 4);
            dc.DrawText(context.Text("Knowledge Brain — Modul folgt", 11, Disabled), new Point(22, 48));
            DrawIcon(dc, Chevron, Outline, 199, 55);
        }
        else
        {
            dc.DrawRoundedRectangle(null, Dashed, tile, 4, 4);
            if (kind == AgentPlugKind.Context) DrawIcon(dc, Search, accent, 193, 13);
        }
        dc.Pop();
        dc.Pop();
    }

    private static Geometry Icon(string path) => Freeze(Geometry.Parse(path));

    private static void DrawIcon(DrawingContext dc, Geometry icon, Pen pen, double x, double y)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        dc.DrawGeometry(null, pen, icon);
        dc.Pop();
    }
}
