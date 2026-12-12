using System;

namespace CanvasDesktop.Overlays;

/// <summary>Creates the presentation pane for an agent card's live session.</summary>
internal static class AgentConsolePaneFactory
{
    internal static IAgentConsolePane Create(IAgentSessionManager herdr, Guid cardId,
        AgentProfile profile, AgentConsoleMode mode, string? workingFolder = null)
        => mode == AgentConsoleMode.Chat
            ? new AgentChatPane(herdr, cardId, profile, workingFolder: workingFolder)
            : new AgentTerminalPane(herdr, cardId);
}
