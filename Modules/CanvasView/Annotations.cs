namespace CanvasDesktop.CanvasView;

public enum AnnotationKind { Arrow, Rectangle, Ellipse, Text }
public enum AnnotationMode { Navigate, Select, Arrow, Rectangle, Ellipse, Text, Agent }
public enum AnnotationChangeKind { Edit, Undo, Redo }
public enum ZOrderAction { None, BringToFront, SendToBack, BringForward, SendBackward }
public enum AnnotationTextAlign { Left, Center, Right }
public enum AnnotationTextEmphasis { Normal, Bold, Italic, BoldItalic }
public enum AnnotationCardFill { Solid, Tinted, None }
public enum AgentConsoleMode { Terminal = 0, Chat = 1 }
public enum ConnectionPort { Auto, Top, Right, Bottom, Left }
public enum ConnectorRouting { Curved, Straight, Orthogonal }
public sealed record CanvasAnnotation
{
    public Guid Id { get; init; }
    public Guid DesktopId { get; init; }
    public AnnotationKind Kind { get; init; }
    public CanvasPoint A { get; init; }
    public CanvasPoint B { get; init; }
    public string Color { get; init; } = "#FBBF24";
    public double Stroke { get; init; } = 3;
    public string Text { get; init; } = "";
    public double FontSize { get; init; } = 18;
    public AnnotationTextAlign TextAlign { get; init; } = AnnotationTextAlign.Left;
    public AnnotationTextEmphasis Emphasis { get; init; } = AnnotationTextEmphasis.Normal;
    public AnnotationCardFill CardFill { get; init; }
    public bool InBackground { get; init; }
    public Guid? SourceId { get; init; }
    public ConnectionPort SourcePort { get; init; } = ConnectionPort.Auto;
    public bool SourceEphemeral { get; init; }
    public Guid? TargetId { get; init; }
    public ConnectionPort TargetPort { get; init; } = ConnectionPort.Auto;
    public bool TargetEphemeral { get; init; }
    public ConnectorRouting Routing { get; init; } = ConnectorRouting.Curved;
    public bool InInventory { get; init; }
    public string AgentTaskId { get; init; } = "";
    public string AgentRole { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AgentName { get; init; }
    public string? AgentWorkingFolder { get; init; }
    public string? AgentPrompt { get; init; }
    /// <summary>How the live agent session is presented: the terminal console or the chat transcript.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public AgentConsoleMode AgentConsoleMode { get; init; }
    /// <summary>The owning agent for a generated output note, never an input plug.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? AgentOutputOwnerId { get; init; }
    // Missing in legacy workspaces means the Codex default; explicit false is an opt-out.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? AgentOutputEnabled { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool WantsAgentOutput => AgentOutputEnabled != false;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? AgentOutputCardId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AgentOutputTextHash { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AgentOutputFullKey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? AgentOutputFullCardId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long AgentOutputSequence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AgentCardPlugsState? AgentPlugs { get; init; }

    [System.Text.Json.Serialization.JsonConstructor]
    public CanvasAnnotation(Guid Id, Guid DesktopId, AnnotationKind Kind,
        CanvasPoint A, CanvasPoint B, string Color = "#FBBF24", double Stroke = 3, string Text = "", double FontSize = 18,
        AnnotationTextAlign TextAlign = AnnotationTextAlign.Left, AnnotationTextEmphasis Emphasis = AnnotationTextEmphasis.Normal,
        AnnotationCardFill CardFill = (AnnotationCardFill)(-1), bool InBackground = false,
        Guid? SourceId = null, ConnectionPort SourcePort = ConnectionPort.Auto, bool SourceEphemeral = false,
        Guid? TargetId = null, ConnectionPort TargetPort = ConnectionPort.Auto, bool TargetEphemeral = false,
        ConnectorRouting Routing = ConnectorRouting.Curved,
        bool InInventory = false,
        string AgentTaskId = "", string AgentRole = "")
    {
        this.Id = Id;
        this.DesktopId = DesktopId;
        this.Kind = Kind;
        this.A = A;
        this.B = B;
        this.Color = Color;
        this.Stroke = Stroke;
        this.Text = Text;
        this.FontSize = FontSize;
        this.TextAlign = TextAlign;
        this.Emphasis = Emphasis;
        this.CardFill = CardFill != (AnnotationCardFill)(-1)
            ? CardFill
            : (Kind == AnnotationKind.Text ? AnnotationCardFill.Solid : AnnotationCardFill.None);
        this.InBackground = InBackground;
        this.SourceId = SourceId;
        this.SourcePort = SourcePort;
        this.SourceEphemeral = SourceEphemeral;
        this.TargetId = TargetId;
        this.TargetPort = TargetPort;
        this.TargetEphemeral = TargetEphemeral;
        this.Routing = Routing;
        this.InInventory = InInventory;
        this.AgentTaskId = AgentTaskId;
        this.AgentRole = AgentRole;
    }

    public CanvasRect Bounds => new(Math.Min(A.X, B.X), Math.Min(A.Y, B.Y), Math.Abs(B.X - A.X), Math.Abs(B.Y - A.Y));
    public bool IsAgentCard() => AgentTaskId.Length != 0 && AgentRole.Length != 0 && Kind != AnnotationKind.Arrow && !InBackground;
    internal CanvasAnnotation NormalizeCompactAgentPlugs() =>
        AgentPlugs is { Expanded: true } plugs && Bounds.Height <= AgentCardPlugsState.CompactCardWorldHeight
            ? this with { AgentPlugs = plugs with { Expanded = false } }
            : this;

    public CanvasAnnotation Translate(double x, double y) => this with { A = new(A.X + x, A.Y + y), B = new(B.X + x, B.Y + y) };
}

/// <summary>Immutable edits, desktop-local bounded history; previews never enter the document.</summary>
public sealed class AnnotationDocument
{
    public const int MaximumItems = 2000;
    public const int MaximumTextLength = 10000;
    public const int MaximumAgentNameLength = 200;
    public const double DefaultFontSize = 18;
    public const double MinimumFontSize = 8;
    public const double MaximumFontSize = 4096;
    public const double MinimumStroke = 1;
    public const double MaximumStroke = 64;
    private readonly List<CanvasAnnotation> _items = [];
    private Dictionary<Guid, (Guid OwnerCardId, AgentPlugKind Kind)> _docked;
    private sealed record HistoryState(CanvasAnnotation[] Items, Func<bool, bool>? Replay, long Order);
    private readonly Dictionary<Guid, (List<HistoryState> Undo, List<HistoryState> Redo)> _history = [];
    public IReadOnlyList<CanvasAnnotation> Items => _items.AsReadOnly();
    public long Revision { get; private set; }
    public AnnotationChangeKind LastChange { get; private set; }
    public Guid LastChangedDesktop { get; private set; }
    public event Action? Changed;
    public AnnotationDocument(IEnumerable<CanvasAnnotation>? items = null)
    {
        var list = items?.ToArray() ?? [];
        Validate(list);
        _items.AddRange(list.Select(item => item.NormalizeCompactAgentPlugs()));
        _docked = BuildDockingIndex(_items);
    }

    public bool IsDocked(Guid id) => _docked.ContainsKey(id);

    public CanvasAnnotation? FindDockedNote(Guid ownerCardId, AgentPlugKind kind, Guid? noteId)
    {
        if (noteId is not { } id || !_docked.TryGetValue(id, out var link) || link != (ownerCardId, kind))
            return null;
        return _items.FirstOrDefault(item => item.Id == id);
    }

    public bool IsHiddenByPlugDocking(CanvasAnnotation item) => IsDocked(item.Id)
        || (item.Kind == AnnotationKind.Arrow && (IsDocked(item.SourceId ?? Guid.Empty)
            || IsDocked(item.TargetId ?? Guid.Empty)));

    private static bool IsValidLink(CanvasAnnotation owner, AgentPlugKind kind, Guid id,
        IReadOnlyDictionary<Guid, CanvasAnnotation> items) =>
        AgentPlugDocking.AcceptsText(kind) && items.TryGetValue(id, out var target)
        && target.DesktopId == owner.DesktopId && AgentPlugDocking.IsEligible(target);

    private static Dictionary<Guid, (Guid OwnerCardId, AgentPlugKind Kind)> BuildDockingIndex(
        IReadOnlyCollection<CanvasAnnotation> items)
    {
        Dictionary<Guid, (Guid, AgentPlugKind)> links = [];
        var byId = items.ToDictionary(item => item.Id);
        foreach (var owner in items)
        {
            foreach (var slot in owner.AgentPlugs?.Slots ?? [])
            {
                if (slot.DockedTextCardId is not { } id) continue;
                if (!IsValidLink(owner, slot.Kind, id, byId) || !links.TryAdd(id, (owner.Id, slot.Kind)))
                    throw new ArgumentException("Invalid or duplicate docked text card.");
            }
        }
        return links;
    }

    public static void RepairVersionOneDockingLinks(CanvasAnnotation[] items)
    {
        Validate(items);
        var byId = items.ToDictionary(item => item.Id);
        var claimed = new HashSet<Guid>();
        for (int i = 0; i < items.Length; i++)
        {
            var owner = items[i];
            if (owner.AgentPlugs?.Slots is not { } slots) continue;
            var invalid = slots.OrderBy(slot => slot.Kind)
                .Where(slot => slot.DockedTextCardId is { } id
                    && (!IsValidLink(owner, slot.Kind, id, byId) || !claimed.Add(id)))
                .Select(slot => slot.Kind).ToHashSet();
            if (invalid.Count != 0)
                items[i] = owner with { AgentPlugs = owner.AgentPlugs with
                {
                    Slots = [.. slots.Select(slot => invalid.Contains(slot.Kind)
                        ? slot with { DockedTextCardId = null } : slot)]
                }};
        }
    }
    public static void Validate(IEnumerable<CanvasAnnotation> items)
    {
        var ids = new HashSet<Guid>(); int count = 0;
        foreach (var item in items)
        {
            if (++count > MaximumItems || item is null || item.Id == Guid.Empty || !ids.Add(item.Id)
                || !Enum.IsDefined(item.Kind) || !ValidPoint(item.A) || !ValidPoint(item.B)
                || !double.IsFinite(item.Stroke) || item.Stroke < MinimumStroke || item.Stroke > MaximumStroke
                || !double.IsFinite(item.FontSize) || item.FontSize < MinimumFontSize || item.FontSize > MaximumFontSize
                || !Enum.IsDefined(item.TextAlign) || !Enum.IsDefined(item.Emphasis) || !Enum.IsDefined(item.CardFill)
                || !Enum.IsDefined(item.SourcePort) || !Enum.IsDefined(item.TargetPort) || !Enum.IsDefined(item.Routing)
                || !Enum.IsDefined(item.AgentConsoleMode)
                || !ValidColor(item.Color) || item.Text is null || item.Text.Length > MaximumTextLength
                || item.AgentTaskId is null || item.AgentTaskId.Length > 200 || item.AgentRole is null || item.AgentRole.Length > 80
                || item.AgentPrompt?.Length > MaximumTextLength
                || item.AgentName?.Length > MaximumAgentNameLength
                || (item.Kind == AnnotationKind.Arrow ? AnnotationGeometry.Distance(item.A, item.B) < 1
                    : item.Bounds.Width < 1 || item.Bounds.Height < 1)
                || (item.Kind == AnnotationKind.Text && string.IsNullOrWhiteSpace(item.Text)))
                throw new ArgumentException("Invalid canvas annotation.");
            ValidateAgentPlugs(item);
        }
    }

    private static void ValidateAgentPlugs(CanvasAnnotation item)
    {
        if (item.AgentPlugs is not { } plugs) return;
        if (!item.IsAgentCard()) throw new ArgumentException("Only agent cards can have plug state.");
        if (plugs.Slots is not { } slots) return;

        var kinds = new HashSet<AgentPlugKind>();
        foreach (var slot in slots)
        {
            if (slot is null || !Enum.IsDefined(slot.Kind) || !kinds.Add(slot.Kind))
                throw new ArgumentException("Agent card plug slots must have unique, defined kinds.");
            if (!IsFinite(slot.RelativeOffset) || (slot.ContextCenter is { } center && !IsFinite(center)))
                throw new ArgumentException("Agent card plug coordinates must be finite.");
            if (slot.ContextRadius is { } radius && (!double.IsFinite(radius) || radius <= 0 || radius > 100000))
                throw new ArgumentException("Agent card plug radius must be positive and at most 100000.");
            if (slot.FrozenContext is not { } context) continue;
            if (slot.Kind != AgentPlugKind.Context || slot.ContextCenter != context.Center.ToCanvasPoint()
                || slot.ContextRadius != context.Radius)
                throw new ArgumentException("Frozen context must match its Context slot's center and radius.");
            context.Validate(item.DesktopId);
        }
    }

    private static bool IsFinite(CanvasPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
    public static bool ValidPoint(CanvasPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && Math.Abs(p.X) <= 10000000 && Math.Abs(p.Y) <= 10000000;
    public static bool ValidColor(string? s) => s is { Length: 7 } && s[0] == '#' && s.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0;
    private (List<HistoryState> Undo, List<HistoryState> Redo) History(Guid desktop)
    {
        if (!_history.TryGetValue(desktop, out var h)) _history[desktop] = h = ([], []);
        return h;
    }
    private void NotifyChanged(Guid desktop, AnnotationChangeKind kind=AnnotationChangeKind.Edit)
    { LastChange=kind;LastChangedDesktop=desktop;Revision++;Changed?.Invoke(); }
    public long HistoryOrder(Guid desktop,bool redo=false)
    {
        if(!_history.TryGetValue(desktop,out var h)) return 0;
        var entries=redo?h.Redo:h.Undo;return entries.Count==0?0:entries[^1].Order;
    }
    public void ClearRedo(Guid desktop) { if(_history.TryGetValue(desktop,out var h))h.Redo.Clear(); }

    /// <summary>Validate the entire transaction before changing anything. One history step and notification.</summary>
    public bool ApplyBatch(long expectedRevision, Guid desktop, IReadOnlyList<CanvasAnnotation> upserts, Func<bool, bool>? replay = null)
    {
        if (expectedRevision != Revision) throw new InvalidOperationException("The canvas changed. Generate a fresh preview.");
        var batch = upserts.ToArray();
        Validate(batch);
        if (batch.Any(a => a.DesktopId != desktop)) throw new ArgumentException("The edit belongs to another desktop.");
        for (int i = 0; i < batch.Length; i++) batch[i] = batch[i].NormalizeCompactAgentPlugs();
        var ids = batch.Select(a => a.Id).ToHashSet();
        if (_items.Any(a => ids.Contains(a.Id) && a.DesktopId != desktop)) throw new ArgumentException("Cannot change another desktop.");
        var next = _items.Select(a => batch.FirstOrDefault(b => b.Id == a.Id) ?? a).ToList();
        next.AddRange(batch.Where(a => !_items.Any(b => b.Id == a.Id)));
        Validate(next);
        var docking = BuildDockingIndex(next);
        if (_items.SequenceEqual(next) && replay == null) return false;
        if (replay?.Invoke(true)==false) throw new InvalidOperationException("The selected group changed. Select it again.");
        Remember(desktop, replay); _items.Clear(); _items.AddRange(next); _docked = docking; NotifyChanged(desktop); return true;
    }

    /// <summary>Pasting annotations is recorded as a single atomic history step.</summary>
    public bool Paste(Guid desktop, IReadOnlyList<CanvasAnnotation> items)
    {
        if (items.Count == 0) return false;
        if (_items.Count + items.Count > MaximumItems)
            throw new InvalidOperationException($"Cannot paste: canvas exceeds maximum limit of {MaximumItems} annotations.");
        return ApplyBatch(Revision, desktop, items);
    }

    /// <summary>
    /// Applies a change that follows from the last edit (re-anchored connectors) without
    /// its own history step: undo already restores the state from before that edit.
    /// </summary>
    public bool ApplyDerivedChange(Guid desktop, IReadOnlyList<CanvasAnnotation> upserts, bool addMissing = false)
    {
        var batch = upserts.ToArray();
        Validate(batch);
        if (batch.Any(a => a.DesktopId != desktop)) throw new ArgumentException("The change belongs to another desktop.");
        for (int i = 0; i < batch.Length; i++) batch[i] = batch[i].NormalizeCompactAgentPlugs();
        var ids = batch.Select(a => a.Id).ToHashSet();
        if (_items.Any(a => ids.Contains(a.Id) && a.DesktopId != desktop)) throw new ArgumentException("Cannot change another desktop.");
        // Every replaced item was validated above and everything else is untouched.
        var next = _items.Select(a => batch.FirstOrDefault(b => b.Id == a.Id) ?? a).ToList();
        if (addMissing)
        {
            next.AddRange(batch.Where(a => !_items.Any(b => b.Id == a.Id)));
            Validate(next);
        }
        if (_items.SequenceEqual(next)) return false;
        var docking = BuildDockingIndex(next);
        _items.Clear(); _items.AddRange(next); _docked = docking;
        NotifyChanged(desktop);
        return true;
    }

    public void Put(CanvasAnnotation item)
    {
        item = item.NormalizeCompactAgentPlugs();
        var index = _items.FindIndex(a => a.Id == item.Id);
        if (index >= 0 && _items[index].DesktopId != item.DesktopId) throw new ArgumentException("Cannot move an annotation between desktops.");
        if (index >= 0 && _items[index] == item) return;
        var next = _items.Where(a => a.Id != item.Id).Append(item).ToArray(); Validate(next);
        var docking = BuildDockingIndex(next);
        Remember(item.DesktopId);
        if (index < 0) _items.Add(item); else _items[index] = item;
        _docked = docking;
        NotifyChanged(item.DesktopId);
    }
    public void Delete(Guid desktop, Guid id)
    {
        if (!_items.Any(a => a.Id == id && a.DesktopId == desktop)) return;
        DeleteItems(desktop, [id]);
    }
    /// <summary>Deletes the items and every arrow anchored to one of them as one history step.</summary>
    public bool DeleteWithConnectors(Guid desktop, IReadOnlyCollection<Guid> ids, Func<bool, bool>? replay = null)
    {
        var removed = ids.Where(id => _items.Any(a => a.Id == id && a.DesktopId == desktop)).ToHashSet();
        if (removed.Count == 0 && replay == null) return false;
        // Arrows are not connectable anchors, so one pass cannot cascade further.
        foreach (var arrow in _items.Where(a => a.DesktopId == desktop && a.Kind == AnnotationKind.Arrow).ToArray())
        {
            if ((arrow.SourceId is { } source && removed.Contains(source)) || (arrow.TargetId is { } target && removed.Contains(target)))
                removed.Add(arrow.Id);
        }
        if (replay?.Invoke(true) == false) return false;
        DeleteItems(desktop, removed, replay);
        return true;
    }

    private void DeleteItems(Guid desktop, HashSet<Guid> removed, Func<bool, bool>? replay = null)
    {
        var owners = removed.Where(IsDocked).Select(id => _docked[id].OwnerCardId).ToHashSet();
        var next = _items.Where(item => !removed.Contains(item.Id)).Select(item =>
        {
            if (!owners.Contains(item.Id)) return item;
            var plugs = item.AgentPlugs!;
            return item with { AgentPlugs = plugs with { Slots = [.. plugs.Slots!.Value.Select(slot =>
                slot.DockedTextCardId is { } note && removed.Contains(note)
                    ? slot with { DockedTextCardId = null } : slot)] }};
        }).ToArray();
        var docking = BuildDockingIndex(next);
        Remember(desktop, replay);
        _items.Clear();
        _items.AddRange(next);
        _docked = docking;
        NotifyChanged(desktop);
    }
    private CanvasAnnotation[] Snapshot(Guid desktop) => _items.Where(a => a.DesktopId == desktop).ToArray();
    private void Remember(Guid desktop, Func<bool, bool>? replay = null)
    {
        var h = History(desktop); h.Undo.Add(new(Snapshot(desktop), replay,CanvasHistoryOrder.Next())); h.Redo.Clear();
        if (h.Undo.Count > 100) h.Undo.RemoveAt(0);
    }
    public bool Undo(Guid desktop, bool redo = false)
    {
        var h = History(desktop); var from = redo ? h.Redo : h.Undo; var to = redo ? h.Undo : h.Redo;
        if (from.Count == 0) return false;
        var snapshot = from[^1];
        if (_items.Count(a => a.DesktopId != desktop) + snapshot.Items.Length > MaximumItems) return false;
        var next = _items.Where(a => a.DesktopId != desktop).Concat(snapshot.Items).ToArray();
        if (next.Select(a => a.Id).Distinct().Count() != next.Length) return false;
        var docking = BuildDockingIndex(next);
        // A companion validates all saved identities and positions before either half replays.
        if (snapshot.Replay?.Invoke(redo) == false) return false;
        to.Add(new(Snapshot(desktop), snapshot.Replay,snapshot.Order)); from.RemoveAt(from.Count - 1);
        _items.Clear(); _items.AddRange(next); _docked = docking;
        NotifyChanged(desktop,redo?AnnotationChangeKind.Redo:AnnotationChangeKind.Undo); return true;
    }

    public bool Update(CanvasAnnotation item, ZOrderAction zOrder = ZOrderAction.None)
    {
        item = item.NormalizeCompactAgentPlugs();
        var index = _items.FindIndex(a => a.Id == item.Id);
        if (index < 0) return false;
        if (_items[index].DesktopId != item.DesktopId) throw new ArgumentException("Cannot move an annotation between desktops.");

        var current = _items[index];
        bool propsChanged = current != item;
        var desktop = item.DesktopId;

        int firstDesktopIndex = _items.FindIndex(a => a.DesktopId == desktop);
        int lastDesktopIndex = _items.FindLastIndex(a => a.DesktopId == desktop);

        bool zChanged = zOrder switch
        {
            ZOrderAction.BringToFront => index != lastDesktopIndex,
            ZOrderAction.SendToBack => index != firstDesktopIndex,
            ZOrderAction.BringForward => index < lastDesktopIndex,
            ZOrderAction.SendBackward => index > firstDesktopIndex,
            _ => false
        };

        if (!propsChanged && !zChanged) return false;

        if (zChanged)
        {
            if (zOrder == ZOrderAction.SendToBack) item = item with { InBackground = true };
            else if (zOrder is ZOrderAction.BringToFront or ZOrderAction.BringForward) item = item with { InBackground = false };
        }
        var next = _items.Select(a => a.Id == item.Id ? item : a).ToArray();
        Validate(next);
        var docking = BuildDockingIndex(next);

        Remember(desktop);
        _items[index] = item;

        if (zChanged)
        {
            _items.RemoveAt(index);
            if (zOrder == ZOrderAction.BringToFront)
            {
                int target = _items.FindLastIndex(a => a.DesktopId == desktop);
                if (target < 0) _items.Add(item); else _items.Insert(target + 1, item);
            }
            else if (zOrder == ZOrderAction.SendToBack)
            {
                int target = _items.FindIndex(a => a.DesktopId == desktop);
                if (target < 0) _items.Add(item); else _items.Insert(target, item);
            }
            else if (zOrder == ZOrderAction.BringForward)
            {
                int target = -1;
                for (int i = index; i < _items.Count; i++)
                {
                    if (_items[i].DesktopId == desktop) { target = i; break; }
                }
                if (target < 0) _items.Add(item); else _items.Insert(target + 1, item);
            }
            else if (zOrder == ZOrderAction.SendBackward)
            {
                int target = -1;
                for (int i = index - 1; i >= 0; i--)
                {
                    if (_items[i].DesktopId == desktop) { target = i; break; }
                }
                if (target < 0) _items.Insert(0, item); else _items.Insert(target, item);
            }
        }

        _docked = docking;
        NotifyChanged(desktop);
        return true;
    }

    public bool BringToFront(Guid desktop, Guid id)
    {
        var item = _items.FirstOrDefault(a => a.Id == id && a.DesktopId == desktop);
        return item != null && Update(item, ZOrderAction.BringToFront);
    }

    public bool SendToBack(Guid desktop, Guid id)
    {
        var item = _items.FirstOrDefault(a => a.Id == id && a.DesktopId == desktop);
        return item != null && Update(item, ZOrderAction.SendToBack);
    }

    public bool BringForward(Guid desktop, Guid id)
    {
        var item = _items.FirstOrDefault(a => a.Id == id && a.DesktopId == desktop);
        return item != null && Update(item, ZOrderAction.BringForward);
    }

    public bool SendBackward(Guid desktop, Guid id)
    {
        var item = _items.FirstOrDefault(a => a.Id == id && a.DesktopId == desktop);
        return item != null && Update(item, ZOrderAction.SendBackward);
    }

    public (int Index, int Total) GetZOrder(Guid desktop, Guid id)
    {
        var desktopItems = _items.Where(a => a.DesktopId == desktop).ToList();
        int idx = desktopItems.FindIndex(a => a.Id == id);
        return (idx, desktopItems.Count);
    }
}

public static class AnnotationGeometry
{
    public const double TextInset = 8;
    // TextBox reserves two canvas units beside the content for its caret.
    public const double TextCaretPadding = 2;
    // DIPs, shared with painting: controls remain usable while the artwork zooms.
    public const double HandleSize = 12;
    public const double HandleHitRadius = 14;
    public const double EdgeHitTolerance = 8;
    public static double Distance(CanvasPoint a, CanvasPoint b) => Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    public static CanvasPoint PortPosition(CanvasRect bounds, ConnectionPort port) => port switch
    {
        ConnectionPort.Top => new(bounds.X + bounds.Width / 2, bounds.Y),
        ConnectionPort.Right => new(bounds.X + bounds.Width, bounds.Y + bounds.Height / 2),
        ConnectionPort.Bottom => new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height),
        ConnectionPort.Left => new(bounds.X, bounds.Y + bounds.Height / 2),
        _ => new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)
    };

    public static (ConnectionPort Source, ConnectionPort Target) AutoPorts(CanvasRect source, CanvasRect target)
    {
        var sc = new CanvasPoint(source.X + source.Width / 2, source.Y + source.Height / 2);
        var tc = new CanvasPoint(target.X + target.Width / 2, target.Y + target.Height / 2);
        double dx = tc.X - sc.X, dy = tc.Y - sc.Y;
        if (Math.Abs(dx) >= Math.Abs(dy))
            return dx >= 0 ? (ConnectionPort.Right, ConnectionPort.Left) : (ConnectionPort.Left, ConnectionPort.Right);
        return dy >= 0 ? (ConnectionPort.Bottom, ConnectionPort.Top) : (ConnectionPort.Top, ConnectionPort.Bottom);
    }

    public static (CanvasPoint A, CanvasPoint B) ComputePortAnchors(
        CanvasRect sourceBounds, ConnectionPort sourcePort,
        CanvasRect targetBounds, ConnectionPort targetPort)
    {
        if (sourcePort == ConnectionPort.Auto || targetPort == ConnectionPort.Auto)
        {
            var (autoSrc, autoTgt) = AutoPorts(sourceBounds, targetBounds);
            if (sourcePort == ConnectionPort.Auto) sourcePort = autoSrc;
            if (targetPort == ConnectionPort.Auto) targetPort = autoTgt;
        }
        return (PortPosition(sourceBounds, sourcePort), PortPosition(targetBounds, targetPort));
    }

    public static (CanvasPoint C1, CanvasPoint C2) BezierControlPoints(
        CanvasPoint a, ConnectionPort sourcePort,
        CanvasPoint b, ConnectionPort targetPort)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double dist = Distance(a, b);
        double d = Math.Clamp(dist * 0.45, 40, 320);

        CanvasPoint d1 = sourcePort switch
        {
            ConnectionPort.Right => new(1, 0),
            ConnectionPort.Left => new(-1, 0),
            ConnectionPort.Top => new(0, -1),
            ConnectionPort.Bottom => new(0, 1),
            _ => Math.Abs(dx) >= Math.Abs(dy) ? (dx >= 0 ? new(1, 0) : new(-1, 0)) : (dy >= 0 ? new(0, 1) : new(0, -1))
        };

        CanvasPoint d2 = targetPort switch
        {
            ConnectionPort.Right => new(1, 0),
            ConnectionPort.Left => new(-1, 0),
            ConnectionPort.Top => new(0, -1),
            ConnectionPort.Bottom => new(0, 1),
            _ => Math.Abs(dx) >= Math.Abs(dy) ? (dx >= 0 ? new(-1, 0) : new(1, 0)) : (dy >= 0 ? new(0, -1) : new(0, 1))
        };

        return (new(a.X + d1.X * d, a.Y + d1.Y * d), new(b.X + d2.X * d, b.Y + d2.Y * d));
    }

    public static (CanvasPoint Midpoint, CanvasPoint Tangent) BezierMidpointAndTangent(
        CanvasPoint a, CanvasPoint c1, CanvasPoint c2, CanvasPoint b)
    {
        var mid = new CanvasPoint(
            (a.X + 3 * c1.X + 3 * c2.X + b.X) / 8.0,
            (a.Y + 3 * c1.Y + 3 * c2.Y + b.Y) / 8.0);
        var tan = new CanvasPoint(
            0.75 * (c2.X - c1.X + b.X - a.X),
            0.75 * (c2.Y - c1.Y + b.Y - a.Y));
        return (mid, tan);
    }

    public static CanvasRect ArrowLabelBounds(
        CanvasPoint midpoint, CanvasPoint tangent, double stroke,
        double labelWidth, double labelHeight)
    {
        double len = Math.Sqrt(tangent.X * tangent.X + tangent.Y * tangent.Y);
        double tx = len > 0.0001 ? tangent.X / len : 1.0;
        double ty = len > 0.0001 ? tangent.Y / len : 0.0;
        double angleRad = Math.Atan2(Math.Abs(ty), Math.Abs(tx));
        double angleDeg = angleRad * (180.0 / Math.PI);

        CanvasPoint center;
        double clearance = labelHeight / 2.0 + stroke / 2.0 + 8.0;

        if (angleDeg <= 35.0)
        {
            center = new(midpoint.X, midpoint.Y - clearance);
        }
        else if (angleDeg >= 55.0)
        {
            center = midpoint;
        }
        else
        {
            double nx = -ty, ny = tx;
            if (ny > 0) { nx = -nx; ny = -ny; }
            center = new(midpoint.X + nx * clearance, midpoint.Y + ny * clearance);
        }

        return new(center.X - labelWidth / 2.0, center.Y - labelHeight / 2.0, labelWidth, labelHeight);
    }

    public static CanvasPoint Constrain(CanvasPoint start, CanvasPoint end, bool arrow)
    {
        double dx = end.X-start.X, dy = end.Y-start.Y;
        if (arrow)
        {
            double angle = Math.Round(Math.Atan2(dy,dx)/(Math.PI/4))*(Math.PI/4), length = Distance(start,end);
            return new(start.X+Math.Cos(angle)*length,start.Y+Math.Sin(angle)*length);
        }
        double size = Math.Max(Math.Abs(dx),Math.Abs(dy));
        return new(start.X+(dx<0?-size:size),start.Y+(dy<0?-size:size));
    }
    public static bool Hit(CanvasAnnotation item, CanvasPoint p, CanvasViewTransform view)
    {
        // Screen-space distance keeps picking usable at every zoom/DPI, including nonuniform DPI.
        CanvasPoint Project(CanvasPoint q) => view.LocalToDip(view.WorldToLocal(q));
        p = Project(p); var a=Project(item.A); var b=Project(item.B);
        if (item.Kind == AnnotationKind.Arrow)
        {
            double strokeDip = Math.Max(2.0, item.Stroke * view.Zoom);
            double hitTolerance = 8 + strokeDip / 2.0;

            if (item.Routing == ConnectorRouting.Curved)
            {
                var (c1w, c2w) = BezierControlPoints(item.A, item.SourcePort, item.B, item.TargetPort);
                var c1 = Project(c1w);
                var c2 = Project(c2w);

                CanvasPoint prev = a;
                for (int i = 1; i <= 12; i++)
                {
                    double t = i / 12.0;
                    double omt = 1.0 - t;
                    double bx = omt * omt * omt * a.X + 3 * omt * omt * t * c1.X + 3 * omt * t * t * c2.X + t * t * t * b.X;
                    double by = omt * omt * omt * a.Y + 3 * omt * omt * t * c1.Y + 3 * omt * t * t * c2.Y + t * t * t * b.Y;
                    var curr = new CanvasPoint(bx, by);
                    double dx = curr.X - prev.X, dy = curr.Y - prev.Y, den = dx * dx + dy * dy;
                    double st = den == 0 ? 0 : Math.Clamp(((p.X - prev.X) * dx + (p.Y - prev.Y) * dy) / den, 0, 1);
                    if (Distance(p, new(prev.X + st * dx, prev.Y + st * dy)) <= hitTolerance) return true;
                    prev = curr;
                }
            }
            else
            {
                double dx = b.X - a.X, dy = b.Y - a.Y, den = dx * dx + dy * dy;
                double t = den == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / den, 0, 1);
                if (Distance(p, new(a.X + t * dx, a.Y + t * dy)) <= hitTolerance) return true;
            }

            if (!string.IsNullOrWhiteSpace(item.Text))
            {
                var (midw, tanw) = item.Routing == ConnectorRouting.Curved
                    ? BezierMidpointAndTangent(item.A, BezierControlPoints(item.A, item.SourcePort, item.B, item.TargetPort).C1, BezierControlPoints(item.A, item.SourcePort, item.B, item.TargetPort).C2, item.B)
                    : (new CanvasPoint((item.A.X + item.B.X) / 2.0, (item.A.Y + item.B.Y) / 2.0), new CanvasPoint(item.B.X - item.A.X, item.B.Y - item.A.Y));

                double approxWidth = Math.Max(40, item.Text.Length * item.FontSize * 0.6 + 20);
                double approxHeight = item.FontSize + 12;
                var labelWorld = ArrowLabelBounds(midw, tanw, item.Stroke, approxWidth, approxHeight);
                var labelDip = view.WorldToDip(labelWorld);
                if (p.X >= labelDip.X - 4 && p.X <= labelDip.X + labelDip.Width + 4 &&
                    p.Y >= labelDip.Y - 4 && p.Y <= labelDip.Y + labelDip.Height + 4)
                    return true;
            }

            return false;
        }
        double x=Math.Min(a.X,b.X), y=Math.Min(a.Y,b.Y), w=Math.Abs(b.X-a.X),h=Math.Abs(b.Y-a.Y);
        if (item.Kind == AnnotationKind.Ellipse)
            return Math.Pow((p.X-x-w/2)/(w/2+8),2)+Math.Pow((p.Y-y-h/2)/(h/2+8),2)<=1;
        return p.X>=x-8 && p.Y>=y-8 && p.X<=x+w+8 && p.Y<=y+h+8;
    }
    // Keep handles separated and usable in screen space, independent of monitor DPI.
    public static bool ShowHandles(CanvasRect bounds, CanvasViewTransform view, bool line = false)
    {
        var r = view.WorldToDip(bounds);
        return line ? Math.Sqrt(r.Width * r.Width + r.Height * r.Height) >= 48
            : r.Width >= 48 && r.Height >= 48;
    }

    public static bool ShowHandles(CanvasAnnotation item, CanvasViewTransform view) =>
        ShowHandles(item.Bounds, view, item.Kind == AnnotationKind.Arrow);

    public static int HandleAt(CanvasAnnotation item, CanvasPointer pointer)
    {
        if (!ShowHandles(item, pointer.View)) return -1;
        var local = pointer.View.LocalToDip(pointer.Position);
        var handles = Handles(item);
        int nearest = -1;
        double distance = HandleHitRadius;
        for (int i = 0; i < handles.Length; i++)
        {
            double candidate = Distance(local, pointer.View.LocalToDip(pointer.View.WorldToLocal(handles[i])));
            if (candidate <= distance) { nearest = i; distance = candidate; }
        }
        if (nearest >= 0 || item.Kind == AnnotationKind.Arrow) return nearest;
        var r = pointer.View.WorldToDip(item.Bounds);
        // The whole edge is a grab target, not just its midpoint.
        if (local.X >= r.X && local.X <= r.X+r.Width)
        {
            if (Math.Abs(local.Y-r.Y) <= EdgeHitTolerance) return 4;
            if (Math.Abs(local.Y-r.Y-r.Height) <= EdgeHitTolerance) return 6;
        }
        if (local.Y >= r.Y && local.Y <= r.Y+r.Height)
        {
            if (Math.Abs(local.X-r.X-r.Width) <= EdgeHitTolerance) return 5;
            if (Math.Abs(local.X-r.X) <= EdgeHitTolerance) return 7;
        }
        return -1;
    }

    public static CanvasAnnotation Resize(CanvasAnnotation original, int handle, CanvasPoint delta, bool constrain)
    {
        if (delta == default) return original;
        var grip = Handles(original)[handle];
        var end = new CanvasPoint(grip.X+delta.X, grip.Y+delta.Y);
        if (original.Kind == AnnotationKind.Arrow)
        {
            var fixedPoint = handle == 0 ? original.B : original.A;
            if (constrain) end = Constrain(fixedPoint, end, true);
            return handle == 0 ? original with { A=end } : original with { B=end };
        }
        if (handle < 4)
        {
            var opposite = Handles(original)[(handle+2)%4];
            if (original.Kind == AnnotationKind.Text)
            {
                // Corners scale type and its usable text area together, preserving wrapping.
                // Project the drag onto the diagonal so either axis can enlarge a title.
                var textBounds = original.Bounds;
                double dx = grip.X - opposite.X, dy = grip.Y - opposite.Y;
                double scale = ((end.X - opposite.X) * dx + (end.Y - opposite.Y) * dy) / (dx * dx + dy * dy);
                scale = Math.Clamp(scale, AnnotationDocument.MinimumFontSize / original.FontSize,
                    AnnotationDocument.MaximumFontSize / original.FontSize);
                double horizontalInset = TextInset * 2 + TextCaretPadding;
                double width = horizontalInset + Math.Max(1, textBounds.Width - horizontalInset) * scale;
                double height = TextInset * 2 + Math.Max(1, textBounds.Height - TextInset * 2) * scale;
                double x = opposite.X + Math.Sign(dx) * width, y = opposite.Y + Math.Sign(dy) * height;
                return original with { A = new(Math.Min(x, opposite.X), Math.Min(y, opposite.Y)),
                    B = new(Math.Max(x, opposite.X), Math.Max(y, opposite.Y)), FontSize = original.FontSize * scale };
            }
            if (constrain) end = Constrain(opposite, end, false);
            return original with { A=opposite, B=end };
        }
        var r = original.Bounds;
        return handle switch
        {
            4 => original with { A=new(r.X,end.Y), B=new(r.X+r.Width,r.Y+r.Height) },
            5 => original with { A=new(r.X,r.Y), B=new(end.X,r.Y+r.Height) },
            6 => original with { A=new(r.X,r.Y), B=new(r.X+r.Width,end.Y) },
            _ => original with { A=new(end.X,r.Y), B=new(r.X+r.Width,r.Y+r.Height) }
        };
    }

    public static CanvasPoint[] Handles(CanvasAnnotation item)
    {
        if (item.Kind==AnnotationKind.Arrow) return [item.A,item.B];
        var r=item.Bounds;
        return [new(r.X,r.Y),new(r.X+r.Width,r.Y),new(r.X+r.Width,r.Y+r.Height),new(r.X,r.Y+r.Height),
            new(r.X+r.Width/2,r.Y),new(r.X+r.Width,r.Y+r.Height/2),
            new(r.X+r.Width/2,r.Y+r.Height),new(r.X,r.Y+r.Height/2)];
    }
}
