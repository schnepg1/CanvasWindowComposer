using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

/// <summary>Forwards the existing Codex notifier and records completed-turn output.</summary>
internal static class CodexOutputNotify
{
    private static readonly object SessionGate = new();
    private static readonly Dictionary<Guid, string> CurrentSessions = [];
    private static readonly Dictionary<Guid, long> SessionEpochs = [];
    internal const string SessionVariable = "CANVAS_CODEX_OUTPUT_SESSION";
    private const string OriginalVariable = "CANVAS_CODEX_ORIGINAL_NOTIFY";
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasWindowComposer", "agent-output");

    internal static async Task<(string Override, Dictionary<string, string> Env)?> PrepareAsync(
        string executable, string cwd, Guid card, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellation,
        string? wrapperOverride = null)
    {
        bool batch = executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        // Only a fixed command is passed to cmd; reject paths with shell expansion characters.
        if (batch && executable.IndexOfAny(['%', '!', '&', '|', '<', '>', '^', '(', ')', '"', '\r', '\n']) >= 0) return null;
        if (!batch && !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        string? wrapper = wrapperOverride ?? Environment.ProcessPath;
        if (wrapper == null || !Path.GetFileName(wrapper).Equals("CanvasDesktop.exe", StringComparison.OrdinalIgnoreCase)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var start = new ProcessStartInfo(batch ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : executable) { WorkingDirectory = cwd, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (environment != null) foreach (var pair in environment) start.Environment[pair.Key] = pair.Value;
        if (batch)
        {
            // cmd /s strips the outer quotes and keeps the inner executable quotes.
            start.Arguments = "/d /s /c \"\"" + executable + "\" app-server\"";
        }
        else start.ArgumentList.Add("app-server");
        using var process = Process.Start(start);
        if (process == null) return null;
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.StandardInput.WriteLineAsync("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"canvas_output\",\"version\":\"1\"}}}".AsMemory(), timeout.Token);
            await process.StandardInput.WriteLineAsync("{\"method\":\"initialized\",\"params\":{}}".AsMemory(), timeout.Token);
            var request = JsonSerializer.Serialize(new { id = 2, method = "config/read", @params = new { cwd, includeLayers = false } });
            await process.StandardInput.WriteLineAsync(request.AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                using var json = JsonDocument.Parse(line);
                var root = json.RootElement;
                if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || id.GetInt32() != 2) continue;
                if (!root.TryGetProperty("result", out var result) || !result.TryGetProperty("config", out var config)) return null;
                string[] original = [];
                if (config.TryGetProperty("notify", out var notify) && notify.ValueKind != JsonValueKind.Null)
                {
                    if (notify.ValueKind != JsonValueKind.Array || notify.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String)) return null;
                    original = notify.EnumerateArray().Select(v => v.GetString()!).ToArray();
                    // Batch notifiers require shell interpretation of arbitrary arguments, which
                    // cannot be forwarded literally by this wrapper.
                    if (original.Length > 0 && (original[0].EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                        || original[0].EndsWith(".bat", StringComparison.OrdinalIgnoreCase))) return null;
                    if (original.Length > 0 && string.Equals(original[0], wrapper, StringComparison.OrdinalIgnoreCase)) return null;
                }
                var session = Guid.NewGuid().ToString("N");
                string cardRoot = Path.Combine(Root, card.ToString("N"));
                Directory.CreateDirectory(cardRoot);
                // Never discard unconsumed answers merely to make room. Refuse capture
                // when its bounded per-card spool is full and preserve the notifier.
                foreach (var old in Directory.EnumerateDirectories(cardRoot))
                    if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
                if (Directory.EnumerateFiles(cardRoot, "*.json", SearchOption.AllDirectories).Take(500).Count() >= 500) return null;
                Directory.CreateDirectory(Path.Combine(cardRoot, session));
                if (environment != null && environment.TryGetValue("CODEX_HOME", out var home))
                {
                    // This is a separate, additive user-level hook source. Codex will
                    // skip it until the operator explicitly trusts it through /hooks.
                    if (wrapper.IndexOfAny(['"', '\r', '\n']) >= 0) return null;
                    string hookFile = Path.Combine(home, "hooks.json");
                    var handler = new { type = "command", command = BuildWindowsStopCommand(wrapper), timeout = 15 };
                    var group = new { hooks = new[] { handler } };
                    var hook = new { hooks = new { Stop = new[] { group } } };
                    using var hookStream = new FileStream(hookFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    JsonSerializer.Serialize(hookStream, hook);
                }
                var env = new Dictionary<string, string>(environment ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
                {
                    [SessionVariable] = card.ToString("N") + "/" + session,
                    [OriginalVariable] = JsonSerializer.Serialize(original)
                };
                return ("notify=" + JsonSerializer.Serialize(new[] { wrapper, "--codex-notify" }), env);
            }
            return null;
        }
        finally
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        }
    }

    // Codex can run hooks under either cmd.exe or PowerShell.  A bare quoted
    // executable is not a PowerShell command; '&' is not a cmd command.  Encode
    // a PowerShell script so the outer shell cannot expand path characters.
    internal static string BuildWindowsStopCommand(string wrapper)
    {
        string shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        // An unquoted absolute system path works in both possible outer shells.
        // Fail closed on unusual Windows installations whose system path needs
        // quoting: a bare executable name would be resolved from the agent cwd.
        if (!Path.IsPathFullyQualified(shell) || !File.Exists(shell) || shell.Any(c =>
            !char.IsAsciiLetterOrDigit(c) && c is not (':' or '\\' or '_' or '-' or '.')))
            throw new InvalidOperationException("A safe system PowerShell path is unavailable.");
        string literal = wrapper.Replace("'", "''", StringComparison.Ordinal);
        string script = "& '" + literal + "' --codex-output-stop";
        return shell + " -NoLogo -NoProfile -NonInteractive -EncodedCommand "
            + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }

    internal static void Activate(Guid card, IReadOnlyDictionary<string, string>? env)
    {
        if (env == null || !env.TryGetValue(SessionVariable, out var identity)) return;
        var parts = identity.Split('/');
        if (parts.Length != 2 || parts[0] != card.ToString("N") || !Guid.TryParseExact(parts[1], "N", out _)) return;
        string target = Path.Combine(Root, parts[0], "current");
        string temporary = target + "." + parts[1] + ".tmp";
        lock (SessionGate)
        {
            File.WriteAllText(temporary, parts[1]);
            File.Move(temporary, target, true);
            SessionEpochs[card] = SessionEpochs.GetValueOrDefault(card) + 1;
            CurrentSessions[card] = parts[1];
        }
    }

    // Called off the UI thread during queue scanning, serialized with activation.
    internal static string? ReadCurrent(Guid card, string directory)
    {
        lock (SessionGate)
        {
            string path = Path.Combine(directory, "current");
            if (!File.Exists(path)) { CurrentSessions.Remove(card); return null; }
            string session = File.ReadAllText(path);
            CurrentSessions[card] = session;
            return session;
        }
    }

    internal static bool IsCurrent(Guid card, string session)
    {
        lock (SessionGate) return CurrentSessions.TryGetValue(card, out var current) && current == session;
    }

    internal static void Deactivate(Guid card)
    {
        long epoch;
        lock (SessionGate)
        {
            epoch = SessionEpochs.GetValueOrDefault(card) + 1;
            SessionEpochs[card] = epoch;
            CurrentSessions.Remove(card);
        }
        _ = Task.Run(() =>
        {
            lock (SessionGate)
            {
                if (SessionEpochs.GetValueOrDefault(card) != epoch) return;
                try { File.Delete(Path.Combine(Root, card.ToString("N"), "current")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        });
    }

    internal static void Handle(string payload) => Handle(payload,
        Environment.GetEnvironmentVariable(SessionVariable), Environment.GetEnvironmentVariable(OriginalVariable), Root);

    internal static void Handle(string payload, string? sessionIdentity, string? originalJson, string root)
    {
        // Forward independently: capture errors must never interfere with the configured notifier.
        try
        {
            var original = JsonSerializer.Deserialize<string[]>(originalJson ?? "[]") ?? [];
            if (original.Length > 0)
            {
                var psi = new ProcessStartInfo(original[0]) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in original.Skip(1)) psi.ArgumentList.Add(arg);
                psi.ArgumentList.Add(payload);
                using var child = Process.Start(psi);
            }
        }
        catch { }
        Capture(payload, sessionIdentity, root, stopHook: false);
    }

    internal static void HandleStop(string payload) => Capture(payload,
        Environment.GetEnvironmentVariable(SessionVariable), Root, stopHook: true);

    internal static void Capture(string payload, string? sessionIdentity, string root, bool stopHook)
    {
        try
        {
            var identity = (sessionIdentity ?? "").Split('/');
            if (identity.Length != 2 || !Guid.TryParseExact(identity[0], "N", out _) || !Guid.TryParseExact(identity[1], "N", out _)) return;
            using var json = JsonDocument.Parse(payload);
            var obj = json.RootElement;
            string typeField = stopHook ? "hook_event_name" : "type";
            string expectedType = stopHook ? "Stop" : "agent-turn-complete";
            string messageField = stopHook ? "last_assistant_message" : "last-assistant-message";
            if (!obj.TryGetProperty(typeField, out var type) || type.GetString() != expectedType
                || !obj.TryGetProperty(messageField, out var message) || message.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(message.GetString())) return;
            string cardRoot = Path.Combine(root, identity[0]);
            if (File.ReadAllText(Path.Combine(cardRoot, "current")) != identity[1]) return;
            string directory = Path.Combine(cardRoot, identity[1]);
            Directory.CreateDirectory(directory);
            using var mutex = new Mutex(false, "Local\\CanvasCodexOutput-" + identity[0]);
            bool acquired;
            try { acquired = mutex.WaitOne(TimeSpan.FromMilliseconds(250)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) return;
            try
            {
                if (Directory.EnumerateFiles(cardRoot, "*.json", SearchOption.AllDirectories).Take(501).Count() >= 500) return;
            // Codex starts the notifier processes in turn order; execution of those
            // processes may be scheduled in a different order.
            long sequence = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
            string destination = Path.Combine(directory, sequence.ToString("D19") + "-" + Guid.NewGuid().ToString("N") + ".json");
            string temporary = destination + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { text = message.GetString(), sequence, provisional = stopHook }));
            File.Move(temporary, destination);
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch { }
    }
}
