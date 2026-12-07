using System;

namespace CanvasDesktop.Platform;

// Logging is best-effort, including from hooks and cleanup paths.
internal static class DiagnosticLog
{
    internal static void Write(Action<string>? sink, string message)
    {
        try { sink?.Invoke(message); }
        catch { /* Diagnostics must not interrupt hook processing or cleanup. */ }
    }
}
