namespace CanvasDesktop.Agent;

internal sealed class NullKnowledgeBrainProvider : IKnowledgeBrainProvider
{
    private static readonly KnowledgeBrainDescription Placeholder = new(false, "Knowledge Brain — Modul folgt");

    public KnowledgeBrainDescription Describe(string? selectedBrainId) => Placeholder;
}
