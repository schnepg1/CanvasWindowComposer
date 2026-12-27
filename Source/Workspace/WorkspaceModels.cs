using System;
using System.Collections.Generic;

namespace CanvasDesktop.Workspace;

internal enum WorkspacePlacement { Deliberate, Temporary }

// Persisted data only: no HWNDs, UI objects, or matching/storage behaviour.
internal sealed class WorkspaceItem
{
    public WorkspacePlacement Placement { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    // Empty means an independent legacy place, even if another place has the same target.
    public Guid CopyGroupId { get; set; }
    public bool IsMainCopy { get; set; } = true;
    public Guid DesktopId { get; set; }
    public string Title { get; set; } = "";
    public string Name { get; set; } = ""; // Optional user label; never overwritten by a changing window title.
    public string ExecutablePath { get; set; } = "";
    public string LaunchExecutablePath { get; set; } = ""; // Optional launcher; ExecutablePath remains the window identity.
    public string Target { get; set; } = "";
    public bool AutoDetectedTarget { get; set; } // Manual choices (including older saved targets) take precedence.
    public string ChromeProfilePath { get; set; } = "";
    public bool CaptureChromeProfile { get; set; } = true;
    public WebResource? WebResource { get; set; }
    public bool IsFolder { get; set; }
    public bool OpenOnStartup { get; set; }
    public bool ExcludeFromAutomaticMinimization { get; set; }
    public WorldRect Bounds { get; set; }
}

internal sealed class WorkspaceCamera
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Zoom { get; set; } = 1;
}

internal sealed class WorkspaceDocument
{
    public int Version { get; set; } = WorkspaceStore.CurrentVersion;
    public bool PlacementPolicyInitialized { get; set; }
    public bool InventoryOpen { get; set; }
    public bool InventoryHelpDismissed { get; set; }
    public List<WorkspacePlacementAdoption> PendingPlacementAdoptions { get; set; } = new();
    public Dictionary<Guid, WorkspaceTemporaryArea> TemporaryAreas { get; set; } = new();
    public List<WorkspaceItem> Items { get; set; } = new();
    public Dictionary<Guid, WorkspaceCamera> Cameras { get; set; } = new();
    public List<WorkspaceZone> Zones { get; set; } = new();
    public List<KanbanBoard> KanbanBoards { get; set; } = new();
    public List<string> DismissedMissionTaskIds { get; set; } = new();
}

// Short-lived upgrade checkpoint, not a saved place or a native-action capability.
// Revalidate PID and process start time before using an outstanding boundary identity.
internal sealed record WorkspacePlacementAdoption(long Handle, uint ProcessId, long ProcessStartedAtUtcTicks)
{
    public WorkspaceWindowIdentity ToIdentity() => new(new IntPtr(Handle), ProcessId, ProcessStartedAtUtcTicks);
}

// Compatibility with the original anchor-only format; migrated to a saved zone.
internal sealed class WorkspaceTemporaryArea
{
    public double X { get; set; }
    public double Y { get; set; }
}

internal static class WorkspaceGeometry
{
    public static bool ValidBounds(WorldRect b) =>
        double.IsFinite(b.X) && double.IsFinite(b.Y) && Math.Abs(b.X) < 10000000 && Math.Abs(b.Y) < 10000000
        && double.IsFinite(b.W) && double.IsFinite(b.H) && b.W >= 1 && b.H >= 1 && b.W <= 32000 && b.H <= 32000;
}

internal sealed class WorkspaceZone
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectFolderPath { get; set; }
    public string AgentTaskId { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsMission => !string.IsNullOrEmpty(AgentTaskId);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsModularMission { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool MissionPositionLocked { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MissionWorkingFolder { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SkillIds { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreProjectSkills { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool KanbanVisible { get; set; }
    public bool IsTemporaryArea { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool InInventory { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DesktopId { get; set; }
    public string Name { get; set; } = "Project area";
    public string Color { get; set; } = "#60A5FA";
    public WorldRect Bounds { get; set; }
    public List<Guid> ItemIds { get; set; } = new();
}
