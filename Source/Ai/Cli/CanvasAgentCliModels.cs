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
}
