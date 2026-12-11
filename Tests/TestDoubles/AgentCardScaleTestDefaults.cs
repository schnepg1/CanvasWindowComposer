using System;
using System.IO;
using System.Runtime.CompilerServices;
using CanvasDesktop.Overlays;

namespace CanvasDesktop.Tests;

/// <summary>
/// Keeps the developer's persisted card scale out of the test process. Layout tests
/// assert the shipped defaults; without this the machine's real settings leak in.
/// </summary>
internal static class AgentCardScaleTestDefaults
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        AgentCardScale.SettingsPath = Path.Combine(
            Path.GetTempPath(),
            "canvas-agent-card-scale-tests-" + Guid.NewGuid().ToString("N"),
            "agent-card-scale.json");
    }
}
