using System.Text;

namespace FtcSwitcher;

internal enum GitRepoActivityKind
{
    HeadChanged = 0,
    CommitMessageUpdated = 1,
    IndexUpdated = 2
}

internal readonly record struct GitRepoActivityEvent(
    string RepoAlias,
    GitRepoActivityKind Kind,
    string? BranchOrRef,
    string? CommitSubject,
    string FileName,
    DateTime ObservedUtc);

/// <summary>
/// Zero-intrusion watcher for <c>.git/HEAD</c>, <c>.git/COMMIT_EDITMSG</c>, and <c>.git/index</c> (06 T-13).
/// Handles Git's atomic lock-file rename pattern (<c>*.lock -&gt; target</c>) with thread-safe debouncing,
/// never executes Git subprocesses or writes to the repository, and only emits sanitized metadata.
/// </summary>
internal sealed class GitRepoActivityWatcher : IDisposable
{
    public static readonly TimeSpan DefaultDebounceInterval = TimeSpan.FromMilliseconds(250);

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly int _debounceMs;
    private readonly Dictionary<GitRepoActivityKind, string> _pending = new();

    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private bool _isWatching;
    private bool _disposed;

    public GitRepoActivityWatcher(
        string repoOrGitPath,
        TimeSpan? debounceInterval = null,
        string? repoAlias = null,
        Func<DateTime>? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(repoOrGitPath))
            throw new ArgumentException("Repository or .git path is required.", nameof(repoOrGitPath));

        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        var interval = debounceInterval ?? DefaultDebounceInterval;
        _debounceMs = (int)Math.Clamp(interval.TotalMilliseconds, 10, 10_000);

        var resolved = ResolveGitDirectory(repoOrGitPath);
        GitDirectory = resolved.GitDir;
        RepoAlias = !string.IsNullOrWhiteSpace(repoAlias)
            ? repoAlias.Trim()
            : resolved.Alias;
    }

    public string GitDirectory { get; }
    public string RepoAlias { get; }

    public bool IsWatching
    {
        get
        {
            lock (_gate)
                return !_disposed && _isWatching;
        }
    }

    public event Action<GitRepoActivityEvent>? ActivityDetected;

    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_isWatching) return true;
            if (!Directory.Exists(GitDirectory)) return false;

            FileSystemWatcher? watcher = null;
            System.Threading.Timer? timer = null;
            try
            {
                timer = new System.Threading.Timer(OnDebounceTimer, null, Timeout.Infinite, Timeout.Infinite);
                watcher = new FileSystemWatcher(GitDirectory)
                {
                    IncludeSubdirectories = false,
                    InternalBufferSize = 32 * 1024,
                    NotifyFilter = NotifyFilters.FileName
                        | NotifyFilters.LastWrite
                        | NotifyFilters.CreationTime
                        | NotifyFilters.Size
                };

                watcher.Changed += OnFileEvent;
                watcher.Created += OnFileEvent;
                watcher.Renamed += OnRenamedEvent;
                watcher.Error += OnWatcherError;
                watcher.EnableRaisingEvents = true;

                _debounceTimer = timer;
                _watcher = watcher;
                _isWatching = true;
                return true;
            }
            catch
            {
                try { watcher?.Dispose(); } catch { }
                try { timer?.Dispose(); } catch { }
                return false;
            }
        }
    }

    public void Stop()
    {
        FileSystemWatcher? watcher;
        System.Threading.Timer? timer;

        lock (_gate)
        {
            _isWatching = false;
            _pending.Clear();
            watcher = _watcher;
            timer = _debounceTimer;
            _watcher = null;
            _debounceTimer = null;
        }

        if (watcher is not null)
        {
            try { watcher.EnableRaisingEvents = false; } catch { }
            watcher.Changed -= OnFileEvent;
            watcher.Created -= OnFileEvent;
            watcher.Renamed -= OnRenamedEvent;
            watcher.Error -= OnWatcherError;
            try { watcher.Dispose(); } catch { }
        }

        if (timer is not null)
        {
            try { timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            try { timer.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    public static bool TryMapWatchedFileName(string? name, out GitRepoActivityKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var leaf = Path.GetFileName(name.Trim());
        if (string.Equals(leaf, "HEAD", StringComparison.OrdinalIgnoreCase))
        {
            kind = GitRepoActivityKind.HeadChanged;
            return true;
        }
        if (string.Equals(leaf, "COMMIT_EDITMSG", StringComparison.OrdinalIgnoreCase))
        {
            kind = GitRepoActivityKind.CommitMessageUpdated;
            return true;
        }
        if (string.Equals(leaf, "index", StringComparison.OrdinalIgnoreCase))
        {
            kind = GitRepoActivityKind.IndexUpdated;
            return true;
        }
        return false;
    }

    public static string? ParseHeadContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        var line = content.Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line))
            return null;

        const string refPrefix = "ref:";
        if (line.StartsWith(refPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var reference = line[refPrefix.Length..].Trim();
            const string headsPrefix = "refs/heads/";
            if (reference.StartsWith(headsPrefix, StringComparison.OrdinalIgnoreCase))
                return reference[headsPrefix.Length..];
            return reference;
        }

        return line.Length >= 7 ? $"detached@{line[..7]}" : line;
    }

    public static string? ParseCommitSubject(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        var lines = content.Replace("\r\n", "\n").Split('\n');
        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;
            return trimmed.Length > 120 ? trimmed[..120] : trimmed;
        }

        return null;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (TryMapWatchedFileName(e.Name, out var kind))
            QueueActivity(kind, Path.GetFileName(e.Name ?? string.Empty));
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        // Git performs atomic writes by creating *.lock / temp files and renaming onto HEAD / index / COMMIT_EDITMSG.
        if (TryMapWatchedFileName(e.Name, out var kind))
            QueueActivity(kind, Path.GetFileName(e.Name ?? string.Empty));
    }

    private static void OnWatcherError(object sender, ErrorEventArgs e)
    {
        // Non-fatal: ignore OS watcher buffer overflow / transient directory errors safely.
    }

    private void QueueActivity(GitRepoActivityKind kind, string fileName)
    {
        lock (_gate)
        {
            if (_disposed || !_isWatching || _debounceTimer is null)
                return;

            _pending[kind] = fileName;
            try
            {
                _debounceTimer.Change(_debounceMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void OnDebounceTimer(object? state)
    {
        KeyValuePair<GitRepoActivityKind, string>[] batch;
        lock (_gate)
        {
            if (_disposed || !_isWatching || _pending.Count == 0)
                return;

            batch = _pending.OrderBy(kv => (int)kv.Key).ToArray();
            _pending.Clear();
        }

        string? branch = ParseHeadContent(TryReadSmallTextFile(Path.Combine(GitDirectory, "HEAD"), maxBytes: 512));

        foreach (var (kind, fileName) in batch)
        {
            string? commitSubject = null;
            if (kind == GitRepoActivityKind.CommitMessageUpdated)
                commitSubject = ParseCommitSubject(TryReadSmallTextFile(Path.Combine(GitDirectory, "COMMIT_EDITMSG"), maxBytes: 8192));

            var ev = new GitRepoActivityEvent(
                RepoAlias: RepoAlias,
                Kind: kind,
                BranchOrRef: branch,
                CommitSubject: commitSubject,
                FileName: fileName,
                ObservedUtc: _utcNow());

            try
            {
                ActivityDetected?.Invoke(ev);
            }
            catch
            {
            }
        }
    }

    private static string? TryReadSmallTextFile(string path, int maxBytes)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int toRead = (int)Math.Min(fs.Length, maxBytes);
                if (toRead <= 0) return string.Empty;
                var buffer = new byte[toRead];
                int read = 0;
                while (read < toRead)
                {
                    int n = fs.Read(buffer, read, toRead - read);
                    if (n <= 0) break;
                    read += n;
                }
                return Encoding.UTF8.GetString(buffer, 0, read);
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(15);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static (string GitDir, string Alias) ResolveGitDirectory(string repoOrGitPath)
    {
        var full = Path.GetFullPath(repoOrGitPath.Trim()).TrimEnd('\\', '/');
        var leaf = Path.GetFileName(full);

        // Case 1: Caller passed the .git directory directly.
        if (string.Equals(leaf, ".git", StringComparison.OrdinalIgnoreCase) && Directory.Exists(full))
        {
            var parent = Path.GetDirectoryName(full);
            var alias = !string.IsNullOrWhiteSpace(parent) ? Path.GetFileName(parent) : "repo";
            return (full, string.IsNullOrWhiteSpace(alias) ? "repo" : alias);
        }

        var dotGitPath = Path.Combine(full, ".git");
        var repoAlias = string.IsNullOrWhiteSpace(leaf) ? "repo" : leaf;

        // Case 2: Standard repository root with .git/ subdirectory.
        if (Directory.Exists(dotGitPath))
            return (dotGitPath, repoAlias);

        // Case 3: Git worktree or submodule where .git is a text file containing "gitdir: <path>".
        if (File.Exists(dotGitPath))
        {
            try
            {
                var firstLine = File.ReadLines(dotGitPath).FirstOrDefault()?.Trim();
                const string prefix = "gitdir:";
                if (!string.IsNullOrWhiteSpace(firstLine)
                    && firstLine.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var target = firstLine[prefix.Length..].Trim();
                    var resolved = Path.IsPathRooted(target)
                        ? Path.GetFullPath(target)
                        : Path.GetFullPath(Path.Combine(full, target));
                    return (resolved, repoAlias);
                }
            }
            catch
            {
            }
        }

        // Case 4: Bare git directory or caller-specified custom git dir (contains HEAD).
        if (File.Exists(Path.Combine(full, "HEAD")))
            return (full, repoAlias);

        return (dotGitPath, repoAlias);
    }
}
