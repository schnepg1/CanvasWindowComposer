using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private readonly AgentCardRuntimeCoordinator _agentRuntime;
    private readonly Dispatcher _agentRuntimeDispatcher = Dispatcher.CurrentDispatcher;
    private IReadOnlyDictionary<Guid, AgentRuntimeView> _agentRuntimeViews = ImmutableDictionary<Guid, AgentRuntimeView>.Empty;
    private IKnowledgeBrainProvider _knowledgeBrainProvider = new NullKnowledgeBrainProvider();
    private (int Surface, CanvasPoint Point, long Timestamp)? _lastContextResendClick;
    private (int Surface, Guid Card)? _contextResendHover;

    internal IKnowledgeBrainProvider KnowledgeBrainProvider
    {
        get => _knowledgeBrainProvider;
        set
        {
            _knowledgeBrainProvider = value;
            UpdateAgentRuntimeViews();
        }
    }

    private CanvasAnnotation? ResolveRuntimeCard(Guid cardId, Guid desktop) =>
        _annotationDocument?.Items.FirstOrDefault(card => card.Id == cardId && card.DesktopId == desktop
            && MissionAgentCard.IsCard(card) && !card.InInventory);

    private IEnumerable<CanvasAnnotation> RuntimeCards() =>
        (_annotationDocument?.Items ?? []).Where(card => card.DesktopId == _annotationDesktop()
            && MissionAgentCard.IsCard(card) && !card.InInventory);

    private IReadOnlyList<SkillManifest>? ResolveRuntimeSkills(CanvasAnnotation card)
    {
        if (_disposed) return null;
        var zones = _placeholderWorkspace?.Document.Zones;
        bool hasAgentSkills = card.AgentPlugs?.Slots?.Any(s =>
            s.Kind == AgentPlugKind.Skills && s.SelectedSkillIds is { IsDefaultOrEmpty: false }) == true;
        bool hasZoneSkills = zones?.Any(z => z.SkillIds is { Count: > 0 }) == true;
        if (!hasAgentSkills && !hasZoneSkills) return null;
        var resolved = SkillInheritanceResolver.Resolve(card, zones ?? [], EnsureSkillLibrary());
        return resolved.ActiveSkills.Count == 0
            ? null
            : resolved.ActiveSkills.Select(entry => entry.Manifest).ToArray();
    }

    private void UpdateAgentRuntimeViews()
    {
        if (_disposed || _annotationDocument == null) return;
        var builder = ImmutableDictionary.CreateBuilder<Guid, AgentRuntimeView>();
        foreach (var card in RuntimeCards())
        {
            var context = AgentPromptContext.Resolve(_annotationDocument, card, ResolveRuntimeSkills(card));
            string? brain = card.AgentPlugs?.Slots?.FirstOrDefault(slot => slot.Kind == AgentPlugKind.KnowledgeBrain)?.SelectedBrainId;
            var view = _agentRuntime.Describe(card.Id, context, _knowledgeBrainProvider.Describe(brain));
            var terminal = _missionStatus.TerminalFor(card.Id);
            if (HerdrSessions.FindAgent(card.AgentRole).Id == "codex" && card.WantsAgentOutput
                && terminal is { IsLive: true } && view.Feedback == null)
                view = view with { Feedback = "Existing session: restart agent if answers do not appear." };
            builder.Add(card.Id, view);
        }
        if (_agentRuntimeViews.Count == builder.Count
            && builder.All(pair => _agentRuntimeViews.TryGetValue(pair.Key, out var previous) && previous == pair.Value)) return;

        _agentRuntimeViews = builder.ToImmutable();
        if (_missionWindows.TerminalCard is { } inspected)
        {
            if (_agentRuntimeViews.TryGetValue(inspected, out var view)) _missionWindows.Window?.UpdateAgentRuntime(view);
            else CloseMissionControl();
        }
        _visualFrames.Request();
    }

    private void AgentRuntimeDocumentChanged()
    {
        var active = RuntimeCards().Select(card => card.Id).ToHashSet();
        foreach (var id in _agentRuntimeViews.Keys.Where(id => !active.Contains(id)))
        {
            _agentRuntime.Forget(id);
            _missionStatus.Remove(id);
        }
        bool firstCard = _agentRuntimeViews.Count == 0 && active.Count != 0;
        UpdateAgentRuntimeViews();
        if (firstCard) _missionStatus.Refresh();
    }

    private void ResetAgentRuntime()
    {
        _agentRuntime.Reset();
        _missionStatus.Clear();
        _lastContextResendClick = null;
        _contextResendHover = null;
        UpdateAgentRuntimeViews();
        _missionStatus.Refresh();
    }

    private void ObserveMissionTerminals(bool connected)
    {
        if (_annotationDocument == null) return;
        foreach (var card in RuntimeCards())
        {
            var terminal = _missionStatus.TerminalFor(card.Id);
            bool matches = terminal?.SessionKey?.Matches(HerdrSessions.FindAgent(card.AgentRole)) ?? true;
            _agentRuntime.Observe(card.Id, terminal,
                AgentPromptContext.Resolve(_annotationDocument, card, ResolveRuntimeSkills(card)), connected && matches);
        }
        UpdateAgentRuntimeViews();
        if (_missionWindows.TerminalCard is { } id)
            _missionWindows.Window?.UpdateObservedTerminal(_missionStatus.TerminalFor(id), connected);
        _terminalOverlays.ApplyAgentStates();
        _visualFrames.Request();
    }

    private Task<AgentRuntimeResult> StartCardRuntimeAsync(Guid card, AgentProfile? profile = null, string? folder = null,
        CancellationToken cancellation = default) =>
        RunAgentCardCommand(card, cancellation, (current, context) =>
        {
            var model = new MissionAgentCard(current);
            var directory = folder ?? ResolveCardFolder(model);
            if (folder == null && !System.IO.Directory.Exists(directory))
                directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var request = new AgentRuntimeRequest(card, context, profile ?? HerdrSessions.FindAgent(current.AgentRole),
                directory, current.AgentPrompt, current.WantsAgentOutput);
            return _agentRuntime.StartAsync(request, cancellation);
        });

    private async Task OpenAgentConversationAsync(CanvasAnnotation selected, string? folder, string? sessionId, bool fork = false)
    {
        var result = await RunAgentCardCommand(selected.Id, default, (current, context) =>
        {
            var directory = ResolveCardFolder(new(current));
            if (current.AgentRole != selected.AgentRole || current.DesktopId != selected.DesktopId
                || !string.Equals(directory, folder, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new AgentRuntimeResult(new(AgentDeliveryStatus.Cancelled)));

            var profile = HerdrSessions.FindAgent(current.AgentRole);
            return _agentRuntime.StartAsync(new(current.Id, context, profile, directory, Task: null,
                CaptureOutput: current.WantsAgentOutput, ResumeSessionId: sessionId, Fork: fork));
        });
        if (result.Started) FocusAgentTerminalOverlay(selected.Id);
    }

    private Task<AgentRuntimeResult> SubmitAgentTaskAsync(Guid card, string task) =>
        RunAgentCardCommand(card, default, (current, context) =>
        {
            var request = new AgentRuntimeRequest(card, context, HerdrSessions.FindAgent(current.AgentRole),
                ResolveCardFolder(new(current)), task, current.WantsAgentOutput);
            return _agentRuntime.SubmitTaskAsync(request, ConfirmAgentRetry(card));
        });

    private Task<AgentRuntimeResult> ResendAgentContextAsync(Guid card, CancellationToken cancellation = default) =>
        RunAgentCardCommand(card, cancellation, (current, context) =>
        {
            if (!_agentRuntimeViews.TryGetValue(card, out var view) || view.Action != AgentContextAction.Pending)
                return Task.FromResult(new AgentRuntimeResult(new(AgentDeliveryStatus.SessionUnavailable)));
            return _agentRuntime.ResendContextAsync(card, context, ConfirmAgentRetry(card), cancellation,
                HerdrSessions.FindAgent(current.AgentRole));
        });

    internal Func<string, bool>? ConfirmAgentRetryOverride { get; set; }

    private bool ConfirmAgentRetry(Guid card)
    {
        if (!_agentRuntimeViews.TryGetValue(card, out var view) || !view.RequiresRetryConfirmation)
            return false;
        string message = view.Feedback ?? "Delivery could not be confirmed. Retrying may send the message twice.";
        return ConfirmAgentRetryOverride?.Invoke(message) ??
            MessageBox.Show(message, "Retry agent delivery?", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private Task<AgentRuntimeResult> RunAgentCardCommand(Guid cardId, CancellationToken cancellation,
        Func<CanvasAnnotation, AgentPromptContext, Task<AgentRuntimeResult>> command)
    {
        var document = _annotationDocument;
        var desktop = _annotationDesktop();
        return _agentRuntimeDispatcher.InvokeAsync(async () =>
        {
            if (_disposed || cancellation.IsCancellationRequested || document == null || document != _annotationDocument
                || desktop != _annotationDesktop() || ResolveRuntimeCard(cardId, desktop) is not { } card)
                return new AgentRuntimeResult(new(AgentDeliveryStatus.Cancelled));
            var result = await command(card, AgentPromptContext.Resolve(document, card, ResolveRuntimeSkills(card)));
            if (_disposed || document != _annotationDocument || desktop != _annotationDesktop()
                || ResolveRuntimeCard(cardId, desktop) == null || result.Delivery.Status == AgentDeliveryStatus.Cancelled)
                return new AgentRuntimeResult(new(AgentDeliveryStatus.Cancelled));
            if (result.Terminal is { } terminal)
            {
                _missionStatus.Observe(cardId, terminal);
                if (result.Started && _terminalOverlays.TryGet(cardId, out var overlay))
                    _ = overlay.Attach(observe: false);
            }
            if (result.Delivery.Status is not (AgentDeliveryStatus.Busy or AgentDeliveryStatus.ConfirmationRequired))
                _missionStatus.Refresh();
            NotifyAgentSessionsChanged();
            _visualFrames.Request();
            return result;
        }).Task.Unwrap();
    }

    private AgentRuntimePass BuildAgentRuntimePass(OverviewOverlay pass, CanvasViewTransform view,
        IReadOnlyList<MissionAgentCard> cards, IReadOnlyDictionary<Guid, System.Drawing.Rectangle> overlayBounds)
    {
        var occluders = new List<Rect>();
        var actions = ImmutableDictionary.CreateBuilder<Guid, Rect>();
        var bodies = new List<(Guid, Rect)>();
        var viewport = AgentPlugViewport(view);
        foreach (var card in cards.Reverse())
        {
            if (overlayBounds.TryGetValue(card.Id, out var screen))
            {
                var dip = view.LocalToDip(new CanvasRect(screen.X - view.Monitor.X, screen.Y - view.Monitor.Y, screen.Width, screen.Height));
                occluders.Add(new(dip.X, dip.Y, dip.Width, dip.Height));
            }
            var world = _visualAgentCardBounds.TryGetValue(card.Id, out var moved) ? moved : card.Bounds;
            var bounds = view.WorldToDip(world);
            if (!AgentCardLayout.IsVisible(bounds)) continue;
            var layout = AgentCardLayout.FromDip(bounds);
            if (!layout.Card.IntersectsWith(viewport)) continue;
            bodies.Add((card.Id, layout.Card));
            if (!_agentRuntimeViews.TryGetValue(card.Id, out var runtime) || runtime.Action == AgentContextAction.Hidden)
                continue;
            if (layout.ContextResendRect(AgentCardLayout.IsCompact(card.Bounds), occluders) is { } rect
                && rect.IntersectsWith(viewport))
                actions.Add(card.Id, rect);
        }
        var hovered = _contextResendHover is { } hover && hover.Surface == _passes.IndexOf(pass) ? hover.Card : (Guid?)null;
        return new(bodies.AsReadOnly(), _agentRuntimeViews, actions.ToImmutable(), hovered);
    }

    private IReadOnlyDictionary<Guid, System.Drawing.Rectangle> GetTerminalOverlayBounds()
    {
        var bounds = new Dictionary<Guid, System.Drawing.Rectangle>();
        foreach (var (id, overlay) in _terminalOverlays.Open)
        {
            if (overlay.IsDisposed || overlay.IsClosing || !overlay.IsVisible) continue;
            var handle = (HWND)new WindowInteropHelper(overlay).Handle;
            if (PInvoke.GetWindowRect(handle, out var rect))
                bounds[id] = System.Drawing.Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom);
        }
        return bounds;
    }

    private Guid? HitContextResend(CanvasPointer pointer)
    {
        if (pointer.SurfaceId < 0 || pointer.SurfaceId >= _passes.Count) return null;
        var pass = _passes[pointer.SurfaceId];
        return pass.Visible && pass.AgentRuntimeFrame is { } frame
            ? _agentCardController.HitContextResend(pointer, frame) : null;
    }

    private bool CanUseContextResend => !_tools.Active && !HasBlockingModalOrDropdownUi
        && !_windowInteraction.Active && _agentContextSession == null
        && _annotationTool?.Mode is AnnotationMode.Select or AnnotationMode.Navigate
        && _backgroundTool?.SelectedId == null && !_zoneTool.Gesture.Armed;

    private bool TryUseContextResend(CanvasPointer pointer, int clicks)
    {
        if (pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None) return false;
        if (IsRepeatedContextResend(pointer)) return true;
        if (!CanUseContextResend || HitContextResend(pointer) is not { } card) return false;
        _lastContextResendClick = (pointer.SurfaceId, pointer.Position, _gestureClock.TickCount64);
        if (clicks <= 1) _ = ResendAgentContextAsync(card);
        return true;
    }

    private bool IsRepeatedContextResend(CanvasPointer pointer) =>
        _lastContextResendClick is { } previous && previous.Surface == pointer.SurfaceId
        && _gestureClock.TickCount64 - previous.Timestamp <= System.Windows.Forms.SystemInformation.DoubleClickTime
        && Math.Abs(pointer.Position.X - previous.Point.X) <= System.Windows.Forms.SystemInformation.DoubleClickSize.Width
        && Math.Abs(pointer.Position.Y - previous.Point.Y) <= System.Windows.Forms.SystemInformation.DoubleClickSize.Height;

    private bool ObserveContextResendHover(CanvasPointer pointer)
    {
        (int, Guid)? hover = CanUseContextResend && HitContextResend(pointer) is { } card ? (pointer.SurfaceId, card) : null;
        if (_contextResendHover != hover)
        {
            _contextResendHover = hover;
            _visualFrames.Request();
        }
        return hover != null;
    }

    private void ClearContextResendHover()
    {
        if (_contextResendHover == null) return;
        _contextResendHover = null;
        _visualFrames.Request();
    }
}
