using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    internal IAgentSessionManager HerdrSessions { get; set; } = new HerdrSessions();
    private MissionCardLayer? _missionCards;
    private MissionControlWindow? _missionControl;
    internal MissionControlWindow? MissionControl => _missionControl;
    private System.Windows.Forms.Timer? _missionStatusTimer;
    private CancellationTokenSource? _missionStatusRequest;
    private Dictionary<Guid, HerdrSessions.Terminal> _missionTerminals = new();
    private readonly Dictionary<Guid, AgentTerminalOverlayWindow> _activeTerminalOverlays = new();
    internal AgentTerminalOverlayWindow? ActiveTerminalOverlay => _activeTerminalOverlays.Values.FirstOrDefault();
    internal IReadOnlyDictionary<Guid, AgentTerminalOverlayWindow> ActiveTerminalOverlays => _activeTerminalOverlays;
    private bool _herdrDisconnected;
    private Guid? _terminalCard;
    private bool _terminalWasAnchored;

    private readonly AgentCardController _agentCardController;
    private AgentTemplateStore? _agentTemplates;
    internal AgentTemplateStore AgentTemplates => _agentTemplates ??= new AgentTemplateStore();
    internal Func<string, string?>? SaveTemplateNamePromptOverride { get; set; }

    internal void SetAgentTemplateStoreForTesting(AgentTemplateStore store)
    {
        _agentTemplates = store;
    }

    private IEnumerable<MissionAgentCard> MissionCards() => _agentCardController.QueryCards();

    private AgentStatusReport? MissionReport(MissionAgentCard card)
    {
        var workflow = _telemetryProvider?.GetReportForCard(card.Layout);
        if (workflow is { State: AgentExecutionState.Testing }) return workflow;
        if (_missionTerminals.TryGetValue(card.Id, out var terminal) && terminal.IsLive
            && Enum.TryParse<AgentExecutionState>(terminal.AgentState, true, out var state))
            return new(card.Role, state, TaskId: card.TaskId);
        return workflow;
    }

    private string? MissionRuntimeLabel(Guid card)
    {
        if (!_missionTerminals.TryGetValue(card, out var terminal)) return null;
        if (_herdrDisconnected) return "Herdr disconnected";
        if (!terminal.IsLive) return "Session ended";
        return !Enum.TryParse<AgentExecutionState>(terminal.AgentState, true, out _)
            ? "Terminal live · no status" : null;
    }

    private void UpdateMissionStatusTimer()
    {
        if (_disposed) return;
        if (_missionStatusTimer == null)
        {
            _missionStatusTimer = new() { Interval = 5000 };
            _missionStatusTimer.Tick += (_, _) => RefreshMissionTerminals();
        }
        _missionStatusTimer.Enabled = CurrentMode == OverviewMode.Zooming || _terminalCard.HasValue;
        if (_missionStatusTimer.Enabled) RefreshMissionTerminals();
    }

    private bool NeedsMissionStatus => _terminalCard.HasValue || (CurrentMode == OverviewMode.Zooming && MissionCards().Any());

    private void RefreshMissionTerminals()
    {
        if (_disposed || _missionStatusRequest != null || !NeedsMissionStatus) return;
        var request = new CancellationTokenSource();
        _missionStatusRequest = request;
        _ = _agentRuntimeDispatcher.InvokeAsync(() => PollMissionTerminals(request));
    }

    private async System.Threading.Tasks.Task PollMissionTerminals(CancellationTokenSource request)
    {
        long generation = _agentRuntime.Generation;
        Dictionary<Guid, HerdrSessions.Terminal>? observed = null;
        try
        {
            request.Token.ThrowIfCancellationRequested();
            var sessions = HerdrSessions;
            observed = await System.Threading.Tasks.Task.Run(() => sessions.Snapshot(request.Token), request.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { }
        finally
        {
            _missionStatusRequest = null;
            request.Dispose();
        }
        if (_disposed || !NeedsMissionStatus) return;
        if (generation != _agentRuntime.Generation)
        {
            RefreshMissionTerminals();
            return;
        }
        if (observed != null) _missionTerminals = observed;
        _herdrDisconnected = observed == null;
        ObserveMissionTerminals(observed != null);
    }

    public void ToggleAiTeams(CanvasPoint? anchor = null)
    {
        if (_missionControl != null) CloseMissionControl();
        else ShowMissionIndex(anchor);
    }

    private void ShowMissionIndex(CanvasPoint? anchor = null)
    {
        if (_teamPods == null || _disposed || CurrentMode != OverviewMode.Zooming) return;
        var window = NewMissionControl();
        window.ShowMissions((_zones?.Items ?? []).Where(z => z.IsMission).ToArray(), name =>
        {
            var area = _screens.PrimaryWorkingArea;
            var (x, y) = _camera.WorldFromVirtual(area.Left + area.Width / 2, area.Top + area.Height / 2);
            var id = _teamPods.CreateMission(_annotationDesktop(), name, anchor ?? new CanvasPoint(x, y));
            if (id == null) return false;
            if (FindMission(id.Value) is { } newMission)
            {
                JumpToZone(newMission);
                ShowMission(newMission);
            }
            return true;
        }, zone =>
        {
            if (FindMission(zone.Id) is { } current) { CloseMissionControl(); JumpToZone(current); }
        }, ShowMission, mission =>
        {
            if (DeleteMission(mission.Id))
            {
                ShowMissionIndex(anchor);
                return true;
            }
            return false;
        });
        window.Present();
    }

    private ZoneView? FindMission(Guid id) => _zones?.Items.FirstOrDefault(z => z.Id == id && z.IsMission);

    private WorkspaceZone? MissionFor(MissionAgentCard card) => _placeholderWorkspace?.Document.Zones
        .FirstOrDefault(z => z.IsMission && z.DesktopId == card.Layout.DesktopId && z.AgentTaskId == card.TaskId);

    internal bool DeleteMission(Guid missionId)
    {
        if (_disposed || _teamPods == null) return false;
        var mission = FindMission(missionId);
        if (mission == null) return false;
        var workspace = _placeholderWorkspace?.Document.Zones.FirstOrDefault(z => z.Id == missionId);
        var taskId = workspace?.AgentTaskId ?? mission.AgentTaskId;
        var cards = MissionCards().Where(c => c.TaskId == taskId).ToArray();
        foreach (var card in cards)
        {
            CloseAgentTerminalOverlay(card.Id);
            if (_terminalCard == card.Id) _terminalCard = null;
        }
        var desktop = _annotationDesktop();
        var notesToDissolve = _annotationDocument?.Items
            .Where(a => a.DesktopId == desktop && a.AgentTaskId == taskId)
            .ToArray() ?? [];

        if (!_teamPods.DeleteMission(missionId)) return false;

        if (notesToDissolve.Length > 0)
        {
            SpawnDissolution(notesToDissolve);
        }
        _annotationStore?.Save();
        Selection.Clear();
        ReconcileVisuals();
        return true;
    }

    private void ShowMission(ZoneView mission)
    {
        if (FindMission(mission.Id) is not { } current) return;
        var workspace = _placeholderWorkspace?.Document.Zones.FirstOrDefault(z => z.Id == current.Id);
        var window = NewMissionControl();
        window.ShowMission(current, MissionCards().Where(c => c.TaskId == workspace?.AgentTaskId).ToArray(),
            ShowMissionAgent, locked => _teamPods?.SetPositionLocked(current.Id, locked) == true, name =>
            {
                if (_teamPods?.AddAgent(current.Id, name) != true) return false;
                ShowMission(current);
                return true;
            },
            () =>
            {
                if (DeleteMission(current.Id))
                {
                    ShowMissionIndex();
                    return true;
                }
                return false;
            },
            () => ShowMissionIndex(),
            card =>
            {
                DeleteAgentCard(card.Id);
                ShowMission(current);
                return true;
            },
            AgentTemplates.Templates,
            template =>
            {
                if (_teamPods?.AddAgentFromTemplate(current.Id, template) != true) return false;
                SaveAndReconcileAgentCards();
                ShowMission(current);
                return true;
            });
        window.Present();
    }

    internal void ShowMissionAgent(MissionAgentCard card)
    {
        if (_disposed || ResolveRuntimeCard(card.Id, _annotationDesktop()) is not { } currentCard) return;
        card = new(currentCard);
        var data = MissionFor(card);
        var mission = data == null ? null : FindMission(data.Id);
        var project = AgentCardContext.ProjectAt(_placeholderWorkspace?.Document.Zones ?? [], card.Layout);
        var folder = AgentCardContext.ResolveWorkingFolder(card.Layout, _telemetryProvider, data?.MissionWorkingFolder, project?.ProjectFolderPath);
        var window = NewMissionControl();
        window.ShowAgent(mission, card, MissionReport(card), folder,
            locked => mission != null && _teamPods?.SetPositionLocked(mission.Id, locked) == true,
            directory =>
            {
                if (mission != null) return _teamPods?.SetWorkingFolder(mission.Id, directory) == true;
                if (!System.IO.Path.IsPathFullyQualified(directory) || !System.IO.Directory.Exists(directory)) return false;
                var current = _annotationDocument?.Items.FirstOrDefault(item => item.Id == card.Id);
                if (current == null) return false;
                _annotationDocument!.Put(current with { AgentWorkingFolder = directory });
                return true;
            }, () => { if (mission != null) ShowMission(mission); },
            (profile, directory, token) => StartCardRuntimeAsync(card.Id, profile, directory, token),
            token => ResendAgentContextAsync(card.Id, token), RefreshMissionTerminals);
        _terminalCard = card.Id;
        if (_agentRuntimeViews.TryGetValue(card.Id, out var runtime)) window.UpdateAgentRuntime(runtime);
        window.UpdateObservedTerminal(GetAgentTerminal(card.Id), !_herdrDisconnected);
        window.TerminalLayoutChanged += () => PositionAgentTerminal(SceneCamera, layoutChanged: true);
        window.Present();
        UpdateMissionStatusTimer();
    }

    private MissionControlWindow NewMissionControl()
    {
        CloseMissionControl();
        var window = new MissionControlWindow(CanvasPanelOwner, HerdrSessions);
        CanvasZOrder.AttachWpfClampHook(window, () => ShouldClampCanvasPanelsBelowTaskbar);
        _missionControl = window;
        _isAiTeamsActive = true;
        window.ExternalTerminalOpened += () => TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false);
        window.Closed += (_, _) =>
        {
            _missionControl = null;
            _terminalCard = null;
            _terminalWasAnchored = false;
            _isAiTeamsActive = false;
            _unifiedDock?.Panel.SetAiTeamsActive(false);
            if (CurrentMode != OverviewMode.Zooming) _missionStatusTimer?.Stop();
        };
        _unifiedDock?.Panel.SetAiTeamsActive(true);
        return window;
    }

    private void PositionAgentTerminal(CanvasCamera camera, bool layoutChanged = false)
    {
        if (_missionControl is not { IsVisible: true } window || !window.HasExpandedTerminal && !layoutChanged
            || _terminalCard is not { } id) return;
        bool collapse = !window.HasExpandedTerminal;
        var card = MissionCards().FirstOrDefault(item => item.Id == id);
        if (card == null) { CloseMissionControl(); return; }
        var bounds = card.Bounds;
        double left = (bounds.X - camera.X) * camera.Zoom;
        double top = (bounds.Y - camera.Y) * camera.Zoom;
        double width = bounds.Width * camera.Zoom;
        double height = bounds.Height * camera.Zoom;
        var pass = _passes.Where(p => p.Visible).Select(p =>
        {
            var area = p.Screen.WorkingArea;
            double intersection = Math.Max(0, Math.Min(left + width, area.Right) - Math.Max(left, area.Left))
                * Math.Max(0, Math.Min(top + height, area.Bottom) - Math.Max(top, area.Top));
            return (Pass: p, Area: area, Intersection: intersection);
        }).OrderByDescending(p => p.Intersection).FirstOrDefault();
        if (pass.Pass == null) return;
        if (pass.Intersection == 0)
        {
            if (_terminalWasAnchored && !collapse) { CloseMissionControl(); return; }
            if (layoutChanged && !collapse)
            {
                var area = _screens.PrimaryWorkingArea;
                var center = CanvasSelection.Center(bounds);
                NavigateToCamera(new CanvasCamera(center.X - (area.Left + area.Width / 2.0) / camera.Zoom,
                    center.Y - (area.Top + area.Height / 2.0) / camera.Zoom, camera.Zoom));
            }
            return;
        }
        _terminalWasAnchored = !collapse;
        double dpi = pass.Pass.DeviceDpi / 96.0;
        int w = Math.Min(pass.Area.Width, (int)Math.Round((collapse ? 460 : 760) * dpi));
        int h = Math.Min(pass.Area.Height, (int)Math.Round((collapse ? 475 : 560) * dpi));
        int x = (int)Math.Clamp(left, pass.Area.Left, pass.Area.Right - w);
        int y = (int)Math.Clamp(top, pass.Area.Top, pass.Area.Bottom - h);
        var hwnd = (HWND)new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (PInvoke.GetWindowRect(hwnd, out var current) && current.left == x && current.top == y
            && current.right == x + w && current.bottom == y + h) return;
        PInvoke.SetWindowPos(hwnd, default, x, y, w, h,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
    }

    private bool CloseMissionControl()
    {
        if (_missionControl == null) return false;
        _missionControl.Close();
        return true;
    }

    private void DisposeMissionControl()
    {
        CloseMissionControl();
        CloseTerminalOverlays();
        _missionStatusRequest?.Cancel();
        _missionStatusTimer?.Dispose();
        _missionStatusTimer = null;
        _agentRuntime.Dispose();
    }

    internal void CloseMissions()
    {
        CloseMissionControl();
        CloseTerminalOverlays();
    }

    private bool IsAgentSessionLive(Guid cardId) =>
        _missionTerminals.TryGetValue(cardId, out var t) && t.IsLive;

    private HerdrSessions.Terminal? GetAgentTerminal(Guid cardId) =>
        _missionTerminals.TryGetValue(cardId, out var t) ? t : null;

    private string? ResolveCardFolder(MissionAgentCard card)
    {
        var data = MissionFor(card);
        var project = AgentCardContext.ProjectAt(_placeholderWorkspace?.Document.Zones ?? [], card.Layout);
        return AgentCardContext.ResolveWorkingFolder(card.Layout, _telemetryProvider, data?.MissionWorkingFolder, project?.ProjectFolderPath);
    }

    internal void CycleAgentProfile(MissionAgentCard card)
    {
        if (_disposed || !_agentCardController.CycleAgentProfile(card.Id)) return;
        _annotationStore?.Save();
        _visualFrames.Request();
    }

    private void SetAgentProfile(Guid cardId, string roleId)
    {
        if (!_disposed && _agentCardController.SetAgentProfile(cardId, roleId)) SaveAndReconcileAgentCards();
    }

    internal void ToggleAgentSession(MissionAgentCard card)
    {
        if (_disposed) return;
        if (IsAgentSessionLive(card.Id))
            StopAgentSession(card);
        else
            StartAgentSession(card);
    }

    internal void StartAgentSession(MissionAgentCard card) => _ = StartCardRuntimeAsync(card.Id);

    internal void StopAgentSession(MissionAgentCard card)
    {
        if (_disposed) return;
        _ = RunAgentCardCommand(card.Id, default, async (_, _) =>
        {
            var stop = _agentRuntime.StopAsync(card.Id);
            if (_activeTerminalOverlays.TryGetValue(card.Id, out var overlay)) overlay.TerminalPane.Disconnect();
            var result = await stop;
            if (result.Delivery.Status == AgentDeliveryStatus.Accepted) _missionTerminals.Remove(card.Id);
            return result;
        });
    }

    private void PromptChangeWorkingFolder(MissionAgentCard card)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == card.Id);
        if (current == null) return;

        var resolved = ResolveCardFolder(card);
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select working directory for agent",
            SelectedPath = !string.IsNullOrWhiteSpace(resolved) && System.IO.Directory.Exists(resolved) ? resolved : "",
            UseDescriptionForTitle = true
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && System.IO.Directory.Exists(dialog.SelectedPath))
        {
            var updated = current with { AgentWorkingFolder = dialog.SelectedPath };
            _annotationDocument.Put(updated);
            _annotationStore?.Save();
            ReconcileVisuals();
        }
    }

    private void PromptEditPrompt(MissionAgentCard card)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == card.Id);
        if (current == null) return;

        var (confirmed, prompt) = PromptConfirmationDialog(CanvasPanelOwner, card.Name, current.AgentPrompt ?? "");
        if (confirmed)
        {
            string newPrompt = string.IsNullOrWhiteSpace(prompt) ? "" : prompt.Trim();
            if (newPrompt.Length > AnnotationDocument.MaximumTextLength)
                newPrompt = newPrompt.Substring(0, AnnotationDocument.MaximumTextLength);

            var updated = current with { AgentPrompt = newPrompt };
            _annotationDocument.Put(updated);
            _annotationStore?.Save();
            ReconcileVisuals();
        }
    }

    /// <summary>
    /// Double-click on a folded card opens the terminal drawer and flies the camera
    /// so the expanded card is readable. Already expanded cards keep the current view.
    /// </summary>
    internal bool ExpandAndFlyToAgentCard(MissionAgentCard card)
    {
        if (_disposed || _annotationDocument == null) return false;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == card.Id);
        if (current == null || Math.Abs(current.B.Y - current.A.Y) >= 180) return false;

        ToggleAgentConsoleDrawer(card.Id);
        var expanded = _annotationDocument.Items.FirstOrDefault(item => item.Id == card.Id);
        if (expanded == null) return false;

        var area = _screens.PrimaryWorkingArea;
        var bounds = new WorldRect
        {
            X = expanded.Bounds.X, Y = expanded.Bounds.Y,
            W = expanded.Bounds.Width, H = expanded.Bounds.Height
        };
        double zoom = Math.Clamp(ZoneGeometry.Fit(bounds, area).Zoom, 0.45, 1.25);
        double centerX = bounds.X + bounds.W / 2.0;
        double centerY = bounds.Y + bounds.H / 2.0;
        var target = new CanvasCamera(centerX - (area.X + area.Width / 2.0) / zoom,
            centerY - (area.Y + area.Height / 2.0) / zoom, zoom);
        NavigateToCamera(target);
        return true;
    }

    internal void ToggleAgentConsoleDrawer(Guid cardId)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == cardId);
        if (current == null) return;

        double currentHeight = Math.Abs(current.B.Y - current.A.Y);
        double newHeight = currentHeight > 200 ? 140 : 340;
        var updated = current with { B = new(current.B.X, current.A.Y + newHeight) };
        _annotationDocument.Put(updated);
        _annotationStore?.Save();

        if (newHeight >= 180)
        {
            OpenAgentTerminalOverlay(cardId, updated);
        }
        else
        {
            CloseAgentTerminalOverlay(cardId);
        }

        _visualFrames.Request();
    }

    internal AgentTerminalOverlayWindow? OpenAgentTerminalOverlay(Guid cardId, CanvasAnnotation? card = null)
    {
        if (_disposed) return null;
        card ??= _annotationDocument?.Items.FirstOrDefault(item => item.Id == cardId);
        if (card == null) return null;

        if (_activeTerminalOverlays.TryGetValue(cardId, out var existing))
        {
            UpdateTerminalOverlayPlacement(existing, card);
            existing.Show();
            existing.Activate();
            existing.Focus();
            return existing;
        }

        var profile = HerdrSessions.FindAgent(card.AgentRole);
        var overlay = new AgentTerminalOverlayWindow(HerdrSessions, cardId, profile, onCollapse: () => ToggleAgentConsoleDrawer(cardId))
        {
            ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar
        };
        _activeTerminalOverlays[cardId] = overlay;
        RegisterTerminalLayer(cardId, overlay);

        var pass = _passes.FirstOrDefault(p => p.Screen.Primary) ?? _passes.FirstOrDefault();
        if (pass != null && pass.IsHandleCreated)
        {
            overlay.Show(pass);
        }
        else
        {
            overlay.Show();
        }

        UpdateTerminalOverlayPlacement(overlay, card);
        _ = overlay.Attach(observe: false);
        overlay.Activate();
        overlay.Focus();
        return overlay;
    }

    internal void DeleteAgentCard(Guid cardId)
    {
        if (_disposed || _annotationDocument == null) return;
        var note = _annotationDocument.Items.FirstOrDefault(item => item.Id == cardId);
        if (note == null) return;
        CloseAgentTerminalOverlay(cardId);
        _annotationDocument.Delete(note.DesktopId, cardId);
        SpawnDissolution([note]);
        _annotationStore?.Save();
        Selection.Clear();
        ReconcileVisuals();
    }

    internal void CloseAgentTerminalOverlay(Guid cardId)
    {
        if (_activeTerminalOverlays.Remove(cardId, out var overlay))
        {
            UnregisterTerminalLayer(cardId);
            overlay.Dispose();
        }
    }

    internal void FocusAgentTerminalOverlay(Guid cardId)
    {
        if (_disposed) return;
        if (_activeTerminalOverlays.TryGetValue(cardId, out var overlay))
        {
            overlay.Activate();
            overlay.Focus();
        }
        else
        {
            OpenAgentTerminalOverlay(cardId);
        }
    }

    internal void CloseTerminalOverlays()
    {
        var overlays = _activeTerminalOverlays.ToArray();
        _activeTerminalOverlays.Clear();
        foreach (var (cardId, overlay) in overlays)
        {
            UnregisterTerminalLayer(cardId);
            overlay.Dispose();
        }
    }

    private static string TerminalLayerName(Guid cardId) => $"AgentTerminal:{cardId:N}";

    /// <summary>
    /// Registers the console drawer with the shared layer stack so it participates in the
    /// same topmost raise order as every other canvas panel instead of fighting for z-order.
    /// </summary>
    private void RegisterTerminalLayer(Guid cardId, AgentTerminalOverlayWindow overlay)
    {
        _layerCoordinator.Register(CanvasLayerTier.AgentTerminal, TerminalLayerName(cardId),
            overlay.RaiseWithoutActivation,
            () => !overlay.IsDisposed && !overlay.IsClosing && overlay.IsVisible);
    }

    private void UnregisterTerminalLayer(Guid cardId) =>
        _layerCoordinator.Unregister(TerminalLayerName(cardId));

    internal void UpdateTerminalOverlaysPlacement()
    {
        if (_disposed || _activeTerminalOverlays.Count == 0) return;

        var pass = _passes.FirstOrDefault(p => p.Screen.Primary) ?? _passes.FirstOrDefault();
        double dpiX = (pass?.DeviceDpi ?? 96.0) / 96.0;
        double dpiY = (pass?.DeviceDpi ?? 96.0) / 96.0;
        var dpi = new DpiScale(dpiX, dpiY);
        var monitorBounds = pass != null ? pass.Screen.Bounds : new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var workingArea = pass != null ? pass.Screen.WorkingArea : monitorBounds;
        var transform = new CanvasViewTransform(_camera.X, _camera.Y, _camera.Zoom,
            new CanvasRect(monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height), dpiX, dpiY);

        List<Guid>? toRemove = null;
        foreach (var (cardId, overlay) in _activeTerminalOverlays.ToArray())
        {
            var card = _annotationDocument?.Items.FirstOrDefault(item => item.Id == cardId);
            if (card == null || Math.Abs(card.B.Y - card.A.Y) < 180)
            {
                (toRemove ??= new()).Add(cardId);
                continue;
            }

            overlay.UpdatePlacement(transform, card.Bounds, dpi, workingArea);
        }

        if (toRemove != null)
        {
            foreach (var id in toRemove)
            {
                CloseAgentTerminalOverlay(id);
            }
        }
    }

    private void UpdateTerminalOverlayPlacement(AgentTerminalOverlayWindow overlay, CanvasAnnotation card)
    {
        var pass = _passes.FirstOrDefault(p => p.Screen.Primary) ?? _passes.FirstOrDefault();
        double dpiX = (pass?.DeviceDpi ?? 96.0) / 96.0;
        double dpiY = (pass?.DeviceDpi ?? 96.0) / 96.0;
        var dpi = new DpiScale(dpiX, dpiY);
        var monitorBounds = pass != null ? pass.Screen.Bounds : new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var workingArea = pass != null ? pass.Screen.WorkingArea : monitorBounds;
        var transform = new CanvasViewTransform(_camera.X, _camera.Y, _camera.Zoom,
            new CanvasRect(monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height), dpiX, dpiY);

        overlay.UpdatePlacement(transform, card.Bounds, dpi, workingArea);
    }

    internal void ExpandAgentCard(Guid cardId)
    {
        if (!_disposed && _agentCardController.ExpandAgentCard(cardId)) SaveAndReconcileAgentCards();
    }

    internal void CollapseAgentCard(Guid cardId)
    {
        if (!_disposed && _agentCardController.CollapseAgentCard(cardId, () => CloseAgentTerminalOverlay(cardId)))
            SaveAndReconcileAgentCards();
    }

    internal void ToggleAgentCardSize(Guid cardId)
    {
        if (!_disposed && _agentCardController.ToggleAgentCardSize(cardId, () => CloseAgentTerminalOverlay(cardId)))
            SaveAndReconcileAgentCards();
    }

    internal CanvasAnnotation SpawnSubagent(Guid parentCardId, string subagentName, string? profileId = null, string? worktreeFolder = null)
    {
        var subagent = _agentCardController.SpawnSubagent(parentCardId, subagentName, profileId, worktreeFolder);
        SaveAndReconcileAgentCards();
        return subagent;
    }

    internal AgentTemplate? SaveCardAsTemplate(CanvasAnnotation card, string templateName)
    {
        if (_disposed || string.IsNullOrWhiteSpace(templateName)) return null;
        var current = _annotationDocument?.Items.FirstOrDefault(item => item.Id == card.Id) ?? card;
        var extracted = AgentTemplateStore.ExtractFromCard(templateName, current, _annotationDocument);
        return AgentTemplates.Save(extracted);
    }

    internal void PromptSaveAsTemplate(MissionAgentCard card)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == card.Id);
        if (current == null) return;

        string defaultName = string.IsNullOrWhiteSpace(card.Name) ? "Agent Template" : card.Name;
        string? templateName = SaveTemplateNamePromptOverride != null
            ? SaveTemplateNamePromptOverride(defaultName)
            : PromptTemplateNameDialog(defaultName);

        if (string.IsNullOrWhiteSpace(templateName)) return;
        SaveCardAsTemplate(current, templateName);
    }

    private string? PromptTemplateNameDialog(string defaultName)
    {
        var (confirmed, text) = PromptConfirmationDialog(CanvasPanelOwner, "Save as Agent Template", defaultName);
        return confirmed && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    }

    internal CanvasAnnotation? CreateAgentCardFromTemplate(
        AgentTemplate template,
        CanvasPoint worldPosition,
        string? taskId = null)
    {
        if (_disposed || _annotationDocument == null) return null;
        ArgumentNullException.ThrowIfNull(template);

        var desktop = _annotationDesktop();
        string? workingFolder = AgentCardContext.ProjectAt(
            _placeholderWorkspace?.Document.Zones ?? [], desktop, worldPosition)?.ProjectFolderPath;

        var batch = AgentTemplateCardFactory.BuildCardBatch(
            template, desktop, worldPosition, taskId, workingFolder);

        if (!_annotationDocument.ApplyBatch(_annotationDocument.Revision, desktop, batch))
            return null;

        SaveAndReconcileAgentCards();
        return batch[0];
    }

    private void SaveAndReconcileAgentCards()
    {
        _annotationStore?.Save();
        ReconcileVisuals();
    }

    private IReadOnlyList<CanvasRect> GetPlacementObstacles(Guid desktopId, Guid? excludeId = null)
    {
        var list = new List<CanvasRect>();
        if (_annotationDocument != null)
        {
            foreach (var item in _annotationDocument.Items)
            {
                if (item.DesktopId == desktopId && !item.InInventory && item.Id != excludeId && !HiddenByPlugDocking(item))
                {
                    list.Add(item.Bounds);
                }
            }
        }
        if (_windows != null)
        {
            foreach (var w in _windows.Windows)
            {
                if (!w.ScreenFixed && w.World.W > 0 && w.World.H > 0)
                {
                    list.Add(new CanvasRect(w.World.X, w.World.Y, w.World.W, w.World.H));
                }
            }
        }
        return list;
    }

    private CanvasRect? GetContainerZoneForCard(CanvasAnnotation card)
    {
        var zone = _placeholderWorkspace?.Document.Zones
            .FirstOrDefault(z => z.DesktopId == card.DesktopId && z.AgentTaskId == card.AgentTaskId);
        if (zone != null && zone.Bounds.W > 0 && zone.Bounds.H > 0)
        {
            return new CanvasRect(zone.Bounds.X, zone.Bounds.Y, zone.Bounds.W, zone.Bounds.H);
        }
        return null;
    }

    internal bool TryHandleAgentCardClick(CanvasPointer pointer)
    {
        if (_disposed || HitMissionCard(pointer) is not { } card) return false;
        bool handled = _agentCardController.TryHandleControlClick(pointer, card,
            () => CycleAgentProfile(card), () => ToggleAgentSession(card), () => ToggleAgentConsoleDrawer(card.Id),
            () => DeleteAgentCard(card.Id), () => PromptChangeWorkingFolder(card));
        if (handled && AgentCardLayout.IsCompact(card.Bounds)) SaveAndReconcileAgentCards();
        return handled;
    }

    internal bool TryInspectMission(CanvasPointer pointer, int clicks = 1, bool allowPlugToggle = true)
    {
        if (pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None || _tools.Active
            || _annotationTool?.Mode is not (AnnotationMode.Select or AnnotationMode.Navigate)
            || _backgroundTool?.SelectedId != null || _zoneTool.Gesture.Armed) return false;
        if (TryUseContextResend(pointer, clicks)) return true;
        if (allowPlugToggle && TryToggleAgentPlugs(pointer, clicks)) return true;
        var header = (_zones?.Items ?? []).LastOrDefault(z => z.IsMission
            && ZoneLabelLayout.Get(z.Bounds, pointer.View) is { } label
            && label.Contains(pointer.Position.X, pointer.Position.Y));
        if (header != null)
        {
            if (header.MissionPositionLocked) { ShowMission(header); return true; }
            return false; // The existing zone tool owns the movable frame header.
        }

        return TryHandleAgentCardClick(pointer);
    }

    private MissionAgentCard? HitMissionCard(CanvasPointer pointer) => _agentCardController.HitCard(pointer);
}
