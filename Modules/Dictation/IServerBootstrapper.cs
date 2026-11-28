namespace CanvasDesktop.Dictation;

/// <summary>Represents a running local server process instance.</summary>
public interface IServerProcess : IDisposable
{
    /// <summary>Process identifier if running or recently exited.</summary>
    int Id { get; }

    /// <summary>Whether the process has terminated.</summary>
    bool HasExited { get; }

    /// <summary>Process exit code if terminated, or null if still running.</summary>
    int? ExitCode { get; }
}

/// <summary>Bootstraps and launches the local speech-to-text transcription server process on demand.</summary>
public interface IServerBootstrapper
{
    /// <summary>Launches a new local transcription server process using the provided boot options.</summary>
    Task<IServerProcess> LaunchAsync(DictationBootOptions options, CancellationToken cancellationToken = default);
}
