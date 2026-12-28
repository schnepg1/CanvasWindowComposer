using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    /// <summary>
    /// Agent-card menu entry point for "Send worker home…". Resolves the sidecar link/worktree,
    /// previews the headless planner warnings in a thin choice dialog, then runs the same host
    /// orchestration as the CLI and reuses the existing runtime/overlay teardown. All safety and git
    /// logic stays in <see cref="WorkerHomeService"/> / <see cref="WorktreeCleanupPlanner"/>.
    /// </summary>
    internal async Task SendWorkerHomeFromMenuAsync(MissionAgentCard card)
    {
        if (_disposed)
            return;

        Guid cardId = card.Id;
        KanbanAgentLink? link = KanbanLinks.GetByCard(cardId);
        string? worktree = link?.WorktreePath;

        // No linked worktree: stop the live session and run the existing UI/runtime teardown only.
        if (string.IsNullOrWhiteSpace(worktree))
        {
            StopAgentSession(card);
            return;
        }

        Guid projectId = link?.ProjectId ?? Guid.Empty;
        string? zoneFolder = ResolveKanbanZoneFolder(projectId);

        var service = new WorkerHomeService();
        WorkerHomePreview preview = await Task
            .Run(() => service.Preview(worktree, zoneFolder))
            .ConfigureAwait(true);

        string warnings;
        bool canForce;
        if (preview.Decision is { } decision && decision.Warnings.Count > 0)
        {
            warnings = string.Join(Environment.NewLine, decision.Warnings);
            bool risky = preview.Status is { IsDirty: true }
                || preview.Status is { UnpushedCommitCount: > 0 };
            canForce = decision.ConfirmationRequired || risky;
        }
        else if (preview.Status is null)
        {
            warnings = "The worktree status could not be inspected. Cleanup will be refused until git can read it.";
            canForce = false;
        }
        else
        {
            warnings = "No uncommitted or unpushed changes were detected by the safety check.";
            canForce = false;
        }

        WorkerHomeDialogChoice choice = WorkerHomeDialog.Show(worktree, link?.Branch, warnings, canForce);
        if (choice.Mode == WorkerHomeDialogMode.Cancel)
            return;

        string cleanup = choice.Mode switch
        {
            WorkerHomeDialogMode.Keep => "keep",
            WorkerHomeDialogMode.WorktreeOnly => "worktree",
            WorkerHomeDialogMode.WorktreeAndBranch => "all",
            _ => "keep"
        };

        try
        {
            var host = new OverviewAgentCliHost(this);
            var args = new CliKanbanSendHomeArgs(cardId.ToString(), cleanup, choice.Force);
            CliKanbanSendHomeResult result = await host
                .KanbanSendHomeAsync(args, CancellationToken.None)
                .ConfigureAwait(true);

            if (result.ConfirmationRequired)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine, result.Warnings),
                    "Send worker home — confirmation required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else if (result.Warnings.Count > 0)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine, result.Warnings),
                    "Send worker home",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            MessageBox.Show(ex.Message, "Send worker home", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // Existing runtime/overlay/mission teardown; the underlying herdr session kill is idempotent.
        StopAgentSession(card);
    }
}
