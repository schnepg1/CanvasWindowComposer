using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class WorkspaceAutosaveTests
{
    private static WorkspaceDocument Document() => new()
    {
        Items = new()
        {
            new WorkspaceItem
            {
                Title = "Editor", ExecutablePath = @"C:\Apps\Editor.exe",
                Bounds = new WorldRect { X = 100, Y = 200, W = 800, H = 600 }
            }
        }
    };

    [Fact]
    public void SaveFailureReportsOnceAndClearsOnRecovery()
    {
        var store = new MemoryWorkspaceStore { Document = Document() };
        var persistence = new WorkspacePersistence(store);
        var transitions = new List<string>();
        persistence.SaveStateChanged += () => transitions.Add(persistence.Failing ? "failed" : "recovered");

        Assert.True(persistence.Save());
        Assert.False(persistence.Failing);
        Assert.Empty(transitions);

        // A changed document is required: an unchanged one is skipped before the store.
        persistence.Document.Items[0].Title = "Changed";
        store.SaveError = new IOException("Disk full");
        Assert.False(persistence.Save("test"));
        Assert.True(persistence.Failing);
        Assert.Equal(new[] { "failed" }, transitions);

        // A second failed attempt is the same episode and must not report again.
        Assert.False(persistence.Save("test"));
        Assert.Equal(new[] { "failed" }, transitions);

        store.SaveError = null;
        Assert.True(persistence.Save("test"));
        Assert.False(persistence.Failing);
        Assert.Equal(new[] { "failed", "recovered" }, transitions);
    }

    [Fact]
    public void FailedLoadDisablesAutosaveAndReportsItOnce()
    {
        var store = new MemoryWorkspaceStore { Document = Document(), LoadError = new IOException("Unreadable") };
        var persistence = new WorkspacePersistence(store);
        Assert.False(persistence.CanSave);

        int reports = 0;
        persistence.SaveStateChanged += () => reports++;

        Assert.False(persistence.Save());
        Assert.False(persistence.Save());
        Assert.Equal(1, reports);
        Assert.True(persistence.Failing);

        // A failed load must still never write over the user's existing files.
        Assert.Equal(0, store.Saves);
        Assert.Equal("Unreadable", persistence.LastError);
    }

    [Fact]
    public void WorkspaceServiceSurfacesAutosaveFailureThroughManualSave()
    {
        using var rig = new WorkspaceHarness();
        rig.Workspace.Start();
        Assert.False(rig.Workspace.AutosaveFailing);

        int reports = 0;
        rig.Workspace.SaveStateChanged += () => reports++;

        rig.Workspace.Document.InventoryHelpDismissed = true;
        rig.Store.SaveError = new IOException("Disk full");
        Assert.False(rig.Workspace.SaveNow());
        Assert.True(rig.Workspace.AutosaveFailing);
        Assert.Equal(1, reports);

        rig.Store.SaveError = null;
        Assert.True(rig.Workspace.SaveNow());
        Assert.False(rig.Workspace.AutosaveFailing);
        Assert.Equal(2, reports);
    }
}
