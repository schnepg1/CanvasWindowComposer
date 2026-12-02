using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CanvasDesktop.Tests;

public partial class HerdrSessionsTests
{
    [Fact]
    public async Task LiveSendUsesOneCorrelatedStructuredRequestWithoutLaunch()
    {
        var card = Guid.NewGuid();
        using var peer = new ScriptedPeer(Hello(1), Listed(2, Owned(card)), Reply(3, new { turn = 2, started = false }));
        var sessions = new HerdrSessions(peer.Connect);
        var text = string.Concat(Enumerable.Repeat("Nachricht β 🌍\n```json\n{\"x\":\"^&%!\\\\\"}\n```\r\n", 2000));
        var result = await sessions.SendToLiveAgent(card, Key(card), text, default);
        Assert.Equal(AgentDeliveryStatus.Accepted, result.Status);
        var requests = peer.Requests;
        Assert.Equal(["hello", "terminal.list", "terminal.send"], requests.Select(Method));
        var parameters = requests[2].GetProperty("params");
        Assert.Equal(text, parameters.GetProperty("text").GetString());
        Assert.Equal("t7", parameters.GetProperty("terminal").GetString());
        Assert.False(parameters.GetProperty("wait").GetBoolean());
        Assert.False(parameters.GetProperty("force").GetBoolean());
    }

    [Theory]
    [InlineData("core")]
    [InlineData("address")]
    [InlineData("created")]
    [InlineData("duplicate")]
    [InlineData("label")]
    [InlineData("keep")]
    [InlineData("pending")]
    [InlineData("ended")]
    [InlineData("missing method")]
    public async Task LiveSendRejectsTargetsItCannotVerify(string mismatch)
    {
        var card = Guid.NewGuid();
        var terminal = Owned(card,
            address: mismatch == "address" ? "t8" : "t7",
            created: mismatch == "created" ? 44UL : 7,
            managed: mismatch == "label" ? "0" : "1",
            keep: mismatch == "keep",
            reason: mismatch == "pending" ? "spawn_pending" : null,
            state: mismatch == "ended" ? "finished" : "live");
        using var peer = new ScriptedPeer(Hello(1, mismatch == "core" ? "other" : "core", mismatch != "missing method"),
            mismatch == "duplicate" ? Listed(2, terminal, Owned(card, "t8")) : Listed(2, terminal));
        var result = await new HerdrSessions(peer.Connect).SendToLiveAgent(card, Key(card), "update", default);
        Assert.Equal(AgentDeliveryStatus.SessionUnavailable, result.Status);
        Assert.DoesNotContain(peer.Requests, request => Method(request) is "terminal.send" or "terminal.run");
    }

    [Theory]
    [InlineData("wrong ID", "Unconfirmed")]
    [InlineData("no turn", "Unconfirmed")]
    [InlineData("closed", "Unconfirmed")]
    [InlineData("rejected", "Rejected")]
    public async Task DeliveryDistinguishesRejectionFromMissingAcknowledgment(string outcome, string expected)
    {
        var card = Guid.NewGuid();
        string response = outcome switch
        {
            "wrong ID" => Reply(77, new { turn = 1 }),
            "no turn" => Reply(3, new { started = true }),
            "rejected" => """{"id":3,"error":{"code":-32000,"message":"private"}}""",
            _ => ""
        };
        using var peer = new ScriptedPeer(Hello(1), Listed(2, Owned(card)), response);
        var result = await new HerdrSessions(peer.Connect).SendToLiveAgent(card, Key(card), "secret task", default);
        Assert.Equal(expected, result.Status.ToString());
        Assert.DoesNotContain("private", result.Message);
        Assert.DoesNotContain("secret task", result.Message);
        Assert.Single(peer.Requests, request => Method(request) == "terminal.send");
    }

    [Fact]
    public async Task StartWithWrapperKeepsFullPromptOffArgvAndWaitsForIdle()
    {
        var card = Guid.NewGuid();
        var booting = Owned(card, status: "blocked");
        using var peer = new ScriptedPeer(Hello(1), Listed(2), Reply(3, booting), Listed(4, booting),
            Listed(5, Owned(card)), Reply(6, new { turn = 0 }));
        var sessions = new HerdrSessions(peer.Connect, _ => @"C:\Program Files\codex.cmd");
        var text = new string('あ', 33000) + "\n%PATH%\n\"quotes\"";
        var terminal = await sessions.StartAgent(HerdrSessions.DefaultAgent, Path.GetTempPath(), card, default, text);
        Assert.Equal(Key(card), terminal.SessionKey);
        Assert.True(terminal.Reported);
        Assert.Equal(AgentDeliveryStatus.Accepted, terminal.InitialDelivery?.Status);
        var requests = peer.Requests;
        Assert.Equal(["hello", "terminal.list", "terminal.run", "terminal.list", "terminal.list", "terminal.send"],
            requests.Select(Method));
        Assert.Equal([@"C:\Program Files\codex.cmd", "--no-daemon", "--dangerously-bypass-approvals-and-sandbox"],
            requests[2].GetProperty("params").GetProperty("argv").EnumerateArray().Select(arg => arg.GetString()));
        Assert.Equal("idle", requests[5].GetProperty("params").GetProperty("if").GetString());
        Assert.Equal(text, requests[5].GetProperty("params").GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("opencode")]
    [InlineData("aider")]
    public async Task StartSendsInitialPromptAfterGraceWhenTerminalHasNeverReported(string agentId)
    {
        var card = Guid.NewGuid();
        var unreported = Owned(card, status: null, reported: false);
        using var peer = new ScriptedPeer(Hello(1), Listed(2), Reply(3, unreported), Listed(4, unreported),
            Listed(5, unreported), Reply(6, new { turn = 0 }));
        var sessions = new HerdrSessions(peer.Connect, _ => $@"C:\{agentId}.exe",
            readinessTimeout: TimeSpan.FromSeconds(5), startupGrace: TimeSpan.FromMilliseconds(250));
        const string text = "Task\n\n## [CANVAS SPATIAL CONTEXT JSON]\n{}";

        var terminal = await sessions.StartAgent(HerdrSessions.FindAgent(agentId), Path.GetTempPath(), card, default, text);

        Assert.Equal(Key(card), terminal.SessionKey);
        Assert.False(terminal.Reported);
        Assert.Null(terminal.AgentState);
        Assert.Equal(AgentDeliveryStatus.Accepted, terminal.InitialDelivery?.Status);
        var requests = peer.Requests;
        Assert.Equal(["hello", "terminal.list", "terminal.run", "terminal.list", "terminal.list", "terminal.send"],
            requests.Select(Method));
        var parameters = requests[5].GetProperty("params");
        Assert.False(parameters.TryGetProperty("if", out _));
        Assert.False(parameters.GetProperty("force").GetBoolean());
        Assert.Equal(text, parameters.GetProperty("text").GetString());
    }

    [Fact]
    public async Task EscapedPayloadOverLimitIsRejectedBeforeOpeningTheBridge()
    {
        var card = Guid.NewGuid();
        var text = new string('\u0001', 3 * 1024 * 1024);
        var sessions = new HerdrSessions(() => throw new InvalidOperationException("Unexpected bridge"));
        await Assert.ThrowsAsync<AgentPayloadTooLargeException>(() =>
            sessions.StartAgent(HerdrSessions.DefaultAgent, Path.GetTempPath(), card, default, text));
        Assert.Equal(AgentDeliveryStatus.TooLarge, (await sessions.SendToLiveAgent(card, Key(card), text, default)).Status);
    }

    [Theory]
    [InlineData("blocked")]
    [InlineData("working")]
    [InlineData(null)]
    public async Task ReadinessExpiryPreservesReportingTerminalWithoutSending(string? status)
    {
        var card = Guid.NewGuid();
        var booting = Owned(card, status: status);
        using var peer = new ScriptedPeer(Hello(1), Listed(2), Reply(3, booting), Listed(4, booting));
        var sessions = new HerdrSessions(peer.Connect, _ => @"C:\codex.exe",
            readinessTimeout: TimeSpan.FromMilliseconds(150), startupGrace: TimeSpan.Zero);
        var terminal = await sessions.StartAgent(HerdrSessions.DefaultAgent, Path.GetTempPath(), card, default, "Task");
        Assert.True(terminal.IsLive);
        Assert.True(terminal.Reported);
        Assert.Equal(AgentDeliveryStatus.Rejected, terminal.InitialDelivery?.Status);
        Assert.Equal(["hello", "terminal.list", "terminal.run", "terminal.list"], peer.Requests.Select(Method));
    }

    [Fact]
    public async Task CallerCancellationStopsTheBridgeAndNeverStartsATerminal()
    {
        var card = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var input = new MemoryStream();
        string replies = Hello(1) + "\n" + Listed(2, Owned(card)) + "\n";
        using var output = new BlockingPeerStream(Encoding.UTF8.GetBytes(replies));
        bool disposed = false;
        var sessions = new HerdrSessions(() => new(input, output, () => disposed = true));
        var send = sessions.SendToLiveAgent(card, Key(card), "Context", cancellation.Token);
        await output.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();
        Assert.Equal(AgentDeliveryStatus.Unconfirmed, (await send).Status);
        Assert.True(disposed);
        Assert.DoesNotContain("terminal.run", Encoding.UTF8.GetString(input.ToArray()));
    }

    [Fact]
    public async Task StartAgentForwardsEnvInTerminalRunAndOmitsWhenNullOrEmpty()
    {
        var card = Guid.NewGuid();
        using var peerWithEnv = new ScriptedPeer(Hello(1), Listed(2), Reply(3, Owned(card)));
        var sessionsWithEnv = new HerdrSessions(peerWithEnv.Connect, _ => @"C:\codex.exe");
        var env = new System.Collections.Generic.Dictionary<string, string>
        {
            ["CODEX_HOME"] = @"C:\Temp\session\.codex"
        };

        await sessionsWithEnv.StartAgent(HerdrSessions.DefaultAgent, Path.GetTempPath(), card, default, null, env);

        var runParamsWithEnv = peerWithEnv.Requests.Single(r => Method(r) == "terminal.run").GetProperty("params");
        Assert.True(runParamsWithEnv.TryGetProperty("env", out var serializedEnv));
        Assert.Equal(@"C:\Temp\session\.codex", serializedEnv.GetProperty("CODEX_HOME").GetString());

        using var peerWithoutEnv = new ScriptedPeer(Hello(1), Listed(2), Reply(3, Owned(card)));
        var sessionsWithoutEnv = new HerdrSessions(peerWithoutEnv.Connect, _ => @"C:\codex.exe");

        await sessionsWithoutEnv.StartAgent(HerdrSessions.DefaultAgent, Path.GetTempPath(), card, default, null, null);

        var runParamsWithoutEnv = peerWithoutEnv.Requests.Single(r => Method(r) == "terminal.run").GetProperty("params");
        Assert.False(runParamsWithoutEnv.TryGetProperty("env", out _));

        using var peerEmptyEnv = new ScriptedPeer(Hello(1), Listed(2), Reply(3, Owned(card)));
        var sessionsEmptyEnv = new HerdrSessions(peerEmptyEnv.Connect, _ => @"C:\codex.exe");

        await sessionsEmptyEnv.StartAgent(HerdrSessions.DefaultAgent, Path.GetTempPath(), card, default, null,
            new System.Collections.Generic.Dictionary<string, string>());

        var runParamsEmptyEnv = peerEmptyEnv.Requests.Single(r => Method(r) == "terminal.run").GetProperty("params");
        Assert.False(runParamsEmptyEnv.TryGetProperty("env", out _));
    }

    private static AgentSessionKey Key(Guid card) => new(card, "core", "t7", 7);
    private static string Method(JsonElement request) => request.GetProperty("method").GetString()!;
    private static string Reply(int id, object result) => JsonSerializer.Serialize(new { id, result });
    private static string Hello(int id, string core = "core", bool send = true) => Reply(id, new
    {
        generation = 1, framed = false, core = new { id = core },
        methods = send ? new[] { "terminal.list", "terminal.run", "terminal.send" } : ["terminal.list", "terminal.run"]
    });
    private static string Listed(int id, params object[] terminals) => Reply(id, new { terminals });
    private static object Owned(Guid card, string address = "t7", ulong created = 7, string managed = "1",
        bool keep = false, string? reason = null, string state = "live", string? status = "idle", bool reported = true) => new
    {
        address, created_ms = created, state, status = status == null ? null : new { state = status }, reported, keep, reason,
        labels = new { canvas_agent = card.ToString("N"), canvas_managed = managed }
    };

    private sealed class ScriptedPeer(params string[] replies) : IDisposable
    {
        private readonly MemoryStream _input = new();
        public JsonElement[] Requests => Encoding.UTF8.GetString(_input.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        public HerdrLineRpc Connect() => new(_input, new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', replies) + "\n")));
        public void Dispose() => _input.Dispose();
    }

    private sealed class BlockingPeerStream(byte[] replies) : MemoryStream(replies)
    {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, cancellationToken);
            if (read > 0) return read;
            Waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
