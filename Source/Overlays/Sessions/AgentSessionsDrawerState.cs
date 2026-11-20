using System;

namespace CanvasDesktop;

/// <summary>UI-independent fold lifecycle for the explicitly opened agent sessions drawer.</summary>
internal sealed class AgentSessionsDrawerState
{
    public bool IsOpen { get; private set; }

    public void Open() => IsOpen = true;

    public void Close() => IsOpen = false;
}