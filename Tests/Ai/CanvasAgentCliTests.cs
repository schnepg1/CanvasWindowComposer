using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class CanvasAgentCliTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "CanvasAgentCliTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void TryParseCliArgs_ParsesAllSupportedCommandsAndFlags()
    {
        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["skill", "create", "--name", "API Audit", "--description", "Checks APIs", "--body", "# Body", "--tags", "api,rest", "--category", "qa"],
            out CliCommandRequest? skillReq, out string? err1, out bool help1));
        Assert.Null(err1);
        Assert.False(help1);
        Assert.Equal("skill create", skillReq!.Command);
        Assert.Equal("API Audit", skillReq.Args.GetProperty("name").GetString());
        Assert.Equal("api,rest", skillReq.Args.GetProperty("tags").GetString());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["template", "create", "--name", "Reviewer", "--profile", "claude", "--skills", "a,b", "--ignore-project-skills", "--ignore-team-skills"],
            out CliCommandRequest? tplReq, out _, out _));
        Assert.Equal("template create", tplReq!.Command);
        Assert.True(tplReq.Args.GetProperty("ignoreProjectSkills").GetBoolean());
        Assert.True(tplReq.Args.GetProperty("ignoreTeamSkills").GetBoolean());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["card", "create", "--template", "Reviewer", "--x", "125.5", "--y", "-40", "--task", "task-1"],
            out CliCommandRequest? cardReq, out _, out _));
        Assert.Equal("card create", cardReq!.Command);
        Assert.Equal(125.5, cardReq.Args.GetProperty("x").GetDouble());
        Assert.Equal(-40, cardReq.Args.GetProperty("y").GetDouble());
        Assert.Equal("task-1", cardReq.Args.GetProperty("task").GetString());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["card", "set-skills", "--card", "Reviewer", "--skills", "s1,s2", "--ignore-project-skills", "false"],
            out CliCommandRequest? setSkillsReq, out _, out _));
        Assert.Equal("card set-skills", setSkillsReq!.Command);
        Assert.False(setSkillsReq.Args.GetProperty("ignoreProjectSkills").GetBoolean());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["team", "create", "--name", "Alpha", "--templates", "Reviewer,Architect", "--skills", "git", "--ignore-project-skills"],
            out CliCommandRequest? teamReq, out _, out _));
        Assert.Equal("team create", teamReq!.Command);
        Assert.Equal("Alpha", teamReq.Args.GetProperty("name").GetString());
        Assert.True(teamReq.Args.GetProperty("ignoreProjectSkills").GetBoolean());
    }

    [Fact]
    public void TryParseCliArgs_HandlesHelpAndInvalidInputs()
    {
        Assert.False(CanvasAgentCliDispatcher.TryParseCliArgs(["--help"], out _, out string? errHelp, out bool showHelp));
        Assert.True(showHelp);
        Assert.Null(errHelp);

        Assert.False(CanvasAgentCliDispatcher.TryParseCliArgs([], out _, out string? errEmpty, out bool showEmpty));
        Assert.False(showEmpty);
        Assert.NotNull(errEmpty);

        Assert.False(CanvasAgentCliDispatcher.TryParseCliArgs(["skill", "create", "positional"], out _, out string? errPos, out _));
        Assert.Contains("positional", errPos, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IpcServer_RoundTrip_ExecutesSkillTemplateCardAndTeamCommands()
    {
        string libraryRoot = Path.Combine(_tempDir, "skills");
        string externalRoot = Path.Combine(_tempDir, "external");
        string extSkill = Path.Combine(externalRoot, "ext-skill");
        Directory.CreateDirectory(extSkill);
        File.WriteAllText(Path.Combine(extSkill, "SKILL.md"), """
            ---
            name: External Skill
            description: Imported skill for CLI test.
            ---
            """);

        using var library = new SkillLibraryService(
            libraryRoot,
            new SkillLibraryImporter(libraryRoot, [("codex", externalRoot)]),
            enableWatcher: false);
        var templates = new AgentTemplateStore(Path.Combine(_tempDir, "agent-templates.json"));
        var host = new InMemoryCliHost(library, templates);
        var dispatcher = new CanvasAgentCliDispatcher(host);

        string pipeName = "CanvasDesktop.AgentCli.Test." + Guid.NewGuid().ToString("N");
        using var server = new CanvasAgentIpcServer(dispatcher, pipeName);
        server.Start();

        // 1. skill create & skill list & skill import
        CliCommandResponse createSkillResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("skill create", JsonSerializer.SerializeToElement(new
            {
                name = "Win32 Auditor",
                description = "Audits HWND and GDI handle lifetimes.",
                body = "# Win32 Auditor",
                tags = new[] { "win32", "audit" }
            })),
            pipeName);
        Assert.True(createSkillResp.Ok, createSkillResp.Error);

        CliCommandResponse importResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("skill import", JsonSerializer.SerializeToElement(new { })),
            pipeName);
        Assert.True(importResp.Ok, importResp.Error);

        CliCommandResponse listSkillsResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("skill list", JsonSerializer.SerializeToElement(new { })),
            pipeName);
        Assert.True(listSkillsResp.Ok, listSkillsResp.Error);
        Assert.Equal(2, library.Skills.Count);
        Assert.NotNull(library.FindById("win32-auditor"));
        Assert.NotNull(library.FindById("ext-skill"));

        // 2. template create & template list
        CliCommandResponse createTplResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("template create", JsonSerializer.SerializeToElement(new
            {
                name = "Reviewer",
                profile = "claude",
                role = "Review PRs",
                rules = "Never skip tests",
                skills = new[] { "win32-auditor" }
            })),
            pipeName);
        Assert.True(createTplResp.Ok, createTplResp.Error);

        CliCommandResponse listTplResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("template list", JsonSerializer.SerializeToElement(new { })),
            pipeName);
        Assert.True(listTplResp.Ok, listTplResp.Error);
        Assert.Single(templates.Templates);

        // 3. card create & card set-skills
        CliCommandResponse createCardResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("card create", JsonSerializer.SerializeToElement(new
            {
                template = "Reviewer",
                x = 150,
                y = 250
            })),
            pipeName);
        Assert.True(createCardResp.Ok, createCardResp.Error);
        var card = Assert.Single(host.Cards);
        Assert.Equal(150, card.Bounds.X);
        Assert.Equal(250, card.Bounds.Y);

        CliCommandResponse setSkillsResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("card set-skills", JsonSerializer.SerializeToElement(new
            {
                card = card.Id.ToString(),
                skills = "win32-auditor,ext-skill",
                ignoreProjectSkills = true
            })),
            pipeName);
        Assert.True(setSkillsResp.Ok, setSkillsResp.Error);
        AgentPlugSlotState? skillsSlot = host.Cards[0].AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
        Assert.NotNull(skillsSlot);
        Assert.True(skillsSlot!.IgnoreProjectSkills);
        Assert.Equal(["win32-auditor", "ext-skill"], skillsSlot.SelectedSkillIds!.Value.ToArray());

        // 4. team create
        CliCommandResponse createTeamResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("team create", JsonSerializer.SerializeToElement(new
            {
                name = "Verification Squad",
                templates = new[] { "Reviewer" },
                x = 500,
                y = 600,
                skills = new[] { "ext-skill" },
                ignoreProjectSkills = true
            })),
            pipeName);
        Assert.True(createTeamResp.Ok, createTeamResp.Error);
        var team = Assert.Single(host.Teams);
        Assert.Equal("Verification Squad", team.Name);
        Assert.Equal(["ext-skill"], team.SkillIds);
        Assert.True(team.IgnoreProjectSkills);
        Assert.Equal(1, team.CardCount);
        Assert.Equal(2, host.Cards.Count);

        // 5. Error handling: unknown command & missing arg
        CliCommandResponse unknownResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("unknown verb", JsonSerializer.SerializeToElement(new { })),
            pipeName);
        Assert.False(unknownResp.Ok);
        Assert.Contains("Unknown command", unknownResp.Error, StringComparison.OrdinalIgnoreCase);

        CliCommandResponse missingArgResp = await CanvasAgentCliClient.SendAsync(
            new CliCommandRequest("card create", JsonSerializer.SerializeToElement(new { })),
            pipeName);
        Assert.False(missingArgResp.Ok);
        Assert.Contains("template", missingArgResp.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IpcServer_MarshalsUiMutationsOntoDispatcherThread()
    {
        int uiThreadId = -1;
        using var ready = new ManualResetEventSlim(false);
        Dispatcher? dispatcher = null;

        var uiThread = new Thread(() =>
        {
            uiThreadId = Environment.CurrentManagedThreadId;
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.IsBackground = true;
        uiThread.Start();
        ready.Wait();

        try
        {
            int observedThreadId = -1;
            string pipeName = "CanvasDesktop.AgentCli.Disp." + Guid.NewGuid().ToString("N");
            using var server = new CanvasAgentIpcServer(async (req, ct) =>
            {
                observedThreadId = await dispatcher!.InvokeAsync(() => Environment.CurrentManagedThreadId);
                return new CliCommandResponse(true, new { threadId = observedThreadId });
            }, pipeName);
            server.Start();

            CliCommandResponse resp = await CanvasAgentCliClient.SendAsync(
                new CliCommandRequest("skill list", JsonSerializer.SerializeToElement(new { })),
                pipeName);

            Assert.True(resp.Ok);
            Assert.Equal(uiThreadId, observedThreadId);
        }
        finally
        {
            dispatcher?.InvokeShutdown();
            uiThread.Join(1000);
        }
    }

    [Fact]
    public async Task IpcServer_MalformedJson_ReturnsErrorResponseWithoutCrashing()
    {
        string pipeName = "CanvasDesktop.AgentCli.Malformed." + Guid.NewGuid().ToString("N");
        using var server = new CanvasAgentIpcServer((_, _) => Task.FromResult(new CliCommandResponse(true)), pipeName);
        server.Start();

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        await using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync("{not-valid-json");

        using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
        string? line = await reader.ReadLineAsync();
        Assert.NotNull(line);
        CliCommandResponse? resp = JsonSerializer.Deserialize<CliCommandResponse>(line!, CanvasAgentIpcServer.JsonOptions);
        Assert.NotNull(resp);
        Assert.False(resp!.Ok);
        Assert.Contains("Malformed JSON", resp.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Program_RunCliCommand_ReturnsZeroOnSuccessAndOneOnFailure()
    {
        string libraryRoot = Path.Combine(_tempDir, "skills");
        using var library = new SkillLibraryService(libraryRoot, enableWatcher: false);
        var templates = new AgentTemplateStore(Path.Combine(_tempDir, "agent-templates.json"));
        var host = new InMemoryCliHost(library, templates);
        string pipeName = "CanvasDesktop.AgentCli.Prog." + Guid.NewGuid().ToString("N");

        using var server = new CanvasAgentIpcServer(new CanvasAgentCliDispatcher(host), pipeName);
        server.Start();

        int helpExit = Program.RunCliCommand(["--help"], pipeName);
        Assert.Equal(0, helpExit);

        int okExit = Program.RunCliCommand(
            ["skill", "create", "--name", "Cli Created", "--description", "Created via Program.RunCliCommand"],
            pipeName);
        Assert.Equal(0, okExit);
        Assert.NotNull(library.FindById("cli-created"));

        int missingServerExit = Program.RunCliCommand(["skill", "list"], pipeName + ".missing");
        Assert.Equal(1, missingServerExit);
    }

    [Fact]
    public void TryParseCliArgs_ParsesKanbanCommandsAndForceFlag()
    {
        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["kanban", "claim", "--task", "t1", "--project", "p1", "--card", "Reviewer", "--role", "programmer", "--worktree", "C:\\wt", "--branch", "agent/x"],
            out CliCommandRequest? claimReq, out string? err1, out bool help1));
        Assert.Null(err1);
        Assert.False(help1);
        Assert.Equal("kanban claim", claimReq!.Command);
        Assert.Equal("t1", claimReq.Args.GetProperty("task").GetString());
        Assert.Equal("p1", claimReq.Args.GetProperty("project").GetString());
        Assert.Equal("Reviewer", claimReq.Args.GetProperty("card").GetString());
        Assert.Equal("programmer", claimReq.Args.GetProperty("role").GetString());
        Assert.Equal("C:\\wt", claimReq.Args.GetProperty("worktree").GetString());
        Assert.Equal("agent/x", claimReq.Args.GetProperty("branch").GetString());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["kanban", "move", "--task", "t1", "--status", "review", "--note", "handoff"],
            out CliCommandRequest? moveReq, out _, out _));
        Assert.Equal("kanban move", moveReq!.Command);
        Assert.Equal("review", moveReq.Args.GetProperty("status").GetString());
        Assert.Equal("handoff", moveReq.Args.GetProperty("note").GetString());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["kanban", "send-home", "--card", "c1", "--cleanup", "all", "--force", "false"],
            out CliCommandRequest? homeReq, out _, out _));
        Assert.Equal("kanban send-home", homeReq!.Command);
        Assert.Equal("all", homeReq.Args.GetProperty("cleanup").GetString());
        Assert.False(homeReq.Args.GetProperty("force").GetBoolean());

        Assert.True(CanvasAgentCliDispatcher.TryParseCliArgs(
            ["kanban", "send-home", "--card", "c1", "--force"],
            out CliCommandRequest? bareForceReq, out _, out _));
        Assert.True(bareForceReq!.Args.GetProperty("force").GetBoolean());
    }

    [Fact]
    public async Task IpcServer_RoundTrip_KanbanVerbsRouteToHost()
    {
        string libraryRoot = Path.Combine(_tempDir, "skills-kanban");
        using var library = new SkillLibraryService(libraryRoot, enableWatcher: false);
        var templates = new AgentTemplateStore(Path.Combine(_tempDir, "agent-templates-kanban.json"));
        var host = new InMemoryCliHost(library, templates);
        var dispatcher = new CanvasAgentCliDispatcher(host);

        string pipeName = "CanvasDesktop.AgentCli.Kanban." + Guid.NewGuid().ToString("N");
        using var server = new CanvasAgentIpcServer(dispatcher, pipeName);
        server.Start();

        var projectId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var cardId = Guid.NewGuid();

        async Task<CliCommandResponse> SendAsync(string command, object args) =>
            await CanvasAgentCliClient.SendAsync(
                new CliCommandRequest(command, JsonSerializer.SerializeToElement(args)), pipeName);

        CliCommandResponse boards = await SendAsync("kanban boards", new { });
        Assert.True(boards.Ok, boards.Error);

        CliCommandResponse list = await SendAsync("kanban list", new { project = projectId, status = "ready" });
        Assert.True(list.Ok, list.Error);

        CliCommandResponse claim = await SendAsync("kanban claim", new
        {
            task = taskId,
            project = projectId,
            card = cardId,
            role = "programmer",
            worktree = "C:\\wt",
            branch = "agent/x"
        });
        Assert.True(claim.Ok, claim.Error);
        Assert.Single(host.ClaimCalls);
        Assert.Equal(taskId.ToString(), host.ClaimCalls[0].TaskId);
        Assert.Equal("programmer", host.ClaimCalls[0].Role);
        Assert.Equal("agent/x", host.ClaimCalls[0].Branch);

        CliCommandResponse move = await SendAsync("kanban move", new { task = taskId, status = "review", note = "handoff" });
        Assert.True(move.Ok, move.Error);
        Assert.Single(host.MoveCalls);
        Assert.Equal("review", host.MoveCalls[0].Status);
        Assert.Equal("handoff", host.MoveCalls[0].Note);

        CliCommandResponse link = await SendAsync("kanban link", new { task = taskId, role = "reviewer", status = "review" });
        Assert.True(link.Ok, link.Error);
        Assert.Single(host.LinkCalls);
        Assert.Equal("reviewer", host.LinkCalls[0].Role);

        CliCommandResponse home = await SendAsync("kanban send-home", new { card = cardId });
        Assert.True(home.Ok, home.Error);
        Assert.Single(host.SendHomeCalls);
        Assert.Equal(cardId.ToString(), host.SendHomeCalls[0].CardId);
        JsonElement keepData = Assert.IsType<JsonElement>(home.Data);
        Assert.Equal("keep", keepData.GetProperty("cleanup").GetString());
        Assert.False(keepData.GetProperty("confirmationRequired").GetBoolean());
        Assert.False(keepData.GetProperty("worktreeRemoved").GetBoolean());

        CliCommandResponse homeAll = await SendAsync("kanban send-home", new { card = cardId, cleanup = "all", force = true });
        Assert.True(homeAll.Ok, homeAll.Error);
        Assert.Equal(2, host.SendHomeCalls.Count);
        Assert.Equal("all", host.SendHomeCalls[1].Cleanup);
        JsonElement allData = Assert.IsType<JsonElement>(homeAll.Data);
        Assert.True(allData.GetProperty("confirmationRequired").GetBoolean());
        Assert.False(allData.GetProperty("worktreeRemoved").GetBoolean());
        Assert.False(allData.GetProperty("branchDeleted").GetBoolean());
        Assert.NotEmpty(allData.GetProperty("warnings").EnumerateArray());

        CliCommandResponse missingTask = await SendAsync("kanban claim", new { project = projectId });
        Assert.False(missingTask.Ok);
        Assert.Contains("task", missingTask.Error, StringComparison.OrdinalIgnoreCase);

        CliCommandResponse unknown = await SendAsync("kanban frobnicate", new { });
        Assert.False(unknown.Ok);
        Assert.Contains("Unknown command", unknown.Error, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class InMemoryCliHost(SkillLibraryService library, AgentTemplateStore templates) : ICanvasAgentCliHost
    {
        private readonly Guid _desktopId = Guid.NewGuid();
        public List<CanvasAnnotation> Cards { get; } = [];
        public List<CliCreatedTeamResult> Teams { get; } = [];

        public async Task<IReadOnlyList<SkillManifest>> ListSkillsAsync(CancellationToken cancellation)
        {
            await library.RefreshAsync(runImport: false, cancellation);
            return library.Skills;
        }

        public Task<SkillManifest> CreateSkillAsync(
            string slug, string name, string description, string body,
            IReadOnlyList<string>? tags, string? category, CancellationToken cancellation) =>
            library.AddOrUpdateLocalSkillAsync(slug, name, description, body, tags, category, cancellation);

        public Task<SkillImportResult> ImportSkillsAsync(string? folderPath, CancellationToken cancellation) =>
            library.ImportExternalAsync(cancellation);

        public Task<IReadOnlyList<AgentTemplate>> ListTemplatesAsync(CancellationToken cancellation) =>
            Task.FromResult(templates.Templates);

        public Task<AgentTemplate> CreateTemplateAsync(
            string name, string profileId, string? roleText, string? rulesText,
            IReadOnlyList<string> skillIds, bool ignoreProjectSkills, bool ignoreTeamSkills,
            CancellationToken cancellation)
        {
            var saved = templates.Save(new AgentTemplate(
                Guid.NewGuid(), name, profileId, roleText, rulesText,
                skillIds, ignoreProjectSkills, ignoreTeamSkills,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            return Task.FromResult(saved);
        }

        public Task<CliCreatedCardResult> CreateCardAsync(
            string templateNameOrId, double x, double y, string? taskId, CancellationToken cancellation)
        {
            AgentTemplate tpl = templates.Find(templateNameOrId)
                ?? throw new KeyNotFoundException($"Agent template '{templateNameOrId}' not found.");
            IReadOnlyList<CanvasAnnotation> batch = AgentTemplateCardFactory.BuildCardBatch(
                tpl, _desktopId, new CanvasPoint(x, y), taskId);
            Cards.Add(batch[0]);
            return Task.FromResult(new CliCreatedCardResult(
                batch[0].Id, batch[0].Text, batch[0].AgentRole, batch[0].AgentTaskId, x, y));
        }

        public Task<CliCardSkillsResult> SetCardSkillsAsync(
            string cardIdOrName, IReadOnlyList<string> skillIds,
            bool? ignoreProjectSkills, bool? ignoreTeamSkills, CancellationToken cancellation)
        {
            int idx = Cards.FindIndex(c => c.Id.ToString().Equals(cardIdOrName, StringComparison.OrdinalIgnoreCase)
                || c.Text.Equals(cardIdOrName, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                throw new KeyNotFoundException($"Agent card '{cardIdOrName}' not found.");

            CanvasAnnotation card = Cards[idx];
            AgentPlugSlotState? existing = card.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
            bool effProj = ignoreProjectSkills ?? existing?.IgnoreProjectSkills ?? false;
            bool effTeam = ignoreTeamSkills ?? existing?.IgnoreTeamSkills ?? false;
            ImmutableArray<string> normalized = skillIds.ToImmutableArray();
            var updatedSlot = (existing ?? new AgentPlugSlotState(AgentPlugKind.Skills, false, default)) with
            {
                SelectedSkillIds = normalized,
                IgnoreProjectSkills = effProj,
                IgnoreTeamSkills = effTeam
            };
            var slots = card.AgentPlugs?.Slots ?? [];
            slots = existing is not null ? slots.Replace(existing, updatedSlot) : slots.Add(updatedSlot);
            Cards[idx] = card with { AgentPlugs = (card.AgentPlugs ?? new()) with { Slots = slots } };

            return Task.FromResult(new CliCardSkillsResult(card.Id, skillIds, effProj, effTeam));
        }

        public Task<CliCreatedTeamResult> CreateTeamAsync(
            string name, IReadOnlyList<string> templateNamesOrIds,
            double? x, double? y, IReadOnlyList<string>? skillIds,
            bool ignoreProjectSkills, CancellationToken cancellation)
        {
            string taskId = Guid.NewGuid().ToString("N");
            int count = 0;
            foreach (string q in templateNamesOrIds)
            {
                AgentTemplate tpl = templates.Find(q)
                    ?? throw new KeyNotFoundException($"Agent template '{q}' not found.");
                var batch = AgentTemplateCardFactory.BuildCardBatch(
                    tpl, _desktopId, new CanvasPoint(x ?? 0, y ?? 0), taskId);
                Cards.Add(batch[0]);
                count++;
            }

            var team = new CliCreatedTeamResult(
                Guid.NewGuid(), name, taskId, skillIds ?? [], ignoreProjectSkills, count);
            Teams.Add(team);
            return Task.FromResult(team);
        }

        public List<CliKanbanClaimArgs> ClaimCalls { get; } = [];
        public List<CliKanbanMoveArgs> MoveCalls { get; } = [];
        public List<CliKanbanLinkArgs> LinkCalls { get; } = [];
        public List<CliKanbanSendHomeArgs> SendHomeCalls { get; } = [];
        public List<CliKanbanBoardSummary> Boards { get; } = [];

        public Task<IReadOnlyList<CliKanbanBoardSummary>> KanbanBoardsAsync(CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<CliKanbanBoardSummary>>(Boards);

        public Task<CliKanbanListResult> KanbanListAsync(string? project, string? statusFilter, CancellationToken cancellation)
        {
            Guid projectId = Guid.TryParse(project, out Guid p) ? p : Guid.NewGuid();
            return Task.FromResult(new CliKanbanListResult(projectId, null, []));
        }

        public Task<CliKanbanClaimResult> KanbanClaimAsync(CliKanbanClaimArgs args, CancellationToken cancellation)
        {
            ClaimCalls.Add(args);
            Guid taskId = Guid.TryParse(args.TaskId, out Guid t) ? t : Guid.Empty;
            Guid? cardId = Guid.TryParse(args.CardId, out Guid c) ? c : null;
            var link = new CliKanbanLink(
                taskId, Guid.NewGuid(), cardId, null,
                args.Worktree, args.Branch, null, args.Role, "Running", args.Note, DateTimeOffset.UtcNow);
            return Task.FromResult(new CliKanbanClaimResult(taskId, "Running", link, true, null));
        }

        public Task<CliKanbanMoveResult> KanbanMoveAsync(CliKanbanMoveArgs args, CancellationToken cancellation)
        {
            MoveCalls.Add(args);
            Guid taskId = Guid.TryParse(args.TaskId, out Guid t) ? t : Guid.Empty;
            string to = string.IsNullOrWhiteSpace(args.Status) ? "review" : args.Status;
            return Task.FromResult(new CliKanbanMoveResult(taskId, "Running", to, true, null, null));
        }

        public Task<CliKanbanLink?> KanbanLinkAsync(CliKanbanLinkArgs args, CancellationToken cancellation)
        {
            LinkCalls.Add(args);
            Guid taskId = Guid.TryParse(args.TaskId, out Guid t) ? t : Guid.Empty;
            Guid? cardId = Guid.TryParse(args.CardId, out Guid c) ? c : null;
            var link = new CliKanbanLink(
                taskId, Guid.NewGuid(), cardId, null,
                args.Worktree, args.Branch, null, args.Role, args.Status, args.Note, DateTimeOffset.UtcNow);
            return Task.FromResult<CliKanbanLink?>(link);
        }

        public Task<CliKanbanSendHomeResult> KanbanSendHomeAsync(CliKanbanSendHomeArgs args, CancellationToken cancellation)
        {
            SendHomeCalls.Add(args);
            Guid cardId = Guid.TryParse(args.CardId, out Guid c) ? c : Guid.Empty;
            string cleanup = string.IsNullOrWhiteSpace(args.Cleanup) ? "keep" : args.Cleanup.Trim().ToLowerInvariant();
            var warnings = new List<string>();
            bool confirmationRequired = false;
            if (cleanup != "keep")
            {
                confirmationRequired = true;
                warnings.Add("Worktree/branch cleanup is not available in this build (arrives in a later phase). No worktree or branch was removed.");
            }
            var result = new CliKanbanSendHomeResult(
                cardId, true, false, cleanup, false, false, null, null,
                confirmationRequired, warnings);
            return Task.FromResult(result);
        }
    }
}
