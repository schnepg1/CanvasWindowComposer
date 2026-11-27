using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal readonly record struct AgentTrayDropZone(AgentCableKey Key, Rect Node, Rect Tray, bool Active, Guid? NoteId)
{
    public const double Proximity = 24;
    public Rect Activation
    {
        get
        {
            var area = Tray;
            if (!area.IsEmpty) area.Inflate(Proximity, Proximity);
            return area;
        }
    }

    public Point ClosestTrayPoint(Point point) => new(
        Math.Clamp(point.X, Tray.Left, Tray.Right), Math.Clamp(point.Y, Tray.Top, Tray.Bottom));

    public bool IsWithinActivation(Point point) =>
        Activation.Contains(point) && (point - ClosestTrayPoint(point)).LengthSquared <= Proximity * Proximity;
}

internal enum AgentTrayDropKind { Canvas, Body, PassiveNode, Blocked, Tray }
internal readonly record struct AgentTrayDrop(AgentTrayDropKind Kind, AgentTrayDropZone? Zone = null, Guid? Body = null);

internal static class AgentTrayDropClassifier
{
    public static AgentTrayDrop Classify(Point point, Rect movedNote, IReadOnlyList<AgentTrayDropZone> zones,
        Func<Point, bool> cutOut, Func<Point, (bool Chrome, Guid? Body)> hitCard)
    {
        if (cutOut(point)) return new(AgentTrayDropKind.Blocked);
        var (chrome, body) = hitCard(point);
        if (chrome) return new(AgentTrayDropKind.PassiveNode);
        if (body != null) return new(AgentTrayDropKind.Body, Body: body);

        int front = -1;
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            if (!zones[i].Node.Contains(point)) continue;
            if (zones[i].Tray.Contains(point)) return new(AgentTrayDropKind.Tray, zones[i]);
            front = i;
            break;
        }
        AgentTrayDropZone? nearest = null;
        double best = AgentTrayDropZone.Proximity * AgentTrayDropZone.Proximity;
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            var zone = zones[i];
            if (front != -1 && front != i) continue;
            if (!zone.Active || zone.Tray.IsEmpty
                || !zone.Activation.IntersectsWith(movedNote)) continue;
            var edge = zone.ClosestTrayPoint(point);
            double distance = (point - edge).LengthSquared;
            if (distance > best || (nearest != null && distance == best)) continue;
            if (cutOut(edge) || hitCard(edge) != default) continue;
            if (Enumerable.Range(i + 1, zones.Count - i - 1).Any(j => zones[j].Node.Contains(edge))) continue;
            nearest = zone;
            best = distance;
        }
        if (nearest is { } tray) return new(AgentTrayDropKind.Tray, tray);
        return front != -1 ? new(AgentTrayDropKind.PassiveNode) : default;
    }
}

internal sealed partial class OverviewManager
{
    private sealed record TrayDragPayload(
        CanvasItemId Key,
        CanvasRect Bounds,
        CanvasAnnotation? Note = null,
        WorkspaceItem? FolderItem = null,
        string? SkillPathOrSlug = null)
    {
        public bool IsSkillSource => FolderItem != null || SkillPathOrSlug != null;
        public bool AcceptsZone(AgentPlugKind kind) =>
            (Note != null && AgentPlugDocking.AcceptsText(kind))
            || (IsSkillSource && AgentPlugDocking.AcceptsSkills(kind));
    }

    private sealed record TrayDropIntent(OverviewOverlay Pass, AgentTrayDropZone Zone, TrayDragPayload Source,
        CanvasPointer Pointer, Rect MovedNote);
    private sealed record DockedTrayEdit(AgentCableKey Key, CanvasAnnotation Note, OverviewOverlay Pass);
    private TrayDropIntent? _trayDropIntent;
    private AgentCableKey? _trayHighlight;
    private DockedTrayEdit? _dockedTrayEdit;
    private (OverviewOverlay Pass, System.Drawing.Point Point)? _lastTrayClick;

    private bool TrayEnvironmentReady => !_disposed && _cfg.InputEnabled && CurrentMode == OverviewMode.Zooming
        && !DesktopHandoffPending && !BackgroundEditorVisible && !CameraActivityInProgress && !IsStartupIntroActive
        && !GuidedTutorialActive && !_windowInteraction.Active && !PeekWorking && !HasBlockingModalOrDropdownUi
        && _missionControl?.IsActive != true && !PlacingWebResource && !_webResourceDialogOpen
        && _desktopStopSurface == null && _settingsWindow?.IsVisible != true && _composerWindow == null
        && _shapeEditor == null && _annotationTool?.HasPendingInteraction != true && _connectionTool?.HasPendingInteraction != true
        && _annotationTool?.Mode is AnnotationMode.Navigate or AnnotationMode.Select
        && _backgroundTool?.SelectedId == null && !_zoneTool.Gesture.Armed && !_isSpaceHeld();

    private void ClearTrayDropIntent()
    {
        _trayDropIntent = null;
        _trayHighlight = null;
    }

    private static Point TrayPointerDip(CanvasPointer pointer)
    {
        var point = pointer.View.LocalToDip(pointer.Position);
        return new(point.X, point.Y);
    }

    private static bool OutsideTrayViewport(OverviewOverlay pass, CanvasViewTransform view, Point point)
    {
        var local = view.DipToLocal(new CanvasPoint(point.X, point.Y));
        return local.X < 0 || local.Y < 0 || local.X >= view.Monitor.Width || local.Y >= view.Monitor.Height
            || pass.IsOutsideTaskbarRegion((int)Math.Floor(local.X + view.Monitor.X),
                (int)Math.Floor(local.Y + view.Monitor.Y));
    }

    private static Rect TrayViewport(OverviewOverlay pass, CanvasViewTransform view)
    {
        if (!pass.ClampBelowTaskbar) return AgentPlugViewport(view);
        var area = OverviewTaskbarRegion.LocalWorkingArea(pass.Screen.Bounds, pass.Screen.WorkingArea);
        var dip = view.LocalToDip(new CanvasRect(area.X, area.Y, area.Width, area.Height));
        return new(dip.X, dip.Y, dip.Width, dip.Height);
    }

    private AgentTrayDropZone[] TrayZones(OverviewOverlay pass, CanvasViewTransform view)
    {
        var viewport = TrayViewport(pass, view);
        var zones = new List<AgentTrayDropZone>();
        long now = _gestureClock.TickCount64;
        foreach (var pose in _cablePoses)
        {
            if (!AgentPlugNodeLayout.TryProject(pose, view, viewport, out var layout)) continue;
            var active = _agentCardController.ActiveTray(pose.Key);
            bool stable = active.HasValue && pose.Trim == 1 && !_cableRetractions.ContainsKey(pose.Key)
                && (!_plugTransitions.TryGetValue(pose.Key.CardId, out var transition) || !transition.IsAnimating(now));
            zones.Add(new(pose.Key, Rect.Intersect(layout.Node, viewport),
                AgentPlugDocking.AcceptsText(pose.Key.Kind) || AgentPlugDocking.AcceptsSkills(pose.Key.Kind)
                    ? Rect.Intersect(layout.Tray, viewport)
                    : Rect.Empty,
                stable, active?.Slot.DockedTextCardId));
        }
        return zones.ToArray();
    }

    private AgentTrayDrop PickTray(OverviewOverlay pass, CanvasPointer pointer, Rect movedNote,
        IReadOnlyList<AgentTrayDropZone> zones)
    {
        return AgentTrayDropClassifier.Classify(TrayPointerDip(pointer), movedNote, zones,
            p => OutsideTrayViewport(pass, pointer.View, p),
            p =>
            {
                var local = pointer.View.DipToLocal(new CanvasPoint(p.X, p.Y));
                var (chrome, body) = _agentCardController.HitPlugTarget(pointer with { Position = local },
                    _gestureClock.TickCount64, SampleAgentPlugs, VisualAgentCardBounds);
                return (chrome != null, body);
            });
    }

    private TrayDragPayload? TrayDragSource(CanvasSelectionMove? move)
    {
        if (move?.Before is not [var item]) return null;

        if (item.Key.Kind == CanvasItemKind.Annotation && item.Annotation is { } note && AgentPlugDocking.IsEligible(note))
        {
            string? skillSource = ResolveSkillSourceFromText(note.Text);
            return new(item.Key, note.Bounds, Note: note, SkillPathOrSlug: skillSource);
        }

        if (item.Key.Kind == CanvasItemKind.Window && _placeholderWorkspace != null)
        {
            var folder = _placeholderWorkspace.Document.Items.FirstOrDefault(w =>
                w.Id == item.Key.Id && w.DesktopId == _annotationDesktop() && w.IsFolder && !string.IsNullOrWhiteSpace(w.Target));
            if (folder != null && HasSkillManifest(folder.Target))
                return new(item.Key, item.Bounds, FolderItem: folder, SkillPathOrSlug: folder.Target);
        }

        return null;
    }

    private string? ResolveSkillSourceFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string trimmed = text.Trim().Split('\n')[0].Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        if (HasSkillManifest(trimmed)) return trimmed;
        if (string.Equals(System.IO.Path.GetFileName(trimmed), SkillManifestParser.SkillFileName, StringComparison.OrdinalIgnoreCase)
            && System.IO.File.Exists(trimmed))
        {
            return System.IO.Path.GetDirectoryName(trimmed);
        }

        var library = _skillLibrary;
        if (library != null && library.FindById(trimmed) is { } found)
            return found.Id;

        return null;
    }

    private static bool HasSkillManifest(string? folderPath) =>
        !string.IsNullOrWhiteSpace(folderPath)
        && System.IO.Directory.Exists(folderPath)
        && System.IO.File.Exists(System.IO.Path.Combine(folderPath, SkillManifestParser.SkillFileName));

    private bool ValidTraySource(TrayDragPayload source)
    {
        if (source.Note is { } note)
        {
            return _annotationDocument is { } document && note.DesktopId == _annotationDesktop()
                && !document.IsDocked(note.Id) && document.Items.Contains(note);
        }

        if (source.FolderItem is { } folder)
        {
            return _placeholderWorkspace != null
                && _placeholderWorkspace.Document.Items.Any(w => w.Id == folder.Id && w.DesktopId == _annotationDesktop());
        }

        return false;
    }

    private static Rect MovedNoteDip(TrayDragPayload source, CanvasSelectionMove move, CanvasViewTransform view)
    {
        var bounds = view.WorldToDip(source.Bounds with { X = source.Bounds.X + move.Dx, Y = source.Bounds.Y + move.Dy });
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    private bool RetainsInvalidTrayIntent(OverviewOverlay pass, Point pointer, TrayDragPayload source,
        IReadOnlyList<AgentTrayDropZone> zones) =>
        _trayDropIntent is { } last && last.Pass == pass && last.Source == source
        && last.Zone.IsWithinActivation(pointer) && (!ValidTraySource(source) || !zones.Contains(last.Zone)
            || PickTray(pass, last.Pointer, last.MovedNote, zones).Zone != last.Zone);

    private void UpdateTrayDropPreview()
    {
        _trayHighlight = null;
        var move = _selectionTool?.MovePreview;
        if (move?.Pointer is not { } pointer || TrayDragSource(move) is not { } source)
        {
            ClearTrayDropIntent();
            return;
        }
        if (!TrayEnvironmentReady || _annotationEditor != null) return;
        if (ProjectAgentPlugPointer(pointer) is not { } target)
        {
            ClearTrayDropIntent();
            return;
        }

        var zones = TrayZones(target.Pass, target.Pointer.View);
        if (RetainsInvalidTrayIntent(target.Pass, TrayPointerDip(target.Pointer), source, zones)) return;
        ClearTrayDropIntent();
        if (!ValidTraySource(source)) return;
        var movedNote = MovedNoteDip(source, move, target.Pointer.View);
        var drop = PickTray(target.Pass, target.Pointer, movedNote, zones);
        if (drop.Zone is not { Active: true, NoteId: null } zone || !source.AcceptsZone(zone.Key.Kind)) return;
        _trayDropIntent = new(target.Pass, zone, source, target.Pointer, movedNote);
        _trayHighlight = zone.Key;
    }

    private AgentTrayDrop RouteTrayRelease(CanvasSelectionMove move)
    {
        if (move.Pointer is not { } pointer || TrayDragSource(move) is not { } source) return default;
        if (!TrayEnvironmentReady || _annotationEditor != null || ProjectAgentPlugPointer(pointer) is not { } target)
            return new(AgentTrayDropKind.Blocked);
        var zones = TrayZones(target.Pass, target.Pointer.View);
        if (RetainsInvalidTrayIntent(target.Pass, TrayPointerDip(target.Pointer), source, zones))
            return new(AgentTrayDropKind.Blocked);
        var drop = PickTray(target.Pass, target.Pointer, MovedNoteDip(source, move, target.Pointer.View), zones);
        if (drop.Zone is { Active: true, NoteId: null } zone && ValidTraySource(source) && source.AcceptsZone(zone.Key.Kind))
        {
            if (zone.Key.Kind == AgentPlugKind.Skills && source.SkillPathOrSlug is { } skillSource)
            {
                AttachDroppedSkill(zone.Key, skillSource);
                return drop;
            }
            if (source.Note is { } note && AgentPlugDocking.AcceptsText(zone.Key.Kind))
                _agentCardController.TryDockTextCard(zone.Key, note);
        }
        else if (drop.Zone is { } mismatch && !source.AcceptsZone(mismatch.Key.Kind))
        {
            return default;
        }
        return drop;
    }

    private void AttachDroppedSkill(AgentCableKey tray, string skillPathOrSlug)
    {
        var library = EnsureSkillLibrary();

        if (HasSkillManifest(skillPathOrSlug))
        {
            _ = AttachDroppedSkillFolderAsync(tray, library, skillPathOrSlug);
            return;
        }

        string? skillId = library.FindById(skillPathOrSlug)?.Id ?? skillPathOrSlug;
        if (!string.IsNullOrWhiteSpace(skillId))
            _agentCardController.TryAttachSkill(tray, skillId);
    }

    private async System.Threading.Tasks.Task AttachDroppedSkillFolderAsync(
        AgentCableKey tray,
        SkillLibraryService library,
        string folderPath)
    {
        try
        {
            SkillManifest? imported = await library.ImportFolderAsync(folderPath).ConfigureAwait(false);
            if (_disposed || imported == null) return;

            await _agentRuntimeDispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                _agentCardController.TryAttachSkill(tray, imported.Id);
                _visualFrames.Request();
            });
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Keep UI responsive and avoid unobserved task exceptions on failed external folder imports.
        }
    }

    private IReadOnlyDictionary<AgentCableKey, CanvasAnnotation> DockedNotesForFrame()
    {
        var result = new Dictionary<AgentCableKey, CanvasAnnotation>();
        if (_annotationDocument is not { } document) return result;
        var notes = document.Items.Where(item => item.DesktopId == _annotationDesktop() && document.IsDocked(item.Id))
            .ToDictionary(item => item.Id);
        if (notes.Count == 0) return result;
        foreach (var card in MissionCards())
            foreach (var slot in card.Layout.AgentPlugs?.Slots ?? [])
                if (slot.DockedTextCardId is { } id && notes.TryGetValue(id, out var note))
                    result.Add(new(card.Id, slot.Kind), note);
        return result;
    }

    private bool IsRepeatedTrayClick(OverviewOverlay pass, System.Windows.Forms.MouseEventArgs e)
    {
        if (e.Button != System.Windows.Forms.MouseButtons.Left || e.Clicks < 2
            || _lastTrayClick is not { } click || click.Pass != pass) return false;
        var tolerance = System.Windows.Forms.SystemInformation.DoubleClickSize;
        return Math.Abs(e.X - click.Point.X) <= tolerance.Width
            && Math.Abs(e.Y - click.Point.Y) <= tolerance.Height;
    }

    private bool TryUseOccupiedTray(CanvasPointer pointer)
    {
        if (pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None
            || _tools.Active || _annotationEditor != null || !TrayEnvironmentReady
            || ProjectAgentPlugPointer(pointer) is not { } target) return false;

        var zones = TrayZones(target.Pass, target.Pointer.View);
        var drop = PickTray(target.Pass, target.Pointer, Rect.Empty, zones);
        if (drop.Zone is not { Active: true } zone || _annotationDocument == null)
            return false;

        if (zone.Key.Kind == AgentPlugKind.Skills)
        {
            var skillsPose = _cablePoses.First(pose => pose.Key == zone.Key);
            var skillsLayout = AgentPlugNodeLayout.For(AgentCableRenderer.VisibleEnd(skillsPose, target.Pointer.View), target.Pointer.View);
            if (!skillsLayout.Tray.Contains(TrayPointerDip(target.Pointer)))
                return false;

            var anchorLocal = target.Pointer.View.DipToLocal(new CanvasPoint(skillsLayout.Tray.Left, skillsLayout.Tray.Bottom));
            var anchorScreen = new Point(target.Pass.OriginX + anchorLocal.X, target.Pass.OriginY + anchorLocal.Y);
            OpenSkillsPicker(zone.Key, anchorScreen, target.Pass.Screen.WorkingArea, target.Pass.MonitorDpi / 96.0);
            return true;
        }

        if (zone.NoteId is not { } id)
            return false;
        var note = _annotationDocument.Items.First(item => item.Id == id);
        var pose = _cablePoses.First(pose => pose.Key == zone.Key);
        var layout = AgentPlugNodeLayout.For(AgentCableRenderer.VisibleEnd(pose, target.Pointer.View), target.Pointer.View);
        _lastTrayClick = (target.Pass, new((int)target.Pointer.Position.X, (int)target.Pointer.Position.Y));
        if (layout.Eject.Contains(TrayPointerDip(target.Pointer)))
        {
            var bounds = SelectionItems().ToDictionary(item => item.Key.Id, item => item.Bounds);
            var origin = EjectedNoteOrigin(note, layout, target.Pointer.View, target.Pass.Screen.WorkingArea);
            _agentCardController.TryEjectDockedTextCard(zone.Key, id, origin,
                anchor => bounds.TryGetValue(anchor, out var value) ? value : null);
        }
        else QueueDockedTextEdit(zone.Key, id, target.Pass, target.Pointer.Position);
        return true;
    }

    internal static CanvasPoint EjectedNoteOrigin(CanvasAnnotation note, AgentPlugNodeLayout layout,
        CanvasViewTransform view, System.Drawing.Rectangle workingArea)
    {
        const double gap = 12;
        var node = layout.Node;
        var size = view.WorldToDip(note.Bounds);
        Point[] neighbors =
        [
            new(node.Right + gap, node.Top),
            new(node.Left - gap - size.Width, node.Top),
            new(node.Left, node.Bottom + gap),
            new(node.Left, node.Top - gap - size.Height)
        ];
        CanvasPoint? fallback = null;
        foreach (var candidate in neighbors)
        {
            var world = view.LocalToWorld(view.DipToLocal(new CanvasPoint(candidate.X, candidate.Y)));
            var moved = note.Translate(world.X - note.Bounds.X, world.Y - note.Bounds.Y);
            if (!AnnotationDocument.ValidPoint(moved.A) || !AnnotationDocument.ValidPoint(moved.B)) continue;
            fallback ??= world;
            var screen = view.WorldToVirtual(world);
            if (screen.X >= workingArea.Left && screen.Y >= workingArea.Top
                && screen.X + note.Bounds.Width * view.Zoom <= workingArea.Right
                && screen.Y + note.Bounds.Height * view.Zoom <= workingArea.Bottom) return world;
        }
        return fallback ?? new(note.Bounds.X, note.Bounds.Y);
    }

    private void QueueDockedTextEdit(AgentCableKey tray, Guid noteId, OverviewOverlay pass, CanvasPoint click)
    {
        if (!pass.IsHandleCreated || pass.IsDisposed) return;
        var note = _annotationDocument?.Items.FirstOrDefault(item => item.Id == noteId);
        if (note == null) return;
        var session = new DockedTrayEdit(tray, note, pass);
        long generation = ++_annotationEditGeneration;
        pass.BeginInvoke((Action)(() =>
        {
            if (generation != _annotationEditGeneration || !TrayEnvironmentReady || _annotationEditor != null) return;
            OpenAnnotationTextEdit(note, null, session, click);
        }));
    }

    private (CanvasViewTransform View, CanvasPoint Anchor)? DockedEditorPlacement(DockedTrayEdit session, CanvasPoint? click = null)
    {
        if (_disposed || CurrentMode != OverviewMode.Zooming || DesktopHandoffPending
            || !_passes.Contains(session.Pass) || !session.Pass.Visible
            || session.Note.DesktopId != _annotationDesktop()
            || _annotationDocument?.Items.Contains(session.Note) != true) return null;

        var view = AgentPlugView(session.Pass, SceneCamera);
        var zones = TrayZones(session.Pass, view);
        int index = Array.FindIndex(zones, zone => zone.Key == session.Key);
        if (index < 0) return null;
        var zone = zones[index];
        if (!zone.Active || zone.NoteId != session.Note.Id || zone.Tray.IsEmpty) return null;
        var pose = _cablePoses.First(pose => pose.Key == session.Key);
        var layout = AgentPlugNodeLayout.For(AgentCableRenderer.VisibleEnd(pose, view), view);
        if (click is { } local)
        {
            var pointer = new CanvasPointer(_passes.IndexOf(session.Pass), local, CanvasPointerButton.Left, CanvasModifiers.None, view);
            if (layout.Eject.Contains(TrayPointerDip(pointer))
                || PickTray(session.Pass, pointer, Rect.Empty, zones).Zone?.Key != session.Key) return null;
        }
        else if (!HasVisibleTrayText(session.Pass, view, layout, zones, index)) return null;

        var anchor = layout.Tray.TopLeft;
        return (view, view.LocalToWorld(view.DipToLocal(new CanvasPoint(anchor.X, anchor.Y))));
    }

    private bool HasVisibleTrayText(OverviewOverlay pass, CanvasViewTransform view, AgentPlugNodeLayout layout,
        AgentTrayDropZone[] zones, int index)
        => HasExposedAgentNodeArea(pass, view, zones[index].Tray, zones, index, layout.Eject);

    private bool HasExposedAgentNodeArea(OverviewOverlay pass, CanvasViewTransform view, Rect area,
        AgentTrayDropZone[] zones, int index, Rect? excluded = null)
    {
        if (area.IsEmpty) return false;
        var occluders = new GeometryGroup { FillRule = FillRule.Nonzero };
        if (excluded is { } rect) occluders.Children.Add(new RectangleGeometry(rect));
        for (int i = index + 1; i < zones.Length; i++)
            if (zones[i].Node.IntersectsWith(area))
                occluders.Children.Add(new RectangleGeometry(zones[i].Node));

        foreach (var geometry in _agentCardController.PlugTargetOccluders(view, area, _gestureClock.TickCount64,
            SampleAgentPlugs, VisualAgentCardBounds))
            occluders.Children.Add(geometry);

        foreach (var cutout in pass.TaskbarPreviewCutouts)
        {
            var dip = view.LocalToDip(new CanvasRect(cutout.X - view.Monitor.X, cutout.Y - view.Monitor.Y,
                cutout.Width, cutout.Height));
            var bounds = new Rect(dip.X, dip.Y, dip.Width, dip.Height);
            if (bounds.IntersectsWith(area)) occluders.Children.Add(new RectangleGeometry(bounds));
        }

        return occluders.Children.Count == 0
            || Geometry.Combine(new RectangleGeometry(area), occluders, GeometryCombineMode.Exclude, null).GetArea() > 0;
    }

    private void RefreshDockedTrayEditor()
    {
        if (_dockedTrayEdit is not { } session || _annotationEditor is not { } editor) return;
        if (DockedEditorPlacement(session) is { } placement)
            editor.SetPlacement(placement.View, session.Pass.Screen.WorkingArea, placement.Anchor);
        else CancelAnnotationEdit();
    }
}
