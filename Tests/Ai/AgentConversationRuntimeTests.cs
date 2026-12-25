using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class AgentConversationRuntimeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("canvas-resume-").FullName;
    private readonly Guid _card = Guid.NewGuid();
    private readonly string _session = Guid.NewGuid().ToString();
    private readonly MockAgentSessionManager _manager = new();
    private IsolatedAgentEnvironmentBuilder Builder => new(_root, Path.Combine(_root, "empty-profile"));

    public void Dispose() => JunctionHelper.DeleteDirectorySafely(_root);

    [Fact]
    public async Task RestartResumesExactSessionWithoutTaskOrContextReplay()
    {
        ConversationFixture.CreateCodex(_root, _card, _root, _session);
        ConversationFixture.CreateCodex(_root, _card, _root, Guid.NewGuid().ToString());
        var context = new AgentPromptContext(Role: new(Guid.NewGuid(), "Role before restart"));
        var request = new AgentRuntimeRequest(_card, context, _manager.DefaultAgent, _root, "Previous task", ResumeSessionId: _session);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var runtime = new AgentCardRuntimeCoordinator(() => _manager, Builder);
            var result = await runtime.StartAsync(request);
            Assert.True(result.Started, result.Delivery.Message);
            Assert.True(_manager.StartedAgents.TryDequeue(out var launch));
            Assert.Null(launch.Prompt);
            Assert.NotNull(launch.Env);
            Assert.Contains("CODEX_HOME", launch.Env.Keys);
            Assert.Equal([.. _manager.DefaultAgent.DefaultArgs, "resume", _session],
                HerdrSessions.BuildAgentArgs(launch.Agent, "codex.exe").ToArray());
            Assert.Empty(_manager.LiveSends);
            Assert.Equal(AgentDeliveryStatus.Accepted, (await runtime.StopAsync(_card)).Delivery.Status);
        }
    }

    [Fact]
    public async Task OpenCodeLaunchUsesTheSelectedProjectSession()
    {
        string path = Path.Combine(_root, _card.ToString("N"), ".local", "share", "opencode", "opencode.db");
        ConversationFixture.Execute(path, $"""
            CREATE TABLE session(id TEXT, title TEXT, time_updated INTEGER, directory TEXT, parent_id TEXT, time_archived INTEGER);
            INSERT INTO session VALUES ('ses_abc123', 'An existing task', 1700000000000, '{_root.Replace("'", "''")}', NULL, NULL);
            """);
        using var runtime = new AgentCardRuntimeCoordinator(() => _manager, Builder);
        var request = new AgentRuntimeRequest(_card, new(), _manager.FindAgent("opencode"), _root, "Old task",
            ResumeSessionId: "ses_abc123");
        Assert.True((await runtime.StartAsync(request)).Started);
        var launch = Assert.Single(_manager.StartedAgents);
        Assert.Null(launch.Prompt);
        Assert.Equal([.. request.Profile.DefaultArgs, "--session", "ses_abc123"], launch.Agent.DefaultArgs);
        Assert.Equal(Path.GetDirectoryName(Path.GetDirectoryName(path)), launch.Env!["XDG_DATA_HOME"]);
    }

    [Fact]
    public async Task MissingOrMovedSessionCannotFallBackToNewChat()
    {
        ConversationFixture.CreateCodex(_root, _card, _root, _session);
        using var runtime = new AgentCardRuntimeCoordinator(() => _manager, Builder);
        var request = new AgentRuntimeRequest(_card, new(), _manager.DefaultAgent, _root, null, ResumeSessionId: _session);
        var otherFolder = Directory.CreateDirectory(Path.Combine(_root, "another-project")).FullName;
        Assert.False((await runtime.StartAsync(request with { Folder = otherFolder })).Started);
        Assert.False((await runtime.StartAsync(request with { CardId = Guid.NewGuid() })).Started);
        Assert.False((await runtime.StartAsync(request with { ResumeSessionId = Guid.NewGuid().ToString() })).Started);
        Assert.Empty(_manager.StartedAgents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveOrUncertainSessionLeavesExistingProfileUntouched(bool live)
    {
        var folder = Directory.CreateDirectory(Builder.GetSessionRoot(_card)).FullName;
        var marker = Path.Combine(folder, "untouched");
        File.WriteAllText(marker, "keep");
        _manager.Terminals[_card] = live ? MockAgentSessionManager.Live(_card) :
            new("", "unknown", null, null) { IsUncertain = true };
        using var runtime = new AgentCardRuntimeCoordinator(() => _manager, Builder);
        var result = await runtime.StartAsync(new(_card, new(), _manager.DefaultAgent, _root, null));
        Assert.Equal(AgentDeliveryStatus.SessionUnavailable, result.Delivery.Status);
        Assert.Equal("keep", File.ReadAllText(marker));
        Assert.Empty(_manager.StartedAgents);
    }

    [Fact]
    public void ResumeAllowsOnlyNativeIdsAndPreservesProviderArguments()
    {
        var profile = _manager.FindAgent("opencode");
        var resume = HerdrSessions.ForResume(profile, "ses_ABC123");
        Assert.NotNull(resume);
        Assert.Equal([.. profile.DefaultArgs, "--session", "ses_ABC123"], resume.DefaultArgs);
        Assert.Null(HerdrSessions.ForResume(profile, "ses_a & command"));
        Assert.Null(HerdrSessions.ForResume(profile, "--last"));
        Assert.Null(HerdrSessions.ForResume(_manager.DefaultAgent, "--last"));
        Assert.Null(HerdrSessions.ForResume(_manager.FindAgent("aider"), _session));
    }

    [Fact]
    public void MenuOpensSelectedThreadAndDisablesSwitchingWhileLive()
    {
        var note = new CanvasAnnotation(_card, Guid.NewGuid(), AnnotationKind.Text, new(0, 0), new(420, 160),
            AgentTaskId: "task", AgentRole: "codex");
        string? selected = "none";
        using var menu = AgentCardContextMenuBuilder.Build(note, false, _ => { }, () => { }, () => { }, () => { },
            () => { }, () => { }, () => { }, conversationFolder: _root, onOpenConversation: id => selected = id);
        var history = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), item => item.Text == "Chat history");
        history.DropDownItems[0].PerformClick();
        Assert.Null(selected);
        AgentConversation[] entries = [new(_session, "A & B\ncontinued", DateTimeOffset.UtcNow)];
        AgentCardContextMenuBuilder.AddConversationItems(history, entries, false, id => selected = id);
        var entry = history.DropDownItems[^1];
        Assert.Contains("A && B continued", entry.Text);
        entry.PerformClick();
        Assert.Equal(_session, selected);
        AgentCardContextMenuBuilder.AddConversationItems(history, entries, true, _ => Assert.Fail());
        Assert.False(history.DropDownItems[^1].Enabled);
    }
}
