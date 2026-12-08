using System;
using System.Collections.Generic;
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
