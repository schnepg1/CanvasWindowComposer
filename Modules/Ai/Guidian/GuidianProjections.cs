using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop.Ai.Guidian;

public sealed record GuidianAccount(string UserId, string? Email, string? SubscriptionTier, string? SubscriptionStatus)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Email) ? UserId : Email!;
}

public sealed record GuidianRoadmap(string Id, string Title)
{
    public override string ToString() => Title;
}

public sealed record GuidianMilestone(string Id, string Title, bool IsAiFocus, double Position,
    IReadOnlyList<GuidianSubtask> Subtasks)
{
    public override string ToString() => Title;
}

public sealed record GuidianSubtask(string Id, string Title, double Position, bool IsComplete)
{
    public override string ToString() => Title;
}

public enum GuidianFocusKind
{
    Subtask,
    Milestone
}

/// <summary>The server-designated focus: the AI-focus milestone's next open subtask, or the milestone itself.</summary>
public sealed record GuidianFocus(string Title, GuidianFocusKind Kind, string MilestoneTitle, string RoadmapTitle,
    string? RoadmapId = null, string? MilestoneId = null, string? SubtaskId = null,
    int? CompletedSubtasks = null, int? TotalSubtasks = null)
{
    public override string ToString() => Title;
}

/// <summary>
/// Defensive readers for Guidian tool payloads. Field names may drift, so lookups are
/// case-insensitive, ignore separators and accept common aliases; unknown shapes are skipped
/// rather than guessed.
/// </summary>
public static class GuidianProjections
{
    private static readonly string[] AccountEnvelopes = ["account", "profile", "user"];
    private static readonly string[] RoadmapArrays = ["roadmaps", "items", "roadmapsList"];
    private static readonly string[] MilestoneArrays = ["milestones", "items", "milestoneList"];
    private static readonly string[] SubtaskArrays = ["subtasks", "subTasks", "tasks", "items", "steps"];
    private static readonly string[] CompleteBooleans = ["completed", "isCompleted", "done", "isDone", "finished", "isFinished"];
    private static readonly string[] StatusNames = ["status", "state", "progress"];
    private static readonly string[] CompleteStatuses = ["done", "complete", "completed", "closed", "finished", "cancelled", "canceled"];
    private static readonly string[] CompletionDates = ["completedAt", "finishedAt", "closedAt"];

    public static GuidianAccount ParseAccount(JsonElement root)
    {
        JsonElement account = FindObject(root, AccountEnvelopes) ?? root;
        string userId = FindString(account, "userId", "user_id", "id", "accountId") ?? string.Empty;
        if (userId.Length == 0)
            throw new AiConnectionException("Guidian did not return an account id. Reconnect Guidian.");
        return new GuidianAccount(userId,
            FindString(account, "email", "emailAddress"),
            FindString(account, "subscriptionTier", "tier", "plan"),
            FindString(account, "subscriptionStatus", "status"));
    }

    public static IReadOnlyList<GuidianRoadmap> ParseRoadmaps(JsonElement root)
    {
        JsonElement? array = FindArray(root, RoadmapArrays);
        if (array == null) return [];
        var roadmaps = new List<GuidianRoadmap>();
        foreach (JsonElement item in array.Value.EnumerateArray())
        {
            string id = FindId(item, "id", "roadmapId", "_id") ?? string.Empty;
            if (id.Length == 0) continue;
            roadmaps.Add(new GuidianRoadmap(id, FindString(item, "name", "title", "label") ?? "Roadmap"));
        }
        return roadmaps;
    }

    public static IReadOnlyList<GuidianMilestone> ParseMilestones(JsonElement root)
    {
        JsonElement owner = FindObject(root, "roadmap") ?? root;
        JsonElement? array = FindArray(owner, MilestoneArrays) ?? FindArray(root, MilestoneArrays);
        if (array == null) return [];
        var milestones = new List<GuidianMilestone>();
        foreach (JsonElement item in array.Value.EnumerateArray())
        {
            string id = FindId(item, "id", "milestoneId", "_id") ?? string.Empty;
            if (id.Length == 0) continue;
            milestones.Add(new GuidianMilestone(
                id,
                FindString(item, "title", "name", "label") ?? "Milestone",
                FindBoolean(item, "aiFocus", "isAiFocus", "focused") ?? false,
                FindNumber(item, "position", "order", "index") ?? 0,
                ParseSubtasks(item, milestoneId: null)));
        }
        return milestones;
    }

    /// <summary>Reads subtasks from a milestone, or the roadmap-level list filtered by milestone id.</summary>
    public static IReadOnlyList<GuidianSubtask> ParseSubtasks(JsonElement owner, string? milestoneId)
    {
        JsonElement? array = FindArray(owner, SubtaskArrays);
        if (array == null) return [];
        var subtasks = new List<GuidianSubtask>();
        foreach (JsonElement item in array.Value.EnumerateArray())
        {
            string id = FindId(item, "id", "subtaskId", "taskId", "_id") ?? string.Empty;
            if (id.Length == 0) continue;
            if (milestoneId != null)
            {
                string? parent = FindId(item, "milestoneId", "milestone_id", "parentId");
                if (!string.Equals(parent, milestoneId, StringComparison.Ordinal)) continue;
            }
            subtasks.Add(new GuidianSubtask(
                id,
                FindString(item, "title", "name", "label", "text") ?? "Untitled task",
                FindNumber(item, "position", "order", "index", "sortOrder") ?? 0,
                IsComplete(item)));
        }
        return subtasks;
    }

    /// <summary>
    /// Focus is server-designated: only a milestone flagged <c>aiFocus</c> counts. Its highest
    /// position incomplete subtask wins; a fully complete milestone shows as itself.
    /// </summary>
    public static GuidianFocus SelectFocus(GuidianRoadmap roadmap, GuidianMilestone milestone,
        IReadOnlyList<GuidianSubtask> subtasks)
    {
        GuidianSubtask? next = subtasks
            .Where(task => !task.IsComplete)
            .OrderByDescending(task => task.Position)
            .FirstOrDefault();
        return next != null
            ? new GuidianFocus(next.Title, GuidianFocusKind.Subtask, milestone.Title, roadmap.Title,
                roadmap.Id, milestone.Id, next.Id, subtasks.Count(t => t.IsComplete), subtasks.Count)
            : new GuidianFocus(milestone.Title, GuidianFocusKind.Milestone, milestone.Title, roadmap.Title,
                roadmap.Id, milestone.Id, null, subtasks.Count(t => t.IsComplete), subtasks.Count);
    }

    /// <summary>Unknown completion metadata counts as open; a silently completed task is worse than a stale one.</summary>
    internal static bool IsComplete(JsonElement item)
    {
        foreach (string name in CompleteBooleans)
            if (FindValue(item, name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } flag)
                return flag.ValueKind == JsonValueKind.True;
        JsonElement? status = FindValue(item, StatusNames);
        if (status is { ValueKind: JsonValueKind.String } text)
        {
            string value = (text.GetString() ?? string.Empty).Trim();
            return CompleteStatuses.Contains(value, StringComparer.OrdinalIgnoreCase);
        }
        foreach (string name in CompletionDates)
            if (FindValue(item, name) is { ValueKind: JsonValueKind.String } date
                && !string.IsNullOrWhiteSpace(date.GetString())) return true;
        return false;
    }

    private static JsonElement? FindObject(JsonElement root, params string[] names)
    {
        foreach (string name in names)
            if (FindValue(root, name) is { ValueKind: JsonValueKind.Object } found) return found;
        return null;
    }

    private static JsonElement? FindArray(JsonElement root, params string[] names)
    {
        foreach (string name in names)
            if (FindValue(root, name) is { ValueKind: JsonValueKind.Array } found) return found;
        return null;
    }

    /// <summary>Property lookup that ignores case and separators, so aiFocus, ai_focus and AIFOCUS all match.</summary>
    private static JsonElement? FindValue(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (string name in names)
        {
            string wanted = Normalize(name);
            foreach (JsonProperty property in element.EnumerateObject())
                if (Normalize(property.Name) == wanted) return property.Value;
        }
        return null;
    }

    private static string Normalize(string name)
        => new(name.Where(character => char.IsLetterOrDigit(character)).Select(char.ToLowerInvariant).ToArray());

    private static string? FindId(JsonElement element, params string[] names)
    {
        foreach (string name in names)
        {
            JsonElement? value = FindValue(element, name);
            if (value is { ValueKind: JsonValueKind.String } text && !string.IsNullOrWhiteSpace(text.GetString()))
                return text.GetString()!.Trim();
            if (value is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out long id) && id > 0)
                return id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static string? FindString(JsonElement element, params string[] names)
    {
        foreach (string name in names)
            if (FindValue(element, name) is { ValueKind: JsonValueKind.String } found)
            {
                string? value = found.GetString();
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
        return null;
    }

    private static bool? FindBoolean(JsonElement element, params string[] names)
    {
        foreach (string name in names)
            if (FindValue(element, name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } found)
                return found.ValueKind == JsonValueKind.True;
        return null;
    }

    private static double? FindNumber(JsonElement element, params string[] names)
    {
        foreach (string name in names)
            if (FindValue(element, name) is { ValueKind: JsonValueKind.Number } found && found.TryGetDouble(out double value))
                return value;
        return null;
    }
}
