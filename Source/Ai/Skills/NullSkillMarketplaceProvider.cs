using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed class NullSkillMarketplaceProvider : ISkillMarketplaceProvider
{
    public bool IsAvailable => false;

    public Task<IReadOnlyList<SkillMarketplaceEntry>> SearchAsync(string query, CancellationToken cancellation = default)
        => Task.FromResult<IReadOnlyList<SkillMarketplaceEntry>>(Array.Empty<SkillMarketplaceEntry>());

    public Task<SkillManifest?> InstallAsync(string entryId, string targetLibraryRoot, CancellationToken cancellation = default)
        => Task.FromResult<SkillManifest?>(null);
}
