using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class AgentLiveContextUpdateTests
{
    private static readonly KnowledgeBrainDescription Brain = new(false, "Unavailable");

    [Fact]
    public async Task DeliveryAcknowledgesOnlyTheContextThatWasSent()
    {
        var id = Guid.NewGuid();
        var mock = new MockAgentSessionManager();
        var delivery = new TaskCompletionSource<AgentDeliveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Deliver = (_, _) => { sending.TrySetResult(); return delivery.Task; };
        using var runtime = new AgentCardRuntimeCoordinator(() => mock);
        var terminal = MockAgentSessionManager.Live(id);
        var empty = new AgentPromptContext();
        var first = new AgentPromptContext(Notes: new(Guid.NewGuid(), "First"));
        var newer = first with { Notes = first.Notes! with { Text = "Newer" } };

        runtime.Observe(id, terminal, empty, true);
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, empty, Brain).Action);
        Assert.Equal(AgentContextAction.Pending, runtime.Describe(id, first, Brain).Action);
        var operation = runtime.ResendContextAsync(id, first);
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(AgentContextAction.Sending, runtime.Describe(id, newer, Brain).Action);
        Assert.Equal(AgentDeliveryStatus.Busy, (await runtime.ResendContextAsync(id, newer)).Delivery.Status);
        delivery.SetResult(AgentDeliveryResult.Accepted);
        Assert.Equal(AgentDeliveryStatus.Accepted, (await operation).Delivery.Status);
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, first, Brain).Action);
        Assert.Equal(AgentContextAction.Pending, runtime.Describe(id, newer, Brain).Action);
        var sent = Assert.Single(mock.LiveSends);
        Assert.Contains("> First", sent.Text);
        Assert.DoesNotContain("[TASK]", sent.Text);
        Assert.Empty(mock.StartedAgents);
    }

    [Fact]
    public async Task UnconfirmedDeliveryRequiresConfirmationAndSurvivesSameSessionReconnect()
    {
        var id = Guid.NewGuid();
        var mock = new MockAgentSessionManager
        {
            Deliver = (_, _) => Task.FromResult(new AgentDeliveryResult(AgentDeliveryStatus.Unconfirmed, "May deliver twice."))
        };
        using var runtime = new AgentCardRuntimeCoordinator(() => mock);
        var terminal = MockAgentSessionManager.Live(id);
        var context = new AgentPromptContext(Role: new(Guid.NewGuid(), "Architect"));
        runtime.Observe(id, terminal, new(), true);
        Assert.Equal(AgentDeliveryStatus.Unconfirmed, (await runtime.ResendContextAsync(id, context)).Delivery.Status);
        runtime.Observe(id, null, context, false);
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, context, Brain).Action);
        runtime.Observe(id, terminal, context, true);
        Assert.True(runtime.Describe(id, context, Brain).RequiresRetryConfirmation);
        Assert.Equal(AgentDeliveryStatus.ConfirmationRequired, (await runtime.ResendContextAsync(id, context)).Delivery.Status);
        Assert.Single(mock.LiveSends);
        runtime.Observe(id, MockAgentSessionManager.Live(id, core: "new-core"), context, true);
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, context, Brain).Action);
        Assert.Null(runtime.Describe(id, context, Brain).Feedback);
    }

    [Fact]
    public async Task StopCancelsAndDrainsThePendingSendBeforeStoppingTheTerminal()
    {
        var id = Guid.NewGuid();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mock = new MockAgentSessionManager
        {
            Deliver = async (_, token) =>
            {
                using var registered = token.Register(() => callerCancelled.TrySetResult());
                entered.SetResult();
                await release.Task;
                return AgentDeliveryResult.Accepted;
            }
        };
        using var runtime = new AgentCardRuntimeCoordinator(() => mock);
        var terminal = MockAgentSessionManager.Live(id);
        var edited = new AgentPromptContext(Rules: new(Guid.NewGuid(), "Rule"));
        runtime.Observe(id, terminal, new(), true);
        long stamp = runtime.Generation;
        var send = runtime.ResendContextAsync(id, edited);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var stop = runtime.StopAsync(id);
        await callerCancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(mock.StoppedAgents);
        Assert.NotEqual(stamp, runtime.Generation);
        release.SetResult();
        Assert.Equal(AgentDeliveryStatus.Cancelled, (await send).Delivery.Status);
        Assert.Equal(AgentDeliveryStatus.Accepted, (await stop).Delivery.Status);
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, edited, Brain).Action);
        Assert.Equal(id, Assert.Single(mock.StoppedAgents));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task DocumentUndoAndCompletedTaskUpdateTheDeliveredReference(int slotIndex)
    {
        var kind = (AgentPlugKind)slotIndex;
        var desktop = Guid.NewGuid();
        var id = Guid.NewGuid();
        var note = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text, new(10, 10), new(50, 50), Text: "Rules");
        var card = new CanvasAnnotation(id, desktop, AnnotationKind.Text, new(50, 50), new(290, 200),
            Text: "Agent", AgentTaskId: "task", AgentRole: "codex");
        var doc = new AnnotationDocument([card, note]);
        AgentPromptContext Context() => AgentPromptContext.Resolve(doc, doc.Items.Single(x => x.Id == id));
        var mock = new MockAgentSessionManager();
        var terminal = MockAgentSessionManager.Live(id);
        mock.Terminals[id] = terminal;
        using var runtime = new AgentCardRuntimeCoordinator(() => mock);
        runtime.Observe(id, terminal, Context(), true);
        doc.Put(card with { AgentPlugs = new(true, [new(kind, true, new(300, 0), note.Id)]) });
        Assert.Equal(AgentContextAction.Pending, runtime.Describe(id, Context(), Brain).Action);
        Assert.True(doc.Undo(desktop));
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, Context(), Brain).Action);
        Assert.True(doc.Undo(desktop, redo: true));
        var submitted = await runtime.SubmitTaskAsync(new(id, Context(), mock.DefaultAgent, null, "Continue"));
        Assert.Equal(AgentDeliveryStatus.Accepted, submitted.Delivery.Status);
        Assert.Contains("## [TASK]\n\n> Continue", Assert.Single(mock.LiveSends).Text);
        Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, Context(), Brain).Action);
        doc.Delete(desktop, note.Id);
        Assert.Equal(AgentContextAction.Pending, runtime.Describe(id, Context(), Brain).Action);
        await runtime.ResendContextAsync(id, Context());
        Assert.Equal(AgentPromptAssembler.Replacement, mock.LiveSends.Last().Text);
    }

    [Fact]
    public async Task ChangingSkillsDoesNotTriggerLiveContextResendAndStartMaterializesIsolatedEnv()
    {
        string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CanvasDesktopTests", $"runtime-skills-{Guid.NewGuid():N}");
        string skillDir = System.IO.Path.Combine(tempRoot, "library", "my-skill");
        System.IO.Directory.CreateDirectory(skillDir);
        System.IO.File.WriteAllText(System.IO.Path.Combine(skillDir, "SKILL.md"), "---\nname: My Skill\ndescription: Skill desc\n---\n");

        try
        {
            var id = Guid.NewGuid();
            var mock = new MockAgentSessionManager();
            var envBuilder = new IsolatedAgentEnvironmentBuilder(
                System.IO.Path.Combine(tempRoot, "sessions"),
                System.IO.Path.Combine(tempRoot, "profile"));
            using var runtime = new AgentCardRuntimeCoordinator(() => mock, envBuilder);

            var skill = new SkillManifest("my-skill", "My Skill", "Skill desc", [], null, skillDir, SkillOriginKind.Local);
            var initial = new AgentPromptContext(Role: new(Guid.NewGuid(), "Programmer"), Skills: []);
            var withSkill = initial with { Skills = [skill] };

            var terminal = MockAgentSessionManager.Live(id, tempRoot);
            runtime.Observe(id, terminal, initial, true);

            // Changing only Skills on a live card must NOT set AgentContextAction.Pending
            Assert.Equal(AgentContextAction.Hidden, runtime.Describe(id, withSkill, Brain).Action);
            Assert.Equal(AgentDeliveryStatus.SessionUnavailable, (await runtime.ResendContextAsync(id, withSkill)).Delivery.Status);

            // Starting a session materializes isolated env and passes it to StartAgent
            var started = await runtime.StartAsync(new(id, withSkill, mock.DefaultAgent, tempRoot, "Execute"));
            Assert.True(started.Started);
            var launch = Assert.Single(mock.StartedAgents);
            Assert.NotNull(launch.Env);
            Assert.True(launch.Env!.ContainsKey("CODEX_HOME"));
            Assert.Contains("## [SKILLS]", launch.Prompt);
            Assert.True(System.IO.Directory.Exists(envBuilder.GetSessionRoot(id)));

            // Stopping cleans up isolated env while preserving the source skill directory
            await runtime.StopAsync(id);
            Assert.False(System.IO.Directory.Exists(envBuilder.GetSessionRoot(id)));
            Assert.True(System.IO.Directory.Exists(skillDir));
        }
        finally
        {
            JunctionHelper.DeleteDirectorySafely(tempRoot);
        }
    }
}
