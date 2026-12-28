using System;
using System.Collections.Generic;

namespace CanvasDesktop.Agent;

internal enum WorkerHomeCleanup
{
    Keep,
    WorktreeOnly,
    WorktreeAndBranch
}

internal sealed record WorktreeCleanupDecision(
    WorkerHomeCleanup Mode,
    bool ConfirmationRequired,
    bool AllowRemove,
    bool AllowBranchDelete,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Headless, IO-free safety decision for "send worker home" cleanup. Structural protections
/// (linked-worktree identity, repository-root/zone match, main-checkout guard, protected branches)
/// are hard refusals that <c>--force</c> can never override. The dirty/unpushed confirmation gate is
/// the only thing explicit force (or a confirmed dialog choice) bypasses.
/// </summary>
internal static class WorktreeCleanupPlanner
{
    public static readonly IReadOnlySet<string> BaselineProtectedBranches =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "main", "window_linking_workflows" };

    public static WorktreeCleanupDecision Plan(
        WorkerHomeCleanup mode,
        GitWorktreeStatus? status,
        bool force,
        IReadOnlySet<string> protectedBranches,
        string? mainRepoRoot,
        string? zoneProjectFolder)
    {
        var warnings = new List<string>();

        // Default: stop the session only. No file or branch deletion, no confirmation.
        if (mode == WorkerHomeCleanup.Keep)
            return new WorktreeCleanupDecision(mode, false, false, false, warnings);

        // ---- Structural protections: hard refusals, force cannot override. ----
        var structural = new List<string>();

        if (status is null)
        {
            structural.Add("The linked worktree could not be inspected, so its safety cannot be verified; no worktree or branch was removed.");
        }
        else
        {
            if (!status.IsLinkedWorktree)
            {
                structural.Add("The target is not a linked agent worktree (it is the main checkout or an ordinary folder); refusing to remove it.");
            }

            string? repoRootNorm = ZoneProjectFolder.NormalizeOrNull(status.RepoRoot);
            string? zoneNorm = ZoneProjectFolder.NormalizeOrNull(zoneProjectFolder);
            if (repoRootNorm is null || zoneNorm is null ||
                !string.Equals(repoRootNorm, zoneNorm, StringComparison.OrdinalIgnoreCase))
            {
                structural.Add("The worktree's repository root does not match the project zone folder; refusing to remove a worktree that belongs to a different repository.");
            }

            string? worktreeNorm = ZoneProjectFolder.NormalizeOrNull(status.WorktreePath);
            string? mainRootNorm = ZoneProjectFolder.NormalizeOrNull(mainRepoRoot);
            if (worktreeNorm is not null && mainRootNorm is not null &&
                string.Equals(worktreeNorm, mainRootNorm, StringComparison.OrdinalIgnoreCase))
            {
                structural.Add("The worktree path resolves to the main repository root; refusing to remove the primary checkout.");
            }

            if (worktreeNorm is not null && zoneNorm is not null &&
                string.Equals(worktreeNorm, zoneNorm, StringComparison.OrdinalIgnoreCase))
            {
                structural.Add("The target path is the project folder itself rather than a linked worktree; refusing to remove it.");
            }

            var protectedSet = new HashSet<string>(BaselineProtectedBranches, StringComparer.OrdinalIgnoreCase);
            if (protectedBranches is not null)
            {
                foreach (string branch in protectedBranches)
                {
                    if (!string.IsNullOrWhiteSpace(branch))
                        protectedSet.Add(branch.Trim());
                }
            }

            if (!string.IsNullOrWhiteSpace(status.Branch) && protectedSet.Contains(status.Branch.Trim()))
            {
                structural.Add($"The branch '{status.Branch}' is a protected integration branch; its worktree and branch cannot be removed by send-worker-home.");
            }
        }

        if (structural.Count > 0)
        {
            // ConfirmationRequired is false: re-invoking with --force cannot bypass a structural block.
            return new WorktreeCleanupDecision(mode, false, false, false, structural);
        }

        // ---- Confirmation gate: dirty or unpushed work needs explicit force/confirmation. ----
        bool dirty = status!.IsDirty || status.UncommittedCount > 0;
        bool unpushed = status.UnpushedCommitCount is int unpushedCount && unpushedCount > 0;

        if ((dirty || unpushed) && !force)
        {
            if (dirty)
                warnings.Add($"The worktree has {status.UncommittedCount} uncommitted change(s). Removing it discards uncommitted work.");
            if (unpushed)
                warnings.Add($"The worktree branch has {status.UnpushedCommitCount} unpushed commit(s). Removing it may discard commits not on the remote.");
            warnings.Add("Re-run with --force (or confirm in the dialog) to override this safety check.");
            return new WorktreeCleanupDecision(mode, true, false, false, warnings);
        }

        if (force && (dirty || unpushed))
        {
            warnings.Add("Force override: the uncommitted/unpushed safety gate was explicitly bypassed. Structural protections still apply.");
        }

        bool allowRemove = true;
        bool allowBranchDelete = mode == WorkerHomeCleanup.WorktreeAndBranch;
        return new WorktreeCleanupDecision(mode, false, allowRemove, allowBranchDelete, warnings);
    }
}
