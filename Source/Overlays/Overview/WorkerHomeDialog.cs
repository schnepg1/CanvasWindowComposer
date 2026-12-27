using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

internal enum WorkerHomeDialogMode
{
    Cancel,
    Keep,
    WorktreeOnly,
    WorktreeAndBranch
}

internal sealed record WorkerHomeDialogChoice(WorkerHomeDialogMode Mode, bool Force);

/// <summary>
/// Thin modal choice view over the headless send-home planner. It shows the worktree/branch and the
/// planner's warnings and collects keep / worktree-only / worktree+branch plus an explicit force.
/// It contains no safety or git logic. Shown only from the agent-card menu, so it is a Desktop
/// surface and is not exercised by the fast headless test gate.
/// </summary>
internal static class WorkerHomeDialog
{
    public static WorkerHomeDialogChoice Show(string worktreePath, string? branch, string warnings, bool canForce)
    {
        using var form = new Form
        {
            Text = "Send worker home",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(560, 300)
        };

        var pathLabel = new Label
        {
            Left = 12,
            Top = 10,
            Width = 536,
            Height = 34,
            Text = $"Worktree: {worktreePath}\nBranch: {branch ?? "(unknown)"}"
        };

        var warningBox = new TextBox
        {
            Left = 12,
            Top = 50,
            Width = 536,
            Height = 130,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Text = warnings
        };

        var forceCheck = new CheckBox
        {
            Left = 12,
            Top = 188,
            Width = 536,
            Height = 24,
            Text = "Force: discard uncommitted/unpushed changes (never bypasses structural protections).",
            Enabled = canForce,
            Checked = false
        };

        var keepButton = new Button { Text = "Keep (stop only)", Left = 12, Top = 252, Width = 128, Height = 32 };
        var worktreeButton = new Button { Text = "Remove worktree", Left = 148, Top = 252, Width = 128, Height = 32 };
        var allButton = new Button { Text = "Worktree + branch", Left = 284, Top = 252, Width = 140, Height = 32 };
        var cancelButton = new Button
        {
            Text = "Cancel",
            Left = 468,
            Top = 252,
            Width = 80,
            Height = 32,
            DialogResult = DialogResult.Cancel
        };

        var choice = new WorkerHomeDialogChoice(WorkerHomeDialogMode.Cancel, false);

        void Choose(WorkerHomeDialogMode mode)
        {
            choice = new WorkerHomeDialogChoice(mode, forceCheck.Checked);
            form.DialogResult = DialogResult.OK;
            form.Close();
        }

        keepButton.Click += (_, _) => Choose(WorkerHomeDialogMode.Keep);
        worktreeButton.Click += (_, _) => Choose(WorkerHomeDialogMode.WorktreeOnly);
        allButton.Click += (_, _) => Choose(WorkerHomeDialogMode.WorktreeAndBranch);

        form.Controls.AddRange(new Control[]
        {
            pathLabel, warningBox, forceCheck,
            keepButton, worktreeButton, allButton, cancelButton
        });
        form.CancelButton = cancelButton;

        form.ShowDialog();
        return choice;
    }
}
