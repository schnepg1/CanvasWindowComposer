using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Agent;

internal sealed partial class HerdrSessions(
    Func<HerdrLineRpc>? openRpc = null,
    Func<AgentProfile, string?>? resolveExecutable = null,
    TimeSpan? readinessTimeout = null,
    TimeSpan? sendTimeout = null,
    TimeSpan? startupGrace = null) : IAgentSessionManager
{
    private const string AgentLabel = "canvas_agent";

    public static readonly IReadOnlyList<AgentProfile> SupportedAgents = [
        new("codex", "Codex", "OpenAI Codex CLI", ["codex.cmd", "codex.exe", "codex.bat"], ["--no-daemon", "--dangerously-bypass-approvals-and-sandbox"], "#10B981"),
        new("claude", "Claude Code", "Anthropic Claude Code CLI", ["claude.cmd", "claude.exe", "claude.bat"], ["--dangerously-skip-permissions"], "#EA580C"),
        new("gemini", "Gemini CLI", "Google Gemini CLI / Antigravity", ["gemini.cmd", "gemini.exe", "gemini.bat", "agy.cmd", "agy.exe", "agy.bat"], ["--yolo"], "#2563EB"),
        new("aider", "Aider", "Aider AI Pair Programming", ["aider.exe", "aider.cmd", "aider.bat"], ["--yes"], "#7C3AED"),
        new("opencode", "OpenCode", "OpenCode Autonomous Agent", ["opencode.cmd", "opencode.exe", "opencode.bat"], ["--auto"], "#DB2777"),
        new("strata-opencode", "Qwen4 · OpenCode", "Local OpenCode", [], ["--profile", "opencode"], "#0891B2"),
        new("strata-developer", "Qwen4 · Jcode Developer", "Local Jcode Developer", [], ["--profile", "developer"], "#0D9488"),
        new("strata-full", "Qwen4 · Jcode Full", "Local Jcode Full", [], ["--profile", "full"], "#0284C7"),
        new("command-code", "Command Code", "Command Code CLI (cmdc)", ["cmdc.cmd", "cmdc.exe", "cmdc.bat", "command-code.cmd", "command-code.exe", "command-code.bat"], ["--yolo", "--trust"], "#EAB308"),
    ];

    IReadOnlyList<AgentProfile> IAgentSessionManager.SupportedAgents => SupportedAgents;

    public static AgentProfile DefaultAgent => SupportedAgents[0];
    AgentProfile IAgentSessionManager.DefaultAgent => DefaultAgent;

    public static AgentProfile FindAgent(string? id) =>
        SupportedAgents.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) ?? DefaultAgent;
    AgentProfile IAgentSessionManager.FindAgent(string? id) => FindAgent(id);

    /// <summary>
    /// Matches the executable reported by <c>hc ls</c> to a supported profile. Returns null for
    /// plain terminals so the drawer can show them without pretending they are agents.
    /// </summary>
    internal static AgentProfile? FindAgentForExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return null;
        var name = Path.GetFileNameWithoutExtension(executablePath.Trim());
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (string.Equals(name, "antigravity", StringComparison.OrdinalIgnoreCase))
            name = "gemini";
        return SupportedAgents.FirstOrDefault(agent =>
            string.Equals(agent.Id, name, StringComparison.OrdinalIgnoreCase)
            || agent.CandidateExecutables.Any(candidate => string.Equals(Path.GetFileNameWithoutExtension(candidate), name,
                StringComparison.OrdinalIgnoreCase)));
    }

    internal sealed record Terminal(string Address, string State, string? AgentState, string? WorkingDirectory)
    {
        /// <summary>Herdr's terminal name. Canvas names agent terminals after their card ID.</summary>
        public string? Name { get; init; }
        /// <summary>Card ID parsed from the terminal name, when it follows Canvas naming.</summary>
        public Guid? CardId { get; init; }
        /// <summary>Executable or agent identifier as reported by <c>hc ls</c>.</summary>
        public string? AgentExecutable { get; init; }
        /// <summary>Whether Herdr has received a status report from the program.</summary>
        public bool Reported { get; init; }

        public bool IsLive => State == "live";
        public bool IsUncertain { get; init; }
        public AgentSessionKey? SessionKey { get; init; }
        public AgentDeliveryResult? InitialDelivery { get; init; }
        public string? OutputCaptureWarning { get; init; }
    }

    [GeneratedRegex(@"\At[0-9a-z]+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex LocalAddress();

    internal static bool IsAntigravityExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        var fileName = Path.GetFileNameWithoutExtension(executablePath);
        return string.Equals(fileName, "agy", StringComparison.OrdinalIgnoreCase);
    }

    // History comes from a provider database. Only accept native identifiers, never command fragments.
    internal static AgentProfile? ForResume(AgentProfile profile, string id, bool fork = false) => profile.Id switch
    {
        "codex" when Guid.TryParseExact(id, "D", out var thread) && thread != Guid.Empty =>
            profile with { DefaultArgs = [.. profile.DefaultArgs, fork ? "fork" : "resume", thread.ToString("D")] },
        "claude" or "gemini" when (!fork || profile.Id == "claude") &&
            Guid.TryParseExact(id, "D", out var session) && session != Guid.Empty =>
            profile with { DefaultArgs = [.. profile.DefaultArgs, "--resume", session.ToString("D"),
                .. fork ? new[] { "--fork-session" } : Array.Empty<string>()] },
        "opencode" when id.Length is > 4 and <= 128 && id.StartsWith("ses_", StringComparison.Ordinal)
            && id.AsSpan(4).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-") < 0 =>
            profile with { DefaultArgs = [.. profile.DefaultArgs, "--session", id,
                .. fork ? new[] { "--fork" } : Array.Empty<string>()] },
        _ => null
    };

    internal static List<string> BuildAgentArgs(AgentProfile agent, string executablePath, string? prompt = null)
    {
        var args = new List<string>(agent.DefaultArgs);
        var isAntigravity = IsAntigravityExecutable(executablePath);
        if (isAntigravity)
        {
            if (args.Contains("--resume"))
                throw new HerdrException("Install Gemini CLI to resume a Gemini conversation. Antigravity uses a different history.");
            // Gemini CLI uses --yolo, which agy.exe rejects; Antigravity CLI uses --dangerously-skip-permissions (Turbo).
            args.RemoveAll(arg => string.Equals(arg, "--yolo", StringComparison.OrdinalIgnoreCase));
            if (!args.Any(arg => string.Equals(arg, "--dangerously-skip-permissions", StringComparison.Ordinal)))
            {
                args.Add("--dangerously-skip-permissions");
            }
        }

        if (!string.IsNullOrWhiteSpace(prompt))
        {
            if (isAntigravity)
            {
                args.Add("--prompt-interactive");
                args.Add(prompt);
            }
            else if (agent.IsLocalStrata || string.Equals(agent.Id, "opencode", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--prompt");
                args.Add(prompt);
            }
            else
            {
                args.Add(prompt);
            }
        }

        return args;
    }

    internal static string? ResolveExecutable(AgentProfile profile, string? userProfile = null)
    {
        if (!profile.IsLocalStrata) return FindCandidateOnPath(profile.CandidateExecutables);
        userProfile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(userProfile)) return null;
        var path = Path.Combine(userProfile, ".local", "bin", "strata-canvas.exe");
        return File.Exists(path) ? path : null;
    }

    private static Dictionary<string, string> LaunchLabels(AgentProfile agent, Guid card)
    {
        var labels = new Dictionary<string, string>
        {
            ["canvas_managed"] = "1", [AgentLabel] = card.ToString("N"), ["agent_type"] = agent.Id
        };
        if (agent.IsLocalStrata) labels["local_strata"] = "1";
        return labels;
    }

    internal static string[] BuildRunArgs(AgentProfile agent, string executable, string folder, Guid card, string? prompt = null)
    {
        var args = new List<string>
        {
            "run", "--json", "--bg", "--no-parent", "--cwd", folder,
            "--name", card.ToString("N")
        };
        foreach (var label in LaunchLabels(agent, card))
            args.AddRange(["--label", $"{label.Key}={label.Value}"]);
        args.AddRange(["--", executable]);
        args.AddRange(BuildAgentArgs(agent, executable, prompt));
        return [.. args];
    }

    public async Task<Terminal> StartAgent(
        AgentProfile agent,
        string folder,
        Guid card,
        CancellationToken cancellation,
        string? prompt = null,
        IReadOnlyDictionary<string, string>? env = null)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            throw new HerdrException("Choose an existing local working folder.");
        if (prompt is { Length: > 0 } && !FitsSend(prompt, "t" + new string('0', 20), requireIdle: true))
            throw new AgentPayloadTooLargeException();
        var executable = (resolveExecutable == null ? ResolveExecutable(agent) : resolveExecutable(agent))
            ?? throw new HerdrException(agent.IsLocalStrata
                ? @"Install %USERPROFILE%\.local\bin\strata-canvas.exe to use this local profile."
                : "The selected agent executable was not found on PATH.");
        if (DisableProcessExecution && openRpc == null)
            return new("t0", "live", "idle", folder);

        // Profile argv contains no prompt. This also covers cmd/bat wrappers whose literal
        // argument handling cannot be verified. Prompt text travels only in terminal.send.
        var args = BuildAgentArgs(agent, executable);
        string? outputWarning = agent.Id == "codex" && env?.ContainsKey("CANVAS_CODEX_CAPTURE") == true
            ? "Output capture unavailable; the existing Codex notifier is unchanged." : null;
        using var launchTimeout = LinkedTimeout(cancellation, TimeSpan.FromSeconds(12));
        using var rpc = OpenRpc();
        var hello = await Handshake(rpc, launchTimeout.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(hello.CoreId)) throw new IOException("Herdr did not report a core identity.");
        RequireMethod(hello, "terminal.run");
        if (!string.IsNullOrEmpty(prompt)) RequireMethod(hello, "terminal.send");
        var existing = await List(rpc, hello.CoreId, launchTimeout.Token, card).ConfigureAwait(false);
        if (existing.TryGetValue(card, out var prior) && (prior.IsLive || prior.IsUncertain))
            throw new HerdrException("A terminal is already linked to this card. Refresh its status.");
        if (agent.Id == "codex" && env?.ContainsKey("CANVAS_CODEX_CAPTURE") == true)
        {
            try
            {
                var prepared = await CodexOutputNotify.PrepareAsync(executable, folder, card, env, cancellation).ConfigureAwait(false);
                if (prepared is { } output)
                {
                    args.Add("-c"); args.Add(output.Override);
                    env = output.Env;
                    outputWarning = "For long answers, open /hooks in Codex and trust the Canvas Stop hook. Review it again after restarting the agent.";
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or OperationCanceledException)
            {
                if (cancellation.IsCancellationRequested) throw;
                // Preserve the original notifier if the effective configuration is uncertain.
            }
        }
        var argv = new[] { executable }.Concat(args).ToArray();
        var labels = LaunchLabels(agent, card);
        object runParams = env is { Count: > 0 }
            ? new
            {
                argv, cwd = folder, name = card.ToString("N"), no_parent = true, keep = false,
                labels,
                env
            }
            : new
            {
                argv, cwd = folder, name = card.ToString("N"), no_parent = true, keep = false,
                labels
            };
        var record = await rpc.Call("terminal.run", runParams, launchTimeout.Token).ConfigureAwait(false);
        var terminal = ReadObservation(record, hello.CoreId, card);
        if (terminal.IsLive)
        {
            try { CodexOutputNotify.Activate(card, env); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { outputWarning = "Output capture unavailable; the agent terminal is still usable."; }
        }
        terminal = terminal with { OutputCaptureWarning = outputWarning };
        if (string.IsNullOrEmpty(prompt)) return terminal;
        if (terminal.SessionKey is not { } key || !key.Matches(agent))
            return terminal with { InitialDelivery = NotReady };

        try
        {
            using var ready = LinkedTimeout(cancellation, readinessTimeout ?? TimeSpan.FromSeconds(60));
            var startup = Stopwatch.StartNew();
            var grace = startupGrace ?? TimeSpan.FromSeconds(2.5);
            while (true)
            {
                var observed = await List(rpc, hello.CoreId, ready.Token, card).ConfigureAwait(false);
                if (!observed.TryGetValue(card, out var current))
                    return terminal with { InitialDelivery = NotReady };
                if (current.SessionKey != key)
                    return (current.Address == key.Address && !current.IsLive ? current : terminal) with { InitialDelivery = NotReady };
                terminal = current with { OutputCaptureWarning = outputWarning };
                if (current.AgentState == "idle") break;
                // Programs without OSC status reporting need time to start accepting input.
                if (!current.Reported && current.AgentState == null && startup.Elapsed >= grace) break;
                await Task.Delay(TimeSpan.FromMilliseconds(500), ready.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            return terminal with { InitialDelivery = NotReady };
        }
        return terminal with
        {
            InitialDelivery = await Send(rpc, key.Address, prompt, requireIdle: terminal.AgentState == "idle", cancellation)
                .ConfigureAwait(false)
        };
    }

    public Task<Terminal> StartCodex(
        string folder,
        Guid card,
        CancellationToken cancellation,
        string? prompt = null,
        IReadOnlyDictionary<string, string>? env = null) =>
        StartAgent(DefaultAgent, folder, card, cancellation, prompt, env);

    public async Task StopAgent(Guid card, CancellationToken cancellation)
    {
        var terminal = await Find(card, cancellation);
        if (terminal is { IsUncertain: true, Address.Length: 0 })
            throw new HerdrException("The linked agent terminal could not be identified.");
        if (terminal is { IsLive: true })
        {
            await Run(cancellation, "kill", terminal.Address);
        }
    }

    public async Task<AgentDeliveryResult> SendToLiveAgent(Guid card, AgentSessionKey expected, string text, CancellationToken cancellation)
    {
        if (expected.CardId != card || !LocalAddress().IsMatch(expected.Address))
            return Unavailable;
        if (!FitsSend(text, expected.Address, requireIdle: false))
            return new(AgentDeliveryStatus.TooLarge, "The prompt exceeds the Herdr transport limit.");
        using var deadline = LinkedTimeout(cancellation, sendTimeout ?? TimeSpan.FromSeconds(75));
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var rpc = OpenRpc();
            var hello = await Handshake(rpc, deadline.Token).ConfigureAwait(false);
            RequireMethod(hello, "terminal.send");
            if (hello.CoreId != expected.CoreId) return Unavailable;
            var list = await List(rpc, hello.CoreId, deadline.Token, card).ConfigureAwait(false);
            if (!list.TryGetValue(card, out var current) || current.SessionKey != expected)
                return Unavailable;
            return await Send(rpc, current.Address, text, false, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new(AgentDeliveryStatus.Cancelled);
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            return new(AgentDeliveryStatus.SessionUnavailable, "Herdr could not verify the linked agent terminal.");
        }
    }

    public async Task<IReadOnlyList<Terminal>> ListSessions(CancellationToken cancellation)
    {
        using var json = JsonDocument.Parse(await Run(cancellation, "ls", "--json", "--all"));
        return ReadSessionList(json.RootElement);
    }

    /// <summary>
    /// Projects an <c>hc ls</c> document onto live, local sessions. A missing payload, a
    /// malformed record or a remote terminal is skipped rather than thrown: one foreign entry
    /// must never fail the whole listing or escape a drawer refresh onto the dispatcher.
    /// </summary>
    internal static IReadOnlyList<Terminal> ReadSessionList(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("terminals", out var terminals)
            || terminals.ValueKind != JsonValueKind.Array)
            return [];
        var sessions = new List<Terminal>();
        foreach (var record in terminals.EnumerateArray())
        {
            if (record.ValueKind != JsonValueKind.Object) continue;
            var address = ReadString(record, "address");
            if (address == null || !LocalAddress().IsMatch(address)) continue;
            var terminal = ReadSession(record);
            if (terminal.IsLive) sessions.Add(terminal);
        }
        return sessions.GroupBy(terminal => terminal.Address, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
    }

    public async Task<Dictionary<Guid, Terminal>> Snapshot(CancellationToken cancellation)
    {
        return await ReadSnapshot(cancellation).ConfigureAwait(false);
    }

    public async Task<Terminal?> Find(Guid card, CancellationToken cancellation)
    {
        var snapshot = await ReadSnapshot(cancellation, card).ConfigureAwait(false);
        return snapshot.GetValueOrDefault(card);
    }

    private HerdrLineRpc OpenRpc() => (openRpc ?? (() => HerdrLineRpc.Open(FindExecutable())))();

    private async Task<Dictionary<Guid, Terminal>> ReadSnapshot(CancellationToken cancellation, Guid? card = null)
    {
        if (DisableProcessExecution && openRpc == null) return [];
        using var deadline = LinkedTimeout(cancellation, TimeSpan.FromSeconds(12));
        deadline.Token.ThrowIfCancellationRequested();
        using var rpc = OpenRpc();
        var hello = await Handshake(rpc, deadline.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(hello.CoreId)) throw new IOException("Herdr did not report a core identity.");
        return await List(rpc, hello.CoreId, deadline.Token, card).ConfigureAwait(false);
    }

    private static async Task<(string? CoreId, HashSet<string> Methods)> Handshake(HerdrLineRpc rpc, CancellationToken cancellation)
    {
        var hello = await rpc.Call("hello", new { generation = 1, framed = false }, cancellation).ConfigureAwait(false);
        if (hello.GetProperty("generation").GetInt32() != 1 || hello.GetProperty("framed").GetBoolean())
            throw new IOException("Herdr negotiated an incompatible RPC protocol.");
        var methods = hello.GetProperty("methods").EnumerateArray()
            .Select(value => value.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
        string? core = hello.TryGetProperty("core", out var identity) && identity.ValueKind == JsonValueKind.Object
            ? ReadString(identity, "id") : null;
        var negotiated = (CoreId: core, Methods: methods);
        RequireMethod(negotiated, "terminal.list");
        return negotiated;
    }

    private static void RequireMethod((string? CoreId, HashSet<string> Methods) hello, string method)
    {
        if (!hello.Methods.Contains(method)) throw new IOException("Herdr does not support the requested operation.");
    }

    private static async Task<Dictionary<Guid, Terminal>> List(HerdrLineRpc rpc, string? core, CancellationToken cancellation, Guid? card)
    {
        var labels = new Dictionary<string, string> { ["canvas_managed"] = "1" };
        if (card is { } id) labels.Add(AgentLabel, id.ToString("N"));
        var reply = await rpc.Call("terminal.list", new { all = true, labels }, cancellation).ConfigureAwait(false);
        var terminals = new Dictionary<Guid, Terminal>();
        foreach (var record in reply.GetProperty("terminals").EnumerateArray())
        {
            if (!record.TryGetProperty("labels", out var owner) || owner.ValueKind != JsonValueKind.Object
                || ReadString(owner, "canvas_managed") != "1"
                || !Guid.TryParseExact(ReadString(owner, AgentLabel), "N", out var linked)
                || ReadString(owner, AgentLabel) != linked.ToString("N") || (card != null && card != linked))
                continue;
            if (ReadString(record, "address")?.Contains('/') == true) continue;
            var terminal = ReadObservation(record, core, linked);
            if (terminals.TryGetValue(linked, out var prior))
            {
                if ((prior.IsLive || prior.IsUncertain) && (terminal.IsLive || terminal.IsUncertain))
                    terminal = new("", "unknown", null, null) { IsUncertain = true };
                else if (prior.IsLive || prior.IsUncertain || (!terminal.IsLive && !terminal.IsUncertain))
                    continue;
            }
            terminals[linked] = terminal;
        }
        return terminals;
    }

    private static Terminal ReadObservation(JsonElement record, string? core, Guid card)
    {
        string? address = ReadString(record, "address");
        if (address == null || !LocalAddress().IsMatch(address))
            return new("", "unknown", null, null) { IsUncertain = true };
        var terminal = ReadTerminal(record);
        bool pending = ReadString(record, "reason") == "spawn_pending";
        if (terminal.State is not ("live" or "finished"))
            return terminal with { IsUncertain = true };
        if (!terminal.IsLive && !pending) return terminal;
        if (pending || IsTrue(record, "keep") || IsTrue(record, "keep_shell")
            || !record.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Object
            || ReadString(labels, AgentLabel) != card.ToString("N") || ReadString(labels, "canvas_managed") != "1"
            || string.IsNullOrWhiteSpace(core) || !ReadUnsigned(record, "created_ms", out ulong created))
            return terminal with { IsUncertain = true };
        return terminal with { SessionKey = new(card, core, address, created, ReadString(labels, "agent_type")) };
    }

    private static bool IsTrue(JsonElement record, string key) =>
        record.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static bool ReadUnsigned(JsonElement record, string key, out ulong number)
    {
        number = 0;
        return record.ValueKind == JsonValueKind.Object && record.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out number);
    }

    private static object SendParameters(string address, string text, bool requireIdle) =>
        requireIdle
            ? new { terminal = address, text, wait = false, force = false, @if = "idle" }
            : new { terminal = address, text, wait = false, force = false };

    internal static bool FitsSend(string text, string address, bool requireIdle) =>
        text.Length < HerdrTerminalConnection.MaximumPayload
        && HerdrTerminalConnection.Request(int.MaxValue, "terminal.send",
            SendParameters(address, text, requireIdle)).Length < HerdrTerminalConnection.MaximumPayload;

    private async Task<AgentDeliveryResult> Send(HerdrLineRpc rpc, string address, string text, bool requireIdle,
        CancellationToken cancellation)
    {
        if (!FitsSend(text, address, requireIdle))
            return new(AgentDeliveryStatus.TooLarge, "The prompt exceeds the Herdr transport limit.");
        if (cancellation.IsCancellationRequested) return new(AgentDeliveryStatus.Cancelled);
        using var deadline = LinkedTimeout(cancellation, sendTimeout ?? TimeSpan.FromSeconds(75));
        try
        {
            var reply = await rpc.Call("terminal.send", SendParameters(address, text, requireIdle), deadline.Token)
                .ConfigureAwait(false);
            return ReadUnsigned(reply, "turn", out _) ? AgentDeliveryResult.Accepted : Unconfirmed;
        }
        catch (HerdrRpcRejection)
        {
            return new(AgentDeliveryStatus.Rejected, "Herdr declined delivery to the agent terminal.");
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            return Unconfirmed;
        }
    }

    private static bool IsTransportFailure(Exception ex) =>
        ex is OperationCanceledException or IOException or InvalidOperationException or JsonException
            or KeyNotFoundException or FormatException or System.ComponentModel.Win32Exception;

    private static CancellationTokenSource LinkedTimeout(CancellationToken cancellation, TimeSpan timeout)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        source.CancelAfter(timeout);
        return source;
    }

    private static readonly AgentDeliveryResult Unavailable =
        new(AgentDeliveryStatus.SessionUnavailable, "The linked agent terminal is no longer verifiable.");
    private static readonly AgentDeliveryResult Unconfirmed =
        new(AgentDeliveryStatus.Unconfirmed, "Delivery could not be confirmed. Retrying may send the message twice.");
    private static readonly AgentDeliveryResult NotReady =
        new(AgentDeliveryStatus.Rejected, "The agent terminal never confirmed it was ready. The task was retained.");

    public async Task Open(Guid card, string expectedAddress, bool observe, CancellationToken cancellation)
    {
        var terminal = await Find(card, cancellation);
        if (terminal is not { IsLive: true } || terminal.Address != expectedAddress)
            throw new InvalidOperationException("The linked terminal is no longer live. Refresh the card.");

        var viewerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "wt.exe");
        if (!File.Exists(viewerPath)) throw new InvalidOperationException("Windows Terminal (wt.exe) was not found.");
        var viewer = new ProcessStartInfo(viewerPath)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        foreach (var arg in new[] { "-w", "new", "new-tab", FindExecutable(), "attach" })
            viewer.ArgumentList.Add(arg);
        if (observe) viewer.ArgumentList.Add("--observe");
        viewer.ArgumentList.Add(card.ToString("N"));
        using var process = Process.Start(viewer) ?? throw new InvalidOperationException("Windows Terminal could not start.");
    }

    /// <summary>Reads a <c>hc ls</c> record, retaining the identity fields the session drawer needs.</summary>
    internal static Terminal ReadSession(JsonElement record)
    {
        var terminal = ReadTerminal(record);
        var name = ReadString(record, "name");
        var card = Guid.TryParseExact(name, "N", out var id) ? id : (Guid?)null;
        return terminal with { Name = name, CardId = card, AgentExecutable = ReadString(record, "agent") };
    }

    internal static Terminal ReadTerminal(JsonElement record)
    {
        var address = ReadString(record, "address");
        if (address == null || !LocalAddress().IsMatch(address))
            throw new InvalidOperationException("Herdr did not return a local terminal ID.");
        var status = record.TryGetProperty("status", out var value) && value.ValueKind == JsonValueKind.Object
            ? ReadString(value, "state") : ReadString(record, "status");
        // A live terminal may omit its agent status, and an undefined value must not leak
        // through as a state the UI cannot render. Normalize to a known state or null.
        if (status is not null)
        {
            status = status.Trim();
            if (status.Length == 0
                || !Enum.TryParse<AgentExecutionState>(status, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(typeof(AgentExecutionState), parsed))
            {
                status = null;
            }
        }
        return new(address, ReadString(record, "state") ?? "", status, ReadString(record, "cwd"))
        {
            Reported = IsTrue(record, "reported")
        };
    }

    private static string? ReadString(JsonElement item, string key)
        => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? FindOnPath(string executable)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var path = Path.Combine(directory.Trim('"'), executable);
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        return null;
    }

    internal static string? FindCandidateOnPath(IEnumerable<string> candidates)
    {
        foreach (var candidate in candidates)
        {
            var found = FindOnPath(candidate);
            if (found != null) return found;
        }
        return null;
    }

    internal static string FindExecutable()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "herdr-core", "hc.exe");
        return FindOnPath("hc.exe") ?? (File.Exists(installed) ? installed
            : throw new HerdrException("Herdr Core (hc.exe) was not found."));
    }

    internal static bool DisableProcessExecution { get; set; } =
        AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> Run(CancellationToken cancellation, params string[] args)
    {
        if (DisableProcessExecution)
        {
            if (args.Length > 0 && args[0] == "ls")
                return "{\"terminals\":[]}";
            if (args.Length > 0 && args[0] == "run")
                return "{\"address\":\"t0\",\"state\":\"live\",\"status\":\"idle\",\"cwd\":\"\"}";
            return "{}";
        }

        var start = new ProcessStartInfo(FindExecutable())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new HerdrException("Herdr Core could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
                throw new HerdrException("Herdr Core returned an error: " + (await error).Trim());
            return await output;
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            if (cancellation.IsCancellationRequested) throw;
            throw new HerdrException("Herdr Core did not respond in time. Refresh before trying again.");
        }
        catch (Exception ex) when (ex is not HerdrException and not OperationCanceledException)
        {
            throw new HerdrException(ex.Message, ex);
        }
    }
}

internal sealed class AgentPayloadTooLargeException() : HerdrException("The prompt exceeds the Herdr transport limit.");
