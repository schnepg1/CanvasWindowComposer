using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private CanvasAgentIpcServer? _agentCliServer;
    private KanbanAgentLinkStore? _kanbanLinks;

    internal KanbanAgentLinkStore KanbanLinks => _kanbanLinks ??= new KanbanAgentLinkStore();

    /// <summary>
    /// Canonical main-repo folder for the regular (non-mission, non-temporary) project zone that owns
    /// a kanban link. Worker worktree paths are execution metadata, never project identities; only
    /// the regular zone's <c>ProjectFolderPath</c> is the protected repository root.
    /// </summary>
    internal string? ResolveKanbanZoneFolder(Guid projectId)
    {
        if (projectId == Guid.Empty || _placeholderWorkspace is null)
            return null;

        WorkspaceZone? zone = _placeholderWorkspace.Document.Zones
            .FirstOrDefault(z => z.Id == projectId && !z.IsMission && !z.IsTemporaryArea);
        return ZoneProjectFolder.NormalizeOrNull(zone?.ProjectFolderPath);
    }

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

        public Task<IReadOnlyList<CliKanbanBoardSummary>> KanbanBoardsAsync(CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                KanbanService kanban = RequireKanban();
                IReadOnlyList<CliKanbanBoardSummary> boards = kanban.ListProjects()
                    .Select(p => new CliKanbanBoardSummary(
                        p.ProjectId, p.Name, p.Folder, p.BoardId,
                        p.Total, p.Ready, p.Running, p.Review, p.Done, p.Blocked))
                    .ToArray();
                return boards;
            }, cancellation);

        public Task<CliKanbanListResult> KanbanListAsync(string? project, string? statusFilter, CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                KanbanService kanban = RequireKanban();
                Guid? projectId = kanban.ResolveProject(project);
                if (projectId is null) throw ProjectNotFound();

                KanbanBoardView? board = kanban.GetBoard(projectId.Value);
                KanbanTaskStatus? filter = null;
                if (!string.IsNullOrWhiteSpace(statusFilter))
                {
                    if (!Enum.TryParse(statusFilter.Trim(), ignoreCase: true, out KanbanTaskStatus parsedStatus))
                        throw new ArgumentException($"Unknown kanban status '{statusFilter}'.");
                    filter = parsedStatus;
                }

                KanbanAgentLinkStore store = owner.KanbanLinks;
                IReadOnlyList<KanbanTaskView> boardTasks = board?.Tasks ?? Array.Empty<KanbanTaskView>();
                CliKanbanTask[] tasks = boardTasks
                    .Where(t => filter is null || t.Status == filter.Value)
                    .Select(t => new CliKanbanTask(
                        t.Id, t.Title, t.Status.ToString(), t.DependencyIds, t.UnmetDependencyIds,
                        t.UpdatedAtUtc, MapLink(store.Get(t.Id))))
                    .ToArray();

                return new CliKanbanListResult(projectId.Value, board?.Id, tasks);
            }, cancellation);

        public async Task<CliKanbanClaimResult> KanbanClaimAsync(CliKanbanClaimArgs args, CancellationToken cancellation)
        {
            ClaimSeed seed = await RunOnUiAsync(() =>
            {
                KanbanService kanban = RequireKanban();
                Guid? projectId = kanban.ResolveProject(args.Project);
                if (projectId is null) throw ProjectNotFound();

                Guid taskId = ParseRequiredGuid(args.TaskId, "task");
                Guid? cardId = ResolveOptionalCardId(args.CardId);

                KanbanResult transition = kanban.ExecutionTransition(projectId.Value, taskId, KanbanTaskStatus.Running);
                if (!transition.Success)
                    throw new InvalidOperationException(transition.Message);

                string? inspectFolder = args.Worktree;
                if (string.IsNullOrWhiteSpace(inspectFolder))
                {
                    if (cardId is Guid resolvedCard && owner._annotationDocument is not null)
                    {
                        CanvasAnnotation? card = owner._annotationDocument.Items.FirstOrDefault(i => i.Id == resolvedCard);
                        inspectFolder = card?.AgentWorkingFolder;
                    }
                    if (string.IsNullOrWhiteSpace(inspectFolder))
                    {
                        WorkspaceZone? zone = owner._placeholderWorkspace!.Document.Zones
                            .FirstOrDefault(z => z.Id == projectId.Value);
                        inspectFolder = zone?.ProjectFolderPath;
                    }
                }

                return new ClaimSeed(projectId.Value, taskId, cardId, inspectFolder,
                    args.Branch, args.TemplateId, args.Role, args.Note);
            }, cancellation).ConfigureAwait(false);

            // Live session + git metadata are process/RPC/IO waits; resolve off the UI thread.
            KanbanSessionLink? session = null;
            string? warning = null;
            if (seed.CardId is Guid liveCardId)
            {
                try
                {
                    HerdrSessions.Terminal? terminal = await owner.HerdrSessions.Find(liveCardId, cancellation).ConfigureAwait(false);
                    if (terminal is not null && terminal.SessionKey is AgentSessionKey key)
                        session = new KanbanSessionLink(key.CoreId, key.Address, key.CreatedMilliseconds, key.ProfileId);
                }
                catch (Exception ex) when (ex is HerdrException or IOException or TimeoutException or OperationCanceledException)
                {
                    warning = "Live agent session could not be resolved: " + ex.Message;
                }
            }

            string? worktreePath = args.Worktree;
            string? branch = seed.Branch;
            if (!string.IsNullOrWhiteSpace(seed.InspectFolder))
            {
                GitWorktreeInfo git = GitWorktreeHelper.GetWorktreeInfo(seed.InspectFolder);
                if (git.IsGitRepo)
                {
                    if (string.IsNullOrWhiteSpace(worktreePath) && git.IsWorktree)
                        worktreePath = seed.InspectFolder;
                    if (string.IsNullOrWhiteSpace(branch))
                        branch = git.BranchName;
                }
            }

            return await RunOnUiAsync(() =>
            {
                KanbanAgentLinkStore store = owner.KanbanLinks;
                Guid? templateId = ParseOptionalGuid(seed.TemplateId, "template");
                var link = new KanbanAgentLink(
                    seed.TaskId, seed.ProjectId, seed.CardId, session,
                    worktreePath, branch, templateId, seed.Role,
                    KanbanTaskStatus.Running.ToString(), seed.Note, DateTimeOffset.UtcNow);
                store.Upsert(link);
                bool saved = store.Save();

                string? resultWarning = warning;
                if (!saved)
                {
                    string saveWarning = "Agent link was not saved: " + store.Status;
                    resultWarning = string.IsNullOrWhiteSpace(resultWarning) ? saveWarning : resultWarning + " " + saveWarning;
                }

                return new CliKanbanClaimResult(
                    seed.TaskId, KanbanTaskStatus.Running.ToString(), MapLink(link), saved, resultWarning);
            }, cancellation).ConfigureAwait(false);
        }

        public Task<CliKanbanMoveResult> KanbanMoveAsync(CliKanbanMoveArgs args, CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                KanbanService kanban = RequireKanban();
                Guid taskId = ParseRequiredGuid(args.TaskId, "task");
                Guid? cardId = ResolveOptionalCardId(args.CardId);

                Guid? projectId = InferProjectId(kanban, owner.KanbanLinks, args.Project, taskId, cardId);
                if (projectId is null) throw ProjectNotFound();

                if (!Enum.TryParse(args.Status?.Trim(), ignoreCase: true, out KanbanTaskStatus target))
                    throw new ArgumentException($"Unknown or invalid status '{args.Status}'. Use one of: backlog, ready, running, review, done, blocked, archived.");

                KanbanBoardView? board = kanban.GetBoard(projectId.Value);
                KanbanTaskView? currentTask = board?.Tasks.FirstOrDefault(t => t.Id == taskId);
                if (currentTask is null)
                    throw new InvalidOperationException("The selected task no longer exists.");

                KanbanTaskStatus from = currentTask.Status;
                KanbanResult result = KanbanRules.IsExecutionTransition(from, target)
                    ? kanban.ExecutionTransition(projectId.Value, taskId, target)
                    : kanban.MoveTask(projectId.Value, taskId, target, insertionIndex: 0);

                if (!result.Success)
                    throw new InvalidOperationException(result.Message);

                CliKanbanLink? linkDto = null;
                KanbanAgentLinkStore store = owner.KanbanLinks;
                if (store.Get(taskId) is KanbanAgentLink existing)
                {
                    var updated = existing with
                    {
                        Status = target.ToString(),
                        LastNote = args.Note ?? existing.LastNote,
                        UpdatedAtUtc = DateTimeOffset.UtcNow
                    };
                    store.Upsert(updated);
                    store.Save();
                    linkDto = MapLink(updated);
                }

                return new CliKanbanMoveResult(
                    taskId, from.ToString(), target.ToString(), from != target, linkDto, null);
            }, cancellation);

        public Task<CliKanbanLink?> KanbanLinkAsync(CliKanbanLinkArgs args, CancellationToken cancellation) =>
            RunOnUiAsync(() =>
            {
                RequireKanban();
                KanbanAgentLinkStore store = owner.KanbanLinks;

                Guid? taskId = ParseOptionalGuid(args.TaskId, "task");
                Guid? cardId = ResolveOptionalCardId(args.CardId);
                if (taskId is null && cardId is null)
                    throw new ArgumentException("Missing required argument '--task' or '--card'.");

                KanbanAgentLink? existing = taskId is Guid t ? store.Get(t) : null;
                existing ??= cardId is Guid c ? store.GetByCard(c) : null;
                if (existing is null)
                    throw new InvalidOperationException(
                        "No agent link exists for this task/card yet. Run 'kanban claim' first to bind the project, card and worktree.");

                Guid? templateId = ParseOptionalGuid(args.TemplateId, "template");
                var updated = existing with
                {
                    WorktreePath = args.Worktree ?? existing.WorktreePath,
                    Branch = args.Branch ?? existing.Branch,
                    TemplateId = templateId ?? existing.TemplateId,
                    Role = args.Role ?? existing.Role,
                    Status = args.Status ?? existing.Status,
                    LastNote = args.Note ?? existing.LastNote,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                store.Upsert(updated);
                store.Save();
                return MapLink(updated);
            }, cancellation);

        public async Task<CliKanbanSendHomeResult> KanbanSendHomeAsync(CliKanbanSendHomeArgs args, CancellationToken cancellation)
        {
            SendHomeSeed seed = await RunOnUiAsync(() =>
            {
                RequireKanban();
                KanbanAgentLinkStore store = owner.KanbanLinks;
                Guid cardId = ResolveRequiredCardId(args.CardId);
                string cleanup = NormalizeCleanup(args.Cleanup);
                bool force = args.Force ?? false;
                KanbanAgentLink? link = store.GetByCard(cardId);
                string? zoneFolder = link is null ? null : owner.ResolveKanbanZoneFolder(link.ProjectId);
                return new SendHomeSeed(
                    cardId, cleanup, force, link?.WorktreePath, link?.Branch, zoneFolder, zoneFolder);
            }, cancellation).ConfigureAwait(false);

            // Session kill + worktree status + pure planner + approved git removal all run off the
            // UI thread; the service never touches the sidecar store or WPF.
            var request = new WorkerHomeRequest(
                seed.CardId, seed.Cleanup, seed.Force,
                seed.WorktreePath, seed.Branch, seed.ZoneFolder, seed.MainRoot);

            var service = new WorkerHomeService();
            WorkerHomeOutcome outcome = await service
                .SendHomeAsync(request, owner.HerdrSessions, cancellation)
                .ConfigureAwait(false);

            // Link mutation stays on the UI thread (store has its own lock, but board/UI affinity is UI).
            await RunOnUiAsync(() =>
            {
                KanbanAgentLinkStore store = owner.KanbanLinks;
                if (store.GetByCard(seed.CardId) is KanbanAgentLink link)
                {
                    if (outcome.LinkAction == WorkerHomeLinkAction.Remove)
                    {
                        store.Remove(link.TaskId);
                    }
                    else
                    {
                        store.Upsert(link with
                        {
                            Status = "sent-home",
                            LastNote = outcome.LinkNote ?? "Worker sent home; agent session stopped.",
                            UpdatedAtUtc = DateTimeOffset.UtcNow
                        });
                    }
                    store.Save();
                }
                return true;
            }, cancellation).ConfigureAwait(false);

            return new CliKanbanSendHomeResult(
                CardId: outcome.CardId,
                SessionStopped: outcome.SessionStopped,
                SessionDeleted: false,
                Cleanup: outcome.Cleanup,
                WorktreeRemoved: outcome.WorktreeRemoved,
                BranchDeleted: outcome.BranchDeleted,
                WorktreePath: outcome.WorktreePath,
                Branch: outcome.Branch,
                ConfirmationRequired: outcome.ConfirmationRequired,
                Warnings: outcome.Warnings);
        }

        private KanbanService RequireKanban()
        {
            if (owner._disposed || owner._placeholderWorkspace is null)
                throw new InvalidOperationException("Workspace is not initialized.");
            return owner._placeholderWorkspace.Kanban;
        }

        private Guid ResolveRequiredCardId(string? idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName))
                throw new ArgumentException("Missing required argument '--card'.");
            if (owner._disposed || owner._annotationDocument is null)
                throw new InvalidOperationException("Annotation document is not initialized.");
            Guid desktop = owner._annotationDesktop();
            CanvasAnnotation? card = ResolveAgentCard(owner._annotationDocument, desktop, idOrName)
                ?? throw new KeyNotFoundException($"Agent card '{idOrName}' not found.");
            return card.Id;
        }

        private Guid? ResolveOptionalCardId(string? idOrName) =>
            string.IsNullOrWhiteSpace(idOrName) ? null : ResolveRequiredCardId(idOrName);

        private static Guid ParseRequiredGuid(string? value, string argumentName)
        {
            if (!Guid.TryParse(value, out Guid id))
                throw new ArgumentException($"Argument '--{argumentName}' must be a valid GUID.");
            return id;
        }

        private static Guid? ParseOptionalGuid(string? value, string argumentName)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (!Guid.TryParse(value, out Guid id))
                throw new ArgumentException($"Argument '--{argumentName}' must be a valid GUID.");
            return id;
        }

        private static Guid? InferProjectId(
            KanbanService kanban, KanbanAgentLinkStore store, string? explicitProject,
            Guid? taskId, Guid? cardId)
        {
            if (!string.IsNullOrWhiteSpace(explicitProject))
                return kanban.ResolveProject(explicitProject);

            KanbanAgentLink? link = null;
            if (taskId is Guid t)
                link = store.Get(t);
            if (link is null && cardId is Guid c)
                link = store.GetByCard(c);
            return link?.ProjectId;
        }

        private static string NormalizeCleanup(string? cleanup)
        {
            string mode = string.IsNullOrWhiteSpace(cleanup) ? "keep" : cleanup.Trim().ToLowerInvariant();
            if (mode is not ("keep" or "worktree" or "all"))
                throw new ArgumentException($"Invalid --cleanup value '{cleanup}'. Use keep, worktree, or all.");
            return mode;
        }

        private static InvalidOperationException ProjectNotFound() =>
            new("The project is unavailable on this desktop. Reopen its board and try again.");

        private static CliKanbanLink? MapLink(KanbanAgentLink? link)
        {
            if (link is null) return null;

            CliKanbanSession? session = null;
            if (link.Session is KanbanSessionLink s)
                session = new CliKanbanSession(s.CoreId, s.Address, s.CreatedMilliseconds, s.ProfileId);

            return new CliKanbanLink(
                link.TaskId, link.ProjectId, link.AgentCardId, session,
                link.WorktreePath, link.Branch, link.TemplateId, link.Role,
                link.Status, link.LastNote, link.UpdatedAtUtc);
        }

        private sealed record ClaimSeed(
            Guid ProjectId, Guid TaskId, Guid? CardId, string? InspectFolder,
            string? Branch, string? TemplateId, string? Role, string? Note);

        private sealed record SendHomeSeed(
            Guid CardId, string Cleanup, bool Force,
            string? WorktreePath, string? Branch, string? ZoneFolder, string? MainRoot);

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
