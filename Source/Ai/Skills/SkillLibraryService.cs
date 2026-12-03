using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed class SkillLibraryService : IDisposable
{
    private const int WatcherDebounceMs = 150;

    private readonly string _libraryRoot;
    private readonly SkillLibraryImporter _importer;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private IReadOnlyList<SkillManifest> _skills = Array.Empty<SkillManifest>();
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private bool _disposed;

    public SkillLibraryService(
        string libraryRoot,
        SkillLibraryImporter? importer = null,
        ISkillMarketplaceProvider? marketplace = null,
        bool enableWatcher = true)
    {
        if (string.IsNullOrWhiteSpace(libraryRoot))
            throw new ArgumentException("Library root cannot be empty.", nameof(libraryRoot));

        _libraryRoot = Path.GetFullPath(libraryRoot);
        _importer = importer ?? new SkillLibraryImporter(_libraryRoot);
        Marketplace = marketplace ?? new NullSkillMarketplaceProvider();

        if (enableWatcher)
            StartWatcher();
    }

    public string LibraryRoot => _libraryRoot;
    public ISkillMarketplaceProvider Marketplace { get; }

    public IReadOnlyList<SkillManifest> Skills
    {
        get
        {
            lock (_gate)
                return _skills;
        }
    }

    public event Action? Changed;

    public SkillManifest? FindById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        string normalized = SkillManifestParser.NormalizeSlug(id);
        lock (_gate)
        {
            foreach (SkillManifest skill in _skills)
            {
                if (skill.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(normalized) && skill.Id.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    return skill;
                }
            }
        }

        return null;
    }

    public async Task RefreshAsync(bool runImport = false, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _refreshLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_libraryRoot);

            if (runImport)
                await _importer.ImportAllAsync(cancellation).ConfigureAwait(false);

            List<SkillManifest> scanned = ScanLibrary(_libraryRoot);
            bool changed;
            lock (_gate)
            {
                changed = !AreEquivalent(_skills, scanned);
                _skills = scanned;
            }

            if (changed)
                Changed?.Invoke();
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<SkillManifest> AddOrUpdateLocalSkillAsync(
        string slug,
        string name,
        string description,
        string body,
        IReadOnlyList<string>? tags = null,
        string? category = null,
        CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string normalizedSlug = SkillManifestParser.NormalizeSlug(slug);
        if (string.IsNullOrEmpty(normalizedSlug))
            throw new ArgumentException("Invalid skill slug.", nameof(slug));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Skill description is required.", nameof(description));

        string skillDir = Path.Combine(_libraryRoot, normalizedSlug);
        Directory.CreateDirectory(skillDir);

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("name: ").AppendLine(string.IsNullOrWhiteSpace(name) ? normalizedSlug : name.Trim());
        sb.Append("description: ").AppendLine(description.Trim().Replace("\r", " ").Replace("\n", " "));
        if (!string.IsNullOrWhiteSpace(category))
            sb.Append("category: ").AppendLine(category.Trim());
        if (tags is { Count: > 0 })
            sb.Append("tags: [").Append(string.Join(", ", tags.Where(t => !string.IsNullOrWhiteSpace(t)))).AppendLine("]");
        sb.AppendLine("---");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(body))
            sb.AppendLine(body.TrimEnd());

        string skillMdPath = Path.Combine(skillDir, SkillManifestParser.SkillFileName);
        await File.WriteAllTextAsync(skillMdPath, sb.ToString(), Encoding.UTF8, cancellation).ConfigureAwait(false);

        await RefreshAsync(runImport: false, cancellation).ConfigureAwait(false);
        return FindById(normalizedSlug)
            ?? throw new InvalidOperationException($"Created skill '{normalizedSlug}' failed to parse.");
    }

    public async Task<SkillManifest?> ImportFolderAsync(string folderPath, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        SkillManifest? imported = await Task.Run(() => _importer.ImportFolder(folderPath), cancellation).ConfigureAwait(false);
        if (imported is null)
            return null;

        await RefreshAsync(runImport: false, cancellation).ConfigureAwait(false);
        return FindById(imported.Id) ?? imported;
    }

    public async Task<SkillImportResult> ImportExternalAsync(CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        SkillImportResult result = await _importer.ImportAllAsync(cancellation).ConfigureAwait(false);
        await RefreshAsync(runImport: false, cancellation).ConfigureAwait(false);
        return result;
    }

    public async Task<bool> SeedBundledSkillsAsync(CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        const string slug = "canvas-agent-cli";
        const string resourceName = "CanvasDesktop.BundledSkills.canvas-agent-cli.SKILL.md";

        string? content = ReadBundledResourceText(resourceName);
        if (string.IsNullOrWhiteSpace(content))
            return false;

        string skillDir = Path.Combine(_libraryRoot, slug);
        string skillMdPath = Path.Combine(skillDir, SkillManifestParser.SkillFileName);
        string originPath = Path.Combine(skillDir, SkillManifestParser.OriginMetadataFileName);
        string contentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content)));

        bool needsWrite = !File.Exists(skillMdPath);
        if (!needsWrite)
        {
            SkillOriginMetadata? existingOrigin = SkillManifestParser.TryReadOriginMetadata(skillDir);
            if (existingOrigin is null
                || existingOrigin.Origin != SkillOriginKind.Bundled
                || !string.Equals(existingOrigin.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase))
            {
                needsWrite = true;
            }
        }

        if (!needsWrite)
            return false;

        Directory.CreateDirectory(skillDir);
        await File.WriteAllTextAsync(skillMdPath, content, new UTF8Encoding(false), cancellation).ConfigureAwait(false);

        var metadata = new SkillOriginMetadata(
            Origin: SkillOriginKind.Bundled,
            SourceCli: "canvas",
            SourcePath: resourceName,
            ContentHash: contentHash,
            ImportedAtUtc: DateTimeOffset.UtcNow);
        string metaJson = System.Text.Json.JsonSerializer.Serialize(metadata, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(originPath, metaJson, new UTF8Encoding(false), cancellation).ConfigureAwait(false);

        await RefreshAsync(runImport: false, cancellation).ConfigureAwait(false);
        return true;
    }

    private static string? ReadBundledResourceText(string resourceName)
    {
        using Stream? stream = typeof(SkillLibraryService).Assembly.GetManifestResourceStream(resourceName);
        if (stream is not null)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        string fallbackPath = Path.Combine(
            AppContext.BaseDirectory,
            "BundledSkills",
            "canvas-agent-cli",
            SkillManifestParser.SkillFileName);
        return File.Exists(fallbackPath) ? File.ReadAllText(fallbackPath, Encoding.UTF8) : null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            _debounceTimer?.Dispose();
            _debounceTimer = null;

            if (_watcher is not null)
            {
                _watcher.Changed -= OnLibraryFsEvent;
                _watcher.Created -= OnLibraryFsEvent;
                _watcher.Deleted -= OnLibraryFsEvent;
                _watcher.Renamed -= OnLibraryRenamed;
                _watcher.Dispose();
                _watcher = null;
            }
        }

        _refreshLock.Dispose();
    }

    private void StartWatcher()
    {
        Directory.CreateDirectory(_libraryRoot);

        var watcher = new FileSystemWatcher(_libraryRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite
        };

        watcher.Changed += OnLibraryFsEvent;
        watcher.Created += OnLibraryFsEvent;
        watcher.Deleted += OnLibraryFsEvent;
        watcher.Renamed += OnLibraryRenamed;

        try
        {
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch
        {
            watcher.Dispose();
        }
    }

    private void OnLibraryFsEvent(object sender, FileSystemEventArgs e) => ScheduleWatcherRefresh();
    private void OnLibraryRenamed(object sender, RenamedEventArgs e) => ScheduleWatcherRefresh();

    private void ScheduleWatcherRefresh()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _debounceTimer ??= new Timer(_ => _ = RefreshFromWatcherAsync(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(WatcherDebounceMs, Timeout.Infinite);
        }
    }

    private async Task RefreshFromWatcherAsync()
    {
        if (_disposed)
            return;

        try
        {
            await RefreshAsync(runImport: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        catch
        {
        }
    }

    private static List<SkillManifest> ScanLibrary(string libraryRoot)
    {
        var results = new List<SkillManifest>();
        if (!Directory.Exists(libraryRoot))
            return results;

        foreach (string dir in Directory.EnumerateDirectories(libraryRoot))
        {
            string skillMdPath = Path.Combine(dir, SkillManifestParser.SkillFileName);
            if (!File.Exists(skillMdPath))
                continue;

            if (SkillManifestParser.TryParseFile(skillMdPath, out SkillManifest? manifest, out _) && manifest is not null)
                results.Add(manifest);
        }

        results.Sort((a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id);
        });

        return results;
    }

    private static bool AreEquivalent(IReadOnlyList<SkillManifest> left, IReadOnlyList<SkillManifest> right)
    {
        if (left.Count != right.Count)
            return false;

        for (int i = 0; i < left.Count; i++)
        {
            SkillManifest a = left[i];
            SkillManifest b = right[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || !string.Equals(a.Description, b.Description, StringComparison.Ordinal)
                || !string.Equals(a.Category, b.Category, StringComparison.Ordinal)
                || !string.Equals(a.FolderPath, b.FolderPath, StringComparison.OrdinalIgnoreCase)
                || a.Origin != b.Origin
                || !a.Tags.SequenceEqual(b.Tags, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
