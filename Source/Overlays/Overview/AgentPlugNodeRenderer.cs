using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Overlays.AgentPlugRenderer;

namespace CanvasDesktop.Overlays;

internal static class AgentPlugNodeRenderer
{
    private static readonly KnowledgeBrainDescription DefaultBrain = new NullKnowledgeBrainProvider().Describe(null);
    private static readonly Brush Fill = Freeze(new SolidColorBrush(Color.FromRgb(25, 28, 39)));
    private static readonly Brush Text = Freeze(new SolidColorBrush(Color.FromRgb(225, 231, 243)));
    private static readonly Brush Disabled = Freeze(new SolidColorBrush(Color.FromRgb(147, 152, 167)));
    private static readonly Brush OptOutBg = Freeze(new SolidColorBrush(Color.FromRgb(54, 41, 20)));
    private static readonly Brush OptOutText = Freeze(new SolidColorBrush(Color.FromRgb(251, 191, 36)));
    private static readonly Pen OptOutBorder = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(245, 158, 11))), 1));
    private static readonly Pen Outline = Freeze(new Pen(Disabled, 1));
    private static readonly Pen Dashed = Freeze(new Pen(Disabled, 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen[] Accents = AgentCardLayout.PlugSockets
        .Select(socket => Freeze(new Pen(Freeze(new SolidColorBrush(socket.Color)), 1.5))).ToArray();
    private static readonly Geometry[] Icons =
    [
        Icon("M 3,16 L 8,10 M 7,12 C 8,4 13,1 18,2 C 18,7 14,12 7,12 M 10,9 L 15,5 M 2,18 L 15,18 Q 19,18 18,14 L 12,14"),
        Icon("M 2,3 H 18 V 17 H 2 Z M 6,6 H 14 V 13 H 6 Z M 10,4 V 8"),
        Icon("M 10,4 C 8,-1 3,1 3,5 C -1,6 0,11 2,12 C 1,17 7,20 10,16 C 13,20 19,17 18,12 C 20,11 21,6 17,5 C 17,1 12,-1 10,4 Z M 10,4 V 16 M 3,5 Q 7,5 7,9 M 17,5 Q 13,5 13,9 M 2,12 Q 5,10 7,13 M 18,12 Q 15,10 13,13"),
        Icon("M 10,1 A 9,9 0 1 1 9.99,1 Z M 4,4 L 16,16"),
        Icon("M 10,1 L 12.2,7.2 L 18.5,8 L 13.5,12.2 L 15,18.5 L 10,15 L 5,18.5 L 6.5,12.2 L 1.5,8 L 7.8,7.2 Z")
    ];
    private static readonly Geometry Search = Icon("M 7,1 A 6,6 0 1 1 6.99,1 Z M 11,11 L 18,18");
    private static readonly Geometry Chevron = Icon("M 0,0 L 4,4 L 8,0");

    private static readonly Geometry EjectIcon = Icon("M 1,8 L 5,3 L 9,8 Z M 1,11 H 9");
    public static void Draw(DrawingContext dc, OverviewAnnotationContext context, AgentPlugKind kind, Point anchor,
        double opacity, CanvasAnnotation? note = null, bool editing = false, bool highlight = false,
        AgentContextHeader? contextHover = null, KnowledgeBrainDescription? brain = null, double scale = 1,
        AgentPlugSlotState? skillsSlot = null, ResolvedCardSkills? resolvedSkills = null, Point? connection = null)
    {
        if (opacity <= 0 || scale <= 0) return;
        var accent = Accents[(int)kind];
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(anchor.X, anchor.Y));
        dc.PushTransform(new ScaleTransform(scale, scale));
        var layout = new AgentPlugNodeLayout(default);
        dc.DrawRoundedRectangle(Fill, accent, layout.Node, 8, 8);
        var contact = (Point)(((connection ?? anchor) - anchor) / scale);
        dc.DrawEllipse(accent.Brush, null, contact, 4, 4);
        DrawGrip(dc, layout.Grip);
        double iconX = 14, iconY = 12;
        if (kind == AgentPlugKind.Context)
        {
            var pin = layout.Pinboard;
            var search = layout.Search;
            if (contextHover is { } hit)
                dc.DrawRoundedRectangle(null, accent, hit == AgentContextHeader.Search ? search : pin, 5, 5);
            iconX = pin.X + 6;
            iconY = pin.Y + 5;
            DrawIcon(dc, Search, accent, search.X + 7, search.Y + 5);
        }
        DrawIcon(dc, Icons[(int)kind], accent, iconX, iconY);
        var title = kind == AgentPlugKind.Rules ? "Rules" : AgentCardLayout.PlugSockets[(int)kind].Label;
        dc.DrawText(context.Text(title, 14, Text), new Point(43, 13));
        var tile = layout.Tray;
        if (kind == AgentPlugKind.KnowledgeBrain)
        {
            brain ??= DefaultBrain;
            var label = context.Text(brain.StatusText, 11, brain.IsAvailable ? Text : Disabled);
            label.MaxTextWidth = tile.Width - 32;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawRoundedRectangle(null, Outline, tile, 4, 4);
            dc.DrawText(label, new Point(22, 48));
            DrawIcon(dc, Chevron, Outline, 199, 55);
        }
        else if (kind == AgentPlugKind.Skills)
        {
            bool ignoreProject = resolvedSkills?.IgnoreProjectSkills == true || skillsSlot?.IgnoreProjectSkills == true;
            bool ignoreTeam = resolvedSkills?.IgnoreTeamSkills == true || skillsSlot?.IgnoreTeamSkills == true;
            DrawOptOutBadges(dc, context, ignoreProject, ignoreTeam, rightX: 203);
            DrawSkillsTray(dc, context, accent, tile, skillsSlot, resolvedSkills, highlight);
        }
        else
        {
            if (note != null) DrawInsertedCard(dc, context, layout, accent, note, editing);
            else if (highlight) DrawHighlight(dc, context, accent, tile);
            else dc.DrawRoundedRectangle(null, Dashed, tile, 4, 4);
        }
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private static void DrawGrip(DrawingContext dc, Rect grip)
    {
        double x = grip.Left + grip.Width / 2, y = grip.Top + grip.Height / 2;
        for (int row = -1; row <= 1; row++)
        {
            dc.DrawEllipse(Disabled, null, new(x - 2, y + row * 4), 1.15, 1.15);
            dc.DrawEllipse(Disabled, null, new(x + 2, y + row * 4), 1.15, 1.15);
        }
    }

    private static void DrawSkillsTray(DrawingContext dc, OverviewAnnotationContext context,
        Pen accent, Rect tile, AgentPlugSlotState? skillsSlot, ResolvedCardSkills? resolvedSkills, bool highlight)
    {
        int count = resolvedSkills != null
            ? resolvedSkills.ActiveSkills.Count
            : skillsSlot?.SelectedSkillIds is { IsDefaultOrEmpty: false } ids ? ids.Length : 0;
        if (highlight)
        {
            DrawHighlight(dc, context, accent, tile);
        }
        else if (count > 0)
        {
            dc.DrawRoundedRectangle(Fill, Outline, tile, 4, 4);
            dc.DrawRoundedRectangle(accent.Brush, null, new Rect(tile.X + 2, tile.Y + 3, 3, tile.Height - 6), 1, 1);
        }
        else
        {
            dc.DrawRoundedRectangle(null, Dashed, tile, 4, 4);
        }

        string status = count switch
        {
            0 => "No skills · Drop or pick",
            1 => "1 Skill active",
            _ => $"{count} Skills active"
        };
        var label = context.Text(status, 11, count > 0 ? Text : Disabled);
        label.MaxTextWidth = tile.Width - 34;
        label.MaxLineCount = 1;
        label.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(label, new Point(count > 0 ? 24 : 22, 48));
        DrawIcon(dc, Chevron, count > 0 ? accent : Outline, 199, 55);
    }

    internal static void DrawOptOutBadges(DrawingContext dc, OverviewAnnotationContext context,
        bool ignoreProject, bool ignoreTeam, double rightX = 214, double topY = 12, double height = 18)
    {
        if (!ignoreProject && !ignoreTeam) return;

        double cursorX = rightX;
        if (ignoreTeam)
            cursorX = DrawPill(dc, context, "No Team", cursorX, topY, height) - 4;
        if (ignoreProject)
            DrawPill(dc, context, "No Proj", cursorX, topY, height);
    }

    private static double DrawPill(DrawingContext dc, OverviewAnnotationContext context,
        string label, double rightX, double topY, double height)
    {
        var text = context.Text(label, 9.5, OptOutText);
        double pillWidth = Math.Ceiling(text.Width) + 10;
        double leftX = rightX - pillWidth;
        var rect = new Rect(leftX, topY, pillWidth, height);
        dc.DrawRoundedRectangle(OptOutBg, OptOutBorder, rect, 4, 4);
        dc.DrawText(text, new Point(leftX + 5, topY + (height - text.Height) / 2));
        return leftX;
    }

    private static void DrawInsertedCard(DrawingContext dc, OverviewAnnotationContext context,
        AgentPlugNodeLayout layout, Pen accent, CanvasAnnotation note, bool editing)
    {
        var tray = layout.Tray;
        dc.DrawRoundedRectangle(Fill, Outline, tray, 4, 4);
        dc.DrawRoundedRectangle(accent.Brush, null, new Rect(tray.X + 2, tray.Y + 3, 3, tray.Height - 6), 1, 1);
        var eject = layout.Eject;
        dc.DrawRoundedRectangle(null, Outline, eject, 4, 4);
        DrawIcon(dc, EjectIcon, Outline, eject.X + 5, eject.Y + 4);
        if (editing) return;
        var excerpt = layout.Excerpt;
        var text = context.Text(note.Text, 11, Text);
        text.LineHeight = 12.5;
        text.MaxTextWidth = excerpt.Width;
        text.MaxTextHeight = excerpt.Height;
        text.MaxLineCount = 2;
        text.Trimming = TextTrimming.CharacterEllipsis;
        dc.PushClip(new RectangleGeometry(excerpt));
        dc.DrawText(text, excerpt.TopLeft);
        dc.Pop();
    }

    private static void DrawHighlight(DrawingContext dc, OverviewAnnotationContext context, Pen accent, Rect tray)
    {
        dc.PushTransform(new ScaleTransform(1.03, 1.03, tray.X + tray.Width / 2, tray.Y + tray.Height / 2));
        dc.PushOpacity(0.24);
        dc.DrawRoundedRectangle(null, new Pen(accent.Brush, 7), tray, 4, 4);
        dc.Pop();
        double offset = context.ReduceMotion ? 0 : -(context.Timestamp % 175) * 0.04;
        var ants = new Pen(accent.Brush, 1) { DashStyle = new DashStyle([4, 3], offset) };
        dc.DrawRoundedRectangle(Fill, ants, tray, 4, 4);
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
