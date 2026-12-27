using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

public record GitWorktreeInfo(
    bool IsGitRepo,
    bool IsWorktree,
    string? RepoRoot,
    string? BranchName,
    string? WorktreeName);

internal sealed record GitWorktreeStatus(
    bool IsLinkedWorktree,
    bool IsDirty,
    int UncommittedCount,
    bool HasUpstream,
    int? UnpushedCommitCount,
    string? Branch,
    string? RepoRoot,
    string? WorktreePath);

internal sealed record GitExecResult(bool Ok, int ExitCode, string StdOut, string StdErr);

public static class GitWorktreeHelper
{
    public static string FormatEnvironmentLabel(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return "📁 (no directory)";

        try
        {
            var info = GetWorktreeInfo(folder);
            if (info.IsWorktree)
            {
                var repo = Path.GetFileName((info.RepoRoot ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(repo))
                    repo = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var branch = string.IsNullOrEmpty(info.BranchName) ? "unknown" : info.BranchName;
                return $"🌿 {repo} ↳ {branch}";
            }

            if (info.IsGitRepo)
            {
                var repo = Path.GetFileName((info.RepoRoot ?? folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var branch = string.IsNullOrEmpty(info.BranchName) ? "HEAD" : info.BranchName;
                return $"📁 {repo} [{branch}]";
            }

            var folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(folderName))
                folderName = folder;
            return $"📁 {folderName}";
        }
        catch
        {
            var fallback = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return $"📁 {(string.IsNullOrEmpty(fallback) ? folder : fallback)}";
        }
    }

    public static GitWorktreeInfo GetWorktreeInfo(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return new GitWorktreeInfo(false, false, null, null, null);

        try
        {
            if (!Directory.Exists(folder))
                return new GitWorktreeInfo(false, false, null, null, null);

            var fullFolderPath = Path.GetFullPath(folder);
            var dotGit = Path.Combine(fullFolderPath, ".git");

            if (Directory.Exists(dotGit))
            {
                // Standard Git repository root
                var headPath = Path.Combine(dotGit, "HEAD");
                var branchName = ParseBranchFromHead(headPath);
                return new GitWorktreeInfo(
                    IsGitRepo: true,
                    IsWorktree: false,
                    RepoRoot: fullFolderPath,
                    BranchName: branchName,
                    WorktreeName: null);
            }

            if (File.Exists(dotGit))
            {
                // Linked git worktree
                var gitDirPath = ReadGitDir(dotGit);
                if (string.IsNullOrEmpty(gitDirPath))
                    return new GitWorktreeInfo(false, false, null, null, null);

                if (!Path.IsPathFullyQualified(gitDirPath))
                {
                    gitDirPath = Path.GetFullPath(Path.Combine(fullFolderPath, gitDirPath));
                }
                else
                {
                    gitDirPath = Path.GetFullPath(gitDirPath);
                }

                if (!Directory.Exists(gitDirPath))
                    return new GitWorktreeInfo(false, false, null, null, null);

                var worktreeName = Path.GetFileName(gitDirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

                var headPath = Path.Combine(gitDirPath, "HEAD");
                var branchName = ParseBranchFromHead(headPath);

                // Resolve repository root
                string? repoRoot = null;
                var commonDirPath = Path.Combine(gitDirPath, "commondir");
                if (File.Exists(commonDirPath))
                {
                    var commonDirRel = File.ReadAllText(commonDirPath).Trim();
                    var commonDir = Path.GetFullPath(Path.Combine(gitDirPath, commonDirRel));
                    repoRoot = Directory.GetParent(commonDir)?.FullName ?? commonDir;
                }
                else
                {
                    var parentDir = Directory.GetParent(gitDirPath);
                    if (parentDir != null && string.Equals(parentDir.Name, "worktrees", StringComparison.OrdinalIgnoreCase))
                    {
                        var dotGitDir = parentDir.Parent;
                        repoRoot = dotGitDir?.Parent?.FullName;
                    }
                }

                return new GitWorktreeInfo(
                    IsGitRepo: true,
                    IsWorktree: true,
                    RepoRoot: repoRoot,
                    BranchName: branchName,
                    WorktreeName: worktreeName);
            }

            return new GitWorktreeInfo(false, false, null, null, null);
        }
        catch
        {
            return new GitWorktreeInfo(false, false, null, null, null);
        }
    }

    private static string? ReadGitDir(string dotGitFile)
    {
        try
        {
            foreach (var rawLine in File.ReadLines(dotGitFile))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    var path = line.Substring("gitdir:".Length).Trim();
                    if (!string.IsNullOrEmpty(path))
                        return path;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static string? ParseBranchFromHead(string headPath)
    {
        try
        {
            if (!File.Exists(headPath))
                return null;

            var line = File.ReadLines(headPath).FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(line))
                return null;

            if (line.StartsWith("ref: refs/heads/", StringComparison.OrdinalIgnoreCase))
            {
                return line.Substring("ref: refs/heads/".Length).Trim();
            }
            if (line.StartsWith("ref: ", StringComparison.OrdinalIgnoreCase))
            {
                return line.Substring("ref: ".Length).Trim();
            }
            return line;
        }
        catch
        {
            return null;
        }
    }

    private const int GitTimeoutMs = 30_000;

    /// <summary>
    /// Inspects a linked worktree's cleanliness, upstream and unpushed state. Returns null when the
    /// folder is not a git repository or its status cannot be read, so callers can hard-refuse rather
    /// than assume a clean, safe-to-delete worktree. All git access goes through the injectable
    /// <paramref name="runner"/> (defaults to a real no-window <c>git</c> process); tests supply a fake.
    /// </summary>
    internal static GitWorktreeStatus? TryGetStatus(string worktreePath, Func<ProcessStartInfo, Process?>? runner = null)
    {
        if (string.IsNullOrWhiteSpace(worktreePath))
            return null;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(worktreePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!Directory.Exists(fullPath))
            return null;

        GitWorktreeInfo info = GetWorktreeInfo(fullPath);
        if (!info.IsGitRepo)
            return null;

        GitExecResult porcelain = RunGit(fullPath, new[] { "status", "--porcelain" }, runner);
        if (!porcelain.Ok)
            return null;

        string[] statusLines = porcelain.StdOut
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int uncommitted = statusLines.Length;

        bool hasUpstream = false;
        int? unpushed = null;
        GitExecResult upstream = RunGit(fullPath, new[] { "rev-parse", "--abbrev-ref", "@{u}" }, runner);
        if (upstream.Ok && !string.IsNullOrWhiteSpace(upstream.StdOut))
        {
            hasUpstream = true;
            GitExecResult count = RunGit(fullPath, new[] { "rev-list", "--count", "@{u}..HEAD" }, runner);
            if (count.Ok && int.TryParse(count.StdOut.Trim(), out int ahead))
                unpushed = ahead;
        }

        return new GitWorktreeStatus(
            info.IsWorktree,
            uncommitted > 0,
            uncommitted,
            hasUpstream,
            unpushed,
            info.BranchName,
            info.RepoRoot,
            fullPath);
    }

    /// <summary>Runs <c>git worktree remove [--force] &lt;path&gt;</c> with the repo root as the working directory.</summary>
    internal static bool TryRemoveWorktree(
        string repoRoot, string worktreePath, bool force, out string error,
        Func<ProcessStartInfo, Process?>? runner = null)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(worktreePath))
        {
            error = "Missing worktree path.";
            return false;
        }

        string workingDirectory = ResolveGitWorkingDirectory(repoRoot, worktreePath);
        var arguments = new List<string> { "worktree", "remove" };
        if (force)
            arguments.Add("--force");
        arguments.Add(worktreePath);

        GitExecResult result = RunGit(workingDirectory, arguments, runner);
        if (!result.Ok)
        {
            error = string.IsNullOrWhiteSpace(result.StdErr) ? "git worktree remove failed." : result.StdErr.Trim();
            return false;
        }
        return true;
    }

    /// <summary>Runs safe <c>git branch -d</c>, or force <c>-D</c> only for an explicitly approved forced cleanup.</summary>
    internal static bool TryDeleteBranch(
        string repoRoot, string branch, bool force, out string error,
        Func<ProcessStartInfo, Process?>? runner = null)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(branch))
        {
            error = "Missing branch name.";
            return false;
        }

        string workingDirectory = ResolveGitWorkingDirectory(repoRoot, null);
        var arguments = new List<string> { "branch", force ? "-D" : "-d", branch };

        GitExecResult result = RunGit(workingDirectory, arguments, runner);
        if (!result.Ok)
        {
            error = string.IsNullOrWhiteSpace(result.StdErr) ? "git branch delete failed." : result.StdErr.Trim();
            return false;
        }
        return true;
    }

    private static string ResolveGitWorkingDirectory(string? repoRoot, string? fallback)
    {
        if (!string.IsNullOrWhiteSpace(repoRoot) && Directory.Exists(repoRoot))
            return repoRoot;
        if (!string.IsNullOrWhiteSpace(fallback) && Directory.Exists(fallback))
            return fallback;
        return Directory.GetCurrentDirectory();
    }

    private static GitExecResult RunGit(
        string workingDirectory, IReadOnlyList<string> arguments,
        Func<ProcessStartInfo, Process?>? runner)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = runner is not null ? runner(startInfo) : Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ObjectDisposedException or InvalidOperationException)
        {
            return new GitExecResult(false, -1, string.Empty, ex.Message);
        }

        if (process is null)
            return new GitExecResult(false, -1, string.Empty, "The git process did not start.");

        using (process)
        {
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();

            bool exited;
            try
            {
                exited = process.WaitForExit(GitTimeoutMs);
            }
            catch (InvalidOperationException)
            {
                exited = process.HasExited;
            }

            if (!exited)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                string timedOutErr = SafeRead(stderrTask);
                return new GitExecResult(false, -1, SafeRead(stdoutTask),
                    "git timed out." + (string.IsNullOrWhiteSpace(timedOutErr) ? string.Empty : " " + timedOutErr));
            }

            string stdout = SafeRead(stdoutTask);
            string stderr = SafeRead(stderrTask);

            int exitCode;
            try { exitCode = process.ExitCode; }
            catch (InvalidOperationException) { exitCode = -1; }

            return new GitExecResult(exitCode == 0, exitCode, stdout, stderr);
        }
    }

    private static string SafeRead(Task<string> readTask)
    {
        try
        {
            return readTask.Wait(GitTimeoutMs) ? readTask.Result : string.Empty;
        }
        catch (AggregateException)
        {
            return string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
