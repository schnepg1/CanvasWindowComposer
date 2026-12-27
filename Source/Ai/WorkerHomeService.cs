using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal enum WorkerHomeLinkAction
{
    None,
    MarkSentHome,
    Remove
}

internal sealed record WorkerHomeRequest(
    Guid CardId,
    string Cleanup,
    bool Force,
    string? WorktreePath,
    string? Branch,
    string? ZoneProjectFolder,
    string? MainRepoRoot);

internal sealed record WorkerHomeOutcome(
    Guid CardId,
    bool SessionStopped,
    string Cleanup,
    bool WorktreeRemoved,
    bool BranchDeleted,
    string? WorktreePath,
    string? Branch,
    bool ConfirmationRequired,
    IReadOnlyList<string> Warnings,
    WorkerHomeLinkAction LinkAction,
    string? LinkNote);

internal sealed record WorkerHomePreview(
    GitWorktreeStatus? Status,
    WorktreeCleanupDecision? Decision,
    string? ZoneFolder);

/// <summary>
/// The git/process boundary for worker-home cleanup. Production forwards to the static
/// <see cref="GitWorktreeHelper"/> process primitives; tests inject an in-memory fake so no real
/// git/worktree/branch operation ever runs outside a throwaway temp clone.
/// </summary>
internal interface IWorkerHomeGit
{
    GitWorktreeStatus? TryGetStatus(string worktreePath);
    bool TryRemoveWorktree(string repoRoot, string worktreePath, bool force, out string error);
    bool TryDeleteBranch(string repoRoot, string branch, bool force, out string error);
}

internal sealed class ProcessWorkerHomeGit(Func<ProcessStartInfo, Process?>? runner = null) : IWorkerHomeGit
{
    private readonly Func<ProcessStartInfo, Process?>? _runner = runner;

    public GitWorktreeStatus? TryGetStatus(string worktreePath) =>
        GitWorktreeHelper.TryGetStatus(worktreePath, _runner);

    public bool TryRemoveWorktree(string repoRoot, string worktreePath, bool force, out string error) =>
        GitWorktreeHelper.TryRemoveWorktree(repoRoot, worktreePath, force, out error, _runner);

    public bool TryDeleteBranch(string repoRoot, string branch, bool force, out string error) =>
        GitWorktreeHelper.TryDeleteBranch(repoRoot, branch, force, out error, _runner);
}

/// <summary>
/// Headless send-worker-home orchestration: live session stop, worktree status, the pure safety
/// planner, and approved git removal. It never touches WPF/WinForms or the sidecar store directly;
/// the CLI host/UI owner marshal link updates back onto the UI thread. All blocking process/RPC waits
/// are expected to run off the UI thread.
/// </summary>
internal sealed class WorkerHomeService(IWorkerHomeGit? git = null)
{
    private readonly IWorkerHomeGit _git = git ?? new ProcessWorkerHomeGit();

    public static IReadOnlySet<string> ResolveProtectedBranches(string? zoneFolder)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(zoneFolder))
            return set;

        GitWorktreeInfo info = GitWorktreeHelper.GetWorktreeInfo(zoneFolder);
        if (info is { IsGitRepo: true, BranchName: { Length: > 0 } branch })
            set.Add(branch);
        return set;
    }

    /// <summary>Read-only status + broadest-mode decision used to populate the UI choice dialog before execution.</summary>
    public WorkerHomePreview Preview(string worktreePath, string? zoneFolder)
    {
        GitWorktreeStatus? status = null;
        try
        {
            status = _git.TryGetStatus(worktreePath);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or OperationCanceledException)
        {
            status = null;
        }

        WorktreeCleanupDecision? decision = null;
        if (!string.IsNullOrWhiteSpace(worktreePath))
        {
            IReadOnlySet<string> protectedBranches = ResolveProtectedBranches(zoneFolder);
            decision = WorktreeCleanupPlanner.Plan(
                WorkerHomeCleanup.WorktreeAndBranch, status, force: false,
                protectedBranches, zoneFolder, zoneFolder);
        }

        return new WorkerHomePreview(status, decision, zoneFolder);
    }

    public async Task<WorkerHomeOutcome> SendHomeAsync(
        WorkerHomeRequest request,
        IAgentSessionManager sessions,
        CancellationToken cancellation)
    {
        var warnings = new List<string>();
        bool sessionStopped = await StopSessionAsync(request.CardId, sessions, warnings, cancellation).ConfigureAwait(false);

        WorkerHomeCleanup mode = ParseMode(request.Cleanup);
        string cleanupString = ModeToString(mode);
        IReadOnlySet<string> protectedBranches = ResolveProtectedBranches(request.ZoneProjectFolder);

        bool worktreeRemoved = false;
        bool branchDeleted = false;
        bool confirmationRequired = false;
        var linkAction = WorkerHomeLinkAction.MarkSentHome;
        string? note = "Worker sent home; agent session stopped.";

        if (mode == WorkerHomeCleanup.Keep)
        {
            // Session stop only; no file or branch deletion.
        }
        else if (string.IsNullOrWhiteSpace(request.WorktreePath))
        {
            warnings.Add("No linked worktree is recorded for this card; the agent session was stopped but there is no worktree or branch to clean.");
        }
        else
        {
            GitWorktreeStatus? status = null;
            try
            {
                status = _git.TryGetStatus(request.WorktreePath);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or OperationCanceledException)
            {
                warnings.Add("The worktree status could not be read: " + ex.Message);
            }

            WorktreeCleanupDecision decision = WorktreeCleanupPlanner.Plan(
                mode, status, request.Force, protectedBranches,
                request.MainRepoRoot ?? request.ZoneProjectFolder,
                request.ZoneProjectFolder);

            warnings.AddRange(decision.Warnings);

            if (decision.ConfirmationRequired)
            {
                confirmationRequired = true;
                note = "Worker sent home; cleanup awaits explicit confirmation (--force).";
            }
            else if (!decision.AllowRemove)
            {
                // Structural hard refusal. Force cannot override; nothing was removed.
                note = "Worker sent home; worktree cleanup was refused by a safety protection.";
            }
            else
            {
                string repoRoot = status?.RepoRoot
                    ?? request.MainRepoRoot
                    ?? request.ZoneProjectFolder
                    ?? string.Empty;

                bool removed = _git.TryRemoveWorktree(
                    repoRoot, request.WorktreePath!, request.Force, out string removeError);

                if (removed)
                {
                    worktreeRemoved = true;

                    if (mode == WorkerHomeCleanup.WorktreeAndBranch
                        && decision.AllowBranchDelete
                        && !string.IsNullOrWhiteSpace(request.Branch))
                    {
                        bool deleted = _git.TryDeleteBranch(
                            repoRoot, request.Branch!, request.Force, out string branchError);
                        if (deleted)
                        {
                            branchDeleted = true;
                        }
                        else
                        {
                            warnings.Add("The worktree was removed, but the branch was not deleted: " + branchError);
                        }
                    }
                }
                else
                {
                    warnings.Add("The worktree could not be removed: " + removeError);
                }

                if (mode == WorkerHomeCleanup.WorktreeAndBranch && worktreeRemoved && branchDeleted)
                {
                    // Worktree and branch are both gone; the sidecar binding is no longer actionable.
                    linkAction = WorkerHomeLinkAction.Remove;
                    note = "Worker sent home; worktree and branch removed.";
                }
                else
                {
                    note = worktreeRemoved
                        ? "Worker sent home; worktree removed." + (branchDeleted ? " Branch deleted." : string.Empty)
                        : "Worker sent home; agent session stopped; worktree cleanup did not complete.";
                }
            }
        }

        return new WorkerHomeOutcome(
            request.CardId,
            sessionStopped,
            cleanupString,
            worktreeRemoved,
            branchDeleted,
            request.WorktreePath,
            request.Branch,
            confirmationRequired,
            warnings,
            linkAction,
            note);
    }

    private static async Task<bool> StopSessionAsync(
        Guid cardId, IAgentSessionManager sessions, List<string> warnings, CancellationToken cancellation)
    {
        try
        {
            HerdrSessions.Terminal? terminal = await sessions.Find(cardId, cancellation).ConfigureAwait(false);
            if (terminal is { IsLive: true })
            {
                await sessions.StopAgent(cardId, cancellation).ConfigureAwait(false);
                return true;
            }
        }
        catch (Exception ex) when (ex is HerdrException or IOException or TimeoutException or OperationCanceledException)
        {
            warnings.Add("The live agent session could not be stopped: " + ex.Message);
        }
        return false;
    }

    private static WorkerHomeCleanup ParseMode(string? cleanup)
    {
        string mode = string.IsNullOrWhiteSpace(cleanup) ? "keep" : cleanup.Trim().ToLowerInvariant();
        return mode switch
        {
            "worktree" => WorkerHomeCleanup.WorktreeOnly,
            "all" => WorkerHomeCleanup.WorktreeAndBranch,
            _ => WorkerHomeCleanup.Keep
        };
    }

    private static string ModeToString(WorkerHomeCleanup mode) => mode switch
    {
        WorkerHomeCleanup.WorktreeOnly => "worktree",
        WorkerHomeCleanup.WorktreeAndBranch => "all",
        _ => "keep"
    };
}
