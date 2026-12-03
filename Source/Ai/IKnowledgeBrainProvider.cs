namespace CanvasDesktop.Agent;

internal sealed record KnowledgeBrainDescription(bool IsAvailable, string StatusText);

internal interface IKnowledgeBrainProvider
{
    KnowledgeBrainDescription Describe(string? selectedBrainId);
}
