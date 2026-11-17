using System;
using System.Text.Json;
using Xunit;

namespace CanvasDesktop.Tests;

public class HerdrSessionsTests
{
    [Theory]
    [InlineData("t0")]
    [InlineData("t1")]
    [InlineData("t7")]
    [InlineData("t14")]
    [InlineData("t1b")]
    [InlineData("t1h")]
    [InlineData("t2z")]
    [InlineData("T1H")]
    [InlineData("T14")]
    public void LocalAddressMatchesDecimalAndBase36Identifiers(string address)
    {
        Assert.Matches(HerdrSessions.LocalAddress(), address);
    }

    [Theory]
    [InlineData("")]
    [InlineData("t")]
    [InlineData("14")]
    [InlineData("1h")]
    [InlineData("machine/t14")]
    [InlineData("vps/t1h")]
    [InlineData("t-1")]
    [InlineData("t_1")]
    [InlineData("t1h/child")]
    public void LocalAddressRejectsNonLocalOrMalformedAddresses(string address)
    {
        Assert.DoesNotMatch(HerdrSessions.LocalAddress(), address);
    }

    [Fact]
    public void ReadTerminalParsesBase36TerminalAddressSuccessfully()
    {
        using var json = JsonDocument.Parse("""
        {
            "address": "t1h",
            "state": "live",
            "status": "idle",
            "cwd": "G:\\Coding\\Projects\\AI Knowledge Brain"
        }
        """);

        var terminal = HerdrSessions.ReadTerminal(json.RootElement);

        Assert.Equal("t1h", terminal.Address);
        Assert.Equal("live", terminal.State);
        Assert.True(terminal.IsLive);
        Assert.Equal("idle", terminal.AgentState);
        Assert.Equal(@"G:\Coding\Projects\AI Knowledge Brain", terminal.WorkingDirectory);
    }

    [Fact]
    public void ReadTerminalParsesNestedStatusObject()
    {
        using var json = JsonDocument.Parse("""
        {
            "address": "t14",
            "state": "live",
            "status": {
                "app": "codex",
                "state": "working"
            },
            "cwd": "D:\\Videos"
        }
        """);

        var terminal = HerdrSessions.ReadTerminal(json.RootElement);

        Assert.Equal("t14", terminal.Address);
        Assert.Equal("live", terminal.State);
        Assert.True(terminal.IsLive);
        Assert.Equal("working", terminal.AgentState);
        Assert.Equal(@"D:\Videos", terminal.WorkingDirectory);
    }

    [Fact]
    public void ReadTerminalThrowsWhenAddressIsNonLocal()
    {
        using var json = JsonDocument.Parse("""
        {
            "address": "vps/t7",
            "state": "live",
            "status": "idle"
        }
        """);

        var ex = Assert.Throws<InvalidOperationException>(() => HerdrSessions.ReadTerminal(json.RootElement));
        Assert.Equal("Herdr did not return a local terminal ID.", ex.Message);
    }

    [Fact]
    public void ReadTerminalThrowsWhenAddressIsMissing()
    {
        using var json = JsonDocument.Parse("""
        {
            "state": "live",
            "status": "idle"
        }
        """);

        var ex = Assert.Throws<InvalidOperationException>(() => HerdrSessions.ReadTerminal(json.RootElement));
        Assert.Equal("Herdr did not return a local terminal ID.", ex.Message);
    }

    [Fact]
    public void SupportedAgentsIncludesCoreAgentsWithDefaults()
    {
        Assert.Contains(HerdrSessions.SupportedAgents, a => a.Id == "codex" && a.DisplayName == "Codex");
        Assert.Contains(HerdrSessions.SupportedAgents, a => a.Id == "claude" && a.DisplayName == "Claude Code");
        Assert.Contains(HerdrSessions.SupportedAgents, a => a.Id == "gemini" && a.DisplayName == "Gemini CLI");
        Assert.Contains(HerdrSessions.SupportedAgents, a => a.Id == "aider" && a.DisplayName == "Aider");
        Assert.Contains(HerdrSessions.SupportedAgents, a => a.Id == "opencode" && a.DisplayName == "OpenCode");

        Assert.Equal("codex", HerdrSessions.DefaultAgent.Id);
        Assert.Equal("claude", HerdrSessions.FindAgent("claude").Id);
        Assert.Equal("codex", HerdrSessions.FindAgent("non_existent").Id);
    }

    [Fact]
    public async Task StartAgentRejectsInvalidWorkingFolder()
    {
        var sessions = new HerdrSessions();
        var agent = HerdrSessions.DefaultAgent;
        var card = Guid.NewGuid();

        await Assert.ThrowsAsync<HerdrException>(() =>
            sessions.StartAgent(agent, "relative\\path", card, default));

        await Assert.ThrowsAsync<HerdrException>(() =>
            sessions.StartAgent(agent, "C:\\NonExistentFolder_123456789", card, default));
    }

    [Fact]
    public void BuildAgentArgsFormatsOpenCodePromptWithFlag()
    {
        var openCode = HerdrSessions.FindAgent("opencode");
        var argsNoPrompt = HerdrSessions.BuildAgentArgs(openCode);
        Assert.Equal(["--auto"], argsNoPrompt);

        var argsWithPrompt = HerdrSessions.BuildAgentArgs(openCode, "Analyze this project");
        Assert.Equal(["--auto", "--prompt", "Analyze this project"], argsWithPrompt);
    }

    [Fact]
    public void BuildAgentArgsFormatsCodexAndClaudePromptPositionally()
    {
        var codex = HerdrSessions.FindAgent("codex");
        var codexArgs = HerdrSessions.BuildAgentArgs(codex, "Fix the bug");
        Assert.Equal(["--no-daemon", "--dangerously-bypass-approvals-and-sandbox", "Fix the bug"], codexArgs);

        var claude = HerdrSessions.FindAgent("claude");
        var claudeArgs = HerdrSessions.BuildAgentArgs(claude, "Refactor code");
        Assert.Equal(["--dangerously-skip-permissions", "Refactor code"], claudeArgs);

        var gemini = HerdrSessions.FindAgent("gemini");
        var geminiArgs = HerdrSessions.BuildAgentArgs(gemini, "Test module");
        Assert.Equal(["--yolo", "Test module"], geminiArgs);
    }
}
