using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed record CliCommandRequest(string Command, JsonElement Args);

internal sealed record CliCommandResponse(bool Ok, object? Data = null, string? Error = null);

internal sealed record CliCreatedCardResult(
    Guid CardId,
    string Name,
    string ProfileId,
    string TaskId,
    double X,
    double Y);

internal sealed record CliCardSkillsResult(
    Guid CardId,
    IReadOnlyList<string> SelectedSkillIds,
    bool IgnoreProjectSkills,
    bool IgnoreTeamSkills);

internal sealed record CliCreatedTeamResult(
    Guid MissionId,
    string Name,
    string TaskId,
    IReadOnlyList<string> SkillIds,
    bool IgnoreProjectSkills,
    int CardCount);

internal sealed record CliKanbanBoardSummary(
    Guid ProjectId,
    string Name,
    string? Folder,
    Guid? BoardId,
    int Total,
    int Ready,
    int Running,
    int Review,
    int Done,
    int Blocked);

internal sealed record CliKanbanSession(
    string? CoreId,
    string? Address,
    ulong? CreatedMilliseconds,
    string? ProfileId);

internal sealed record CliKanbanLink(
    Guid TaskId,
    Guid ProjectId,
    Guid? AgentCardId,
    CliKanbanSession? Session,
    string? WorktreePath,
    string? Branch,
    Guid? TemplateId,
    string? Role,
    string? Status,
    string? LastNote,
    DateTimeOffset UpdatedAtUtc);

internal sealed record CliKanbanTask(
    Guid Id,
    string Title,
    string Status,
    IReadOnlyList<Guid> DependencyIds,
    IReadOnlyList<Guid> UnmetDependencyIds,
    DateTimeOffset UpdatedAtUtc,
    CliKanbanLink? Link);

internal sealed record CliKanbanListResult(
    Guid ProjectId,
    Guid? BoardId,
    IReadOnlyList<CliKanbanTask> Tasks);

internal sealed record CliKanbanClaimResult(
    Guid TaskId,
    string Status,
    CliKanbanLink? Link,
    bool LinkSaved,
    string? Warning);

internal sealed record CliKanbanMoveResult(
    Guid TaskId,
    string FromStatus,
    string ToStatus,
    bool Changed,
    CliKanbanLink? Link,
    string? Warning);

internal sealed record CliKanbanSendHomeResult(
    Guid CardId,
    bool SessionStopped,
    bool SessionDeleted,
    string Cleanup,
    bool WorktreeRemoved,
    bool BranchDeleted,
    string? WorktreePath,
    string? Branch,
    bool ConfirmationRequired,
    IReadOnlyList<string> Warnings);

internal sealed record CliKanbanClaimArgs(
    string? Project,
    string? TaskId,
    string? CardId,
    string? Worktree,
    string? Branch,
    string? TemplateId,
    string? Role,
    string? Note);

internal sealed record CliKanbanMoveArgs(
    string? Project,
    string? TaskId,
    string? Status,
    string? CardId,
    string? Note);

internal sealed record CliKanbanLinkArgs(
    string? TaskId,
    string? CardId,
    string? Worktree,
    string? Branch,
    string? TemplateId,
    string? Role,
    string? Status,
    string? Note);

internal sealed record CliKanbanSendHomeArgs(
    string? CardId,
    string? Cleanup,
    bool? Force);

internal interface ICanvasAgentCliHost
{
    Task<IReadOnlyList<SkillManifest>> ListSkillsAsync(CancellationToken cancellation);

    Task<SkillManifest> CreateSkillAsync(
        string slug,
        string name,
        string description,
        string body,
        IReadOnlyList<string>? tags,
        string? category,
        CancellationToken cancellation);

    Task<SkillImportResult> ImportSkillsAsync(string? folderPath, CancellationToken cancellation);

    Task<IReadOnlyList<AgentTemplate>> ListTemplatesAsync(CancellationToken cancellation);

    Task<AgentTemplate> CreateTemplateAsync(
        string name,
        string profileId,
        string? roleText,
        string? rulesText,
        IReadOnlyList<string> skillIds,
        bool ignoreProjectSkills,
        bool ignoreTeamSkills,
        CancellationToken cancellation);

    Task<CliCreatedCardResult> CreateCardAsync(
        string templateNameOrId,
        double x,
        double y,
        string? taskId,
        CancellationToken cancellation);

    Task<CliCardSkillsResult> SetCardSkillsAsync(
        string cardIdOrName,
        IReadOnlyList<string> skillIds,
        bool? ignoreProjectSkills,
        bool? ignoreTeamSkills,
        CancellationToken cancellation);

    Task<CliCreatedTeamResult> CreateTeamAsync(
        string name,
        IReadOnlyList<string> templateNamesOrIds,
        double? x,
        double? y,
        IReadOnlyList<string>? skillIds,
        bool ignoreProjectSkills,
        CancellationToken cancellation);

    Task<IReadOnlyList<CliKanbanBoardSummary>> KanbanBoardsAsync(CancellationToken cancellation);

    Task<CliKanbanListResult> KanbanListAsync(string? project, string? statusFilter, CancellationToken cancellation);

    Task<CliKanbanClaimResult> KanbanClaimAsync(CliKanbanClaimArgs args, CancellationToken cancellation);

    Task<CliKanbanMoveResult> KanbanMoveAsync(CliKanbanMoveArgs args, CancellationToken cancellation);

    Task<CliKanbanLink?> KanbanLinkAsync(CliKanbanLinkArgs args, CancellationToken cancellation);

    Task<CliKanbanSendHomeResult> KanbanSendHomeAsync(CliKanbanSendHomeArgs args, CancellationToken cancellation);
}
