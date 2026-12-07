using System;
using System.Windows.Forms;

namespace CanvasDesktop.Hosting;

internal static class WorkspaceDialogs
{
    public static void NamePlace(IWin32Window owner, IWorkspaceCommands workspace, Guid id)
        => WorkspaceInteractionDialogs.NamePlace(owner.Handle, workspace, id);

    public static void LinkWindow(IWin32Window owner, IWorkspaceCommands workspace, Guid id)
        => WorkspaceInteractionDialogs.LinkWindow(owner.Handle, workspace, id);

    public static void ChooseLaunchExecutable(IWin32Window owner, IWorkspaceCommands workspace, Guid id)
    {
        using var dialog = new OpenFileDialog { Title = "Choose application to launch", Filter = "Applications (*.exe)|*.exe" };
        if (dialog.ShowDialog(owner) == DialogResult.OK) workspace.SetLaunchExecutable(id, dialog.FileName);
    }

    public static void ChooseTarget(IWin32Window owner, IWorkspaceCommands workspace, Guid id, bool folder)
    {
        if (folder)
        {
            using var dialog = new FolderBrowserDialog { Description = "Folder to reopen for this saved window" };
            if (dialog.ShowDialog(owner) == DialogResult.OK) workspace.SetTarget(id, dialog.SelectedPath, true);
        }
        else
        {
            using var dialog = new OpenFileDialog { Title = "File to open with this saved application" };
            if (dialog.ShowDialog(owner) == DialogResult.OK) workspace.SetTarget(id, dialog.FileName, false);
        }
    }

    public static bool ChooseProjectFolder(IWin32Window? owner, WorkspaceService workspace, Guid id,
        Action<string>? report = null, Func<string?, string?>? folderPicker = null, System.Windows.Window? wpfOwner = null)
    {
        var zone = System.Linq.Enumerable.FirstOrDefault(workspace.Zones.Items, z => z.Id == id);
        string? initialDirectory = zone?.ProjectFolderPath is { } p && System.IO.Directory.Exists(p) ? p : null;
        string? selectedFolder;
        if (folderPicker != null)
        {
            selectedFolder = folderPicker(initialDirectory);
        }
        else
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Choose project folder" };
            if (initialDirectory != null) picker.InitialDirectory = initialDirectory;
            if (wpfOwner != null)
            {
                if (picker.ShowDialog(wpfOwner) != true) return false;
            }
            else
            {
                if (picker.ShowDialog() != true) return false;
            }
            selectedFolder = picker.FolderName;
        }

        if (string.IsNullOrWhiteSpace(selectedFolder)) return false;
        bool saved = workspace.SetProjectFolder(id, selectedFolder);
        report?.Invoke(saved ? "Project folder saved. Its placeholder can be moved freely."
            : workspace.Status ?? "The project folder could not be saved.");
        return saved;
    }
}
