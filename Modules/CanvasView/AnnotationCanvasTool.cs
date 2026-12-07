namespace CanvasDesktop.CanvasView;

public sealed class AnnotationCanvasTool(AnnotationDocument document, Func<Guid> desktop, Func<CanvasAnnotation, CanvasAnnotation>? fitText = null,
    Func<CanvasAnnotation, bool, double, CanvasAnnotation>? resolveConnections = null,
    Func<CanvasAnnotation, string?>? resolveProjectFolder = null) : ICanvasTool
{
    public Func<CanvasAnnotation, string?>? ResolveProjectFolder { get; set; } = resolveProjectFolder;
    public const double DefaultTextCardWidth = 240;
    public const double DefaultTextCardHeight = 48;
    public const double MinimumTextCardWidth = 80;
    public const double MinimumTextCardHeight = 48;
    public AnnotationMode Mode { get; private set; }
    public Guid? SelectedId { get; private set; }
    public string Color { get; private set; } = "#FBBF24";
    public double Stroke { get; private set; } = 3;
    public double FontSize { get; private set; } = AnnotationDocument.DefaultFontSize;
    public ConnectorRouting Routing { get; private set; } = ConnectorRouting.Curved;
    public AnnotationTextAlign TextAlign { get; private set; } = AnnotationTextAlign.Left;
    public AnnotationTextEmphasis Emphasis { get; private set; } = AnnotationTextEmphasis.Normal;
    public AnnotationCardFill CardFill { get; private set; } = AnnotationCardFill.Solid;
    public CanvasAnnotation? Preview { get; private set; }
    private CanvasAnnotation? _original;
    private CanvasPoint _start;
    private Guid _gestureDesktop;
    private int _handle = -1;
    private bool _active, _creating;
    public bool HasPendingInteraction => _active;
    public CanvasAnnotation? Selected => document.Items.FirstOrDefault(a => a.Id == SelectedId && IsFreeTarget(a));
    private bool IsFreeTarget(CanvasAnnotation item) => item.DesktopId == desktop() && item.AgentTaskId.Length == 0
        && !document.IsHiddenByPlugDocking(item);
    public void PruneDockedSelection()
    {
        if (SelectedId is { } id && document.Items.Any(a => a.Id == id && document.IsHiddenByPlugDocking(a)))
            ClearSelection();
    }
    public event Action<CanvasAnnotation>? EditTextRequested;
    public void SetMode(AnnotationMode mode) { Cancel(); Mode=mode; if (mode==AnnotationMode.Navigate) SelectedId=null; }
    public void ClearSelection() { Cancel(); SelectedId=null; }
    /// <summary>
    /// Restyling existing elements never becomes the standard for later creations: the border
    /// thickness only changes when nothing is selected and the shelf configures the next one.
    /// </summary>
    public void SetStyle(string color, double stroke, IReadOnlyCollection<Guid>? targets = null)
    {
        if (!AnnotationDocument.ValidColor(color) || !double.IsFinite(stroke) || stroke < AnnotationDocument.MinimumStroke || stroke > AnnotationDocument.MaximumStroke) throw new ArgumentException("Invalid style.");
        Cancel(); Color=color;
        if (ResolveTargets(targets).Length == 0) Stroke=stroke;
        ApplyToTargets(targets, item => item with { Color=color,Stroke=stroke });
    }
    public void SetRouting(ConnectorRouting routing, IReadOnlyCollection<Guid>? targets = null)
    {
        if (!Enum.IsDefined(routing)) throw new ArgumentException("Invalid connector routing.");
        Cancel(); Routing=routing;
        ApplyToTargets(targets, item => item.Kind == AnnotationKind.Arrow ? item with { Routing=routing } : item);
    }
    /// <summary>Adopts a connector's look as the standard for later arrows without touching the document.</summary>
    public void SetConnectorDefault(string color, double stroke, ConnectorRouting routing)
    {
        if (!AnnotationDocument.ValidColor(color) || !double.IsFinite(stroke) || stroke < AnnotationDocument.MinimumStroke || stroke > AnnotationDocument.MaximumStroke)
            throw new ArgumentException("Invalid connector style.");
        if (!Enum.IsDefined(routing)) throw new ArgumentException("Invalid connector routing.");
        Cancel(); Color=color; Stroke=stroke; Routing=routing;
    }
    public void SetFontSize(double fontSize, IReadOnlyCollection<Guid>? targets = null)
    {
        if (!double.IsFinite(fontSize) || fontSize<AnnotationDocument.MinimumFontSize || fontSize>AnnotationDocument.MaximumFontSize)
            throw new ArgumentException("Invalid text size.");
        Cancel(); FontSize=fontSize;
        ApplyToTargets(targets, item => item.Kind == AnnotationKind.Arrow
            ? item with { FontSize=fontSize }
            : FitText(item with { FontSize=fontSize }));
    }
    public void SetTextStyle(AnnotationTextAlign? align=null, AnnotationTextEmphasis? emphasis=null, AnnotationCardFill? fill=null,
        IReadOnlyCollection<Guid>? targets = null)
    {
        if (align is {} a && !Enum.IsDefined(a)) throw new ArgumentException("Invalid text alignment.");
        if (emphasis is {} e && !Enum.IsDefined(e)) throw new ArgumentException("Invalid text emphasis.");
        if (fill is {} f && !Enum.IsDefined(f)) throw new ArgumentException("Invalid card fill.");
        Cancel();
        if (align is {} newAlign) TextAlign=newAlign;
        if (emphasis is {} newEmphasis) Emphasis=newEmphasis;
        if (fill is {} newFill) CardFill=newFill;
        ApplyToTargets(targets, item =>
        {
            var updated=item;
            if (align is {} selectedAlign) updated=updated with { TextAlign=selectedAlign };
            if (emphasis is {} selectedEmphasis) updated=updated with { Emphasis=selectedEmphasis };
            if (fill is {} selectedFill && item.Kind != AnnotationKind.Arrow) updated=updated with { CardFill=selectedFill };
            return item.Kind == AnnotationKind.Arrow ? updated : FitText(updated);
        });
    }
    /// <summary>The focused element, or the explicitly requested same-kind group.</summary>
    private CanvasAnnotation[] ResolveTargets(IReadOnlyCollection<Guid>? targets) => targets is { Count: > 0 }
        ? document.Items.Where(a => targets.Contains(a.Id) && IsFreeTarget(a)).ToArray()
        : Selected is {} selected ? [selected] : [];
    /// <summary>Applies a style edit to the focused element or every group member as one undoable step.</summary>
    private void ApplyToTargets(IReadOnlyCollection<Guid>? targets, Func<CanvasAnnotation, CanvasAnnotation> edit)
    {
        var items = ResolveTargets(targets);
        if (items.Length == 0) return;
        document.ApplyBatch(document.Revision, desktop(), items.Select(edit).ToArray());
    }
    public CanvasAnnotation? Hit(CanvasPointer pointer) => document.Items.LastOrDefault(a => !a.InInventory
        && IsFreeTarget(a) && AnnotationGeometry.Hit(a,pointer.World,pointer.View));
    public bool PointerDown(CanvasPointer p)
    {
        if (p.Button!=CanvasPointerButton.Left || Mode==AnnotationMode.Navigate) return false;
        Cancel(); _gestureDesktop=desktop(); _start=p.World; _active=true;
        if (Mode==AnnotationMode.Select)
        {
            var selected=Selected;
            _handle=selected is null?-1:AnnotationGeometry.HandleAt(selected,p);
            _original=_handle>=0?selected:Hit(p);
            SelectedId=_original?.Id; Preview=_original; return true;
        }
        _creating=true; SelectedId=null;
        var kind=Mode switch { AnnotationMode.Arrow=>AnnotationKind.Arrow,AnnotationMode.Rectangle=>AnnotationKind.Rectangle,AnnotationMode.Ellipse=>AnnotationKind.Ellipse,_=>AnnotationKind.Text };
        var fill=kind==AnnotationKind.Text?CardFill:AnnotationCardFill.None;
        Preview=new(Guid.NewGuid(),_gestureDesktop,kind,_start,_start,Color,Stroke,FontSize:FontSize,
            TextAlign:TextAlign,Emphasis:Emphasis,CardFill:fill,Routing:Routing);
        return true;
    }
    public void PointerMove(CanvasPointer p)
    {
        if (!_active) return;
        if (desktop()!=_gestureDesktop) { ClearSelection(); return; }
        var end=p.World;
        if (_creating && Preview is {} drawing)
        {
            if (p.Modifiers.HasFlag(CanvasModifiers.Shift)) end=AnnotationGeometry.Constrain(_start,end,drawing.Kind==AnnotationKind.Arrow);
            Preview=drawing with { B=end }; return;
        }
        if (_original is not {} original) return;
        if (_handle<0) { Preview=original.Translate(end.X-_start.X,end.Y-_start.Y); return; }
        Preview=FitText(AnnotationGeometry.Resize(original,_handle,new(end.X-_start.X,end.Y-_start.Y),p.Modifiers.HasFlag(CanvasModifiers.Shift)));
    }
    public void PointerUp(CanvasPointer p)
    {
        if (!_active) return;
        PointerMove(p); if (!_active) return;
        var result=Preview; bool creating=_creating; int handle=_handle; var original=_original;
        Cancel();
        if (result is null) return;
        if (creating && Mode == AnnotationMode.Agent)
        {
            var workingFolder = ResolveProjectFolder?.Invoke(result);
            result = result with { B = new(result.A.X + 280, result.A.Y + 140), Text = "Codex",
                AgentTaskId = "standalone-" + result.Id.ToString("N"), AgentRole = "codex",
                AgentWorkingFolder = workingFolder };
            Mode = AnnotationMode.Select;
            try { AnnotationDocument.Validate([result]); } catch (ArgumentException) { return; }
            if (document.Items.Count < AnnotationDocument.MaximumItems) document.Put(result);
            SelectedId = result.Id;
            return;
        }
        if (creating && result.Kind==AnnotationKind.Text)
        {
            Mode=AnnotationMode.Select; EditTextRequested?.Invoke(SizeTextCard(result,p.View.Zoom)); return;
        }
        // Reject accidental clicks or invalid/out-of-range previews without changing history.
        if (creating && AnnotationGeometry.Distance(result.A,result.B)*p.View.Zoom < 4) return;
        // Dragging an arrow end decides what it is attached to: an item under the drop point
        // re-targets that end, empty space detaches it into a free arrow.
        if (!creating && handle is 0 or 1 && result.Kind==AnnotationKind.Arrow && original is { } before && result != before
            && resolveConnections is { } resolve) result = resolve(result, handle == 0, p.View.Zoom);
        try { AnnotationDocument.Validate([result]); } catch (ArgumentException) { return; }
        if (creating && document.Items.Count >= AnnotationDocument.MaximumItems) return;
        document.Put(result); SelectedId=result.Id;
    }
    private CanvasAnnotation FitText(CanvasAnnotation item) => fitText?.Invoke(item) ?? item;
    private static CanvasAnnotation SizeTextCard(CanvasAnnotation item,double zoom)
    {
        double dx=item.B.X-item.A.X, dy=item.B.Y-item.A.Y;
        // A click creates the familiar default card; a drag keeps its extent, with a usable minimum.
        if (AnnotationGeometry.Distance(item.A,item.B)*zoom<4)
            return item with { B=new(item.A.X+DefaultTextCardWidth,item.A.Y+DefaultTextCardHeight) };
        double width=Math.Sign(dx)==0?DefaultTextCardWidth:Math.Sign(dx)*Math.Max(Math.Abs(dx),MinimumTextCardWidth);
        double height=Math.Sign(dy)==0?DefaultTextCardHeight:Math.Sign(dy)*Math.Max(Math.Abs(dy),MinimumTextCardHeight);
        return item with { B=new(item.A.X+width,item.A.Y+height) };
    }
    public void Select(Guid id) { Cancel(); SelectedId = document.Items.Any(a => a.Id == id && IsFreeTarget(a)) ? id : null; }
    public void Delete() { if (Selected is {} item) document.Delete(desktop(),item.Id); ClearSelection(); }
    public void Cancel() { _active=false; _creating=false; Preview=null; _original=null; _handle=-1; }
    public CanvasCursor CursorAt(CanvasPointer p)
    {
        if (Mode is not (AnnotationMode.Navigate or AnnotationMode.Select)) return CanvasCursor.Crosshair;
        if (Mode == AnnotationMode.Navigate) return CanvasCursor.Default;
        if (Selected is {} item)
        {
            int handle = _active ? _handle : AnnotationGeometry.HandleAt(item,p);
            if (handle >= 0)
                return item.Kind == AnnotationKind.Arrow ? CanvasCursor.Crosshair : handle switch
                {
                    0 or 2 => CanvasCursor.ResizeNorthWestSouthEast,
                    1 or 3 => CanvasCursor.ResizeNorthEastSouthWest,
                    4 or 6 => CanvasCursor.ResizeNorthSouth,
                    _ => CanvasCursor.ResizeEastWest
                };
        }
        return Hit(p) != null ? CanvasCursor.Move : CanvasCursor.Default;
    }
    public bool HasHandleAt(CanvasPointer p) => Mode == AnnotationMode.Select && Selected is {} item && AnnotationGeometry.HandleAt(item, p) >= 0;
}
