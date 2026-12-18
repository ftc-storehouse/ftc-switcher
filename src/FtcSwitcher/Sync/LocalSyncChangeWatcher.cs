using System.Text.Json;

namespace FtcSwitcher.Sync;

internal enum LocalSyncChangeKind
{
    Upserted = 0,
    Deleted = 1,
    Renamed = 2
}

internal sealed record LocalSyncChange(
    string RelPath,
    string FullPath,
    LocalSyncChangeKind Kind,
    DateTime ObservedUtc,
    long SizeBytes = 0,
    string? PreviousRelPath = null);

internal sealed record LocalSyncChangeBatch(
    long Sequence,
    DateTime FlushedUtc,
    IReadOnlyList<LocalSyncChange> Changes,
    bool OverflowRescanRecommended = false);

internal sealed record SyncFileWatermark(
    long SizeBytes,
    long LastWriteUtcTicks,
    string? ContentBlake3 = null);

/// <summary>
/// Persisted local + remote incremental delta cursor state (S-04):
/// tracks local debounced sequence numbers, per-file watermarks for offline change catch-up,
/// and remote change-feed / listing tokens (e.g. Google Drive <c>changes.list</c> page token,
/// S3/WebDAV object listing cursor, and manifest ETag).
/// </summary>
internal sealed class SyncDeltaCursor
{
    public int SchemaVersion { get; set; } = 1;
    public string ProviderName { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public long LocalSequence { get; set; }
    public DateTime? LastLocalScanUtc { get; set; }
    public DateTime? LastLocalEventUtc { get; set; }
    public string? RemotePageToken { get; set; }
    public string? RemoteManifestETag { get; set; }
    public long RemoteGeneration { get; set; }
    public DateTime? LastRemotePollUtc { get; set; }
    public Dictionary<string, SyncFileWatermark> KnownLocalFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public static SyncDeltaCursor Load(string cursorFilePath)
    {
        if (string.IsNullOrWhiteSpace(cursorFilePath) || !File.Exists(cursorFilePath))
            return new SyncDeltaCursor();

        try
        {
            var json = AtomicIo.ReadTextShared(cursorFilePath);
            var cursor = JsonSerializer.Deserialize<SyncDeltaCursor>(json, JsonRead.Indented) ?? new SyncDeltaCursor();
            cursor.KnownLocalFiles = cursor.KnownLocalFiles is null
                ? new Dictionary<string, SyncFileWatermark>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, SyncFileWatermark>(cursor.KnownLocalFiles, StringComparer.OrdinalIgnoreCase);
            return cursor;
        }
        catch
        {
            return new SyncDeltaCursor();
        }
    }

    public void Save(string cursorFilePath)
    {
        if (string.IsNullOrWhiteSpace(cursorFilePath))
            throw new ArgumentException("游标持久化路径不能为空。", nameof(cursorFilePath));

        UpdatedUtc = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(this, JsonRead.Indented);
        AtomicIo.WriteText(cursorFilePath, json);
    }

    public long AdvanceLocalBatch(IReadOnlyList<LocalSyncChange> changes, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var now = utcNow ?? DateTime.UtcNow;
        LocalSequence++;
        LastLocalEventUtc = now;
        UpdatedUtc = now;

        foreach (var ch in changes)
        {
            var normRel = NormalizeRelPath(ch.RelPath);
            if (ch.Kind == LocalSyncChangeKind.Deleted)
            {
                KnownLocalFiles.Remove(normRel);
                continue;
            }

            if (ch.Kind == LocalSyncChangeKind.Renamed && !string.IsNullOrWhiteSpace(ch.PreviousRelPath))
                KnownLocalFiles.Remove(NormalizeRelPath(ch.PreviousRelPath));

            if (AtomicIo.TryGetStamp(ch.FullPath, out long ticks, out long len))
            {
                string? existingHash = KnownLocalFiles.TryGetValue(normRel, out var prev)
                    && prev.LastWriteUtcTicks == ticks
                    && prev.SizeBytes == len
                    ? prev.ContentBlake3
                    : null;
                KnownLocalFiles[normRel] = new SyncFileWatermark(len, ticks, existingHash);
            }
            else
            {
                KnownLocalFiles[normRel] = new SyncFileWatermark(ch.SizeBytes, ch.ObservedUtc.Ticks, null);
            }
        }

        return LocalSequence;
    }

    public void AdvanceRemoteCursor(
        string? remotePageToken,
        string? remoteManifestETag = null,
        long? remoteGeneration = null,
        DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        RemotePageToken = remotePageToken;
        if (remoteManifestETag is not null)
            RemoteManifestETag = remoteManifestETag;
        if (remoteGeneration.HasValue)
            RemoteGeneration = remoteGeneration.Value;
        LastRemotePollUtc = now;
        UpdatedUtc = now;
    }

    public SyncDeltaCursor CloneSnapshot()
    {
        return new SyncDeltaCursor
        {
            SchemaVersion = SchemaVersion,
            ProviderName = ProviderName,
            DeviceId = DeviceId,
            LocalSequence = LocalSequence,
            LastLocalScanUtc = LastLocalScanUtc,
            LastLocalEventUtc = LastLocalEventUtc,
            RemotePageToken = RemotePageToken,
            RemoteManifestETag = RemoteManifestETag,
            RemoteGeneration = RemoteGeneration,
            LastRemotePollUtc = LastRemotePollUtc,
            KnownLocalFiles = new Dictionary<string, SyncFileWatermark>(KnownLocalFiles, StringComparer.OrdinalIgnoreCase),
            UpdatedUtc = UpdatedUtc
        };
    }

    /// <summary>
    /// Scans <paramref name="watchRootDir"/> against <see cref="KnownLocalFiles"/> using strict
    /// <see cref="CloudSyncFilter"/> exclusion rules to detect offline creates/edits/deletes.
    /// </summary>
    public IReadOnlyList<LocalSyncChange> DetectOfflineChanges(
        string watchRootDir,
        long maxFileSizeBytes = LocalSyncChangeWatcher.DefaultMaxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs = null,
        DateTime? utcNow = null)
    {
        var fullRoot = Path.GetFullPath(watchRootDir);
        var now = utcNow ?? DateTime.UtcNow;
        var changes = new List<LocalSyncChange>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(fullRoot) && !CloudSyncFilter.IsReparsePoint(fullRoot))
            ScanDirectory(fullRoot, fullRoot, maxFileSizeBytes, extraExcludedDirs, now, seen, changes);

        foreach (var known in KnownLocalFiles.Keys)
        {
            if (!seen.Contains(known))
            {
                var fullPath = Path.GetFullPath(Path.Combine(fullRoot, known.Replace('/', Path.DirectorySeparatorChar)));
                changes.Add(new LocalSyncChange(known, fullPath, LocalSyncChangeKind.Deleted, now, 0));
            }
        }

        LastLocalScanUtc = now;
        UpdatedUtc = now;
        changes.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelPath, b.RelPath));
        return changes;
    }

    private void ScanDirectory(
        string rootDir,
        string currentDir,
        long maxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs,
        DateTime now,
        HashSet<string> seen,
        List<LocalSyncChange> changes)
    {
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(currentDir); }
        catch { return; }

        foreach (var file in files)
        {
            try
            {
                if (CloudSyncFilter.IsReparsePoint(file)) continue;
                var fi = new FileInfo(file);
                if (!fi.Exists) continue;
                if (LocalSyncChangeWatcher.ShouldExcludePath(rootDir, file, fi.Length, maxFileSizeBytes, extraExcludedDirs, out _, out var relPath))
                    continue;

                seen.Add(relPath);
                long ticks = fi.LastWriteTimeUtc.Ticks;
                if (!KnownLocalFiles.TryGetValue(relPath, out var existing)
                    || existing.SizeBytes != fi.Length
                    || existing.LastWriteUtcTicks != ticks)
                {
                    changes.Add(new LocalSyncChange(relPath, file, LocalSyncChangeKind.Upserted, now, fi.Length));
                }
            }
            catch { }
        }

        IEnumerable<string> subDirs;
        try { subDirs = Directory.EnumerateDirectories(currentDir); }
        catch { return; }

        foreach (var sub in subDirs)
        {
            try
            {
                if (CloudSyncFilter.IsReparsePoint(sub)) continue;
                var name = Path.GetFileName(sub);
                if (CloudSyncFilter.ShouldExcludeDirectory(name, extraExcludedDirs))
                    continue;
                ScanDirectory(rootDir, sub, maxFileSizeBytes, extraExcludedDirs, now, seen, changes);
            }
            catch { }
        }
    }

    internal static string NormalizeRelPath(string relPath) =>
        (relPath ?? string.Empty).Replace('\\', '/').Trim('/');
}

/// <summary>
/// S-04 local file change watcher built on <see cref="FileSystemWatcher"/> with:
/// - Configurable sliding-window debounce (default ~2 seconds, injectable for fast unit tests)
/// - Coalescing of rapid multi-write bursts and safe handling of atomic temp-file renames
/// - Persisted <see cref="SyncDeltaCursor"/> local/remote incremental cursor state
/// - Strict <see cref="CloudSyncFilter"/> exclusion enforcement (<c>stage-calibration.json</c>,
///   <c>node_modules</c>, caches, reparse points, blacklisted/oversized paths never enter sync queue)
/// </summary>
internal sealed class LocalSyncChangeWatcher : IDisposable
{
    public static readonly TimeSpan DefaultDebounceWindow = TimeSpan.FromSeconds(2);
    public const long DefaultMaxFileSizeBytes = 5L * 1024 * 1024;

    private sealed class PendingChangeEntry
    {
        public string RelPath { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public LocalSyncChangeKind Kind { get; set; }
        public DateTime ObservedUtc { get; set; }
        public bool CreatedInCurrentWindow { get; set; }
        public string? PreviousRelPath { get; set; }
    }

    private readonly object _gate = new();
    private readonly object _flushGate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly int _debounceMs;
    private readonly long _maxFileSizeBytes;
    private readonly IReadOnlySet<string>? _extraExcludedDirs;
    private readonly string? _cursorFilePath;
    private readonly Dictionary<string, PendingChangeEntry> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SyncDeltaCursor _cursor;

    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private bool _isWatching;
    private bool _overflowDetected;
    private bool _disposed;

    public LocalSyncChangeWatcher(
        string watchRootDir,
        TimeSpan? debounceWindow = null,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs = null,
        string? cursorFilePath = null,
        Func<DateTime>? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(watchRootDir))
            throw new ArgumentException("监听根目录不能为空。", nameof(watchRootDir));

        WatchRootDir = Path.GetFullPath(watchRootDir);
        DebounceWindow = debounceWindow ?? DefaultDebounceWindow;
        _debounceMs = (int)Math.Clamp(DebounceWindow.TotalMilliseconds, 15, 60_000);
        _maxFileSizeBytes = Math.Max(1, maxFileSizeBytes);
        _extraExcludedDirs = extraExcludedDirs;
        _cursorFilePath = string.IsNullOrWhiteSpace(cursorFilePath) ? null : Path.GetFullPath(cursorFilePath);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _cursor = _cursorFilePath is not null ? SyncDeltaCursor.Load(_cursorFilePath) : new SyncDeltaCursor();
    }

    public string WatchRootDir { get; }
    public TimeSpan DebounceWindow { get; }
    public long MaxFileSizeBytes => _maxFileSizeBytes;
    public string? CursorFilePath => _cursorFilePath;

    public bool IsWatching
    {
        get
        {
            lock (_gate)
                return !_disposed && _isWatching;
        }
    }

    public event Action<LocalSyncChangeBatch>? ChangesDetected;

    public SyncDeltaCursor GetCursorSnapshot()
    {
        lock (_flushGate)
            return _cursor.CloneSnapshot();
    }

    public void UpdateRemoteCursor(
        string? remotePageToken,
        string? remoteManifestETag = null,
        long? remoteGeneration = null)
    {
        lock (_flushGate)
        {
            _cursor.AdvanceRemoteCursor(remotePageToken, remoteManifestETag, remoteGeneration, _utcNow());
            if (_cursorFilePath is not null)
                _cursor.Save(_cursorFilePath);
        }
    }

    public IReadOnlyList<LocalSyncChange> ScanOfflineDelta(bool advanceCursor = false)
    {
        lock (_flushGate)
        {
            var changes = _cursor.DetectOfflineChanges(WatchRootDir, _maxFileSizeBytes, _extraExcludedDirs, _utcNow());
            if (advanceCursor && changes.Count > 0)
                _cursor.AdvanceLocalBatch(changes, _utcNow());
            if (_cursorFilePath is not null && (advanceCursor || changes.Count > 0))
                _cursor.Save(_cursorFilePath);
            return changes;
        }
    }

    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_isWatching) return true;
            if (!Directory.Exists(WatchRootDir) || CloudSyncFilter.IsReparsePoint(WatchRootDir))
                return false;

            FileSystemWatcher? watcher = null;
            System.Threading.Timer? timer = null;
            try
            {
                timer = new System.Threading.Timer(OnDebounceTimer, null, Timeout.Infinite, Timeout.Infinite);
                watcher = new FileSystemWatcher(WatchRootDir)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName
                        | NotifyFilters.DirectoryName
                        | NotifyFilters.LastWrite
                        | NotifyFilters.Size
                        | NotifyFilters.CreationTime
                };

                watcher.Created += OnCreated;
                watcher.Changed += OnChanged;
                watcher.Deleted += OnDeleted;
                watcher.Renamed += OnRenamed;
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
            _overflowDetected = false;
            watcher = _watcher;
            timer = _debounceTimer;
            _watcher = null;
            _debounceTimer = null;
        }

        if (watcher is not null)
        {
            try { watcher.EnableRaisingEvents = false; } catch { }
            watcher.Created -= OnCreated;
            watcher.Changed -= OnChanged;
            watcher.Deleted -= OnDeleted;
            watcher.Renamed -= OnRenamed;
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

    public bool ShouldExcludePath(string fullPath, long? knownFileSizeBytes, out string reason) =>
        ShouldExcludePath(WatchRootDir, fullPath, knownFileSizeBytes, _maxFileSizeBytes, _extraExcludedDirs, out reason, out _);

    public static bool ShouldExcludePath(
        string watchRootDir,
        string fullPath,
        long? knownFileSizeBytes,
        long maxFileSizeBytes,
        IReadOnlySet<string>? extraExcludedDirs,
        out string reason,
        out string normalizedRelPath)
    {
        reason = string.Empty;
        normalizedRelPath = string.Empty;

        if (string.IsNullOrWhiteSpace(fullPath))
        {
            reason = "空路径";
            return true;
        }

        string fullRoot;
        string normalizedFull;
        try
        {
            fullRoot = Path.GetFullPath(watchRootDir);
            normalizedFull = Path.GetFullPath(fullPath);
        }
        catch
        {
            reason = "路径格式无效";
            return true;
        }

        var rel = Path.GetRelativePath(fullRoot, normalizedFull).Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(rel)
            || rel == "."
            || rel.StartsWith("../", StringComparison.Ordinal)
            || rel == ".."
            || Path.IsPathRooted(rel))
        {
            reason = "路径位于监听根目录之外";
            return true;
        }

        normalizedRelPath = rel.Trim('/');
        var segments = normalizedRelPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            reason = "空相对路径";
            return true;
        }

        // Check every ancestor directory segment strictly against CloudSyncFilter + reparse points
        string walkDir = fullRoot;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            var seg = segments[i];
            if (CloudSyncFilter.ShouldExcludeDirectory(seg, extraExcludedDirs))
            {
                reason = $"位于排除目录 ({seg})";
                return true;
            }

            walkDir = Path.Combine(walkDir, seg);
            if (Directory.Exists(walkDir) && CloudSyncFilter.IsReparsePoint(walkDir))
            {
                reason = $"跳过符号链接/联接目录 ({seg})";
                return true;
            }
        }

        var fileName = segments[^1];
        if (IsTransientAtomicTempName(fileName))
        {
            reason = $"原子写入临时文件 ({fileName})";
            return true;
        }

        long effectiveSize = knownFileSizeBytes ?? 0;
        if (!knownFileSizeBytes.HasValue && File.Exists(normalizedFull))
        {
            if (CloudSyncFilter.IsReparsePoint(normalizedFull))
            {
                reason = $"跳过符号链接文件 ({fileName})";
                return true;
            }

            try { effectiveSize = new FileInfo(normalizedFull).Length; }
            catch { effectiveSize = 0; }
        }

        return CloudSyncFilter.ShouldExcludeFile(normalizedFull, effectiveSize, maxFileSizeBytes, out reason);
    }

    internal static bool IsTransientAtomicTempName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        if (fileName.Contains(".tmp.", StringComparison.OrdinalIgnoreCase)) return true;
        if (fileName.StartsWith("~$", StringComparison.Ordinal)) return true;
        if (fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith("~", StringComparison.Ordinal))
            return true;
        return false;
    }

    private void OnCreated(object sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath) || Directory.Exists(e.FullPath))
            return;
        if (ShouldExcludePath(WatchRootDir, e.FullPath, null, _maxFileSizeBytes, _extraExcludedDirs, out _, out var relPath))
            return;

        EnqueuePending(relPath, e.FullPath, LocalSyncChangeKind.Upserted, isCreate: true, previousRelPath: null);
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath) || Directory.Exists(e.FullPath))
            return;
        if (ShouldExcludePath(WatchRootDir, e.FullPath, null, _maxFileSizeBytes, _extraExcludedDirs, out _, out var relPath))
            return;

        EnqueuePending(relPath, e.FullPath, LocalSyncChangeKind.Upserted, isCreate: false, previousRelPath: null);
    }

    private void OnDeleted(object sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath))
            return;
        // Deleted file no longer exists on disk -> evaluate name/directory rules with size=0
        if (ShouldExcludePath(WatchRootDir, e.FullPath, 0, _maxFileSizeBytes, _extraExcludedDirs, out _, out var relPath))
            return;

        EnqueueDeleted(relPath, e.FullPath);
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        string oldRel = string.Empty;
        string newRel = string.Empty;
        bool oldExcluded = string.IsNullOrWhiteSpace(e.OldFullPath)
            || ShouldExcludePath(WatchRootDir, e.OldFullPath, 0, _maxFileSizeBytes, _extraExcludedDirs, out _, out oldRel);
        bool newExcluded = string.IsNullOrWhiteSpace(e.FullPath)
            || Directory.Exists(e.FullPath)
            || ShouldExcludePath(WatchRootDir, e.FullPath, null, _maxFileSizeBytes, _extraExcludedDirs, out _, out newRel);

        if (oldExcluded && newExcluded)
            return;

        // Atomic temp-file rename (e.g. target.json.tmp.xxx -> target.json) or moved in from excluded dir
        if (oldExcluded && !newExcluded)
        {
            EnqueuePending(newRel, e.FullPath, LocalSyncChangeKind.Upserted, isCreate: false, previousRelPath: null);
            return;
        }

        // Moved out to an excluded directory or renamed to an excluded filename (e.g. .bak / stage-calibration.json)
        if (!oldExcluded && newExcluded)
        {
            EnqueueDeleted(oldRel, e.OldFullPath);
            return;
        }

        // Both old and new paths are valid sync paths
        EnqueueRenamed(oldRel, newRel, e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || !_isWatching || _debounceTimer is null)
                return;
            _overflowDetected = true;
            try { _debounceTimer.Change(_debounceMs, Timeout.Infinite); } catch { }
        }
    }

    private void EnqueuePending(string relPath, string fullPath, LocalSyncChangeKind kind, bool isCreate, string? previousRelPath)
    {
        var now = _utcNow();
        lock (_gate)
        {
            if (_disposed || !_isWatching || _debounceTimer is null)
                return;

            if (_pending.TryGetValue(relPath, out var existing))
            {
                existing.FullPath = fullPath;
                existing.ObservedUtc = now;
                if (existing.Kind == LocalSyncChangeKind.Deleted)
                {
                    // File was deleted and re-created within the same debounce window -> net Upserted
                    existing.Kind = LocalSyncChangeKind.Upserted;
                    existing.PreviousRelPath = null;
                }
                else if (existing.Kind != LocalSyncChangeKind.Renamed)
                {
                    existing.Kind = kind;
                }
            }
            else
            {
                _pending[relPath] = new PendingChangeEntry
                {
                    RelPath = relPath,
                    FullPath = fullPath,
                    Kind = kind,
                    ObservedUtc = now,
                    CreatedInCurrentWindow = isCreate,
                    PreviousRelPath = previousRelPath
                };
            }

            ResetDebounceTimerLocked();
        }
    }

    private void EnqueueDeleted(string relPath, string fullPath)
    {
        var now = _utcNow();
        lock (_gate)
        {
            if (_disposed || !_isWatching || _debounceTimer is null)
                return;

            if (_pending.TryGetValue(relPath, out var existing))
            {
                if (existing.CreatedInCurrentWindow)
                {
                    // Transient file created and deleted inside the same debounce window -> cancel out completely
                    _pending.Remove(relPath);
                    return;
                }

                if (existing.Kind == LocalSyncChangeKind.Renamed && !string.IsNullOrWhiteSpace(existing.PreviousRelPath))
                {
                    // Existing file was renamed A -> B then B deleted -> net Delete(A)
                    var origRel = existing.PreviousRelPath;
                    _pending.Remove(relPath);
                    _pending[origRel] = new PendingChangeEntry
                    {
                        RelPath = origRel,
                        FullPath = Path.GetFullPath(Path.Combine(WatchRootDir, origRel.Replace('/', Path.DirectorySeparatorChar))),
                        Kind = LocalSyncChangeKind.Deleted,
                        ObservedUtc = now,
                        CreatedInCurrentWindow = false
                    };
                    ResetDebounceTimerLocked();
                    return;
                }
            }

            _pending[relPath] = new PendingChangeEntry
            {
                RelPath = relPath,
                FullPath = fullPath,
                Kind = LocalSyncChangeKind.Deleted,
                ObservedUtc = now,
                CreatedInCurrentWindow = false
            };

            ResetDebounceTimerLocked();
        }
    }

    private void EnqueueRenamed(string oldRelPath, string newRelPath, string newFullPath)
    {
        var now = _utcNow();
        lock (_gate)
        {
            if (_disposed || !_isWatching || _debounceTimer is null)
                return;

            bool oldWasCreatedInWindow = false;
            string? chainedOrigin = oldRelPath;

            if (_pending.TryGetValue(oldRelPath, out var oldPending))
            {
                oldWasCreatedInWindow = oldPending.CreatedInCurrentWindow;
                if (oldPending.Kind == LocalSyncChangeKind.Renamed && !string.IsNullOrWhiteSpace(oldPending.PreviousRelPath))
                    chainedOrigin = oldPending.PreviousRelPath;
                _pending.Remove(oldRelPath);
            }

            if (oldWasCreatedInWindow)
            {
                // Atomic write via custom staging filename (e.g. foo.new -> foo.json) inside same debounce window
                _pending[newRelPath] = new PendingChangeEntry
                {
                    RelPath = newRelPath,
                    FullPath = newFullPath,
                    Kind = LocalSyncChangeKind.Upserted,
                    ObservedUtc = now,
                    CreatedInCurrentWindow = false,
                    PreviousRelPath = null
                };
            }
            else if (string.Equals(chainedOrigin, newRelPath, StringComparison.OrdinalIgnoreCase))
            {
                // Renamed A -> B -> A within same window -> net Upserted(A)
                _pending[newRelPath] = new PendingChangeEntry
                {
                    RelPath = newRelPath,
                    FullPath = newFullPath,
                    Kind = LocalSyncChangeKind.Upserted,
                    ObservedUtc = now,
                    CreatedInCurrentWindow = false,
                    PreviousRelPath = null
                };
            }
            else
            {
                _pending[newRelPath] = new PendingChangeEntry
                {
                    RelPath = newRelPath,
                    FullPath = newFullPath,
                    Kind = LocalSyncChangeKind.Renamed,
                    ObservedUtc = now,
                    CreatedInCurrentWindow = false,
                    PreviousRelPath = chainedOrigin
                };
            }

            ResetDebounceTimerLocked();
        }
    }

    private void ResetDebounceTimerLocked()
    {
        try { _debounceTimer?.Change(_debounceMs, Timeout.Infinite); } catch { }
    }

    private void OnDebounceTimer(object? state)
    {
        FlushPendingChanges();
    }

    public LocalSyncChangeBatch? FlushPendingChanges()
    {
        List<PendingChangeEntry> drained;
        bool overflow;

        lock (_gate)
        {
            if (_disposed)
                return null;
            if (_pending.Count == 0 && !_overflowDetected)
                return null;

            drained = _pending.Values.ToList();
            _pending.Clear();
            overflow = _overflowDetected;
            _overflowDetected = false;
        }

        // Re-validate every drained entry at flush time (catches files that grew past MaxFileSizeBytes
        // or disappeared as transient temp artifacts before the debounce window settled)
        var validated = new List<LocalSyncChange>(drained.Count);
        foreach (var entry in drained)
        {
            var effectiveKind = entry.Kind;
            var effectivePrevRel = entry.PreviousRelPath;

            if (effectiveKind == LocalSyncChangeKind.Deleted)
            {
                if (!File.Exists(entry.FullPath))
                {
                    if (ShouldExcludePath(WatchRootDir, entry.FullPath, 0, _maxFileSizeBytes, _extraExcludedDirs, out _, out _))
                        continue;
                    validated.Add(new LocalSyncChange(entry.RelPath, entry.FullPath, LocalSyncChangeKind.Deleted, entry.ObservedUtc, 0));
                    continue;
                }

                // Atomic overwrite event reordering: file exists again at flush time -> emit Upserted instead of dropping.
                effectiveKind = LocalSyncChangeKind.Upserted;
                effectivePrevRel = null;
            }

            if (Directory.Exists(entry.FullPath))
                continue;
            if (!File.Exists(entry.FullPath))
            {
                if (!entry.CreatedInCurrentWindow)
                    validated.Add(new LocalSyncChange(entry.RelPath, entry.FullPath, LocalSyncChangeKind.Deleted, entry.ObservedUtc, 0));
                continue;
            }

            if (CloudSyncFilter.IsReparsePoint(entry.FullPath))
                continue;

            long sizeBytes;
            try { sizeBytes = new FileInfo(entry.FullPath).Length; }
            catch { continue; }

            if (ShouldExcludePath(WatchRootDir, entry.FullPath, sizeBytes, _maxFileSizeBytes, _extraExcludedDirs, out _, out var relPath))
                continue;

            validated.Add(new LocalSyncChange(relPath, entry.FullPath, effectiveKind, entry.ObservedUtc, sizeBytes, effectivePrevRel));
        }

        if (validated.Count == 0 && !overflow)
            return null;

        validated.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelPath, b.RelPath));

        LocalSyncChangeBatch batch;
        lock (_flushGate)
        {
            var now = _utcNow();
            long seq = validated.Count > 0 ? _cursor.AdvanceLocalBatch(validated, now) : _cursor.LocalSequence;
            if (_cursorFilePath is not null && validated.Count > 0)
            {
                try { _cursor.Save(_cursorFilePath); } catch { }
            }
            batch = new LocalSyncChangeBatch(seq, now, validated, overflow);
        }

        try
        {
            ChangesDetected?.Invoke(batch);
        }
        catch { }

        return batch;
    }
}
