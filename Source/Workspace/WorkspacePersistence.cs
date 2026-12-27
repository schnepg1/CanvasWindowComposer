using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Linq;

namespace CanvasDesktop.Workspace;

internal interface IWorkspaceStore
{
    WorkspaceDocument Load(out string? warning);
    void Save(WorkspaceDocument document);
}

/// <summary>Owns load failure protection and save-on-change, independently of UI.</summary>
internal sealed class WorkspacePersistence
{
    private static readonly JsonSerializerOptions FingerprintOptions = new() { IncludeFields = true };
    private readonly IWorkspaceStore _store;
    private readonly bool _canSave;
    private readonly Action<string>? _log;
    private string? _lastSaved;
    private bool _failing;
    public WorkspaceDocument Document { get; }
    public string? LoadWarning { get; }
    public string? LastError { get; private set; }
    public bool CanSave => _canSave;
    public bool Failing => _failing;
    /// <summary>Fires only when the failing state changes, never once per attempt.</summary>
    public event Action? SaveStateChanged;

    public WorkspacePersistence(IWorkspaceStore store, Action<string>? log = null)
    {
        _store = store;
        _log = log;
        try
        {
            Document = store.Load(out var warning);
            WorkspaceCopies.Normalize(Document);
            LoadWarning = warning;
            _canSave = true;
        }
        catch (Exception ex)
        {
            Document = new();
            LastError = ex.Message;
            // A failed load must never replace the user's existing workspace.
            _canSave = false;
        }
    }

    public bool Save() => Save("change");

    public bool Save(string reason)
    {
        if (!_canSave)
        {
            // A failed load disables every write for the session; surface it once.
            Report(true);
            return false;
        }
        try
        {
            var saved = SavedState(Document);
            string current = JsonSerializer.Serialize(saved, FingerprintOptions);
            if (current != _lastSaved)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                _store.Save(saved);
                _lastSaved = current; // Advance only after a successful atomic save.
                // Phase 0 diagnostic: one line per real write, silent for no-op saves.
                long elapsedMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                _log?.Invoke($"workspace saved reason={reason} items={saved.Items.Count} zones={saved.Zones.Count} bytes={current.Length} elapsedMs={elapsedMs}");
            }
            LastError = null;
            Report(false);
            return true;
        }
        catch (Exception ex)
        {
            LastError = "Workspace could not be saved: " + ex.Message;
            Report(true);
            return false;
        }
    }

    private void Report(bool failing)
    {
        if (_failing == failing) return;
        _failing = failing;
        _log?.Invoke(failing ? "workspace save failing: " + LastError : "workspace save recovered");
        SaveStateChanged?.Invoke();
    }

    internal static WorkspaceDocument SavedState(WorkspaceDocument document)
    {
        WorkspaceCopies.Normalize(document);
        var items = document.Items.Where(i => i.Placement != WorkspacePlacement.Temporary).ToList();
        var ids = items.Select(i => i.Id).ToHashSet();
        return new WorkspaceDocument
        {
            Version = document.Version, PlacementPolicyInitialized = document.PlacementPolicyInitialized,
            InventoryOpen = document.InventoryOpen,
            InventoryHelpDismissed = document.InventoryHelpDismissed,
            PendingPlacementAdoptions = new(document.PendingPlacementAdoptions),
            TemporaryAreas = new(document.TemporaryAreas), Cameras = new(document.Cameras), Items = items,
            DismissedMissionTaskIds = new(document.DismissedMissionTaskIds),
            KanbanBoards = document.KanbanBoards.Select(KanbanRules.Clone).ToList(),
            Zones = document.Zones.Select(z => new WorkspaceZone { Id = z.Id, DesktopId = z.DesktopId,
                Name = z.Name, Color = z.Color, Bounds = z.Bounds, IsTemporaryArea = z.IsTemporaryArea, AgentTaskId = z.AgentTaskId,
                MissionPositionLocked = z.MissionPositionLocked,
                IsModularMission = z.IsModularMission,
                MissionWorkingFolder = z.MissionWorkingFolder,
                ProjectFolderPath = z.ProjectFolderPath,
                SkillIds = z.SkillIds is { Count: > 0 } ? new List<string>(z.SkillIds) : null,
                IgnoreProjectSkills = z.IgnoreProjectSkills,
                KanbanVisible = z.KanbanVisible,
                InInventory = z.InInventory,
                ItemIds = z.IsTemporaryArea ? new() : z.ItemIds.Where(ids.Contains).ToList() }).ToList()
        };
    }
}
