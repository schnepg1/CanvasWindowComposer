using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class ConversationContinuityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("canvas-continuity-").FullName;
    private readonly Guid _card = Guid.NewGuid();
    private readonly string _id = Guid.NewGuid().ToString();
    public void Dispose() => JunctionHelper.DeleteDirectorySafely(_root);

    [Theory]
    [InlineData("claude", false)]
    [InlineData("gemini", false)]
    [InlineData("gemini", true)]
    public async Task DiscoveryImportSearchReadAndResumeAreProjectScoped(string provider, bool legacy)
    {
        var old = Path.Combine(_root, "legacy");
        var durable = Path.Combine(_root, "current");
        var paths = new AgentConversationStore(durable, old);
        var history = new ProjectHistoryStore(paths, Path.Combine(_root, "preferences"));
        var card = new HistoryCard(_card, "Writer", provider);
        string file;
        string records;
        if (provider == "claude")
        {
            file = Path.Combine(old, _card.ToString("N"), ".claude", "projects", "demo", _id + ".jsonl");
            records = JsonSerializer.Serialize(new { type = "user", sessionId = _id, cwd = _root, message = new { content = "Question" } }) +
                "\n" + """{"type":"assistant","message":{"content":[{"type":"thinking","text":"hidden"},{"type":"text","text":"Answer"}]}}""";
        }
        else
        {
            file = Path.Combine(old, _card.ToString("N"), ".gemini", ".gemini", "tmp", "demo", "chats", legacy ? "session-demo.json" : "session-demo.jsonl");
            var projectHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_root))).ToLowerInvariant();
            var messages = new object[] {
                new { type = "user", content = "Question" },
                new { type = "gemini", content = new object[] { new { thought = true, text = "hidden" }, new { text = "Answer" } } }
            };
            records = legacy ? JsonSerializer.Serialize(new { sessionId = _id, projectHash, messages }) :
                JsonSerializer.Serialize(new { sessionId = _id, projectHash }) + "\n" +
                string.Join("\n", messages.Select(m => JsonSerializer.Serialize(m)));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, records);
        var entry = Assert.Single(await history.SearchAsync(_root, [card], "Answer", false));
        Assert.Equal("Question", entry.Conversation.Title);
        Assert.Empty(await history.SearchAsync(_root, [card], "hidden", false));
        Assert.Empty(await history.SearchAsync(_root + "-other", [card], "", false));
        var manager = new MockAgentSessionManager();
        var profile = HerdrSessions.FindAgent(provider);
        using var runtime = new AgentCardRuntimeCoordinator(() => manager,
            new IsolatedAgentEnvironmentBuilder(durable, Path.Combine(_root, "fake"), old));
        var result = await runtime.StartAsync(new(_card, new(), profile, _root, "stale", ResumeSessionId: _id));
        Assert.True(result.Started, result.Delivery.Message);
        Assert.True(manager.StartedAgents.TryDequeue(out var launch));
        Assert.Null(launch.Prompt);
        Assert.Equal(["--resume", _id], launch.Agent.DefaultArgs.TakeLast(2).ToArray());
        await runtime.StopAsync(_card);
        Assert.Equal(records, File.ReadAllText(file));
        File.Delete(file);
        Assert.Equal(["Question", "Answer"], (await history.TranscriptAsync(_root, entry, default)).Select(l => l.Text).ToArray());
        await Assert.ThrowsAsync<IOException>(() => history.TranscriptAsync(_root + "-other", entry, default));
    }

    [Fact]
    public async Task GeminiOnlyExposesCurrentMessagesAfterEditsAndRewinds()
    {
        var card = new HistoryCard(_card, "Writer", "gemini");
        var history = new ProjectHistoryStore(new AgentConversationStore(_root), Path.Combine(_root, "prefs"));
        var path = Path.Combine(_root, _card.ToString("N"), ".gemini", ".gemini", "tmp", "demo", "chats", "session-a.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_root)));
        File.WriteAllText(path, JsonSerializer.Serialize(new { sessionId = _id, projectHash = hash }) + "\n" + """
            {"id":"1","type":"user","content":"discarded first question"}
            {"$set":{"messages":[{"id":"a","type":"user","content":"discarded title"}]}}
            {"id":"b","type":"gemini","content":"discarded version"}
            {"id":"b","type":"gemini","content":"B"}
            {"id":"c","type":"gemini","content":"discarded old"}
            {"id":"d","type":"user","content":"discarded removal"}
            {"$patch":{"id":"a","content":"New title","updates":[{"id":"c","content":"C"}],"removeIds":["d"],"orderIds":["c","b","b","unknown"]}}
            {"id":"e","type":"user","content":"discarded rewind"}
            {"id":"f","type":"gemini","content":"discarded reply"}
            {"$rewindTo":"e"}
            """);
        var entry = Assert.Single(await history.SearchAsync(_root, [card], "", false));
        Assert.Equal("New title", entry.Conversation.Title);
        Assert.Empty(await history.SearchAsync(_root, [card], "discarded", false));
        var lines = await history.TranscriptAsync(_root, entry, default);
        Assert.Equal(["New title", "C", "B"], lines.Select(x => x.Text).ToArray());
        Assert.DoesNotContain("discarded", ConversationText.Markdown(entry.Conversation.Title, "source", lines));
        Assert.DoesNotContain("discarded", ConversationText.Brief(lines, 500));
        File.AppendAllText(path, "\n{\"$rewindTo\":\"missing\"}\n");
        Assert.Empty(await history.SearchAsync(_root, [card], "", false));
    }

    [Theory]
    [InlineData("codex", "fork")]
    [InlineData("opencode", "--fork")]
    [InlineData("claude", "--fork-session")]
    public void BranchTargetsAnExactId(string provider, string branchFlag)
    {
        var profile = HerdrSessions.FindAgent(provider);
        string id = provider == "opencode" ? "ses_test01" : _id;
        var args = HerdrSessions.ForResume(profile, id, true)!.DefaultArgs;
        Assert.Contains(branchFlag, args);
        Assert.Contains(id, args);
        Assert.Null(HerdrSessions.ForResume(profile, "--last", true));
        Assert.DoesNotContain(branchFlag, profile.DefaultArgs);
    }

    [Fact]
    public void IncompatibleProvidersCannotOpenAnotherAgentsHistory()
    {
        var gemini = HerdrSessions.FindAgent("gemini");
        Assert.Null(HerdrSessions.ForResume(gemini, _id, true));
        Assert.Throws<HerdrException>(() => HerdrSessions.BuildAgentArgs(HerdrSessions.ForResume(gemini, _id)!, "agy.exe"));
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("opencode")]
    public async Task TranscriptIsOrderedAndContainsNoToolCalls(string profile)
    {
        var store = new ProjectHistoryStore(new AgentConversationStore(_root), Path.Combine(_root, "meta"));
        var card = new HistoryCard(_card, "Test", profile);
        string id = profile == "codex" ? _id : "ses_Test";
        if (profile == "codex")
        {
            ConversationFixture.CreateCodex(_root, _card, _root, id);
            ConversationFixture.Execute(Path.Combine(_root, _card.ToString("N"), ".codex", "thread_history_1.sqlite"), $$"""
                CREATE TABLE thread_items(thread_id TEXT,item_type TEXT,item_json TEXT,rollout_ordinal INTEGER);
                INSERT INTO thread_items VALUES
                ('{{id}}','agentMessage','{"text":"Answer"}',3),
                ('{{id}}','reasoning','{"text":"private"}',2),
                ('{{id}}','userMessage','{"content":[{"type":"text","text":"Question"}]}',1);
                """);
        }
        else
        {
            ConversationFixture.Execute(Path.Combine(_root, _card.ToString("N"), ".local", "share", "opencode", "opencode.db"), $$"""
                CREATE TABLE session(id TEXT,title TEXT,time_updated INTEGER,directory TEXT,parent_id TEXT,time_archived INTEGER);
                INSERT INTO session VALUES ('{{id}}','Example',1700000000000,'{{_root.Replace("'", "''")}}',NULL,NULL);
                CREATE TABLE message(id TEXT,session_id TEXT,data TEXT);
                INSERT INTO message VALUES ('a','{{id}}','{"role":"assistant"}'),('b','{{id}}','{"role":"user"}');
                CREATE TABLE part(id TEXT,session_id TEXT,message_id TEXT,time_created INTEGER,data TEXT);
                INSERT INTO part VALUES ('1','{{id}}','a',3,'{"type":"text","text":"Answer"}'),
                ('2','{{id}}','a',2,'{"type":"tool","text":"private"}'),('3','{{id}}','b',1,'{"type":"text","text":"Question"}');
                """);
        }
        var entry = Assert.Single(await store.SearchAsync(_root, [card], id, false));
        Assert.Equal([new ConversationLine("User", "Question"), new ConversationLine("Assistant", "Answer")],
            (await store.TranscriptAsync(_root, entry, default)).ToArray());
    }
}
