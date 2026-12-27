using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed record AgentRuntimeRequest(Guid CardId, AgentPromptContext Context, AgentProfile Profile, string? Folder,
    string? Task, bool CaptureOutput = false, string? ResumeSessionId = null, bool Fork = false);

internal sealed record AgentRuntimeResult(AgentDeliveryResult Delivery, HerdrSessions.Terminal? Terminal = null, bool Started = false);

internal enum AgentContextAction { Hidden, Pending, Sending }

internal sealed record AgentRuntimeView(
    AgentPromptContext Context, KnowledgeBrainDescription Brain, AgentContextAction Action, string? Feedback,
    bool RequiresRetryConfirmation)
{
    public const string PendingLabel = "Kontext geändert · An Agenten nachsenden";
    public string ActionLabel => Action == AgentContextAction.Sending ? "Wird gesendet …" : PendingLabel;

    public string PlugSummary =>
        $"Role · {Slot(Context.Role)}\nRules & Prohibitions · {Slot(Context.Rules)}\nContext · {Slot(Context.Notes)}\n" +
        (Context.Snapshot is { } snapshot ? $"Radius snapshot · {snapshot.CapturedAtUtc:u}" : "Radius snapshot · Empty") +
        $"\n{Brain.StatusText}";

    private static string Slot(AgentPromptNote? note) => note == null ? "Empty" : "Connected";
}

/// <summary>Owns live identity, delivery references and operation lifetimes on the host thread.</summary>
internal sealed class AgentCardRuntimeCoordinator(
    Func<IAgentSessionManager> sessions,
    IsolatedAgentEnvironmentBuilder? environmentBuilder = null) : IDisposable
{
    private sealed record Observation(AgentSessionKey? Key, AgentPromptContext? Reference, bool Reachable,
        AgentDeliveryResult? Feedback = null);

    private enum OperationKind { Start, Task, Context, Stop }

    private sealed class Operation(OperationKind kind, CancellationToken cancellation) : IDisposable
    {
        public OperationKind Kind { get; } = kind;
        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AgentSessionKey? Expected { get; set; }
        public bool Invalidated { get; private set; }

        public void Invalidate()
        {
            Invalidated = true;
            Cancellation.Cancel();
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Completion.TrySetResult();
        }
    }

    private readonly Dictionary<Guid, Observation> _observations = [];
    private readonly Dictionary<Guid, Operation> _operations = [];
    private readonly Dictionary<Guid, AgentCardTranscriptSummary> _summaries = [];
    private bool _disposed;
    public bool IsBusy(Guid card) => _operations.ContainsKey(card);
    public long Generation { get; private set; }
    public event Action? Changed;

    /// <summary>Raised when a card's chat summary changed, so the canvas can repaint it.</summary>
    public event Action? SummaryChanged;

    /// <summary>The last published chat summary of a card, or null when it has none.</summary>
    public AgentCardTranscriptSummary? SummaryFor(Guid card) => _summaries.GetValueOrDefault(card);

    /// <summary>
    /// Stores a chat summary the pane computed on transcript change. An equal summary is
    /// dropped, so a 120 ms tick without a change costs nothing.
    /// </summary>
    public void PublishSummary(Guid card, AgentCardTranscriptSummary summary)
    {
        if (_disposed || summary == null) return;
        if (_summaries.TryGetValue(card, out var previous) && previous == summary) return;
        _summaries[card] = summary;
        SummaryChanged?.Invoke();
    }

    public AgentRuntimeView Describe(Guid card, AgentPromptContext context, KnowledgeBrainDescription brain)
    {
        var state = _observations.GetValueOrDefault(card);
        var operation = _operations.GetValueOrDefault(card);
        var action = operation?.Kind == OperationKind.Context && !operation.Cancellation.IsCancellationRequested
            ? AgentContextAction.Sending
            : operation == null && state is { Reachable: true, Key: not null } && state.Reference != context
                ? AgentContextAction.Pending : AgentContextAction.Hidden;
        return new(context, brain, action, state?.Feedback?.Message,
            state?.Feedback?.Status == AgentDeliveryStatus.Unconfirmed);
    }

    // A changed capture preference supersedes the informational setup notice, but
    // must not erase a delivery failure or an unconfirmed-send warning.
    public void ClearAcceptedFeedback(Guid card)
    {
        if (_observations.TryGetValue(card, out var state)
            && state.Feedback?.Status == AgentDeliveryStatus.Accepted)
            _observations[card] = state with { Feedback = null };
    }

    public void Observe(Guid card, HerdrSessions.Terminal? terminal, AgentPromptContext context, bool connected)
    {
        _operations.TryGetValue(card, out var operation);
        if (operation?.Kind is OperationKind.Stop || (operation != null && operation.Expected == null)) return;
        var prior = _observations.GetValueOrDefault(card);
        if (!connected || terminal is { IsUncertain: true } || terminal is { IsLive: true, SessionKey: null })
        {
            if (prior != null) _observations[card] = prior with { Reachable = false };
            return;
        }

        if (terminal?.SessionKey is { } key && terminal.IsLive)
        {
            if (prior?.Key == key)
                _observations[card] = prior with { Reachable = true };
            else
            {
                if (operation?.Expected != key) operation?.Invalidate();
                _observations[card] = new(key, context, true);
            }
        }
        else
        {
            if (operation?.Expected != null) operation.Invalidate();
            if (prior?.Key != null) _observations.Remove(card);
        }
    }

    public Task<AgentRuntimeResult> StartAsync(AgentRuntimeRequest request, CancellationToken cancellation = default) =>
        Run(request.CardId, request.Context, OperationKind.Start, false, cancellation,
            (manager, operation) => Start(manager, request, operation.Cancellation.Token));

    public Task<AgentRuntimeResult> SubmitTaskAsync(AgentRuntimeRequest request, bool confirmedRetry = false,
        CancellationToken cancellation = default) =>
        Run(request.CardId, request.Context, OperationKind.Task, confirmedRetry, cancellation, async (manager, operation) =>
        {
            var token = operation.Cancellation.Token;
            var terminal = await Task.Run(() => manager.Find(request.CardId, token), token);
            if (terminal is { IsUncertain: true } or { IsLive: true, SessionKey: null })
                return Failure(AgentDeliveryStatus.SessionUnavailable, "Herdr could not verify the linked agent terminal.");
            if (terminal?.SessionKey is not { } key || !terminal.IsLive)
                return await Start(manager, request, token);
            if (!key.Matches(request.Profile))
                return Failure(AgentDeliveryStatus.SessionUnavailable, "Stop the linked terminal before switching agent profiles.");
            operation.Expected = key;
            Observe(request.CardId, terminal, request.Context, true);
            string text = AgentPromptAssembler.AssembleTask(request.Context, request.Task);
            var delivery = await Task.Run(() => manager.SendToLiveAgent(request.CardId, key, text, token), token);
            return new(delivery, terminal);
        });

    public Task<AgentRuntimeResult> ResendContextAsync(Guid card, AgentPromptContext current, bool confirmedRetry = false,
        CancellationToken cancellation = default, AgentProfile? profile = null)
    {
        if (!_observations.TryGetValue(card, out var state) || !state.Reachable || state.Key is not { } key
            || state.Reference == current || (profile != null && !key.Matches(profile)))
            return Task.FromResult(Failure(AgentDeliveryStatus.SessionUnavailable));

        return Run(card, current, OperationKind.Context, confirmedRetry, cancellation, async (manager, operation) =>
        {
            operation.Expected = key;
            string text = AgentPromptAssembler.AssembleContextUpdate(current);
            var token = operation.Cancellation.Token;
            var delivery = await Task.Run(() => manager.SendToLiveAgent(card, key, text, token), token);
            return new(delivery);
        });
    }

    private async Task<AgentRuntimeResult> Start(IAgentSessionManager manager, AgentRuntimeRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Folder) || !Path.IsPathFullyQualified(request.Folder) || !Directory.Exists(request.Folder))
            return Failure(AgentDeliveryStatus.Rejected, "Choose an existing local working folder.");

        // Preparing a profile replaces its skill mounts and credentials. Check before touching it,
        // even though terminal.run also checks the live identity immediately before launch.
        var existing = await Task.Run(() => manager.Find(request.CardId, token), token);
        if (existing is { IsLive: true } or { IsUncertain: true })
            return Failure(AgentDeliveryStatus.SessionUnavailable, "Stop the current agent before opening a conversation.");

        var profile = request.Profile;
        if (request.Fork && request.ResumeSessionId == null)
            return Failure(AgentDeliveryStatus.Rejected, "Choose a conversation to branch.");
        if (request.ResumeSessionId is { } id)
        {
            if (environmentBuilder == null || HerdrSessions.ForResume(profile, id, request.Fork) is not { } resume)
                return Failure(AgentDeliveryStatus.Rejected, "This conversation cannot be resumed.");

            var history = await environmentBuilder.ListAsync(request.CardId, profile.Id, request.Folder, token);
            if (!history.Any(entry => entry.SessionId == id))
                return Failure(AgentDeliveryStatus.Rejected, "This conversation is no longer available for this card and folder.");
            profile = resume;
        }

        IReadOnlyDictionary<string, string>? env = null;
        if (environmentBuilder != null)
        {
            var isolated = await Task.Run(
                () => environmentBuilder.Build(request.CardId, request.Profile, request.Context.Skills ?? []),
                token);
            env = isolated.EnvironmentVariables;
        }

        if (request.CaptureOutput && request.Profile.Id == "codex" && env != null)
        {
            var extended = new Dictionary<string, string>(env, StringComparer.OrdinalIgnoreCase) { ["CANVAS_CODEX_CAPTURE"] = "1" };
            env = extended;
        }

        // Resuming restores the provider's context. Replaying a task here could repeat side effects.
        string text = request.ResumeSessionId == null ? AgentPromptAssembler.AssembleTask(request.Context, request.Task) : "";
        try
        {
            var terminal = await Task.Run(() => manager.StartAgent(profile, request.Folder, request.CardId, token,
                text.Length == 0 ? null : text, env), token);
            var result = terminal.InitialDelivery ?? (terminal.IsLive
                ? AgentDeliveryResult.Accepted : new(AgentDeliveryStatus.Rejected, "The agent terminal did not start."));
            if (!terminal.IsLive)
                environmentBuilder?.Cleanup(request.CardId);
            return new(result, terminal, Started: terminal.IsLive);
        }
        catch
        {
            environmentBuilder?.Cleanup(request.CardId);
            throw;
        }
    }

    private async Task<AgentRuntimeResult> Run(Guid card, AgentPromptContext context, OperationKind kind,
        bool confirmedRetry, CancellationToken cancellation,
        Func<IAgentSessionManager, Operation, Task<AgentRuntimeResult>> action)
    {
        if (_disposed || cancellation.IsCancellationRequested) return Failure(AgentDeliveryStatus.Cancelled);
        if (_operations.ContainsKey(card)) return Failure(AgentDeliveryStatus.Busy, "An agent operation is already in progress.");
        if (!confirmedRetry && _observations.GetValueOrDefault(card)?.Feedback?.Status == AgentDeliveryStatus.Unconfirmed)
            return Failure(AgentDeliveryStatus.ConfirmationRequired, "Delivery could not be confirmed. Retrying may send the message twice.");

        using var operation = Begin(card, kind, cancellation);
        try
        {
            var result = await action(sessions(), operation);
            if (!Owns(card, operation)) return Failure(AgentDeliveryStatus.Cancelled);
            PublishResult(card, context, operation, result);
            return result;
        }
        catch (AgentPayloadTooLargeException)
        {
            return PublishFailure(card, operation, AgentDeliveryStatus.TooLarge, "The prompt exceeds the Herdr transport limit.");
        }
        catch (OperationCanceledException) when (operation.Cancellation.IsCancellationRequested)
        {
            return Failure(AgentDeliveryStatus.Cancelled);
        }
        catch (UnauthorizedAccessException)
        {
            return PublishFailure(card, operation, AgentDeliveryStatus.Rejected, "Canvas could not access the agent profile or history.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or OperationCanceledException
            or System.Text.Json.JsonException or KeyNotFoundException or FormatException or System.ComponentModel.Win32Exception)
        {
            return PublishFailure(card, operation, AgentDeliveryStatus.Rejected, "The Herdr operation failed. Refresh the terminal status before retrying.");
        }
        finally { End(card, operation); }
    }

    private void PublishResult(Guid card, AgentPromptContext context, Operation operation, AgentRuntimeResult result)
    {
        var previous = _observations.GetValueOrDefault(card);
        var identity = result.Terminal?.SessionKey ?? operation.Expected ?? previous?.Key;
        bool accepted = result.Delivery.Status == AgentDeliveryStatus.Accepted;
        var reference = accepted ? context : previous?.Key == identity ? previous?.Reference : new AgentPromptContext();
        bool reachable = result.Delivery.Status != AgentDeliveryStatus.SessionUnavailable
            && (result.Started ? result.Terminal?.SessionKey != null : previous?.Reachable == true);
        var feedback = accepted && result.Terminal?.OutputCaptureWarning is { } warning
            ? new AgentDeliveryResult(AgentDeliveryStatus.Accepted, warning)
            : accepted ? null : result.Delivery;
        _observations[card] = new(identity, reference, reachable, feedback);
    }

    public async Task<AgentRuntimeResult> StopAsync(Guid card, CancellationToken cancellation = default)
    {
        if (_disposed) return Failure(AgentDeliveryStatus.Cancelled);
        var previous = _operations.GetValueOrDefault(card);
        if (previous?.Kind == OperationKind.Stop) return Failure(AgentDeliveryStatus.Busy);
        previous?.Invalidate();
        using var operation = Begin(card, OperationKind.Stop, cancellation);
        try
        {
            if (previous != null) await previous.Completion.Task;
            var token = operation.Cancellation.Token;
            var manager = sessions();
            await Task.Run(() => manager.StopAgent(card, token), token);
            environmentBuilder?.Cleanup(card);
            if (!Owns(card, operation)) return Failure(AgentDeliveryStatus.Cancelled);
            _observations.Remove(card);
            return new(AgentDeliveryResult.Accepted);
        }
        catch (OperationCanceledException) when (operation.Cancellation.IsCancellationRequested)
        {
            return Failure(AgentDeliveryStatus.Cancelled);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException
            or System.Text.Json.JsonException or KeyNotFoundException or FormatException or System.ComponentModel.Win32Exception)
        {
            return PublishFailure(card, operation, AgentDeliveryStatus.Rejected, "Herdr could not stop the linked terminal.");
        }
        finally { End(card, operation); }
    }

    private Operation Begin(Guid card, OperationKind kind, CancellationToken cancellation)
    {
        var operation = new Operation(kind, cancellation);
        _operations[card] = operation;
        Generation++;
        Changed?.Invoke();
        return operation;
    }

    private bool Owns(Guid card, Operation operation) => !_disposed && !operation.Invalidated
        && _operations.GetValueOrDefault(card) == operation;

    private void End(Guid card, Operation operation)
    {
        if (_operations.GetValueOrDefault(card) != operation) return;
        _operations.Remove(card);
        Generation++;
        if (!_disposed) Changed?.Invoke();
    }

    private AgentRuntimeResult PublishFailure(Guid card, Operation operation, AgentDeliveryStatus status, string message)
    {
        if (!Owns(card, operation)) return Failure(AgentDeliveryStatus.Cancelled);
        var state = _observations.GetValueOrDefault(card) ?? new(null, null, false);
        var failure = Failure(status, message);
        _observations[card] = state with { Feedback = failure.Delivery };
        return failure;
    }

    private static AgentRuntimeResult Failure(AgentDeliveryStatus status, string? message = null) =>
        new(new(status, message));

    public void Forget(Guid card)
    {
        _observations.Remove(card);
        _summaries.Remove(card);
        if (_operations.TryGetValue(card, out var operation)) operation.Invalidate();
        Generation++;
    }

    public void Reset()
    {
        _observations.Clear();
        _summaries.Clear();
        foreach (var operation in _operations.Values) operation.Invalidate();
        Generation++;
    }

    public void Dispose()
    {
        _disposed = true;
        Reset();
    }
}
