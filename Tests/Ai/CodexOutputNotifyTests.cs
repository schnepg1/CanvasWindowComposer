using System.Text.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Diagnostics;
using CanvasDesktop.Agent;

namespace CanvasDesktop.Tests;

public sealed class CodexOutputNotifyTests
{
    [Fact]
    public async Task ResolvesConfigThroughSelectedBatchLauncherWithoutActivatingSession()
    {
        string root = Path.Combine(Path.GetTempPath(), "canvas output " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var card = Guid.NewGuid();
        string cardRoot = Path.Combine(CodexOutputNotify.Root, card.ToString("N"));
        try
        {
            string launcher = Path.Combine(root, "codex.cmd");
            await File.WriteAllTextAsync(launcher,
                "@echo off\r\necho {\"id\":2,\"result\":{\"config\":{\"notify\":[]}}}\r\npowershell -NoProfile -Command Start-Sleep -Seconds 5\r\n");
            string wrapper = Path.Combine(root, "CanvasDesktop.exe");
            var result = await CodexOutputNotify.PrepareAsync(launcher, root, card,
                new Dictionary<string, string> { ["CODEX_HOME"] = root }, default, wrapper);
            Assert.NotNull(result);
            Assert.Contains("--codex-notify", result.Value.Override);
            Assert.False(File.Exists(Path.Combine(cardRoot, "current")));
            using var hook = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "hooks.json")));
            var handler = hook.RootElement.GetProperty("hooks").GetProperty("Stop")[0].GetProperty("hooks")[0];
            Assert.Equal(CodexOutputNotify.BuildWindowsStopCommand(wrapper), handler.GetProperty("command").GetString());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(cardRoot)) Directory.Delete(cardRoot, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopCommandRunsThroughWindowsShellAndPreservesRawUtf8(bool outerPowerShell)
    {
        string root = Path.Combine(Path.GetTempPath(), "canvas hook O'Brien $tick` % ! " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var card = Guid.NewGuid(); var session = Guid.NewGuid().ToString("N");
        string cardRoot = Path.Combine(CodexOutputNotify.Root, card.ToString("N"));
        try
        {
            // The test executable needs the normal app host dependencies beside it.
            foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
                File.Copy(source, Path.Combine(root, Path.GetFileName(source)));
            // A cwd-local executable with this name must never be selected by the hook.
            await File.WriteAllTextAsync(Path.Combine(root, "powershell.exe"), "not an executable");
            string app = Path.Combine(root, "CanvasDesktop.exe");
            Assert.True(File.Exists(app));
            Directory.CreateDirectory(cardRoot);
            await File.WriteAllTextAsync(Path.Combine(cardRoot, "current"), session);
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var start = new ProcessStartInfo(outerPowerShell
                ? Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe") : Path.Combine(system, "cmd.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = root
            };
            if (outerPowerShell)
            {
                start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
            }
            else { start.ArgumentList.Add("/d"); start.ArgumentList.Add("/s"); start.ArgumentList.Add("/c"); }
            start.ArgumentList.Add(CodexOutputNotify.BuildWindowsStopCommand(app));
            start.Environment[CodexOutputNotify.SessionVariable] = card.ToString("N") + "/" + session;
            using var process = Process.Start(start)!;
            string answer = string.Concat(Enumerable.Repeat("Unicode Ω and 漢字\n", 5000));
            string payload = JsonSerializer.Serialize(new { hook_event_name = "Stop", last_assistant_message = answer },
                new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Assert.Contains("Ω", payload);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                await process.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                Assert.True(process.ExitCode == 0, await stderr);
                Assert.Equal("{}", (await stdout).Trim());
            }
            finally
            {
                try { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
                catch (InvalidOperationException) { }
            }
            string file = Assert.Single(Directory.GetFiles(Path.Combine(cardRoot, session), "*.json"));
            using var eventJson = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            Assert.Equal(answer, eventJson.RootElement.GetProperty("text").GetString());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(cardRoot)) Directory.Delete(cardRoot, true);
        }
    }

    [Fact]
    public void StopPayloadCapturesLargeUnicodeAsProvisional()
    {
        string root = Path.Combine(Path.GetTempPath(), "canvas-stop-" + Guid.NewGuid().ToString("N"));
        string card = Guid.NewGuid().ToString("N"), session = Guid.NewGuid().ToString("N");
        string text = string.Concat(Enumerable.Repeat("long Ω answer\n", 12000));
        try
        {
            string cardRoot = Path.Combine(root, card); Directory.CreateDirectory(cardRoot);
            File.WriteAllText(Path.Combine(cardRoot, "current"), session);
            string payload = JsonSerializer.Serialize(new { hook_event_name = "Stop", last_assistant_message = text });
            CodexOutputNotify.Capture(payload, card + "/" + session, root, true);
            using var data = JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(cardRoot, session), "*.json"))));
            Assert.Equal(text, data.RootElement.GetProperty("text").GetString());
            Assert.True(data.RootElement.GetProperty("provisional").GetBoolean());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void CapturesOnlyCurrentSessionAndIgnoresMissingText()
    {
        string root = Path.Combine(Path.GetTempPath(), "canvas-output-test-" + Guid.NewGuid().ToString("N"));
        string card = Guid.NewGuid().ToString("N"), session = Guid.NewGuid().ToString("N");
        try
        {
            string cardDir = Path.Combine(root, card); Directory.CreateDirectory(cardDir);
            File.WriteAllText(Path.Combine(cardDir, "current"), session);
            string payload = JsonSerializer.Serialize(new { type = "agent-turn-complete", last_assistant_message = "unused" })
                .Replace("last_assistant_message", "last-assistant-message").Replace("unused", "reply Ω");
            CodexOutputNotify.Handle(payload, card + "/" + Guid.NewGuid().ToString("N"), "[]", root);
            Assert.Empty(Directory.GetDirectories(cardDir));
            CodexOutputNotify.Handle("{\"type\":\"agent-turn-complete\",\"last-assistant-message\":null}", card + "/" + session, "[]", root);
            Assert.Empty(Directory.GetDirectories(cardDir));
            CodexOutputNotify.Handle(payload, card + "/" + session, "[]", root);
            var file = Assert.Single(Directory.GetFiles(Path.Combine(cardDir, session), "*.json"));
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal("reply Ω", json.RootElement.GetProperty("text").GetString());
            Assert.True(json.RootElement.GetProperty("sequence").GetInt64() > 0);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ForwardsOriginalPayloadEvenWhenCaptureIdentityIsInvalid()
    {
        string root = Path.Combine(Path.GetTempPath(), "canvas-output-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string script = Path.Combine(root, "forward.ps1"), destination = Path.Combine(root, "received.txt");
            await File.WriteAllTextAsync(script, "param($destination, $payload)\n[IO.File]::WriteAllText($destination, $payload, [Text.UTF8Encoding]::new($false))");
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            string original = JsonSerializer.Serialize(new[] { powershell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, destination });
            const string payload = "{\"type\":\"agent-turn-complete\",\"last-assistant-message\":\"Hello Ω\"}";
            CodexOutputNotify.Handle(payload, "invalid", original, root);
            for (int i = 0; i < 80 && !File.Exists(destination); i++) await Task.Delay(50);
            Assert.True(File.Exists(destination));
            Assert.Equal(payload, await File.ReadAllTextAsync(destination));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
