using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

/// <summary>
/// Domain exception thrown when Herdr process management, communication, or terminal streams fail.
/// </summary>
internal class HerdrException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

internal readonly record struct AgentSessionKey(Guid CardId, string CoreId, string Address, ulong CreatedMilliseconds, string? ProfileId = null)
{
    public bool Matches(AgentProfile profile) => ProfileId == null ? !profile.IsLocalStrata
        : string.Equals(ProfileId, profile.Id, StringComparison.OrdinalIgnoreCase);
}

internal enum AgentDeliveryStatus { Accepted, Rejected, SessionUnavailable, Unconfirmed, TooLarge, Cancelled, Busy, ConfirmationRequired }

internal sealed record AgentDeliveryResult(AgentDeliveryStatus Status, string? Message = null)
{
    public static AgentDeliveryResult Accepted { get; } = new(AgentDeliveryStatus.Accepted);
}

/// <summary>
/// Abstraction for managing background AI agent terminal sessions via Herdr.
/// Decouples the UI layer from concrete OS process spawning and CLI execution.
/// </summary>
internal interface IAgentSessionManager
{
    IReadOnlyList<AgentProfile> SupportedAgents { get; }
    AgentProfile DefaultAgent { get; }
    AgentProfile FindAgent(string? id);

    Task<HerdrSessions.Terminal> StartAgent(
        AgentProfile agent,
        string folder,
        Guid card,
        CancellationToken cancellation,
        string? prompt = null,
        IReadOnlyDictionary<string, string>? env = null);
    Task<HerdrSessions.Terminal> StartCodex(
        string folder,
        Guid card,
        CancellationToken cancellation,
        string? prompt = null,
        IReadOnlyDictionary<string, string>? env = null);
    Task StopAgent(Guid card, CancellationToken cancellation);
    Task<AgentDeliveryResult> SendToLiveAgent(Guid card, AgentSessionKey expected, string text, CancellationToken cancellation);
    Task<Dictionary<Guid, HerdrSessions.Terminal>> Snapshot(CancellationToken cancellation);
    /// <summary>Every live Herdr terminal, including ones whose agent card no longer exists.</summary>
    Task<IReadOnlyList<HerdrSessions.Terminal>> ListSessions(CancellationToken cancellation);
    Task<HerdrSessions.Terminal?> Find(Guid card, CancellationToken cancellation);
    Task Open(Guid card, string expectedAddress, bool observe, CancellationToken cancellation);
}
