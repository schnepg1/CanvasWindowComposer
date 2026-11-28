using System.Diagnostics;
using CanvasDesktop.Dictation;

namespace CanvasDesktop.Dictation.Tests;

public class ProcessServerBootstrapperTests
{
    [Fact]
    public void CreateStartInfoThrowsWhenOptionsNull()
    {
        Assert.Throws<ArgumentNullException>(() => ProcessServerBootstrapper.CreateStartInfo(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void CreateStartInfoThrowsWhenLaunchCommandEmptyOrWhitespace(string? command)
    {
        var options = new DictationBootOptions(AutoStart: true, LaunchCommand: command);
        Assert.Throws<ArgumentException>(() => ProcessServerBootstrapper.CreateStartInfo(options));
    }

    [Fact]
    public void CreateStartInfoParsesPlainCommandWithoutArguments()
    {
        var options = new DictationBootOptions(AutoStart: true, LaunchCommand: "python.exe");
        var psi = ProcessServerBootstrapper.CreateStartInfo(options);

        Assert.Equal("python.exe", psi.FileName);
        Assert.Equal(string.Empty, psi.Arguments);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
        Assert.Equal(string.Empty, psi.WorkingDirectory);
    }

    [Fact]
    public void CreateStartInfoParsesCommandWithArguments()
    {
        var options = new DictationBootOptions(AutoStart: true, LaunchCommand: "python server.py --port 8765 --mode mic");
        var psi = ProcessServerBootstrapper.CreateStartInfo(options);

        Assert.Equal("python", psi.FileName);
        Assert.Equal("server.py --port 8765 --mode mic", psi.Arguments);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
    }

    [Fact]
    public void CreateStartInfoParsesQuotedFileNameWithSpacesAndArguments()
    {
        var options = new DictationBootOptions(
            AutoStart: true,
            LaunchCommand: "\"C:\\Program Files\\Python 3.12\\python.exe\" \"G:\\Scripts\\server.py\" --port 8765");
        var psi = ProcessServerBootstrapper.CreateStartInfo(options);

        Assert.Equal("C:\\Program Files\\Python 3.12\\python.exe", psi.FileName);
        Assert.Equal("\"G:\\Scripts\\server.py\" --port 8765", psi.Arguments);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
    }

    [Fact]
    public void CreateStartInfoParsesQuotedFileNameWithoutArguments()
    {
        var options = new DictationBootOptions(
            AutoStart: true,
            LaunchCommand: "\"C:\\Tools\\dictation_server.exe\"");
        var psi = ProcessServerBootstrapper.CreateStartInfo(options);

        Assert.Equal("C:\\Tools\\dictation_server.exe", psi.FileName);
        Assert.Equal(string.Empty, psi.Arguments);
    }

    [Fact]
    public void CreateStartInfoSetsValidWorkingDirectory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "dictation-boot-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var options = new DictationBootOptions(
                AutoStart: true,
                LaunchCommand: "python server.py",
                WorkingDirectory: tempDir);
            var psi = ProcessServerBootstrapper.CreateStartInfo(options);

            Assert.Equal(tempDir, psi.WorkingDirectory);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CreateStartInfoThrowsWhenWorkingDirectoryDoesNotExist()
    {
        string nonExistent = Path.Combine(Path.GetTempPath(), "non-existent-" + Guid.NewGuid().ToString("N"));
        var options = new DictationBootOptions(
            AutoStart: true,
            LaunchCommand: "python server.py",
            WorkingDirectory: nonExistent);

        Assert.Throws<DirectoryNotFoundException>(() => ProcessServerBootstrapper.CreateStartInfo(options));
    }

    [Fact]
    public async Task LaunchAsyncThrowsWhenCancelled()
    {
        var bootstrapper = new ProcessServerBootstrapper();
        var options = new DictationBootOptions(AutoStart: true, LaunchCommand: "python.exe");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            bootstrapper.LaunchAsync(options, cts.Token));
    }

    [Fact]
    public async Task LaunchAsyncThrowsInvalidOperationWhenStarterReturnsNull()
    {
        var bootstrapper = new ProcessServerBootstrapper(info => null);
        var options = new DictationBootOptions(AutoStart: true, LaunchCommand: "python.exe");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bootstrapper.LaunchAsync(options));
    }
}
