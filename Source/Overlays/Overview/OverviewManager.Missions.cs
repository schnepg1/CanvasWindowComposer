using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    internal IAgentSessionManager HerdrSessions { get; set; } = new HerdrSessions();
    private MissionCardLayer? _missionCards;
    internal MissionControlWindow? MissionControl => _missionWindows.Window;
    private readonly MissionWindowHost _missionWindows;
    private readonly MissionStatusMonitor _missionStatus;
    internal AgentTerminalOverlayWindow? ActiveTerminalOverlay => _terminalOverlays.Open.Values.FirstOrDefault();
    internal IReadOnlyDictionary<Guid, AgentTerminalOverlayWindow> ActiveTerminalOverlays => _terminalOverlays.Open;
    private readonly AgentTerminalOverlayHost _terminalOverlays;

    private readonly AgentCardController _agentCardController;
    private AgentTemplateStore? _agentTemplates;
    internal AgentTemplateStore AgentTemplates => _agentTemplates ??= new AgentTemplateStore();
    internal Func<string, string?>? SaveTemplateNamePromptOverride { get; set; }

    internal void SetAgentTemplateStoreForTesting(AgentTemplateStore store)
    {
        _agentTemplates = store;
    }

    private IEnumerable<MissionAgentCard> MissionCards() => _agentCardController.QueryCards();

    internal static bool TryReportedState(string? value, out AgentExecutionState state)
    {
        state = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return Enum.TryParse(trimmed, ignoreCase: true, out state)
            && Enum.IsDefined(typeof(AgentExecutionState), state);
    }

    private AgentStatusReport? MissionReport(MissionAgentCard card)
    {
        var workflow = _telemetryProvider?.GetReportForCard(card.Layout);
        if (workflow is { State: AgentExecutionState.Testing }) return workflow;
        if (_missionStatus.TerminalFor(card.Id) is { IsLive: true } terminal)
        {
            if (TryReportedState(terminal.AgentState, out var state))
            {
                return new(card.Role, state, TaskId: card.TaskId);
            }
            // A live terminal with no reported execution state keeps any telemetry state
            // the manager already reports (including Blocked); Live is used only when
            // there is truly no state at all.
            if (workflow?.State is { } reported && Enum.IsDefined(typeof(AgentExecutionState), reported))
            {
                return workflow;
            }
            return new(card.Role, AgentExecutionState.Live, TaskId: card.TaskId);
        }
        return workflow;
    }

    private string? MissionRuntimeLabel(Guid card)
    {
        var terminal = _missionStatus.TerminalFor(card);
        if (terminal == null) return null;
        if (!_missionStatus.Connected) return "Herdr disconnected";
        if (!terminal.IsLive) return "Session ended";
        return null;
    }

    internal void ObserveTerminalForTesting(Guid cardId, HerdrSessions.Terminal terminal) =>
        _missionStatus.Observe(cardId, terminal);

    internal void SetTelemetryProviderForTesting(ITeamTelemetryProvider provider) =>
        _telemetryProvider = provider;

    internal AgentStatusReport? MissionReportForTesting(MissionAgentCard card) => MissionReport(card);

    public void ToggleAiTeams(CanvasPoint? anchor = null)
    {
        if (_missionWindows.Window != null) CloseMissionControl();
        else ShowMissionIndex(anchor);
    }

    private void ShowMissionIndex(CanvasPoint? anchor = null)
    {
        if (_teamPods == null || _disposed || CurrentMode != OverviewMode.Zooming) return;
        var window = _missionWindows.Create();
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
            if (_missionWindows.TerminalCard == card.Id) _missionWindows.TerminalCard = null;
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
        var window = _missionWindows.Create();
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
        var window = _missionWindows.Create();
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
            token => ResendAgentContextAsync(card.Id, token), _missionStatus.Refresh,
            popOut: () => FocusAgentTerminalOverlay(card.Id),
            publishSummary: summary => _agentRuntime.PublishSummary(card.Id, summary));
        _missionWindows.TerminalCard = card.Id;
        if (_agentRuntimeViews.TryGetValue(card.Id, out var runtime)) window.UpdateAgentRuntime(runtime);
        window.UpdateObservedTerminal(_missionStatus.TerminalFor(card.Id), _missionStatus.Connected);
        window.TerminalLayoutChanged += () => _missionWindows.Position(SceneCamera, layoutChanged: true);
        window.Present();
        _missionStatus.Update();
    }

    private bool CloseMissionControl() => _missionWindows.Close();

    private void DisposeMissionControl()
    {
        _missionWindows.Close();
        CloseTerminalOverlays();
        _missionStatus.Dispose();
        _agentRuntime.Dispose();
    }

    internal void CloseMissions()
    {
        CloseMissionControl();
        CloseTerminalOverlays();
    }

    private bool IsAgentSessionLive(Guid cardId) => _missionStatus.IsLive(cardId);

    private HerdrSessions.Terminal? GetAgentTerminal(Guid cardId) => _missionStatus.TerminalFor(cardId);

    private string? ResolveCardFolder(MissionAgentCard card)
    {
        var data = MissionFor(card);
        var project = AgentCardContext.ProjectAt(_placeholderWorkspace?.Document.Zones ?? [], card.Layout);
        return AgentCardContext.ResolveWorkingFolder(card.Layout, _telemetryProvider, data?.MissionWorkingFolder, project?.ProjectFolderPath);
    }

    private bool CanChangeProfile(Guid id) =>
        !_disposed && !_agentRuntime.IsBusy(id) && !IsAgentSessionLive(id)
        && GetAgentTerminal(id) is not { IsUncertain: true };

    internal void CycleAgentProfile(MissionAgentCard card)
    {
        if (!CanChangeProfile(card.Id) || !_agentCardController.CycleAgentProfile(card.Id)) return;
        ProfileChanged(card.Id);
        _annotationStore?.Save();
        _visualFrames.Request();
    }

    private bool SetAgentProfile(Guid cardId, string roleId)
    {
        if (!CanChangeProfile(cardId) || !_agentCardController.SetAgentProfile(cardId, roleId)) return false;
        ProfileChanged(cardId);
        SaveAndReconcileAgentCards();
        return true;
    }

    private void ProfileChanged(Guid id)
    {
        _terminalOverlays.Close(id);
        if (_missionWindows.TerminalCard == id && ResolveRuntimeCard(id, _annotationDesktop()) is { } current)
            _missionWindows.Window?.SelectProfile(current.AgentRole);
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
            if (_terminalOverlays.TryGet(card.Id, out var overlay)) overlay.ConsolePane.Disconnect();
            var result = await stop;
            if (result.Delivery.Status == AgentDeliveryStatus.Accepted) _missionStatus.Remove(card.Id);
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

        ToggleAgentConsoleDrawer(card.Id, flyToPrimary: true);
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

    internal void ToggleAgentConsoleDrawer(Guid cardId) => ToggleAgentConsoleDrawer(cardId, flyToPrimary: false);

    private void ToggleAgentConsoleDrawer(Guid cardId, bool flyToPrimary)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = ResolveRuntimeCard(cardId, _annotationDesktop());
        if (current == null) return;

        var bounds = current.Bounds;
        bool opening = !AgentCardController.KeepsTerminalDrawer(bounds);
        var original = new Size(bounds.Width, bounds.Height);
        Size next;
        if (opening)
        {
            var expanded = TerminalPlacement.ExpandedSize(bounds, _terminalOverlays.ExpansionDpi(bounds, flyToPrimary));
            next = new Size(expanded.Width, expanded.Height);
        }
        else
        {
            // Moving a card keeps its folded size, while a manual resize takes priority.
            next = _terminalOverlays.TryGet(cardId, out var overlay) && overlay.CardSizes is { } sizes
                && original == sizes.Expanded ? sizes.Folded : new Size(bounds.Width, AgentCardScale.CardHeight);
        }
        var updated = current with { B = new(current.A.X + next.Width, current.A.Y + next.Height) };
        _annotationDocument.Put(updated);
        _annotationStore?.Save();

        if (opening)
        {
            if (OpenAgentTerminalOverlay(cardId) is { } opened) opened.CardSizes = (original, next);
        }
        else CloseAgentTerminalOverlay(cardId);
        _visualFrames.Request();
    }

    internal AgentTerminalOverlayWindow? OpenAgentTerminalOverlay(Guid cardId) =>
        _terminalOverlays.Show(cardId);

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

    internal void CloseAgentTerminalOverlay(Guid cardId) => _terminalOverlays.Close(cardId);

    /// <summary>
    /// Docks a popped-out console back into Mission Control. A compact card keeps its height
    /// and only loses the overlay; an expanded card collapses and closes the overlay.
    /// </summary>
    internal void DockAgentTerminalOverlay(Guid cardId)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == cardId);
        if (current == null) return;

        if (AgentCardController.KeepsTerminalDrawer(current.Bounds))
        {
            ToggleAgentConsoleDrawer(cardId);
            return;
        }

        CloseAgentTerminalOverlay(cardId);
        _visualFrames.Request();
    }

    internal void FocusAgentTerminalOverlay(Guid cardId)
    {
        if (_disposed || CurrentMode != OverviewMode.Zooming || IsStartupIntroActive ||
            ResolveRuntimeCard(cardId, _annotationDesktop()) is not { } current) return;
        // A Mission Control pop-out also needs a drawer when the card was folded.
        if (!AgentCardController.KeepsTerminalDrawer(current.Bounds)) ToggleAgentConsoleDrawer(cardId);

        // Flush the docked draft first; retire ownership only if the overlay actually opens.
        if (_missionWindows.Window?.TerminalPane is AgentChatPane chat) chat.SaveDraft();
        _terminalOverlays.Focus(cardId);
        if (_terminalOverlays.Open.ContainsKey(cardId)
            && _missionWindows.Window?.TerminalPane is AgentChatPane retired)
        {
            retired.RetireDraftOwnership();
        }
        // An open overlay must pick up edits made in the docked composer instead of keeping
        // the text it had when it was first popped out (including a newly opened overlay).
        if (_terminalOverlays.TryGet(cardId, out var overlayChatWindow)
            && overlayChatWindow.ConsolePane is AgentChatPane overlayChat)
        {
            overlayChat.ReloadDraftFromStore();
        }
    }

    internal void SetAgentConsoleMode(Guid cardId, AgentConsoleMode mode)
    {
        if (_disposed || _annotationDocument == null) return;
        var current = _annotationDocument.Items.FirstOrDefault(item => item.Id == cardId);
        if (current == null) return;
        if (current.AgentConsoleMode != mode)
        {
            var updated = current with { AgentConsoleMode = mode };
            if (!_annotationDocument.Update(updated)) return;
            _annotationStore?.Save();
            ReconcileVisuals();
        }
        _terminalOverlays.SetMode(cardId, mode);
    }

    internal void CloseTerminalOverlays() => _terminalOverlays.CloseAll();

    internal void UpdateTerminalOverlaysPlacement() => _terminalOverlays.UpdatePlacement(_visualAgentCardBounds);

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

    /// <summary>
    /// Changes the card size for every card. The card that opened the menu is resized at once, so
    /// its larger text is visible immediately. Zero steps resets the size.
    /// </summary>
    internal void AdjustAgentCardSize(int steps, Guid? cardId = null)
    {
        if (_disposed || !AgentCardScale.AdjustCardScale(steps)) return;
        if (cardId is { } id && _agentCardController.ResizeAgentCardToScale(id)) SaveAndReconcileAgentCards();
        _terminalOverlays.ApplyFontScale();
        _missionWindows.Window?.ApplyFontScale();
        _visualFrames.Request();
    }

    /// <summary>Changes terminal text size on its own, on top of the card size.</summary>
    internal void AdjustAgentTerminalTextSize(int steps)
    {
        if (_disposed || !AgentCardScale.AdjustTerminalScale(steps)) return;
        _terminalOverlays.ApplyFontScale();
        _missionWindows.Window?.ApplyFontScale();
        _visualFrames.Request();
    }

    /// <summary>Changes chat text size on its own. The terminal size does not move.</summary>
    internal void AdjustAgentChatTextSize(int steps)
    {
        if (_disposed || !AgentCardScale.AdjustChatScale(steps)) return;
        _terminalOverlays.ApplyFontScale();
        _missionWindows.Window?.ApplyFontScale();
        _visualFrames.Request();
    }

    internal CanvasAnnotation SpawnSubagent(Guid parentCardId, string subagentName, string? profileId = null, string? worktreeFolder = null)
    {
        var subagent = _agentCardController.SpawnSubagent(parentCardId, subagentName, profileId, worktreeFolder);
        SaveAndReconcileAgentCards();
        return subagent;
    }

    /// <summary>
    /// Forks a chat transcript into a new agent card. The new card is placed with the subagent
    /// planner and receives the transcript prefix as its first prompt. The source card, its
    /// transcript and its git state stay untouched, and no worktree is created.
    /// </summary>
    internal bool ForkAgentChat(Guid cardId, string transcript)
    {
        if (_disposed || _annotationDocument is not { } document || string.IsNullOrWhiteSpace(transcript))
            return false;
        if (document.Items.FirstOrDefault(item => item.Id == cardId && MissionAgentCard.IsCard(item)) is not { } parent)
            return false;

        var placement = SubagentPlacementPlanner.PlanPlacement(
            parent.Bounds, GetPlacementObstacles(parent.DesktopId, parent.Id),
            GetContainerZoneForCard(parent), AgentCardScale.CardScale);
        string name = string.IsNullOrWhiteSpace(parent.Text) ? "Agent" : parent.Text.Trim();
        var template = AgentTemplateStore.ExtractFromCard(name + " (fork)", parent, document);
        if (CreateAgentCardFromTemplate(template, new CanvasPoint(placement.X, placement.Y)) is not { } card)
            return false;

        if (!string.IsNullOrWhiteSpace(parent.AgentWorkingFolder)
            && document.Items.FirstOrDefault(item => item.Id == card.Id) is { } created)
        {
            document.Update(created with { AgentWorkingFolder = parent.AgentWorkingFolder });
            SaveAndReconcileAgentCards();
        }

        _ = SubmitAgentTaskAsync(card.Id, transcript);
        return true;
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
        string? result = null;
        var dialog = WorkspaceInteractionDialogs.CreateNameDialog(CanvasPanelOwner,
            "Save as Agent Template", "Template name",
            "Save this card's agent profile, role, rules and skills as a reusable template.",
            defaultName, AnnotationDocument.MaximumAgentNameLength, name =>
            {
                if (!string.IsNullOrWhiteSpace(name)) result = name.Trim();
            });
        ShowCanvasModal(dialog);
        return result;
    }

    /// <summary>
    /// Applies a saved template to the existing agent card instead of creating a second card.
    /// The card keeps its position, task and work folder, and updates its profile, name, docked
    /// Role/Rules notes and Skills plug in one edit.
    /// </summary>
    internal bool ApplyTemplateToCard(Guid cardId, AgentTemplate template)
    {
        if (_disposed || _annotationDocument is not { } document || template == null) return false;
        var desktop = _annotationDesktop();
        var card = document.Items.FirstOrDefault(item => item.Id == cardId && item.DesktopId == desktop && MissionAgentCard.IsCard(item));
        if (card == null) return false;

        var profile = HerdrSessions.FindAgent(template.ProfileId);
        var slots = card.AgentPlugs?.Slots?.ToList() ?? [];
        var upserts = new List<CanvasAnnotation>();
        var removedNotes = new List<Guid>();

        void ApplyTextSlot(AgentPlugKind kind, string? text)
        {
            string? trimmed = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            int index = slots.FindIndex(slot => slot.Kind == kind);
            AgentPlugSlotState? existing = index >= 0 ? slots[index] : null;
            var note = document.FindDockedNote(card.Id, kind, existing?.DockedTextCardId);
            if (trimmed == null)
            {
                if (note != null) removedNotes.Add(note.Id);
                if (index >= 0) slots.RemoveAt(index);
                return;
            }

            if (note != null)
            {
                upserts.Add(note with { Text = trimmed });
                slots[index] = existing! with { Deployed = true, DockedTextCardId = note.Id };
                return;
            }

            var gap = AgentTemplateCardFactory.DefaultRelativeOffset(kind, card.Bounds.Width, card.Bounds.Height);
            var created = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new CanvasPoint(card.Bounds.X, card.Bounds.Y),
                new CanvasPoint(card.Bounds.X + AgentTemplateCardFactory.DefaultNoteWidth,
                    card.Bounds.Y + AgentTemplateCardFactory.DefaultNoteHeight), Text: trimmed);
            upserts.Add(created);
            var slot = (existing ?? new AgentPlugSlotState(kind, true, gap)) with
            {
                Deployed = true,
                DockedTextCardId = created.Id
            };
            if (index >= 0) slots[index] = slot; else slots.Add(slot);
        }

        ApplyTextSlot(AgentPlugKind.Role, template.RoleText);
        ApplyTextSlot(AgentPlugKind.Rules, template.RulesText);

        var normalizedSkills = (template.SkillIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
        int skillsIndex = slots.FindIndex(slot => slot.Kind == AgentPlugKind.Skills);
        if (normalizedSkills.IsDefaultOrEmpty && !template.IgnoreProjectSkills && !template.IgnoreTeamSkills)
        {
            if (skillsIndex >= 0) slots.RemoveAt(skillsIndex);
        }
        else
        {
            var gap = AgentTemplateCardFactory.DefaultRelativeOffset(AgentPlugKind.Skills, card.Bounds.Width, card.Bounds.Height);
            var slot = (skillsIndex >= 0 ? slots[skillsIndex] : new AgentPlugSlotState(AgentPlugKind.Skills, true, gap)) with
            {
                Deployed = true,
                SelectedSkillIds = normalizedSkills.IsDefaultOrEmpty ? null : normalizedSkills,
                IgnoreProjectSkills = template.IgnoreProjectSkills,
                IgnoreTeamSkills = template.IgnoreTeamSkills
            };
            if (skillsIndex >= 0) slots[skillsIndex] = slot; else slots.Add(slot);
        }

        string cardName = string.IsNullOrWhiteSpace(template.Name) ? profile.DisplayName : template.Name.Trim();
        var updatedCard = card with
        {
            AgentRole = profile.Id,
            Text = cardName,
            AgentPlugs = slots.Count == 0 ? null
                : new AgentCardPlugsState(card.AgentPlugs?.Expanded ?? true, [.. slots])
        };
        upserts.Insert(0, updatedCard);

        if (!document.ApplyBatch(document.Revision, desktop, upserts)) return false;
        foreach (var noteId in removedNotes) document.Delete(desktop, noteId);
        ProfileChanged(cardId);
        SaveAndReconcileAgentCards();
        return true;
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
            template, desktop, worldPosition, taskId, workingFolder,
            cardWidth: AgentCardScale.CardWidth, cardHeight: AgentCardScale.CardHeight);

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
