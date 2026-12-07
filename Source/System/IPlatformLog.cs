using System;

namespace CanvasDesktop.Platform;

/// <summary>
/// Diagnostic sink for the platform layer. Platform services must never reach into the
/// app shell to log, so the writer is supplied by composition instead.
/// </summary>
internal interface IPlatformLog
{
    void Write(string message);
}

/// <summary>
/// Composition root for platform diagnostics. The app shell installs its writer during
/// startup; tests and any early call site fall back to a silent sink.
/// </summary>
internal static class PlatformLog
{
    private static IPlatformLog _current = Silent.Instance;

    internal static IPlatformLog Default => _current;

    internal static void Install(IPlatformLog? log) => _current = log ?? Silent.Instance;

    internal static IPlatformLog Guard(IPlatformLog sink) => new SafeSink(sink);

    private sealed class SafeSink(IPlatformLog sink) : IPlatformLog
    {
        public void Write(string message) { try { sink.Write(message); } catch { } }
    }

    private sealed class Silent : IPlatformLog
    {
        internal static readonly Silent Instance = new();
        public void Write(string message) { }
    }
}
