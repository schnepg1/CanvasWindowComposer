using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed record SkillMarketplaceEntry(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Tags,
    string? Category = null,
    string? Author = null,
    string? Version = null);

internal interface ISkillMarketplaceProvider
{
    bool IsAvailable { get; }
    Task<IReadOnlyList<SkillMarketplaceEntry>> SearchAsync(string query, CancellationToken cancellation = default);
    Task<SkillManifest?> InstallAsync(string entryId, string targetLibraryRoot, CancellationToken cancellation = default);
}
