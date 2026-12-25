using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class ProjectHistoryStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CanvasDesktopTests", Guid.NewGuid().ToString("N"));
    private readonly HistoryCard _card = new(Guid.NewGuid(), "Designer", "codex");
    private readonly string _id = Guid.NewGuid().ToString();
    private string Preferences => Path.Combine(_root, "metadata");
    private string Home => Path.Combine(_root, _card.CardId.ToString("N"), ".codex");
    private ProjectHistoryStore Store => new(new AgentConversationStore(_root), Preferences);

    public ProjectHistoryStoreTests() => ConversationFixture.CreateCodex(_root, _card.CardId, _root, _id);
    public void Dispose() => JunctionHelper.DeleteDirectorySafely(_root);

    [Fact]
    public async Task DisplayPreferencesSurviveReopenAndAreScopedToOneCardAndProject()
    {
        var other = new HistoryCard(Guid.NewGuid(), "Developer", "codex");
        ConversationFixture.CreateCodex(_root, other.CardId, _root, _id);
        HistoryCard[] cards = [_card, other, other];
        var before = File.ReadAllBytes(Path.Combine(Home, "state_5.sqlite"));
        var entry = Assert.Single(await Store.SearchAsync(_root, cards, "designer", false));
        await Store.UpdateAsync(_root, entry, " Café\n☀ ", true, false);
        var results = await Store.SearchAsync(@"\\?\" + _root.ToUpperInvariant(), cards, "", false);
        Assert.Equal(2, results.Count);
        Assert.True(results[0].Pinned);
        Assert.Equal("Café ☀", results[0].Conversation.Title);
        Assert.Equal("Example", results[1].Conversation.Title);
        await Store.UpdateAsync(_root, entry, null, false, true);
        Assert.Equal(other, Assert.Single(await Store.SearchAsync(_root, cards, "", false)).Card);
        var archived = Assert.Single(await Store.SearchAsync(_root, cards, "café", true));
        await Store.UpdateAsync(_root, archived, null, false, false);
        Assert.Empty(await Store.SearchAsync(_root, cards, "", true));
        Assert.Single(await Store.SearchAsync(_root, cards, "café", false));
        Assert.Empty(await Store.SearchAsync(_root + "-other", cards, "", false));
        await Assert.ThrowsAsync<IOException>(() => Store.UpdateAsync(_root + "-other", entry, "wrong", false, false));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Home, "state_5.sqlite")));
    }

    [Fact]
    public async Task CodexSearchReturnsOnlyReadableProjectMessagesAndNeverPersistsSnippets()
    {
        var other = Guid.NewGuid().ToString();
        ConversationFixture.CreateCodex(_root, _card.CardId, _root + "-other", other);
        ConversationFixture.Execute(Path.Combine(Home, "thread_history_1.sqlite"), $$"""
            CREATE TABLE thread_items(thread_id TEXT, item_type TEXT, item_json TEXT);
            INSERT INTO thread_items VALUES
              ('{{_id}}','userMessage','{'),
              ('{{other}}','agentMessage','{"text":"private"}'),
              ('{{_id}}','reasoning','{"text":"private"}'),
              ('{{_id}}','userMessage','{"content":[{"type":"tool","text":"private"},{"type":"text","text":"alpha\nbeta"}]}'),
              ('{{_id}}','agentMessage','{"text":"it''s a test"}');
            """);
        var entry = Assert.Single(await Store.SearchAsync(_root, [_card], "BETA", false));
        Assert.Equal("alpha beta", entry.MatchPreview);
        Assert.Single(await Store.SearchAsync(_root, [_card], "it's", false));
        Assert.Empty(await Store.SearchAsync(_root, [_card], "private", false));
        Assert.Empty(await Store.SearchAsync(_root, [_card], "' OR 1=1 --", false));
        await Store.UpdateAsync(_root, entry, null, true, false);
        string metadata = File.ReadAllText(Assert.Single(Directory.GetFiles(Preferences)));
        Assert.DoesNotContain("alpha", metadata);
        Assert.DoesNotContain("Example", metadata);
    }

    [Fact]
    public async Task OpenCodeFindsOnlyTextParts()
    {
        var card = new HistoryCard(Guid.NewGuid(), "Coder", "opencode");
        string path = Path.Combine(_root, card.CardId.ToString("N"), ".local", "share", "opencode", "opencode.db");
        ConversationFixture.Execute(path, $$"""
            CREATE TABLE session(id TEXT, title TEXT, time_updated INTEGER, directory TEXT, parent_id TEXT, time_archived INTEGER);
            INSERT INTO session VALUES ('ses_ab123', 'Example', 1700000000000, '{{_root.Replace("'", "''")}}', NULL, NULL);
            CREATE TABLE part(session_id TEXT, data TEXT);
            INSERT INTO part VALUES ('ses_ab123', '{"type":"text","text":"needle"}'),
                ('ses_ab123','{"type":"tool","text":"private"}'), ('ses_other','{"type":"text","text":"private"}');
            """);
        Assert.Empty(await Store.SearchAsync(_root, [card], "private", false));
        Assert.Equal("needle", Assert.Single(await Store.SearchAsync(_root, [card], "needle", false)).MatchPreview);
    }

    [Fact]
    public async Task CancelledInvalidAndCorruptUpdatesPreserveMetadata()
    {
        var entry = Assert.Single(await Store.SearchAsync(_root, [_card], "", false));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Store.SearchAsync(_root, [_card], "", false, new CancellationToken(true)));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.UpdateAsync(_root, entry, new string('a', 161), true, false));
        await Task.WhenAll(Enumerable.Range(1, 5).Select(i => Store.UpdateAsync(_root, entry, "title" + i, true, false)));
        string path = Assert.Single(Directory.GetFiles(Preferences));
        Assert.Single(await Store.SearchAsync(_root, [_card], "title", false));
        File.WriteAllText(path, "{}");
        await Assert.ThrowsAsync<IOException>(() => Store.UpdateAsync(_root, entry, "new", false, false));
        Assert.Equal("{}", File.ReadAllText(path));
        var healthy = new HistoryCard(Guid.NewGuid(), "Healthy", "codex");
        var broken = new HistoryCard(Guid.NewGuid(), "Broken", "codex");
        ConversationFixture.CreateCodex(_root, healthy.CardId, _root, _id);
        string dir = Path.Combine(_root, broken.CardId.ToString("N"), ".codex");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "state_5.sqlite"), "broken");
        var results = await Store.SearchAsync(_root, [broken, _card, healthy], "", false);
        Assert.True(Assert.IsType<HistoryResults>(results).IsPartial);
        Assert.Equal(healthy, Assert.Single(results).Card);
    }
}
