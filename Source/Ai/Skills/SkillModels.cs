using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CanvasDesktop.Agent;

internal enum SkillOriginKind
{
    Local,
    Imported,
    Bundled,
    Marketplace
}

internal sealed record SkillManifest(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Tags,
    string? Category,
    string FolderPath,
    SkillOriginKind Origin,
    string? SourceCli = null,
    string? SourcePath = null);

internal sealed record SkillOriginMetadata(
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    SkillOriginKind Origin,
    string? SourceCli,
    string? SourcePath,
    string? ContentHash,
    DateTimeOffset ImportedAtUtc);
