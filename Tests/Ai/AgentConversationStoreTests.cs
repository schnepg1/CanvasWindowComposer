using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class AgentConversationStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CanvasDesktopTests", Guid.NewGuid().ToString("N"));
    private readonly Guid _card = Guid.NewGuid();
    private readonly string _id = Guid.NewGuid().ToString();
    private string Legacy => Path.Combine(_root, "legacy");
    private string Recovery => Path.Combine(_root, "recovery");
    private string Durable => Path.Combine(_root, "durable");
    private string User => Path.Combine(_root, "user");
    private string Home(string root) => Path.Combine(root, _card.ToString("N"), ".codex");

    public void Dispose() => JunctionHelper.DeleteDirectorySafely(_root);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyAndRecoveryIndexesSurviveStopAndRestart(bool legacy)
    {
        var source = legacy ? Legacy : Recovery;
        Directory.CreateDirectory(Home(Legacy));
        ConversationFixture.CreateCodex(source, _card, @"\\?\" + _root, _id);
        string paginated = Path.Combine(Home(source), "thread_history_1.sqlite");
        File.WriteAllText(paginated, "paged");
        Directory.CreateDirectory(Path.Combine(Home(source), "sessions"));
        File.WriteAllText(Path.Combine(Home(source), "sessions", "entry.jsonl"), "synthetic");
        File.WriteAllText(Path.Combine(Home(source), "auth.json"), "old");
        Directory.CreateDirectory(Path.Combine(User, ".codex"));
        File.WriteAllText(Path.Combine(User, ".codex", "auth.json"), "new");

        var builder = new IsolatedAgentEnvironmentBuilder(Durable, User, Legacy, Recovery);
        Assert.Equal(_id, Assert.Single(await builder.ListAsync(_card, "codex", _root)).SessionId);
        var profile = HerdrSessions.FindAgent("codex");
        builder.Build(_card, profile, []);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Home(Durable), "auth.json")));
        builder.Cleanup(_card);
        Assert.False(File.Exists(Path.Combine(Home(Durable), "auth.json")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Home(source), "auth.json")));
        Assert.True(File.Exists(paginated));
        File.WriteAllText(Path.Combine(Home(Durable), "thread_history_1.sqlite"), "new content");
        var restarted = new IsolatedAgentEnvironmentBuilder(Durable, User, Legacy, Recovery);
        restarted.Build(_card, profile, []);
        Assert.Equal("new content", File.ReadAllText(Path.Combine(Home(Durable), "thread_history_1.sqlite")));
        Assert.Equal(_id, Assert.Single(await restarted.ListAsync(_card, "codex", _root)).SessionId);
        string? rollout = null;
        ConversationDatabase.Query(Path.Combine(Home(Durable), "state_5.sqlite"), "select rollout_path from threads",
            row => rollout = ConversationDatabase.Text(row, 0));
        Assert.Equal(Path.Combine(Home(Durable), "sessions", "entry.jsonl"), rollout);
        Assert.True(File.Exists(rollout));
    }

    [Fact]
    public async Task OnlyValidParentThreadsInSelectedProjectAndCardAreListed()
    {
        var builder = new IsolatedAgentEnvironmentBuilder(Durable, User);
        ConversationFixture.CreateCodex(Durable, _card, _root, _id);
        ConversationFixture.CreateCodex(Durable, _card, _root, _id);
        ConversationFixture.CreateCodex(Durable, _card, _root, "--last");
        ConversationFixture.CreateCodex(Durable, _card, User, Guid.NewGuid().ToString());
        string child = Guid.NewGuid().ToString();
        ConversationFixture.CreateCodex(Durable, _card, _root, child);
        ConversationFixture.Execute(Path.Combine(Home(Durable), "state_5.sqlite"),
            $"UPDATE threads SET agent_path='child' WHERE id='{child}'");
        Assert.Equal(_id, Assert.Single(await builder.ListAsync(_card, "codex", _root)).SessionId);
        Assert.Empty(await builder.ListAsync(Guid.NewGuid(), "codex", _root));
        Assert.Empty(await builder.ListAsync(_card, "claude", _root));
    }

    [Fact]
    public async Task OpenCodeHistorySurvivesCleanup()
    {
        string path = Path.Combine(Durable, _card.ToString("N"), ".local", "share", "opencode", "opencode.db");
        ConversationFixture.Execute(path, $"""
            CREATE TABLE session(id TEXT, title TEXT, time_updated INTEGER, directory TEXT, parent_id TEXT, time_archived INTEGER);
            INSERT INTO session VALUES ('ses_ab123', 'Example', 1700000000000, '{_root.Replace("'", "''")}', NULL, NULL);
            """);
        var builder = new IsolatedAgentEnvironmentBuilder(Durable, User);
        builder.Build(_card, HerdrSessions.FindAgent("opencode"), []);
        builder.Cleanup(_card);
        var session = Assert.Single(await builder.ListAsync(_card, "opencode", _root));
        Assert.Equal("ses_ab123", session.SessionId);
        Assert.Equal(1700000000, session.UpdatedAt.ToUnixTimeSeconds());
    }

    [Fact]
    public void InvalidIndexLeavesSourceIntactAndDestinationUnpublished()
    {
        Directory.CreateDirectory(Home(Legacy));
        string original = Path.Combine(Home(Legacy), "state_5.sqlite");
        File.WriteAllText(original, "broken");
        var builder = new IsolatedAgentEnvironmentBuilder(Durable, User, Legacy, Recovery);
        Assert.Throws<IOException>(() => builder.Build(_card, HerdrSessions.FindAgent("codex"), []));
        Assert.Equal("broken", File.ReadAllText(original));
        Assert.False(Directory.Exists(Home(Durable)));
    }

    [Fact]
    public void RefuseLinkedLegacyHistory()
    {
        ConversationFixture.CreateCodex(Legacy, _card, _root, _id);
        Directory.CreateDirectory(User);
        Assert.True(JunctionHelper.TryCreateJunction(Path.Combine(Home(Legacy), "sessions"), User, out var error), error);
        var builder = new IsolatedAgentEnvironmentBuilder(Durable, User, Legacy, Recovery);
        Assert.Throws<IOException>(() => builder.Build(_card, HerdrSessions.FindAgent("codex"), []));
        Assert.True(Directory.Exists(User));
        Assert.False(Directory.Exists(Home(Durable)));
    }
}
