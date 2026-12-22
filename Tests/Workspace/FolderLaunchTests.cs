using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class FolderLaunchTests
{
    private const string ExplorerExe = @"C:\Windows\explorer.exe";
    private const string RustyExe = @"C:\Users\ESCEHA\AppData\Local\rustyfiles\current\rustyfiles.exe";
    private const string Folder = @"G:\Coding\Projects\Canvas\CanvasWindowComposer";

    private static WorkspaceItem FolderItem() => new()
    {
        Title = "CanvasWindowComposer - Datei-Explorer",
        ExecutablePath = ExplorerExe,
        Target = Folder,
        IsFolder = true,
        Placement = WorkspacePlacement.Deliberate,
        Bounds = new WorldRect { X = 5000, Y = 7000, W = 800, H = 600 }
    };

    private static WorkspaceDocument Document(WorkspaceItem item) => new()
    {
        PlacementPolicyInitialized = true, Items = new() { item }
    };

    [Fact]
    public void OpeningAFolderPlaceholderMatchesTheNewExplorerWindow()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = ExplorerExe;
        rig.Workspace.Start();
        rig.Workspace.Open(item.Id);
        var handle = (IntPtr)42;
        rig.Api.AddWindow(handle, 10, 20, 800, 600, title: "CanvasWindowComposer - Datei-Explorer");
        rig.Identity.Folders[handle] = Folder;
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.True(rig.Workspace.IsOpen(item));
    }

    [Fact]
    public void OpeningAFolderPlaceholderMatchesAfterTheFolderSnapshotArrives()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = ExplorerExe;
        rig.Workspace.Start();
        rig.Workspace.Open(item.Id);
        var handle = (IntPtr)42;
        rig.Api.AddWindow(handle, 10, 20, 800, 600, title: "CanvasWindowComposer - Datei-Explorer");
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.False(rig.Workspace.IsOpen(item));
        rig.Identity.Folders[handle] = Folder;
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.True(rig.Workspace.IsOpen(item));
    }

    [Fact]
    public void OpeningAFolderPlaceholderMatchesAfterASlowFolderSnapshot()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = ExplorerExe;
        rig.Workspace.Start();
        rig.Workspace.Open(item.Id);
        var handle = (IntPtr)42;
        rig.Api.AddWindow(handle, 10, 20, 800, 600, title: "CanvasWindowComposer - Datei-Explorer");
        for (int i = 0; i < 6; i++)
        {
            rig.Clock.Advance(2000);
            rig.Workspace.Tick();
        }
        rig.Identity.Folders[handle] = Folder;
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.True(rig.Workspace.IsOpen(item));
    }

    [Fact]
    public void AFolderWindowWaitingForItsFolderIsALinkCandidate()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = ExplorerExe;
        rig.Workspace.Start();
        rig.Workspace.Open(item.Id);
        var handle = (IntPtr)42;
        rig.Api.AddWindow(handle, 10, 20, 800, 600, title: "CanvasWindowComposer - Datei-Explorer");
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.Single(rig.Workspace.LinkCandidates(item.Id));
    }

    [Fact]
    public void OpeningAFolderPlaceholderMatchesTheDefaultFolderHandlerWindow()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = RustyExe;
        rig.Identity.DefaultFolderHandler = RustyExe;
        rig.Workspace.Start();
        rig.Workspace.Open(item.Id);
        var handle = (IntPtr)42;
        rig.Api.AddWindow(handle, 10, 20, 800, 600, title: "CanvasWindowComposer - rustyfiles");
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.True(rig.Workspace.IsOpen(item));
        Assert.Equal(RustyExe, item.ExecutablePath);
    }

    [Fact]
    public void AnExistingDefaultFolderHandlerWindowMatchesWhenItNavigatesToTheFolder()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = RustyExe;
        rig.Identity.DefaultFolderHandler = RustyExe;
        rig.Workspace.Start();
        var handle = (IntPtr)42;
        rig.Api.AddWindow(handle, 10, 20, 800, 600, title: "Startseite - rustyfiles");
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.False(rig.Workspace.IsOpen(item));
        rig.Workspace.Open(item.Id);
        rig.Api.Windows[handle].Title = "CanvasWindowComposer - rustyfiles";
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.True(rig.Workspace.IsOpen(item));
        Assert.Equal(RustyExe, item.ExecutablePath);
    }

    [Fact]
    public void ADefaultFolderHandlerWindowIsALinkCandidate()
    {
        var item = FolderItem();
        using var rig = new WorkspaceHarness(Document(item));
        rig.Identity.Exe = ExplorerExe;
        rig.Identity.DefaultFolderHandler = RustyExe;
        rig.Workspace.Start();
        var explorer = (IntPtr)41;
        rig.Api.AddWindow(explorer, 10, 20, 800, 600, title: "CanvasWindowComposer - Datei-Explorer");
        rig.Identity.Folders[explorer] = Folder;
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        Assert.True(rig.Workspace.IsOpen(item));
        var rusty = (IntPtr)42;
        rig.Api.AddWindow(rusty, 30, 40, 800, 600, pid: 7, title: "CanvasWindowComposer - rustyfiles");
        rig.Identity.Executables[7] = RustyExe;
        rig.Clock.Advance(2000);
        rig.Workspace.Tick();
        var candidates = rig.Workspace.LinkCandidates(item.Id);
        Assert.Contains(candidates, c => c.Description.Contains("rustyfiles"));
    }
}
