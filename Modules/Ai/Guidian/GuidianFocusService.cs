using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Ai.Guidian;

public sealed record GuidianFocusResult(GuidianAccount Account, GuidianFocus? Focus);

/// <summary>
/// Loads the account and the server-designated focus. Roadmaps are walked with a bounded paginator
/// until a milestone flagged <c>aiFocus</c> appears; no client-side "next unstarted item" guessing.
/// </summary>
public sealed class GuidianFocusService(IGuidianMcp mcp)
{
    internal const int PageSize = 100;
    internal const int MaximumPages = 10;

    private static readonly IReadOnlyDictionary<string, object?> NoArguments = new Dictionary<string, object?>();

    public async Task<GuidianFocusResult> LoadAsync(CancellationToken cancellation)
    {
        var tools = await mcp.ListToolsAsync(cancellation).ConfigureAwait(false);
        if (tools.Contains("get_my_current_focus", StringComparer.Ordinal))
        {
            using JsonDocument current = await mcp.CallToolAsync("get_my_current_focus", NoArguments, cancellation).ConfigureAwait(false);
            return ParseCurrentFocus(current.RootElement);
        }
        GuidianAccount account;
        using (JsonDocument accountData = await mcp
            .CallToolAsync("get_my_account", NoArguments, cancellation).ConfigureAwait(false))
        {
            account = GuidianProjections.ParseAccount(accountData.RootElement);
        }

        using JsonDocument roadmapData = await mcp.CallToolAsync("list_roadmaps",
            new Dictionary<string, object?> { ["userId"] = account.UserId }, cancellation).ConfigureAwait(false);

        foreach (GuidianRoadmap roadmap in GuidianProjections.ParseRoadmaps(roadmapData.RootElement))
        {
            GuidianFocus? focus = await FindFocusAsync(account.UserId, roadmap, cancellation).ConfigureAwait(false);
            if (focus != null) return new GuidianFocusResult(account, focus);
        }
        return new GuidianFocusResult(account, null);
    }

    private static GuidianFocusResult ParseCurrentFocus(JsonElement root)
    {
        var account = GuidianProjections.ParseAccount(root);
        if (!root.TryGetProperty("focus", out var focus))
            throw new AiConnectionException("Guidian did not return focus information.");
        if (focus.ValueKind == JsonValueKind.Null) return new(account, null);
        if (focus.ValueKind != JsonValueKind.Object
            || !focus.TryGetProperty("roadmap", out var roadmap) || roadmap.ValueKind != JsonValueKind.Object
            || !focus.TryGetProperty("milestone", out var milestone) || milestone.ValueKind != JsonValueKind.Object)
            throw new AiConnectionException("Guidian returned invalid focus information.");
        string? roadmapTitle = Text(roadmap, "title"), milestoneTitle = Text(milestone, "title");
        if (string.IsNullOrWhiteSpace(roadmapTitle) || string.IsNullOrWhiteSpace(milestoneTitle))
            throw new AiConnectionException("Guidian returned incomplete focus information.");
        JsonElement next = default;
        bool hasNext = focus.TryGetProperty("nextSubtask", out next) && next.ValueKind == JsonValueKind.Object;
        string? nextTitle = hasNext ? Text(next, "title") : null;
        if (hasNext && string.IsNullOrWhiteSpace(nextTitle))
            throw new AiConnectionException("Guidian returned an incomplete focused task.");
        int? completed = null, total = null;
        if (focus.TryGetProperty("progress", out var progress) && progress.ValueKind == JsonValueKind.Object
            && progress.TryGetProperty("completedSubtasks", out var done) && done.ValueKind == JsonValueKind.Number && done.TryGetInt32(out int d)
            && progress.TryGetProperty("totalSubtasks", out var all) && all.ValueKind == JsonValueKind.Number && all.TryGetInt32(out int a)
            && d >= 0 && a >= d)
        { completed = d; total = a; }
        return new(account, new GuidianFocus(nextTitle ?? milestoneTitle, hasNext ? GuidianFocusKind.Subtask : GuidianFocusKind.Milestone,
            milestoneTitle, roadmapTitle, Id(roadmap), Id(milestone), hasNext ? Id(next) : null, completed, total));
    }

    private static string? Text(JsonElement value, string name)
        => value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    private static string? Id(JsonElement value)
        => value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long n) && n > 0
            ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : Text(value, "id");

    private async Task<GuidianFocus?> FindFocusAsync(string userId, GuidianRoadmap roadmap, CancellationToken cancellation)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int page = 0; page < MaximumPages; page++)
        {
            using JsonDocument data = await mcp.CallToolAsync("get_roadmap_with_milestones",
                new Dictionary<string, object?>
                {
                    ["userId"] = userId,
                    ["roadmapId"] = long.TryParse(roadmap.Id, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out long numericId) && numericId > 0
                        ? numericId : roadmap.Id,
                    ["limit"] = PageSize,
                    ["offset"] = page * PageSize
                }, cancellation).ConfigureAwait(false);

            IReadOnlyList<GuidianMilestone> milestones = GuidianProjections.ParseMilestones(data.RootElement);
            if (milestones.Count == 0) return null;

            int added = 0;
            foreach (GuidianMilestone milestone in milestones)
            {
                if (!seen.Add(milestone.Id)) continue;
                added++;
                if (!milestone.IsAiFocus) continue;
                IReadOnlyList<GuidianSubtask> subtasks = milestone.Subtasks.Count > 0
                    ? milestone.Subtasks
                    : GuidianProjections.ParseSubtasks(data.RootElement, milestone.Id);
                return GuidianProjections.SelectFocus(roadmap, milestone, subtasks);
            }

            if (added == 0 || milestones.Count < PageSize) return null;
        }
        return null;
    }
}
