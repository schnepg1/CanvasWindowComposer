using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

/// <summary>
/// P3 Ready→worker delegation coverage. Unlike the canned <c>InMemoryCliHost</c> (which records
/// calls and returns fixed DTOs), <see cref="KanbanDelegationHost"/> wires the REAL
/// <see cref="KanbanService"/>, a temp-file <see cref="KanbanAgentLinkStore"/> and the
/// <see cref="MockAgentSessionManager"/> fake, and mirrors the production host's
/// execution-vs-manual routing/claim enrichment. The real WPF OverviewAgentCliHost cannot be
/// instantiated headless (it needs an OverviewManager/dispatcher/annotation document), so this
/// adapter exercises the same application core + dispatcher + in-memory named pipe with fakes only.
/// </summary>
public sealed class KanbanDelegationRoundTripTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "KanbanDelegationTests-" + Guid.NewGuid().ToString("N"));

    public KanbanDelegationRoundTripTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task Pipe_Boards_List_Claim_MoveReview_RoundTrips_WithRealServiceStoreAndSession()
    {
        var desktop = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var missionId = Guid.NewGuid();
        var temporaryId = Guid.NewGuid();
        var cardId = Guid.NewGuid();
        string mainFolder = Path.Combine(_dir, "CanvasWindowComposer");
        string worktree = Path.Combine(_dir, "CanvasWindowComposer-agent-task-slug");

        var document = new WorkspaceDocument();
        document.Zones.Add(new WorkspaceZone
        {
            Id = projectId, DesktopId = desktop, Name = "Main repo",
            ProjectFolderPath = mainFolder, Bounds = new WorldRect { W = 800, H = 600 }
        });
        document.Zones.Add(new WorkspaceZone
        {
            Id = missionId, DesktopId = desktop, Name = "Orchestrator pod", AgentTaskId = "mission-1",
            Bounds = new WorldRect { W = 800, H = 600 }
        });
        document.Zones.Add(new WorkspaceZone
        {
            Id = temporaryId, DesktopId = desktop, Name = "Scratch", IsTemporaryArea = true,
            Bounds = new WorldRect { W = 800, H = 600 }
        });

        var prereq = KanbanTestData.Task("Done prerequisite", KanbanTaskStatus.Done);
        var openDep = KanbanTestData.Task("Still running prerequisite", KanbanTaskStatus.Running);
        var worker = KanbanTestData.Task("Dependency-ready worker", KanbanTaskStatus.Ready, dependencies: [prereq.Id]);
        var blocked = KanbanTestData.Task("Blocked worker", KanbanTaskStatus.Ready, dependencies: [openDep.Id]);
        var board = KanbanTestData.Board(prereq, openDep, worker, blocked);
        board.ProjectId = projectId;
        document.KanbanBoards.Add(board);

        var kanban = new KanbanService(document, () => desktop, () => true);
        var store = new KanbanAgentLinkStore(Path.Combine(_dir, "kanban-links.json"));
        var sessions = new MockAgentSessionManager();
        sessions.Terminals[cardId] = MockAgentSessionManager.Live(cardId, worktree, "core-e2e", 42);
        var host = new KanbanDelegationHost(kanban, store, sessions);

        string pipeName = "CanvasDesktop.AgentCli.Delegation." + Guid.NewGuid().ToString("N");
        using var server = new CanvasAgentIpcServer(new CanvasAgentCliDispatcher(host), pipeName);
        server.Start();

        async Task<CliCommandResponse> SendAsync(string command, object args) =>
            await CanvasAgentCliClient.SendAsync(
                new CliCommandRequest(command, JsonSerializer.SerializeToElement(args)), pipeName);

        // boards: only the regular project zone is listed (mission + temporary excluded).
        CliCommandResponse boardsResp = await SendAsync("kanban boards", new { });
        Assert.True(boardsResp.Ok, boardsResp.Error);
        var boards = DataAs<IReadOnlyList<CliKanbanBoardSummary>>(boardsResp);
        CliKanbanBoardSummary summary = Assert.Single(boards!);
        Assert.Equal(projectId, summary.ProjectId);
        Assert.Equal(mainFolder, summary.Folder);
        Assert.Equal(board.Id, summary.BoardId);
        Assert.Equal(4, summary.Total);
        Assert.Equal(2, summary.Ready);
        Assert.Equal(1, summary.Running);
        Assert.Equal(1, summary.Done);

        // list ready by zone id: dependency-ready task has no unmet deps; the blocked one does.
        CliCommandResponse listResp = await SendAsync("kanban list", new { project = projectId, status = "ready" });
        Assert.True(listResp.Ok, listResp.Error);
        var list = DataAs<CliKanbanListResult>(listResp);
        Assert.Equal(projectId, list!.ProjectId);
        Assert.Equal(2, list.Tasks.Count);

        CliKanbanTask workerDto = list.Tasks.Single(t => t.Id == worker.Id);
        Assert.Empty(workerDto.UnmetDependencyIds);
        Assert.Null(workerDto.Link);
        CliKanbanTask blockedDto = list.Tasks.Single(t => t.Id == blocked.Id);
        Assert.Equal([openDep.Id], blockedDto.UnmetDependencyIds);

        // list also resolves the regular project by its canonical main-repo folder.
        CliCommandResponse listByFolder = await SendAsync("kanban list", new { project = mainFolder, status = "ready" });
        Assert.True(listByFolder.Ok, listByFolder.Error);
        Assert.Equal(projectId, DataAs<CliKanbanListResult>(listByFolder)!.ProjectId);

        // claim: Ready -> Running, live session + worktree/branch/role enriched into the link.
        CliCommandResponse claimResp = await SendAsync("kanban claim", new
        {
            task = worker.Id,
            project = projectId,
            card = cardId,
            worktree,
            branch = "agent/task-slug",
            role = "programmer",
            note = "kickoff"
        });
        Assert.True(claimResp.Ok, claimResp.Error);
        var claim = DataAs<CliKanbanClaimResult>(claimResp);
        Assert.Equal(KanbanTaskStatus.Running.ToString(), claim!.Status);
        Assert.True(claim.LinkSaved);
        Assert.Null(claim.Warning);
        Assert.NotNull(claim.Link);
        Assert.Equal(projectId, claim.Link!.ProjectId);
        Assert.Equal(cardId, claim.Link.AgentCardId);
        Assert.Equal(worktree, claim.Link.WorktreePath);
        Assert.Equal("agent/task-slug", claim.Link.Branch);
        Assert.Equal("programmer", claim.Link.Role);
        Assert.NotNull(claim.Link.Session);
        Assert.Equal("core-e2e", claim.Link.Session!.CoreId);
        Assert.Equal("t0", claim.Link.Session.Address);
        Assert.Equal(42UL, claim.Link.Session.CreatedMilliseconds);

        // Real domain state + sidecar persistence (reloaded from disk).
        Assert.Equal(KanbanTaskStatus.Running,
            kanban.GetBoard(projectId)!.Tasks.Single(t => t.Id == worker.Id).Status);
        KanbanAgentLink? stored = store.Get(worker.Id);
        Assert.NotNull(stored);
        Assert.Equal("Running", stored!.Status);
        Assert.Equal(worktree, stored.WorktreePath);
        var reloaded = new KanbanAgentLinkStore(store.FilePath);
        Assert.Equal(worktree, reloaded.Get(worker.Id)!.WorktreePath);

        // move review: Running -> Review is privileged; project inferred from the claim link.
        CliCommandResponse moveResp = await SendAsync("kanban move", new
        {
            task = worker.Id,
            status = "review",
            note = "fast tests green"
        });
        Assert.True(moveResp.Ok, moveResp.Error);
        var move = DataAs<CliKanbanMoveResult>(moveResp);
        Assert.Equal("Running", move!.FromStatus);
        Assert.Equal("Review", move.ToStatus);
        Assert.True(move.Changed);
        Assert.NotNull(move.Link);
        Assert.Equal("Review", move.Link!.Status);
        Assert.Equal("fast tests green", move.Link.LastNote);
        Assert.Equal(KanbanTaskStatus.Review,
            kanban.GetBoard(projectId)!.Tasks.Single(t => t.Id == worker.Id).Status);
        Assert.Equal("Review", store.Get(worker.Id)!.Status);
    }

    [Fact]
    public async Task HostRouting_ManualVsPrivileged_ReclaimBlockedReadyDoneAndUnmetClaim()
    {
        var worker = KanbanTestData.Task("Worker", KanbanTaskStatus.Ready);
        var reviewTask = KanbanTestData.Task("Already in review", KanbanTaskStatus.Review);
        var openDep = KanbanTestData.Task("Open prerequisite", KanbanTaskStatus.Running);
        var unmet = KanbanTestData.Task("Unmet claim", KanbanTaskStatus.Ready, dependencies: [openDep.Id]);
        var board = KanbanTestData.Board(worker, reviewTask, openDep, unmet);

        var h = CreateHarness(board);
        var ct = CancellationToken.None;
        string worktree = Path.Combine(h.Folder, "wt-worker");

        var claim = await h.Host.KanbanClaimAsync(new CliKanbanClaimArgs(
            Project: h.ProjectId.ToString(), TaskId: worker.Id.ToString(), CardId: h.CardId.ToString(),
            Worktree: worktree, Branch: "agent/worker", TemplateId: null, Role: "programmer", Note: null), ct);
        Assert.Equal("Running", claim.Status);
        Assert.True(claim.LinkSaved);

        // Manual move cannot leave Running: the ExecutionControlled lock is unchanged.
        KanbanResult manual = h.Kanban.MoveTask(h.ProjectId, worker.Id, KanbanTaskStatus.Review, 0);
        Assert.Equal(KanbanError.ExecutionControlled, manual.Error);

        // Host routes Running -> Review to the privileged execution API.
        var toReview = await h.Host.KanbanMoveAsync(new CliKanbanMoveArgs(
            Project: null, TaskId: worker.Id.ToString(), Status: "review", CardId: null, Note: "handoff"), ct);
        Assert.Equal("Review", toReview.ToStatus);
        Assert.True(toReview.Changed);

        // Review -> Running is the privileged re-claim after changes requested.
        var reclaim = await h.Host.KanbanMoveAsync(new CliKanbanMoveArgs(
            Project: null, TaskId: worker.Id.ToString(), Status: "running", CardId: null,
            Note: "changes requested"), ct);
        Assert.Equal("Running", reclaim.ToStatus);

        // Running -> Blocked is privileged.
        var blocked = await h.Host.KanbanMoveAsync(new CliKanbanMoveArgs(
            Project: null, TaskId: worker.Id.ToString(), Status: "blocked", CardId: null, Note: "stuck"), ct);
        Assert.Equal("Blocked", blocked.ToStatus);

        // Blocked -> Ready is a normal manual transition (not an execution pair).
        var ready = await h.Host.KanbanMoveAsync(new CliKanbanMoveArgs(
            Project: null, TaskId: worker.Id.ToString(), Status: "ready", CardId: null, Note: null), ct);
        Assert.Equal("Ready", ready.ToStatus);

        // Review -> Done is the existing manual transition (approval + merge), not privileged.
        // This task was seeded directly into Review and has no claim link, so supply the regular
        // project explicitly; the linked worker moves above infer it from the sidecar.
        var done = await h.Host.KanbanMoveAsync(new CliKanbanMoveArgs(
            Project: h.ProjectId.ToString(), TaskId: reviewTask.Id.ToString(), Status: "done", CardId: null, Note: "merged"), ct);
        Assert.Equal("Done", done.ToStatus);

        // A Ready task with an unmet prerequisite is rejected at claim (server-side re-validation),
        // stays Ready, and writes no claim link.
        var badClaim = new CliKanbanClaimArgs(
            Project: h.ProjectId.ToString(), TaskId: unmet.Id.ToString(), CardId: h.CardId.ToString(),
            Worktree: Path.Combine(h.Folder, "wt-bad"), Branch: "agent/bad", TemplateId: null,
            Role: "programmer", Note: null);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Host.KanbanClaimAsync(badClaim, ct));
        Assert.Contains("prerequisite", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(KanbanTaskStatus.Ready,
            h.Kanban.GetBoard(h.ProjectId)!.Tasks.Single(t => t.Id == unmet.Id).Status);
        Assert.Null(h.Store.Get(unmet.Id));
    }

    [Fact]
    public void ResolveProject_AcceptsIdAndCanonicalFolder_RejectsLinkedWorktreeAndMission()
    {
        var h = CreateHarness();
        var missionId = Guid.NewGuid();
        string missionFolder = h.Folder + "-mission";
        h.Doc.Zones.Add(new WorkspaceZone
        {
            Id = missionId, DesktopId = h.Desktop, Name = "Orchestrator pod", AgentTaskId = "mission-1",
            ProjectFolderPath = missionFolder, Bounds = new WorldRect { W = 800, H = 600 }
        });

        string parent = Path.GetDirectoryName(h.Folder)!;
        string leaf = Path.GetFileName(h.Folder);
        string linkedSibling = Path.Combine(parent, leaf + "-agent-task-slug");
        string linkedNested = Path.Combine(h.Folder, ".worktrees", "agent-slug");

        // Canonical project identity resolves by zone id and by main-repo folder.
        Assert.Equal(h.ProjectId, h.Kanban.ResolveProject(h.ProjectId.ToString()));
        Assert.Equal(h.ProjectId, h.Kanban.ResolveProject(h.Folder));

        // A linked agent/<task> worktree path is sidecar metadata, not project identity: exact
        // folder matching (no prefix) rejects both a sibling worktree and an in-repo worktree dir.
        Assert.Null(h.Kanban.ResolveProject(linkedSibling));
        Assert.Null(h.Kanban.ResolveProject(linkedNested));

        // Mission/pod zones from `team create` are excluded even on the same active desktop.
        Assert.Null(h.Kanban.ResolveProject(missionId.ToString()));
        Assert.Null(h.Kanban.ResolveProject(missionFolder));

        Assert.Null(h.Kanban.ResolveProject(null));
        Assert.Null(h.Kanban.ResolveProject("not-a-guid-and-not-a-rooted-path"));
    }

    private (WorkspaceDocument Doc, Guid Desktop, KanbanService Kanban, KanbanAgentLinkStore Store,
        MockAgentSessionManager Sessions, KanbanDelegationHost Host, Guid ProjectId, Guid CardId, string Folder)
        CreateHarness(KanbanBoard? board = null)
    {
        var desktop = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var cardId = Guid.NewGuid();
        string folder = Path.Combine(_dir, "repo-" + Guid.NewGuid().ToString("N"));

        var document = new WorkspaceDocument();
        document.Zones.Add(new WorkspaceZone
        {
            Id = projectId, DesktopId = desktop, Name = "Main project",
            ProjectFolderPath = folder, Bounds = new WorldRect { W = 800, H = 600 }
        });
        if (board is not null)
        {
            board.ProjectId = projectId;
            document.KanbanBoards.Add(board);
        }

        var kanban = new KanbanService(document, () => desktop, () => true);
        var store = new KanbanAgentLinkStore(Path.Combine(_dir, "links-" + Guid.NewGuid().ToString("N") + ".json"));
        var sessions = new MockAgentSessionManager();
        var host = new KanbanDelegationHost(kanban, store, sessions);
        return (document, desktop, kanban, store, sessions, host, projectId, cardId, folder);
    }

    private static T? DataAs<T>(CliCommandResponse response) where T : class
    {
        if (response.Data is JsonElement element)
            return JsonSerializer.Deserialize<T>(element.GetRawText(), CanvasAgentIpcServer.JsonOptions);
        return null;
    }

    /// <summary>
    /// Headless functional adapter over the real kanban application core. Serves the
    /// boards/list/claim/move kickoff flow with faked sessions; the unused verbs throw because the
    /// canned <see cref="InMemoryCliHost"/> already covers link/send-home and skill/template/card/team.
    /// </summary>
    private sealed class KanbanDelegationHost(
        KanbanService kanban,
        KanbanAgentLinkStore links,
        MockAgentSessionManager sessions,
        Func<string, GitWorktreeInfo>? worktreeInfo = null) : ICanvasAgentCliHost
    {
        private readonly KanbanService _kanban = kanban;
        private readonly KanbanAgentLinkStore _links = links;
        private readonly MockAgentSessionManager _sessions = sessions;
        private readonly Func<string, GitWorktreeInfo>? _worktreeInfo = worktreeInfo;

        public Task<IReadOnlyList<CliKanbanBoardSummary>> KanbanBoardsAsync(CancellationToken cancellation)
        {
            IReadOnlyList<CliKanbanBoardSummary> boards = _kanban.ListProjects()
                .Select(p => new CliKanbanBoardSummary(
                    p.ProjectId, p.Name, p.Folder, p.BoardId,
                    p.Total, p.Ready, p.Running, p.Review, p.Done, p.Blocked))
                .ToArray();
            return Task.FromResult(boards);
        }

        public Task<CliKanbanListResult> KanbanListAsync(string? project, string? statusFilter, CancellationToken cancellation)
        {
            Guid? projectId = _kanban.ResolveProject(project);
            if (projectId is null) throw ProjectNotFound();

            KanbanBoardView? board = _kanban.GetBoard(projectId.Value);
            KanbanTaskStatus? filter = null;
            if (!string.IsNullOrWhiteSpace(statusFilter))
            {
                if (!Enum.TryParse(statusFilter.Trim(), ignoreCase: true, out KanbanTaskStatus parsed))
                    throw new ArgumentException($"Unknown kanban status '{statusFilter}'.");
                filter = parsed;
            }

            CliKanbanTask[] tasks = (board?.Tasks ?? Array.Empty<KanbanTaskView>())
                .Where(t => filter is null || t.Status == filter.Value)
                .Select(t => new CliKanbanTask(
                    t.Id, t.Title, t.Status.ToString(), t.DependencyIds, t.UnmetDependencyIds,
                    t.UpdatedAtUtc, MapLink(_links.Get(t.Id))))
                .ToArray();

            return Task.FromResult(new CliKanbanListResult(projectId.Value, board?.Id, tasks));
        }

        public async Task<CliKanbanClaimResult> KanbanClaimAsync(CliKanbanClaimArgs args, CancellationToken cancellation)
        {
            Guid? projectId = _kanban.ResolveProject(args.Project);
            if (projectId is null) throw ProjectNotFound();

            Guid taskId = ParseRequiredGuid(args.TaskId, "task");
            Guid? cardId = ResolveOptionalCard(args.CardId);

            KanbanResult transition = _kanban.ExecutionTransition(projectId.Value, taskId, KanbanTaskStatus.Running);
            if (!transition.Success) throw new InvalidOperationException(transition.Message);

            KanbanSessionLink? session = null;
            string? warning = null;
            if (cardId is Guid liveCardId)
            {
                try
                {
                    HerdrSessions.Terminal? terminal = await _sessions.Find(liveCardId, cancellation).ConfigureAwait(false);
                    if (terminal is not null && terminal.SessionKey is AgentSessionKey key)
                        session = new KanbanSessionLink(key.CoreId, key.Address, key.CreatedMilliseconds, key.ProfileId);
                }
                catch (Exception ex)
                {
                    warning = "Live agent session could not be resolved: " + ex.Message;
                }
            }

            string? inspectFolder = args.Worktree;
            string? worktreePath = args.Worktree;
            string? branch = args.Branch;
            if (!string.IsNullOrWhiteSpace(inspectFolder))
            {
                GitWorktreeInfo git = _worktreeInfo is not null
                    ? _worktreeInfo(inspectFolder)
                    : GitWorktreeHelper.GetWorktreeInfo(inspectFolder);
                if (git.IsGitRepo)
                {
                    if (string.IsNullOrWhiteSpace(worktreePath) && git.IsWorktree) worktreePath = inspectFolder;
                    if (string.IsNullOrWhiteSpace(branch)) branch = git.BranchName;
                }
            }

            Guid? templateId = ParseOptionalGuid(args.TemplateId, "template");
            var link = new KanbanAgentLink(
                taskId, projectId.Value, cardId, session,
                worktreePath, branch, templateId, args.Role,
                KanbanTaskStatus.Running.ToString(), args.Note, DateTimeOffset.UtcNow);
            _links.Upsert(link);
            bool saved = _links.Save();
            if (!saved)
            {
                string saveWarning = "Agent link was not saved: " + _links.Status;
                warning = string.IsNullOrWhiteSpace(warning) ? saveWarning : warning + " " + saveWarning;
            }

            return new CliKanbanClaimResult(
                taskId, KanbanTaskStatus.Running.ToString(), MapLink(link), saved, warning);
        }

        public Task<CliKanbanMoveResult> KanbanMoveAsync(CliKanbanMoveArgs args, CancellationToken cancellation)
        {
            Guid taskId = ParseRequiredGuid(args.TaskId, "task");
            Guid? cardId = ResolveOptionalCard(args.CardId);
            Guid? projectId = InferProjectId(args.Project, taskId, cardId);
            if (projectId is null) throw ProjectNotFound();

            if (!Enum.TryParse(args.Status?.Trim(), ignoreCase: true, out KanbanTaskStatus target))
                throw new ArgumentException(
                    $"Unknown or invalid status '{args.Status}'. Use one of: backlog, ready, running, review, done, blocked, archived.");

            KanbanBoardView? board = _kanban.GetBoard(projectId.Value);
            KanbanTaskView? current = board?.Tasks.FirstOrDefault(t => t.Id == taskId);
            if (current is null) throw new InvalidOperationException("The selected task no longer exists.");

            KanbanTaskStatus from = current.Status;
            KanbanResult result = KanbanRules.IsExecutionTransition(from, target)
                ? _kanban.ExecutionTransition(projectId.Value, taskId, target)
                : _kanban.MoveTask(projectId.Value, taskId, target, insertionIndex: 0);

            if (!result.Success) throw new InvalidOperationException(result.Message);

            CliKanbanLink? linkDto = null;
            if (_links.Get(taskId) is KanbanAgentLink existing)
            {
                var updated = existing with
                {
                    Status = target.ToString(),
                    LastNote = args.Note ?? existing.LastNote,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                _links.Upsert(updated);
                _links.Save();
                linkDto = MapLink(updated);
            }

            return Task.FromResult(new CliKanbanMoveResult(
                taskId, from.ToString(), target.ToString(), from != target, linkDto, null));
        }

        public Task<CliKanbanLink?> KanbanLinkAsync(CliKanbanLinkArgs args, CancellationToken cancellation) =>
            throw new InvalidOperationException("KanbanLinkAsync is not served by KanbanDelegationHost; the canned InMemoryCliHost covers the link verb.");

        public Task<CliKanbanSendHomeResult> KanbanSendHomeAsync(CliKanbanSendHomeArgs args, CancellationToken cancellation) =>
            throw new InvalidOperationException("KanbanSendHomeAsync is not served by KanbanDelegationHost; the canned InMemoryCliHost covers the send-home verb.");

        public Task<IReadOnlyList<SkillManifest>> ListSkillsAsync(CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<SkillManifest> CreateSkillAsync(string slug, string name, string description, string body,
            IReadOnlyList<string>? tags, string? category, CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<SkillImportResult> ImportSkillsAsync(string? folderPath, CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<IReadOnlyList<AgentTemplate>> ListTemplatesAsync(CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<AgentTemplate> CreateTemplateAsync(string name, string profileId, string? roleText, string? rulesText,
            IReadOnlyList<string> skillIds, bool ignoreProjectSkills, bool ignoreTeamSkills, CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<CliCreatedCardResult> CreateCardAsync(string templateNameOrId, double x, double y, string? taskId, CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<CliCardSkillsResult> SetCardSkillsAsync(string cardIdOrName, IReadOnlyList<string> skillIds,
            bool? ignoreProjectSkills, bool? ignoreTeamSkills, CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");
        public Task<CliCreatedTeamResult> CreateTeamAsync(string name, IReadOnlyList<string> templateNamesOrIds,
            double? x, double? y, IReadOnlyList<string>? skillIds, bool ignoreProjectSkills, CancellationToken cancellation) =>
            throw new InvalidOperationException("Non-kanban verbs are not served by KanbanDelegationHost.");

        private Guid? InferProjectId(string? explicitProject, Guid? taskId, Guid? cardId)
        {
            if (!string.IsNullOrWhiteSpace(explicitProject))
                return _kanban.ResolveProject(explicitProject);

            KanbanAgentLink? link = null;
            if (taskId is Guid t) link = _links.Get(t);
            if (link is null && cardId is Guid c) link = _links.GetByCard(c);
            return link?.ProjectId;
        }

        private Guid? ResolveOptionalCard(string? idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName)) return null;
            if (Guid.TryParse(idOrName, out Guid id)) return id;
            throw new KeyNotFoundException($"Agent card '{idOrName}' not found.");
        }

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

        private static InvalidOperationException ProjectNotFound() =>
            new("The project is unavailable on this desktop. Reopen its board and try again.");
    }
}
