using System.Diagnostics;

namespace CanvasDesktop.Dictation;

/// <summary>
/// Default implementation of <see cref="IServerBootstrapper"/> that launches the transcription
/// server process via <see cref="Process.Start(ProcessStartInfo)"/>.
/// </summary>
public sealed class ProcessServerBootstrapper : IServerBootstrapper
{
    public static ProcessServerBootstrapper Instance { get; } = new();

    private readonly Func<ProcessStartInfo, Process?> _processStarter;

    public ProcessServerBootstrapper(Func<ProcessStartInfo, Process?>? processStarter = null)
    {
        _processStarter = processStarter ?? (info => Process.Start(info));
    }

    public Task<IServerProcess> LaunchAsync(DictationBootOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = CreateStartInfo(options);
        var process = _processStarter(startInfo)
            ?? throw new InvalidOperationException($"Failed to launch dictation server process: {startInfo.FileName}");

        return Task.FromResult<IServerProcess>(new ProcessServerProcess(process));
    }

    /// <summary>
    /// Builds and validates a <see cref="ProcessStartInfo"/> from the given <see cref="DictationBootOptions"/>.
    /// </summary>
    public static ProcessStartInfo CreateStartInfo(DictationBootOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.LaunchCommand))
            throw new ArgumentException("Launch command cannot be empty.", nameof(options));

        string command = options.LaunchCommand.Trim();
        string fileName;
        string arguments;

        if (command.StartsWith('\"'))
        {
            int closingQuote = command.IndexOf('\"', 1);
            if (closingQuote > 0)
            {
                fileName = command[1..closingQuote];
                arguments = command[(closingQuote + 1)..].Trim();
            }
            else
            {
                fileName = command.Trim('\"');
                arguments = string.Empty;
            }
        }
        else
        {
            int spaceIndex = command.IndexOfAny([' ', '\t']);
            if (spaceIndex > 0)
            {
                fileName = command[..spaceIndex];
                arguments = command[spaceIndex..].Trim();
            }
            else
            {
                fileName = command;
                arguments = string.Empty;
            }
        }

        string? workingDirectory = null;
        if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
        {
            string dir = options.WorkingDirectory.Trim();
            if (!Directory.Exists(dir))
                throw new DirectoryNotFoundException($"Working directory does not exist: {dir}");

            workingDirectory = dir;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (workingDirectory != null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        return startInfo;
    }

    private sealed class ProcessServerProcess : IServerProcess
    {
        private readonly Process _process;
        private bool _disposed;

        public ProcessServerProcess(Process process)
        {
            _process = process ?? throw new ArgumentNullException(nameof(process));
        }

        public int Id
        {
            get
            {
                try { return _process.Id; }
                catch { return 0; }
            }
        }

        public bool HasExited
        {
            get
            {
                try { return _process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }

        public int? ExitCode
        {
            get
            {
                try { return _process.HasExited ? _process.ExitCode : null; }
                catch { return null; }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _process.Dispose();
        }
    }
}
