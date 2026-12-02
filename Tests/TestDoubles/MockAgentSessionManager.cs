using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Tests;

internal sealed class MockAgentSessionManager : IAgentSessionManager
{
    public IReadOnlyList<AgentProfile> SupportedAgents { get; init; } = HerdrSessions.SupportedAgents;
    public AgentProfile DefaultAgent => SupportedAgents[0];
    public AgentProfile FindAgent(string? id) =>
        SupportedAgents.FirstOrDefault(agent => string.Equals(agent.Id, id, StringComparison.OrdinalIgnoreCase)) ?? DefaultAgent;

    public ConcurrentQueue<(Guid Card, AgentSessionKey Session, string Text)> LiveSends { get; } = new();
    public ConcurrentQueue<(Guid Card, AgentProfile Agent, string Folder, string? Prompt, IReadOnlyDictionary<string, string>? Env)> StartedAgents { get; } = new();
    public ConcurrentQueue<Guid> StoppedAgents { get; } = new();
    public ConcurrentDictionary<Guid, HerdrSessions.Terminal> Terminals { get; } = new();
    public Func<string, CancellationToken, Task<AgentDeliveryResult>>? Deliver { get; set; }
    public Func<CancellationToken, Task<Dictionary<Guid, HerdrSessions.Terminal>>>? Observe { get; set; }

    public Task<HerdrSessions.Terminal?> Find(Guid card, CancellationToken cancellation) =>
        Task.FromResult(Terminals.GetValueOrDefault(card));

    public Task<HerdrSessions.Terminal> StartAgent(
        AgentProfile agent,
        string folder,
        Guid card,
        CancellationToken cancellation,
        string? prompt = null,
        IReadOnlyDictionary<string, string>? env = null)
    {
        StartedAgents.Enqueue((card, agent, folder, prompt, env));
        var terminal = Live(card, folder);
        Terminals[card] = terminal;
        return Task.FromResult(terminal);
    }

    public Task<HerdrSessions.Terminal> StartCodex(
        string folder,
        Guid card,
        CancellationToken cancellation,
        string? prompt = null,
        IReadOnlyDictionary<string, string>? env = null) =>
        StartAgent(DefaultAgent, folder, card, cancellation, prompt, env);

    public Task StopAgent(Guid card, CancellationToken cancellation)
    {
        StoppedAgents.Enqueue(card);
        Terminals.TryRemove(card, out _);
        return Task.CompletedTask;
    }

    public Task<AgentDeliveryResult> SendToLiveAgent(Guid card, AgentSessionKey expected, string text, CancellationToken cancellation)
    {
        LiveSends.Enqueue((card, expected, text));
        return Deliver?.Invoke(text, cancellation) ?? Task.FromResult(AgentDeliveryResult.Accepted);
    }

    public Task<Dictionary<Guid, HerdrSessions.Terminal>> Snapshot(CancellationToken cancellation) =>
        Observe?.Invoke(cancellation) ?? Task.FromResult(new Dictionary<Guid, HerdrSessions.Terminal>(Terminals));

    public static HerdrSessions.Terminal Live(Guid card, string? folder = null, string core = "core", ulong created = 1) =>
        new("t0", "live", "idle", folder) { SessionKey = new(card, core, "t0", created) };

    public IReadOnlyList<HerdrSessions.Terminal> Sessions { get; set; } = [];

    public Task<IReadOnlyList<HerdrSessions.Terminal>> ListSessions(CancellationToken cancellation) =>
        Task.FromResult(Sessions);

    public Task Open(Guid card, string expectedAddress, bool observe, CancellationToken cancellation) =>
        Task.CompletedTask;
}
