using System;
using System.Collections.Generic;

namespace CanvasDesktop.Agent;

/// <summary>
/// Declarative specification for an AI agent platform supported by Canvas and Herdr.
/// </summary>
internal sealed record AgentProfile(
    string Id,
    string DisplayName,
    string Subtitle,
    string[] CandidateExecutables,
    string[] DefaultArgs,
    string AccentColorHex
)
{
    public bool IsLocalStrata => Id is "strata-opencode" or "strata-developer" or "strata-full";
}
