using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Tests;

public sealed class WorkerHomeCleanupTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _root;
    private readonly string _worktree;
    private readonly string _otherRoot;

    public WorkerHomeCleanupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "CanvasWorkerHomeTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _root = Path.Combine(_tempDir, "main-repo");
        _worktree = Path.Combine(_tempDir, "main-repo-agent-task-1");
        _otherRoot = Path.Combine(_tempDir, "other-repo");
        // The executor resolves its git working directory to an existing repo root; create the folders
        // (they stay empty and the fake runner never runs git, so no real worktree/branch is touched).
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_worktree);
        Directory.CreateDirectory(_otherRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    // ---------------------------------------------------------------- planner

    private static readonly IReadOnlySet<string> NoExtraBranches =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private GitWorktreeStatus Status(
        string? root = null, string? worktree = null, string branch = "agent/task-1",
        bool isLinked = true, bool dirty = false, int uncommitted = 0,
        bool hasUpstream = true, int? unpushed = 0) =>
        new(
            IsLinkedWorktree: isLinked,
            IsDirty: dirty,
            UncommittedCount: uncommitted,
            HasUpstream: hasUpstream,
            UnpushedCommitCount: unpushed,
            Branch: branch,
            RepoRoot: root ?? _root,
            WorktreePath: worktree ?? _worktree);

    private WorktreeCleanupDecision Plan(
        WorkerHomeCleanup mode, GitWorktreeStatus? status, bool force = false,
        IReadOnlySet<string>? protectedBranches = null, string? mainRoot = null, string? zone = null) =>
        WorktreeCleanupPlanner.Plan(
            mode, status, force, protectedBranches ?? NoExtraBranches,
            mainRoot ?? _root, zone ?? _root);

    private static string Joined(WorktreeCleanupDecision decision) =>
        string.Join(" ", decision.Warnings);

    [Fact]
    public void Plan_Keep_NeverAllowsRemovalOrConfirmation()
    {
        var decision = Plan(WorkerHomeCleanup.Keep, Status(dirty: true, unpushed: 5));
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.False(decision.ConfirmationRequired);
        Assert.Empty(decision.Warnings);
    }

    [Fact]
    public void Plan_WorktreeOnly_CleanLinked_AllowsRemoveButNotBranchDelete()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeOnly, Status());
        Assert.True(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.False(decision.ConfirmationRequired);
    }

    [Fact]
    public void Plan_All_CleanLinked_AllowsRemoveAndBranchDelete()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch, Status());
        Assert.True(decision.AllowRemove);
        Assert.True(decision.AllowBranchDelete);
        Assert.False(decision.ConfirmationRequired);
    }

    [Fact]
    public void Plan_Dirty_NotForced_RequiresConfirmationAndBlocksRemoval()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch, Status(dirty: true, uncommitted: 3));
        Assert.True(decision.ConfirmationRequired);
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.Contains("uncommitted", Joined(decision), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Plan_Unpushed_NotForced_RequiresConfirmationAndBlocksRemoval()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch, Status(unpushed: 2));
        Assert.True(decision.ConfirmationRequired);
        Assert.False(decision.AllowRemove);
        Assert.Contains("unpushed", Joined(decision), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Plan_Dirty_Forced_AllowsRemovalWithOverrideWarning()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch, Status(dirty: true, uncommitted: 3), force: true);
        Assert.False(decision.ConfirmationRequired);
        Assert.True(decision.AllowRemove);
        Assert.True(decision.AllowBranchDelete);
        Assert.Contains("Force override", Joined(decision), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Plan_NotLinked_MainCheckout_RefusesEvenWithForce()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch,
            Status(isLinked: false, branch: "main", worktree: _root, root: _root), force: true);
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.False(decision.ConfirmationRequired);
        Assert.NotEmpty(decision.Warnings);
    }

    [Fact]
    public void Plan_NonLinkedOrdinaryFolder_RefusesEvenWithForce()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeOnly,
            Status(isLinked: false, branch: "agent/task-1"), force: true);
        Assert.False(decision.AllowRemove);
        Assert.NotEmpty(decision.Warnings);
    }

    [Fact]
    public void Plan_WorktreePathEqualsMainRoot_Refuses()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeOnly,
            Status(isLinked: true, worktree: _root, root: _root, branch: "agent/task-1"));
        Assert.False(decision.AllowRemove);
        Assert.Contains("main repository root", Joined(decision), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Plan_RepoRootMismatch_RefusesEvenWithForce()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch,
            Status(root: _otherRoot, branch: "agent/task-1"), force: true,
            mainRoot: _root, zone: _root);
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.NotEmpty(decision.Warnings);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("window_linking_workflows")]
    public void Plan_ProtectedBaselineBranch_RefusesEvenWithForce(string protectedBranch)
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch,
            Status(branch: protectedBranch), force: true);
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.False(decision.ConfirmationRequired);
        Assert.Contains("protected", Joined(decision), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Plan_DynamicPrimaryIntegrationBranch_RefusesEvenWithForce()
    {
        var extra = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "develop" };
        var decision = Plan(WorkerHomeCleanup.WorktreeAndBranch,
            Status(branch: "develop"), force: true, protectedBranches: extra);
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.NotEmpty(decision.Warnings);
    }

    [Fact]
    public void Plan_NullStatus_Refuses()
    {
        var decision = Plan(WorkerHomeCleanup.WorktreeOnly, null, force: true);
        Assert.False(decision.AllowRemove);
        Assert.False(decision.AllowBranchDelete);
        Assert.NotEmpty(decision.Warnings);
    }

    // ------------------------------------------------- executor (fake runner)

    [Fact]
    public void Executor_FakeProcessRunner_BuildsRemoveAndBranchArgumentsWithoutRealGit()
    {
        var calls = new List<ProcessStartInfo>();
        Process? Runner(ProcessStartInfo psi)
        {
            calls.Add(psi);
            return null; // no real process: executor records args and reports a start failure.
        }

        GitWorktreeHelper.TryRemoveWorktree(_root, _worktree, force: false, out _, Runner);
        GitWorktreeHelper.TryRemoveWorktree(_root, _worktree, force: true, out _, Runner);
        GitWorktreeHelper.TryDeleteBranch(_root, "agent/task-1", force: false, out _, Runner);
        GitWorktreeHelper.TryDeleteBranch(_root, "agent/task-1", force: true, out _, Runner);

        Assert.Equal(4, calls.Count);

        ProcessStartInfo removeClean = calls[0];
        Assert.Equal("git", removeClean.FileName);
        Assert.Equal(_root, removeClean.WorkingDirectory);
        Assert.True(removeClean.CreateNoWindow);
        Assert.True(removeClean.RedirectStandardOutput);
        Assert.True(removeClean.RedirectStandardError);
        Assert.False(removeClean.UseShellExecute);
        Assert.Equal(new[] { "worktree", "remove", _worktree }, removeClean.ArgumentList.ToArray());

        Assert.Equal(new[] { "worktree", "remove", "--force", _worktree }, calls[1].ArgumentList.ToArray());
        Assert.Equal(new[] { "branch", "-d", "agent/task-1" }, calls[2].ArgumentList.ToArray());
        Assert.Equal(new[] { "branch", "-D", "agent/task-1" }, calls[3].ArgumentList.ToArray());
    }

    // ------------------------------------------------------------- service

    private sealed class FakeGitGateway : IWorkerHomeGit
    {
        public GitWorktreeStatus? Status { get; set; }
        public bool RemoveResult { get; set; } = true;
        public bool DeleteResult { get; set; } = true;
        public int StatusCalls { get; private set; }
        public List<(string RepoRoot, string Path, bool Force)> RemoveCalls { get; } = [];
        public List<(string RepoRoot, string Branch, bool Force)> DeleteCalls { get; } = [];

        public GitWorktreeStatus? TryGetStatus(string worktreePath)
        {
            StatusCalls++;
            return Status;
        }

        public bool TryRemoveWorktree(string repoRoot, string worktreePath, bool force, out string error)
        {
            RemoveCalls.Add((repoRoot, worktreePath, force));
            error = RemoveResult ? string.Empty : "fake remove failure";
            return RemoveResult;
        }

        public bool TryDeleteBranch(string repoRoot, string branch, bool force, out string error)
        {
            DeleteCalls.Add((repoRoot, branch, force));
            error = DeleteResult ? string.Empty : "fake delete failure";
            return DeleteResult;
        }
    }

    private WorkerHomeRequest Request(
        Guid cardId, string cleanup = "keep", bool force = false,
        string? worktree = null, string? branch = "agent/task-1", string? zone = null)
    {
        string z = zone ?? _root;
        return new WorkerHomeRequest(
            CardId: cardId, Cleanup: cleanup, Force: force,
            WorktreePath: worktree, Branch: branch,
            ZoneProjectFolder: z, MainRepoRoot: z);
    }

    private KanbanAgentLinkStore NewStore() =>
        new(Path.Combine(_tempDir, "links-" + Guid.NewGuid().ToString("N") + ".json"));

    private static void SeedLink(KanbanAgentLinkStore store, Guid taskId, Guid projectId, Guid cardId, string? worktree, string branch)
    {
        store.Upsert(new KanbanAgentLink(
            taskId, projectId, cardId, null, worktree, branch,
            null, "programmer", "Running", "seed", DateTimeOffset.UtcNow));
        store.Save();
    }

    private static void ApplyOutcomeToStore(KanbanAgentLinkStore store, Guid cardId, WorkerHomeOutcome outcome)
    {
        KanbanAgentLink? link = store.GetByCard(cardId);
        if (link is null)
            return;

        if (outcome.LinkAction == WorkerHomeLinkAction.Remove)
        {
            store.Remove(link.TaskId);
        }
        else
        {
            store.Upsert(link with
            {
                Status = "sent-home",
                LastNote = outcome.LinkNote,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
        }
        store.Save();
    }

    [Fact]
    public async Task Service_Keep_StopsSessionAndDeletesNothing_MarksLinkSentHome()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        sessions.Terminals[cardId] = MockAgentSessionManager.Live(cardId, _root);

        var store = NewStore();
        SeedLink(store, Guid.NewGuid(), Guid.NewGuid(), cardId, _worktree, "agent/task-1");

        var gateway = new FakeGitGateway { Status = Status() };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "keep", worktree: _worktree), sessions, CancellationToken.None);

        Assert.True(outcome.SessionStopped);
        Assert.Contains(cardId, sessions.StoppedAgents);
        Assert.Equal(0, gateway.StatusCalls);
        Assert.Empty(gateway.RemoveCalls);
        Assert.Empty(gateway.DeleteCalls);
        Assert.False(outcome.ConfirmationRequired);
        Assert.False(outcome.WorktreeRemoved);
        Assert.Equal(WorkerHomeLinkAction.MarkSentHome, outcome.LinkAction);

        ApplyOutcomeToStore(store, cardId, outcome);
        Assert.Equal("sent-home", store.GetByCard(cardId)!.Status);
    }

    [Fact]
    public async Task Service_UnconfirmedDirty_RequiresConfirmationAndMakesNoDestructiveCall()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var gateway = new FakeGitGateway { Status = Status(dirty: true, uncommitted: 3, unpushed: 0) };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "worktree", force: false, worktree: _worktree),
            sessions, CancellationToken.None);

        Assert.True(outcome.ConfirmationRequired);
        Assert.False(outcome.WorktreeRemoved);
        Assert.False(outcome.BranchDeleted);
        Assert.Empty(gateway.RemoveCalls);
        Assert.Empty(gateway.DeleteCalls);
        Assert.NotEmpty(outcome.Warnings);
        Assert.Equal(WorkerHomeLinkAction.MarkSentHome, outcome.LinkAction);
    }

    [Fact]
    public async Task Service_ForcedDirty_ValidLinkedWorker_AllowsRemovalAndBranchDelete_RemovesLink()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var projectId = Guid.NewGuid();

        var store = NewStore();
        SeedLink(store, taskId, projectId, cardId, _worktree, "agent/task-1");

        var gateway = new FakeGitGateway
        {
            Status = Status(dirty: true, uncommitted: 3, unpushed: 2),
            RemoveResult = true,
            DeleteResult = true
        };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "all", force: true, worktree: _worktree, branch: "agent/task-1"),
            sessions, CancellationToken.None);

        Assert.False(outcome.ConfirmationRequired);
        Assert.True(outcome.WorktreeRemoved);
        Assert.True(outcome.BranchDeleted);
        Assert.Single(gateway.RemoveCalls);
        Assert.True(gateway.RemoveCalls[0].Force);
        Assert.Equal(_worktree, gateway.RemoveCalls[0].Path);
        Assert.Single(gateway.DeleteCalls);
        Assert.True(gateway.DeleteCalls[0].Force);
        Assert.Equal("agent/task-1", gateway.DeleteCalls[0].Branch);
        Assert.Contains("Force override", string.Join(" ", outcome.Warnings), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkerHomeLinkAction.Remove, outcome.LinkAction);

        ApplyOutcomeToStore(store, cardId, outcome);
        Assert.Null(store.GetByCard(cardId));
        Assert.Empty(store.All);
    }

    [Fact]
    public async Task Service_StructuralRefusal_NotLinked_MakesNoDeletionEvenWithForce()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var store = NewStore();
        SeedLink(store, Guid.NewGuid(), Guid.NewGuid(), cardId, _root, "agent/task-1");

        var gateway = new FakeGitGateway { Status = Status(isLinked: false, worktree: _root, root: _root) };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "all", force: true, worktree: _root),
            sessions, CancellationToken.None);

        Assert.False(outcome.WorktreeRemoved);
        Assert.False(outcome.BranchDeleted);
        Assert.False(outcome.ConfirmationRequired);
        Assert.NotEmpty(outcome.Warnings);
        Assert.Empty(gateway.RemoveCalls);
        Assert.Empty(gateway.DeleteCalls);
        Assert.Equal(WorkerHomeLinkAction.MarkSentHome, outcome.LinkAction);

        ApplyOutcomeToStore(store, cardId, outcome);
        Assert.NotNull(store.GetByCard(cardId));
        Assert.Equal("sent-home", store.GetByCard(cardId)!.Status);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("window_linking_workflows")]
    public async Task Service_ProtectedBranch_MakesNoDeletionEvenWithForce(string protectedBranch)
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var gateway = new FakeGitGateway { Status = Status(branch: protectedBranch) };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "all", force: true, worktree: _worktree, branch: protectedBranch),
            sessions, CancellationToken.None);

        Assert.False(outcome.WorktreeRemoved);
        Assert.False(outcome.BranchDeleted);
        Assert.Empty(gateway.RemoveCalls);
        Assert.Empty(gateway.DeleteCalls);
        Assert.NotEmpty(outcome.Warnings);
    }

    [Fact]
    public async Task Service_RepoRootMismatch_MakesNoDeletion()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var gateway = new FakeGitGateway { Status = Status(root: _otherRoot, branch: "agent/task-1") };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "worktree", force: true, worktree: _worktree),
            sessions, CancellationToken.None);

        Assert.False(outcome.WorktreeRemoved);
        Assert.Empty(gateway.RemoveCalls);
        Assert.Empty(gateway.DeleteCalls);
        Assert.NotEmpty(outcome.Warnings);
    }

    [Fact]
    public async Task Service_MissingWorktreePath_NoStatusOrRemoval_MarksSentHome()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var gateway = new FakeGitGateway { Status = Status() };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "worktree", force: false, worktree: null),
            sessions, CancellationToken.None);

        Assert.Equal(0, gateway.StatusCalls);
        Assert.Empty(gateway.RemoveCalls);
        Assert.Empty(gateway.DeleteCalls);
        Assert.False(outcome.WorktreeRemoved);
        Assert.NotEmpty(outcome.Warnings);
        Assert.Equal(WorkerHomeLinkAction.MarkSentHome, outcome.LinkAction);
    }

    [Fact]
    public async Task Service_WorktreeOnly_Clean_RemovesWorktreeButNotBranch_MarksSentHome()
    {
        var sessions = new MockAgentSessionManager();
        var cardId = Guid.NewGuid();
        var store = NewStore();
        SeedLink(store, Guid.NewGuid(), Guid.NewGuid(), cardId, _worktree, "agent/task-1");

        var gateway = new FakeGitGateway { Status = Status() };
        var service = new WorkerHomeService(gateway);

        WorkerHomeOutcome outcome = await service.SendHomeAsync(
            Request(cardId, cleanup: "worktree", force: false, worktree: _worktree),
            sessions, CancellationToken.None);

        Assert.True(outcome.WorktreeRemoved);
        Assert.False(outcome.BranchDeleted);
        Assert.Single(gateway.RemoveCalls);
        Assert.False(gateway.RemoveCalls[0].Force);
        Assert.Empty(gateway.DeleteCalls);
        Assert.Equal(WorkerHomeLinkAction.MarkSentHome, outcome.LinkAction);

        ApplyOutcomeToStore(store, cardId, outcome);
        Assert.Equal("sent-home", store.GetByCard(cardId)!.Status);
    }
}
