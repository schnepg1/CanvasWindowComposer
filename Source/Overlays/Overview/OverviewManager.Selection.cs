using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

internal sealed partial class OverviewManager
{
    internal CanvasSelection Selection { get; } = new();
    private CanvasSelectionTool? _selectionTool;
    private SelectionAnnotationLayer? _selectionLayer;
    private IReadOnlyList<CanvasSelectionItem> _selectionRenderItems=[];
    internal CanvasSelectionTool? SelectionTool => _selectionTool;
    private readonly Dictionary<IntPtr, (Guid Id, uint Pid)> _selectionWindows = [];
    private double _selectionRadius = 1200;
    private (CanvasPoint Center, double Radius)? _proximityCircle;

    private void AttachSelection()
    {
        _selectionRadius = _appConfig.SelectionRadius;
        Selection.SwitchDesktop(_annotationDesktop());
        _wm.WindowRemoving+=OnSelectionWindowRemoving;
        _selectionTool = new(Selection, SelectionItems, HitSelectionItem, () => _annotationTool?.Mode == AnnotationMode.Select);
        _selectionTool.MoveRequested += MoveSelection;
        _selectionLayer = new(Selection, () => _selectionRenderItems, _selectionTool, () => _proximityCircle,
            () => CurrentMode == OverviewMode.Zooming && !IsStartupIntroActive && _annotationEditor == null,
            _connectionTool, HiddenByPlugDocking);
        Selection.Changed += () =>
        {
            if (!_isPasting) _annotationPasteOffsetCount = 0;
            _proximityCircle=null;
            var ids = Selection.Ids;
            if (ids.Count == 1 && ids.First().Kind == CanvasItemKind.Annotation) _annotationTool?.Select(ids.First().Id);
            else _annotationTool?.ClearSelection();
            // Selecting a project also selects everything inside it, so the focused
            // project comes from the selected projects instead of the selection count.
            if (CanvasSelection.FocusedProject(ids, ZoneParents) is { } projectId) _zoneTool.SelectZone(projectId);
            else _zoneTool.Deselect();
            if (_composerWindow is { IsDisposed: false } composer)
            {
                Guid? selectedId = ids.Count == 0 ? _annotationTool?.SelectedId : null;
                composer.CanvasChanged(CurrentComposerNotes(), CurrentComposerReferences(), ids, selectedId);
            }
        };
    }

    /// <summary>The focused project, which owns the resize handles of its area.</summary>
    internal Guid? FocusedZoneId => _zoneTool.SelectedZoneId;

    /// <summary>The parent of every project area, used to resolve a nested focus.</summary>
    private IReadOnlyDictionary<Guid, Guid?> ZoneParents()
        => _zones?.Items.ToDictionary(z => z.Id, z => z.ParentId) ?? new Dictionary<Guid, Guid?>();

    private void OnSelectionWindowRemoving(IntPtr handle)
    {
        if (!_selectionWindows.TryGetValue(handle,out var identity)) return;
        // Cancel before pruning: a marquee cancellation restores its previous selection.
        if (_selectionTool?.HasPendingInteraction == true)
        {
            _selectionTool.Cancel();
            CancelInteraction();
        }
        _selectionWindows.Remove(handle);
        var key = new CanvasItemId(CanvasItemKind.Window,identity.Id);
        Selection.Replace(Selection.Ids.Where(id => id != key));
        _selectionRenderItems = _selectionRenderItems.Where(item => item.Key != key).ToArray();
        // WindowRemoving runs before the canvas drops the handle. Avoid rebuilding
        // SelectionItems here, which would assign that closing window a new identity.
        RefreshAnnotationUi();
    }

    internal IReadOnlyList<CanvasSelectionItem> SelectionItems()
    {
        var result = new List<CanvasSelectionItem>();
        static CanvasRect Rect(WorldRect b) => new(b.X,b.Y,b.W,b.H);
        if (_annotationDocument != null)
            result.AddRange(_annotationDocument.Items.Where(a => a.DesktopId == _annotationDesktop() && !a.InInventory
                && !HiddenByPlugDocking(a))
                .Select(a => new CanvasSelectionItem(new(CanvasItemKind.Annotation,a.Id),a.Bounds,a.Text,Annotation:a,
                    ExcludeFromSpatialGroups: a.AgentTaskId.Length > 0)));
        if (_placeholderWorkspace != null)
            result.AddRange(_placeholderWorkspace.Document.Items.Where(i => i.DesktopId == _annotationDesktop() && !i.Bounds.PinnedToScreen && !i.Bounds.InInventory)
                .Select(i => new CanvasSelectionItem(new(CanvasItemKind.Window,i.Id),Rect(i.Bounds),i.Name.Length>0?i.Name:i.Title)));
        var mapped = _overviewItemIds;
        var visible = _windows.Windows.Where(w => !w.ScreenFixed).ToArray();
        foreach (var stale in _selectionWindows.Keys.Where(h => !_mainCanvas.HasWindow(h) || _win32.GetWindowProcessId(h)!=_selectionWindows[h].Pid).ToArray()) _selectionWindows.Remove(stale);
        foreach (var w in visible)
        {
            if (mapped.ContainsKey(w.HWnd)) continue;
            uint pid = _win32.GetWindowProcessId(w.HWnd);
            if (!_selectionWindows.TryGetValue(w.HWnd,out var identity) || identity.Pid != pid)
                _selectionWindows[w.HWnd] = identity = (Guid.NewGuid(),pid);
            result.Add(new(new(CanvasItemKind.Window,identity.Id),Rect(w.World),_win32.GetWindowTitle(w.HWnd), Ephemeral: true));
        }
        if (_zones != null)
        {
            var zones = _zones.Items;
            var currentDesktop = _annotationDesktop();
            var annotItems = _annotationDocument?.Items
                .Where(a => a.DesktopId == currentDesktop && !a.InInventory && a.Kind != AnnotationKind.Arrow
                    && !a.InBackground && a.AgentTaskId.Length == 0 && !HiddenByPlugDocking(a))
                .ToList() ?? [];

            result.AddRange(zones.Select(z =>
            {
                var zRect = Rect(z.Bounds);
                if (z.IsMission)
                {
                    var cards = _annotationDocument?.Items.Where(a => a.DesktopId == currentDesktop && a.AgentTaskId == z.AgentTaskId)
                        .Select(a => new CanvasItemId(CanvasItemKind.Annotation, a.Id)).ToArray();
                    return new CanvasSelectionItem(new(CanvasItemKind.Project, z.Id), zRect, z.Name, cards, ExplicitMembersOnly: true);
                }
                var memberWindows = _zones.Members(z.Id).Where(m => m.Assigned).Select(m => new CanvasItemId(CanvasItemKind.Window, m.Id));
                var memberProjects = zones.Where(child => child.ParentId == z.Id).Select(child => new CanvasItemId(CanvasItemKind.Project, child.Id));
                var memberAnnotations = annotItems
                    .Where(a => CanvasSelection.Contains(zRect, CanvasSelection.Center(a.Bounds)))
                    .Select(a => new CanvasItemId(CanvasItemKind.Annotation, a.Id));
                return new CanvasSelectionItem(new(CanvasItemKind.Project, z.Id), zRect, z.Name,
                    memberWindows.Concat(memberProjects).Concat(memberAnnotations).ToArray());
            }));
        }
        return result;
    }

    private CanvasItemId? HitSelectionItem(CanvasPointer p)
    {
        if (_zones != null)
            foreach (var z in _zones.Items.Reverse())
                if (ZoneLabelLayout.Get(z.Bounds,p.View) is {} label && label.Contains(p.Position.X,p.Position.Y))
                    return new(CanvasItemKind.Project,z.Id);
        if (_annotationTool?.Hit(p) is {} annotation) return new(CanvasItemKind.Annotation,annotation.Id);
        if (HitMissionCard(p) is {} card) return new(CanvasItemKind.Annotation, card.Id);
        var pass = _passes.ElementAtOrDefault(p.SurfaceId);
        int index = pass == null ? _windows.HitTest(p.World.X,p.World.Y)
            : HitOverviewWindow(pass,(int)p.Position.X,(int)p.Position.Y,p.World.X,p.World.Y);
        if (index >= 0 && !_windows.Windows[index].ScreenFixed)
        {
            var handle = _windows.Windows[index].HWnd;
            if (p.Button == CanvasPointerButton.Left) BringWindowToFront(index);
            if (_overviewItemIds.TryGetValue(handle,out var id)) return new(CanvasItemKind.Window,id);
            SelectionItems();
            if (_selectionWindows.TryGetValue(handle,out var identity)) return new(CanvasItemKind.Window,identity.Id);
        }
        return null;
    }

    internal void SelectNearby(double radius, bool add = false)
    {
        CancelInteraction();
        var screen = _screens.PrimaryWorkingArea;
        var center = _camera.WorldFromVirtual(screen.X+screen.Width/2,screen.Y+screen.Height/2);
        _selectionRadius = radius;
        if (_appConfig is AppConfig config)
        {
            try { config.SetSelectionRadius(radius); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            { _annotationError="The radius works for this session, but its preference could not be saved."; }
        }
        Selection.Nearby(new(center.x,center.y),radius,SelectionItems(),add);
        _proximityCircle = (new(center.x,center.y),radius);
        _annotationTool?.SetMode(AnnotationMode.Select);
        RefreshToolPreview(); FocusOverview();
    }

    internal Func<IntPtr, string, string, (bool Confirmed, string Prompt)> PromptConfirmationDialog { get; set; } = AgentPromptConfirmationDialog.ShowPromptConfirmation;

    internal bool TryPromptAgentWithTextCard(CanvasAnnotation textCard, MissionAgentCard targetAgent)
    {
        if (_annotationDocument == null || HiddenByPlugDocking(textCard)) return false;
        string initialPrompt = textCard.Text.Trim();
        if (string.IsNullOrWhiteSpace(initialPrompt)) return false;

        var (confirmed, prompt) = PromptConfirmationDialog(CanvasPanelOwner, targetAgent.Name, initialPrompt);
        if (!confirmed) return true;

        prompt = string.IsNullOrWhiteSpace(prompt) ? initialPrompt : prompt.Trim();
        if (prompt.Length > AnnotationDocument.MaximumTextLength)
        {
            prompt = prompt.Substring(0, AnnotationDocument.MaximumTextLength);
        }

        var currentAgent = _annotationDocument.Items.FirstOrDefault(a => a.Id == targetAgent.Id);
        if (currentAgent != null)
        {
            var updatedAgent = currentAgent with { AgentPrompt = prompt };
            _annotationDocument.Put(updatedAgent);
            _annotationStore?.Save();
        }

        var data = MissionFor(targetAgent);
        var mission = data == null ? null : FindMission(data.Id);
        var project = AgentCardContext.ProjectAt(_placeholderWorkspace?.Document.Zones ?? [], targetAgent.Layout);
        var folder = AgentCardContext.ResolveWorkingFolder(targetAgent.Layout, _telemetryProvider, data?.MissionWorkingFolder, project?.ProjectFolderPath);

        var sessions = HerdrSessions;
        var agentProfile = sessions.FindAgent(targetAgent.Role);

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                await sessions.SendPrompt(targetAgent.Id, prompt, folder, cts.Token, agentProfile);
            }
            catch (Exception)
            {
            }
        });

        return true;
    }

    internal void MoveSelection(CanvasSelectionMove move)
    {
        if (_annotationDocument == null || Selection.Desktop != _annotationDesktop()) return;
        var desktop=_annotationDesktop();
        var trayDrop = RouteTrayRelease(move);
        ClearTrayDropIntent();
        if (trayDrop.Kind is AgentTrayDropKind.Tray or AgentTrayDropKind.Blocked) return;
        if (trayDrop.Kind != AgentTrayDropKind.PassiveNode
            && move.Before.Count == 1 && move.Before[0].Key.Kind == CanvasItemKind.Annotation)
        {
            var textCard = _annotationDocument.Items.FirstOrDefault(a => a.Id == move.Before[0].Key.Id
                && a.DesktopId == desktop && AgentPlugDocking.IsEligible(a) && !HiddenByPlugDocking(a));
            if (textCard != null && !string.IsNullOrWhiteSpace(textCard.Text))
            {
                var targetBounds = new CanvasRect(textCard.Bounds.X + move.Dx, textCard.Bounds.Y + move.Dy, textCard.Bounds.Width, textCard.Bounds.Height);
                var targetCenter = CanvasSelection.Center(targetBounds);
                var dropPoint = move.DropPoint ?? targetCenter;
                var targetAgent = trayDrop.Body is { } direct ? MissionCards().FirstOrDefault(c => c.Id == direct)
                    : MissionCards().LastOrDefault(c =>
                    CanvasSelection.Contains(c.Bounds, dropPoint)
                    || CanvasSelection.Contains(c.Bounds, targetCenter)
                    || CanvasSelection.Intersects(targetBounds, c.Bounds));
                if (targetAgent != null)
                {
                    if (TryPromptAgentWithTextCard(textCard, targetAgent))
                    {
                        RefreshAnnotationUi();
                        return;
                    }
                }
            }
        }
        try
        {
            var current = SelectionItems().ToDictionary(i => i.Key);
            if (move.Before.Any(i => !current.TryGetValue(i.Key,out var now) || now.Bounds != i.Bounds
                || i.Key.Kind==CanvasItemKind.Project && !(i.Members??[]).ToHashSet().SetEquals(now.Members??[])))
                throw new InvalidOperationException("The group changed during the drag. Select it again.");
            if (_zones != null)
                foreach (var mission in _zones.Items.Where(zone => zone.IsMission))
                {
                    var key = new CanvasItemId(CanvasItemKind.Project, mission.Id);
                    bool movingFrame = move.Before.Any(item => item.Key == key);
                    bool movingCards = move.Before.Any(item => item.Annotation?.AgentTaskId == mission.AgentTaskId);
                    if (!movingFrame && movingCards)
                        throw new InvalidOperationException("Use the mission frame to move its cards.");
                    if (movingFrame && mission.MissionPositionLocked)
                        throw new InvalidOperationException("Unlock the mission before moving it.");
                }
            var moved = _annotationDocument.Items.Where(a => move.Before.Any(i => i.Key == new CanvasItemId(CanvasItemKind.Annotation,a.Id)))
                .Select(a => a.Translate(move.Dx,move.Dy)).ToList();
            var movedIds = move.Before.Select(i => i.Key.Id).ToHashSet();
            var connectedArrows = _annotationDocument.Items
                .Where(a => a.DesktopId == desktop && a.Kind == AnnotationKind.Arrow
                    && !HiddenByPlugDocking(a) && !moved.Any(m => m.Id == a.Id))
                .Where(a => (a.SourceId.HasValue && movedIds.Contains(a.SourceId.Value)) || (a.TargetId.HasValue && movedIds.Contains(a.TargetId.Value)))
                .ToList();
            foreach (var arrow in connectedArrows)
            {
                bool srcMoved = arrow.SourceId.HasValue && movedIds.Contains(arrow.SourceId.Value);
                bool tgtMoved = arrow.TargetId.HasValue && movedIds.Contains(arrow.TargetId.Value);
                if (srcMoved && tgtMoved)
                {
                    moved.Add(arrow.Translate(move.Dx, move.Dy));
                }
                else
                {
                    CanvasRect srcRect = arrow.SourceId.HasValue && current.TryGetValue(new(CanvasItemKind.Annotation, arrow.SourceId.Value), out var sa)
                        ? (srcMoved ? new(sa.Bounds.X + move.Dx, sa.Bounds.Y + move.Dy, sa.Bounds.Width, sa.Bounds.Height) : sa.Bounds)
                        : (arrow.SourceId.HasValue && current.TryGetValue(new(CanvasItemKind.Window, arrow.SourceId.Value), out var sw)
                            ? (srcMoved ? new(sw.Bounds.X + move.Dx, sw.Bounds.Y + move.Dy, sw.Bounds.Width, sw.Bounds.Height) : sw.Bounds)
                            : (arrow.SourceId.HasValue && current.TryGetValue(new(CanvasItemKind.Project, arrow.SourceId.Value), out var sp)
                                ? (srcMoved ? new(sp.Bounds.X + move.Dx, sp.Bounds.Y + move.Dy, sp.Bounds.Width, sp.Bounds.Height) : sp.Bounds)
                                : new CanvasRect(arrow.A.X + (srcMoved ? move.Dx : 0), arrow.A.Y + (srcMoved ? move.Dy : 0), 0, 0)));

                    CanvasRect tgtRect = arrow.TargetId.HasValue && current.TryGetValue(new(CanvasItemKind.Annotation, arrow.TargetId.Value), out var ta)
                        ? (tgtMoved ? new(ta.Bounds.X + move.Dx, ta.Bounds.Y + move.Dy, ta.Bounds.Width, ta.Bounds.Height) : ta.Bounds)
                        : (arrow.TargetId.HasValue && current.TryGetValue(new(CanvasItemKind.Window, arrow.TargetId.Value), out var tw)
                            ? (tgtMoved ? new(tw.Bounds.X + move.Dx, tw.Bounds.Y + move.Dy, tw.Bounds.Width, tw.Bounds.Height) : tw.Bounds)
                            : (arrow.TargetId.HasValue && current.TryGetValue(new(CanvasItemKind.Project, arrow.TargetId.Value), out var tp)
                                ? (tgtMoved ? new(tp.Bounds.X + move.Dx, tp.Bounds.Y + move.Dy, tp.Bounds.Width, tp.Bounds.Height) : tp.Bounds)
                                : new CanvasRect(arrow.B.X + (tgtMoved ? move.Dx : 0), arrow.B.Y + (tgtMoved ? move.Dy : 0), 0, 0)));

                    var (newA, newB) = AnnotationGeometry.ComputePortAnchors(srcRect, arrow.SourcePort, tgtRect, arrow.TargetPort);
                    moved.Add(arrow with { A = newA, B = newB });
                }
            }
            AnnotationDocument.Validate(moved);
            var savedWindowIds = move.Before.Where(i => i.Key.Kind == CanvasItemKind.Window && _placeholderWorkspace?.Document.Items.Any(w => w.Id == i.Key.Id) == true).Select(i => i.Key.Id).ToArray();
            var areaIds = move.Before.Where(i => i.Key.Kind == CanvasItemKind.Project).Select(i => i.Key.Id).ToArray();
            var before = savedWindowIds.Length+areaIds.Length>0 ? _placeholderWorkspace?.SelectionSnapshot(savedWindowIds,areaIds) : null;
            WorkspaceSelectionPlacement? after = null;
            if (before != null)
            {
                if (before.Items.Count != savedWindowIds.Length || before.Areas.Count != areaIds.Length) throw new InvalidOperationException("A selected item is unavailable.");
                ZoneItemPlacement Translate(ZoneItemPlacement p, bool area = false)
                {
                    if (!ZoneLayoutPlanner.TryTranslate(p.Bounds,move.Dx,move.Dy,out var b,area)) throw new ArgumentException("The destination is outside the canvas limits.");
                    return p with { Bounds=b };
                }
                if (before.Items.Concat(before.Areas).Any(p => !move.Before.Any(i => i.Key.Id==p.Id && i.Bounds==new CanvasRect(p.Bounds.X,p.Bounds.Y,p.Bounds.W,p.Bounds.H))))
                    throw new InvalidOperationException("The group changed during the drag. Select it again.");
                after = before with { Items=before.Items.Select(p => Translate(p)).ToArray(),Areas=before.Areas.Select(p => Translate(p,area:true)).ToArray() };
            }
            else if (areaIds.Length > 0) throw new InvalidOperationException("Attach the workspace before moving project areas.");
            var session = new List<(IntPtr Handle, Guid Id, uint Pid, WorldRect Before, WorldRect After)>();
            foreach (var item in move.Before.Where(i => i.Key.Kind == CanvasItemKind.Window && !savedWindowIds.Contains(i.Key.Id)))
            {
                var pair = _selectionWindows.FirstOrDefault(p => p.Value.Id == item.Key.Id);
                if (pair.Key == IntPtr.Zero || _win32.GetWindowProcessId(pair.Key) != pair.Value.Pid
                    || !_mainCanvas.Windows.TryGetValue(pair.Key,out var b) || b.PinnedToScreen || !ZoneLayoutPlanner.TryTranslate(b,move.Dx,move.Dy,out var destination))
                    throw new InvalidOperationException("A selected window changed. Select it again.");
                session.Add((pair.Key,pair.Value.Id,pair.Value.Pid,b,destination));
            }
            string? nativeWarning=null;
            bool Place(bool redo)
            {
                if (DesktopHandoffPending || !_wm.TryBeginPeriodicWorkspacePlacementWork())
                {
                    nativeWarning = WorkspaceService.PlacementRetryMessage;
                    return false;
                }
                try { return PlaceWindows(redo); }
                finally { _wm.EndPeriodicWorkspacePlacementWork(); }
            }
            bool PlaceWindows(bool redo)
            {
                if (_annotationDesktop() != desktop) return false;
                var mapped=_placeholderWorkspace?.GetOverviewItemIds();
                foreach (var p in session)
                    if (mapped?.ContainsKey(p.Handle)==true || !_selectionWindows.TryGetValue(p.Handle,out var identity) || identity.Id!=p.Id || _win32.GetWindowProcessId(p.Handle)!=p.Pid
                        || !_mainCanvas.Windows.TryGetValue(p.Handle,out var b) || !ZoneLayoutPlanner.SamePlacement(b,redo?p.Before:p.After)) return false;
                if (before != null && after != null && !_placeholderWorkspace!.ApplySelectionPlacement(redo?before:after,redo?after:before)) return false;
                bool accepted=CanvasWindowPlacement.ApplySelection(_mainCanvas,_win32,session.Select(p=>(p.Handle,redo?p.After:p.Before)).ToArray());
                nativeWarning=accepted?null:"The group moved, but Windows could not update some restore positions.";
                _annotationError=nativeWarning??_placeholderWorkspace?.Status;
                _wm.Reproject(true); RefreshZoneLayout(); return true;
            }
            // Validate the complete annotation batch before applying the workspace half.
            AnnotationDocument.Validate(_annotationDocument.Items.Select(a => moved.FirstOrDefault(b => b.Id==a.Id)??a));
            bool external = savedWindowIds.Length+areaIds.Length+session.Count>0;
            bool committed=_annotationDocument.ApplyBatch(_annotationDocument.Revision,_annotationDesktop(),moved,external?Place:null);
            if(committed && (move.Dx!=0 || move.Dy!=0) && move.Before.Any(i=>i.Key.Kind==CanvasItemKind.Window))ObserveTourWindow();
            _proximityCircle=null; RefreshZoneLayout();
            _annotationError=nativeWarning??_placeholderWorkspace?.Status;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { _annotationError=ex.Message; }
        RefreshToolPreview();
    }
}
