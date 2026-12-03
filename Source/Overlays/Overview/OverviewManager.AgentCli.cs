using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private CanvasAgentIpcServer? _agentCliServer;

    internal CanvasAgentCliDispatcher CreateAgentCliDispatcher() =>
        new(new OverviewAgentCliHost(this));

    internal void StartAgentCliServer(string? pipeName = null)
    {
        if (_disposed || _agentCliServer is not null)
            return;

        string targetPipe = string.IsNullOrWhiteSpace(pipeName)
            ? CanvasAgentIpcServer.DefaultPipeName
            : pipeName;
        var server = new CanvasAgentIpcServer(CreateAgentCliDispatcher(), targetPipe);
        server.Start();
        _agentCliServer = server;
    }

    private void StopAgentCliServer()
    {
        _agentCliServer?.Dispose();
        _agentCliServer = null;
    }

    private sealed class OverviewAgentCliHost(OverviewManager owner) : ICanvasAgentCliHost
    {
        public async Task<IReadOnlyList<SkillManifest>> ListSkillsAsync(CancellationToken cancellation)
        {
            SkillLibraryService library = await RunOnUiAsync(() => owner.EnsureSkillLibrary(), cancellation).ConfigureAwait(false);
            await library.RefreshAsync(runImport: false, cancellation).ConfigureAwait(false);
            return library.Skills;
        }

        public async Task<SkillManifest> CreateSkillAsync(
            string slug,
            string name,
            string description,
            string body,
            IReadOnlyList<string>? tags,
            string? category,
            CancellationToken cancellation)
        {
            SkillLibraryService library = await RunOnUiAsync(() => owner.EnsureSkillLibrary(), cancellation).ConfigureAwait(false);
            return await library.AddOrUpdateLocalSkillAsync(
                slug, name, description, body, tags, category, cancellation).ConfigureAwait(false);
        }

        public async Task<SkillImportResult> ImportSkillsAsync(string? folderPath, CancellationToken cancellation)
        {
            SkillLibraryService library = await RunOnUiAsync(() => owner.EnsureSkillLibrary(), cancellation).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(folderPath))
            {
                SkillManifest? imported = await library.ImportFolderAsync(folderPath, cancellation).ConfigureAwait(false);
                if (imported is null)
                    throw new InvalidOperationException($"No valid SKILL.md found in '{folderPath}'.");
                return new SkillImportResult(1, 0, 0, Array.Empty<string>());
            }

            return await library.ImportExternalAsync(cancellation).ConfigureAwait(false);
        }

        public Task<IReadOnlyList<AgentTemplate>> ListTemplatesAsync(CancellationToken cancellation) =>
            RunOnUiAsync(() => owner.AgentTemplates.Templates, cancellation);

        public Task<AgentTemplate> CreateTemplateAsync(
            string name,
            string profileId,
            string? roleText,
            string? rulesText,
            IReadOnlyList<string> skillIds,
            bool ignoreProjectSkills,
            bool ignoreTeamSkills,
            CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                var template = new AgentTemplate(
                    Guid.NewGuid(),
                    name,
                    profileId,
                    roleText,
                    rulesText,
                    skillIds,
                    ignoreProjectSkills,
                    ignoreTeamSkills,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow);
                return owner.AgentTemplates.Save(template);
            }, cancellation);

        public Task<CliCreatedCardResult> CreateCardAsync(
            string templateNameOrId,
            double x,
            double y,
            string? taskId,
            CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                if (owner._disposed || owner._annotationDocument is null)
                    throw new InvalidOperationException("Annotation document is not initialized.");

                AgentTemplate template = owner.AgentTemplates.Find(templateNameOrId)
                    ?? throw new KeyNotFoundException($"Agent template '{templateNameOrId}' not found.");

                CanvasAnnotation card = owner.CreateAgentCardFromTemplate(
                    template,
                    new CanvasPoint(x, y),
                    taskId)
                    ?? throw new InvalidOperationException($"Failed to create agent card from template '{template.Name}'.");

                return new CliCreatedCardResult(
                    card.Id,
                    card.Text,
                    card.AgentRole,
                    card.AgentTaskId,
                    card.Bounds.X,
                    card.Bounds.Y);
            }, cancellation);

        public Task<CliCardSkillsResult> SetCardSkillsAsync(
            string cardIdOrName,
            IReadOnlyList<string> skillIds,
            bool? ignoreProjectSkills,
            bool? ignoreTeamSkills,
            CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                if (owner._disposed || owner._annotationDocument is null)
                    throw new InvalidOperationException("Annotation document is not initialized.");

                Guid desktop = owner._annotationDesktop();
                CanvasAnnotation? card = ResolveAgentCard(owner._annotationDocument, desktop, cardIdOrName)
                    ?? throw new KeyNotFoundException($"Agent card '{cardIdOrName}' not found.");

                AgentPlugSlotState? existingSlot = card.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
                bool effectiveIgnoreProject = ignoreProjectSkills ?? existingSlot?.IgnoreProjectSkills ?? false;
                bool effectiveIgnoreTeam = ignoreTeamSkills ?? existingSlot?.IgnoreTeamSkills ?? false;

                ImmutableArray<string> normalized = skillIds
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToImmutableArray();

                owner._agentCardController.TryUpdateSkillsSlot(
                    card.Id,
                    normalized,
                    effectiveIgnoreProject,
                    effectiveIgnoreTeam);
                owner.SaveAndReconcileAgentCards();

                return new CliCardSkillsResult(
                    card.Id,
                    normalized.IsDefaultOrEmpty ? Array.Empty<string>() : normalized.ToArray(),
                    effectiveIgnoreProject,
                    effectiveIgnoreTeam);
            }, cancellation);

        public Task<CliCreatedTeamResult> CreateTeamAsync(
            string name,
            IReadOnlyList<string> templateNamesOrIds,
            double? x,
            double? y,
            IReadOnlyList<string>? skillIds,
            bool ignoreProjectSkills,
            CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                if (owner._disposed || owner._teamPods is null || owner._placeholderWorkspace is null || owner._annotationDocument is null)
                    throw new InvalidOperationException("Workspace or TeamPodService is not initialized.");

                var resolvedTemplates = new List<AgentTemplate>(templateNamesOrIds.Count);
                foreach (string query in templateNamesOrIds)
                {
                    AgentTemplate tpl = owner.AgentTemplates.Find(query)
                        ?? throw new KeyNotFoundException($"Agent template '{query}' not found.");
                    resolvedTemplates.Add(tpl);
                }

                CanvasPoint anchor;
                if (x.HasValue && y.HasValue)
                {
                    anchor = new CanvasPoint(x.Value, y.Value);
                }
                else
                {
                    var area = owner._screens.PrimaryWorkingArea;
                    var (vx, vy) = owner._camera.WorldFromVirtual(area.Left + area.Width / 2, area.Top + area.Height / 2);
                    anchor = new CanvasPoint(vx, vy);
                }

                Guid desktop = owner._annotationDesktop();
                Guid? missionId = owner._teamPods.CreateMission(desktop, name, anchor);
                if (!missionId.HasValue)
                    throw new InvalidOperationException($"Failed to create team '{name}' (invalid or duplicate name).");

                WorkspaceZone zone = owner._placeholderWorkspace.Document.Zones
                    .FirstOrDefault(z => z.Id == missionId.Value)
                    ?? throw new InvalidOperationException($"Created mission zone '{missionId.Value}' not found.");

                List<string> normalizedSkills = (skillIds ?? [])
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => s.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (normalizedSkills.Count > 0 || ignoreProjectSkills)
                {
                    zone.SkillIds = normalizedSkills.Count > 0 ? normalizedSkills : null;
                    zone.IgnoreProjectSkills = ignoreProjectSkills;
                    owner._placeholderWorkspace.SaveNow();
                    owner._placeholderWorkspace.Zones.NotifyDesktopChanged();
                }

                int cardCount = 0;
                foreach (AgentTemplate template in resolvedTemplates)
                {
                    if (owner._teamPods.AddAgentFromTemplate(missionId.Value, template))
                        cardCount++;
                }

                owner.SaveAndReconcileAgentCards();
                return new CliCreatedTeamResult(
                    missionId.Value,
                    zone.Name,
                    zone.AgentTaskId,
                    normalizedSkills,
                    ignoreProjectSkills,
                    cardCount);
            }, cancellation);

        private async Task<T> RunOnUiAsync<T>(Func<T> action, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (owner._agentRuntimeDispatcher.CheckAccess())
                return action();

            return await owner._agentRuntimeDispatcher.InvokeAsync(action).Task.ConfigureAwait(false);
        }

        private static CanvasAnnotation? ResolveAgentCard(AnnotationDocument document, Guid desktopId, string cardIdOrName)
        {
            if (Guid.TryParse(cardIdOrName, out Guid id))
            {
                return document.Items.FirstOrDefault(item =>
                    item.DesktopId == desktopId && item.Id == id && item.AgentRole.Length > 0);
            }

            return document.Items.FirstOrDefault(item =>
                item.DesktopId == desktopId
                && item.AgentRole.Length > 0
                && string.Equals(item.Text, cardIdOrName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }
}
