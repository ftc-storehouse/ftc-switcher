using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher.Memory;

internal sealed record HlcTimestamp(long PhysicalMs, int Logical, string NodeId) : IComparable<HlcTimestamp>
{
    public int CompareTo(HlcTimestamp? other)
    {
        if (other is null) return 1;
        var cmp = PhysicalMs.CompareTo(other.PhysicalMs);
        if (cmp != 0) return cmp;
        cmp = Logical.CompareTo(other.Logical);
        if (cmp != 0) return cmp;
        return StringComparer.Ordinal.Compare(NodeId, other.NodeId);
    }

    public override string ToString() => $"{PhysicalMs}:{Logical}@{NodeId}";
}

/// <summary>
/// Hybrid Logical Clock (Kulkarni et al.) with deterministic node-ID total-order tie-breaking.
/// </summary>
internal sealed class HybridLogicalClock
{
    private readonly Func<long> _physicalClockMs;
    private HlcTimestamp _current;

    public string NodeId { get; }

    public HybridLogicalClock(string nodeId, Func<long>? physicalClockMs = null, HlcTimestamp? initial = null)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
            throw new ArgumentException("nodeId 不能为空。", nameof(nodeId));

        NodeId = nodeId.Trim();
        _physicalClockMs = physicalClockMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _current = initial is not null
            ? new HlcTimestamp(initial.PhysicalMs, Math.Max(0, initial.Logical), NodeId)
            : new HlcTimestamp(0, 0, NodeId);
    }

    public HlcTimestamp Current => _current;

    public HlcTimestamp Tick()
    {
        var pt = _physicalClockMs();
        _current = pt > _current.PhysicalMs
            ? new HlcTimestamp(pt, 0, NodeId)
            : new HlcTimestamp(_current.PhysicalMs, _current.Logical + 1, NodeId);
        return _current;
    }

    public HlcTimestamp Receive(HlcTimestamp remote)
    {
        var pt = _physicalClockMs();
        var maxPt = Math.Max(pt, Math.Max(_current.PhysicalMs, remote.PhysicalMs));
        int logical;
        if (maxPt == _current.PhysicalMs && maxPt == remote.PhysicalMs)
            logical = Math.Max(_current.Logical, remote.Logical) + 1;
        else if (maxPt == _current.PhysicalMs)
            logical = _current.Logical + 1;
        else if (maxPt == remote.PhysicalMs)
            logical = remote.Logical + 1;
        else
            logical = 0;

        _current = new HlcTimestamp(maxPt, logical, NodeId);
        return _current;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum CausalRelation
{
    Equal = 0,
    Before = 1,
    After = 2,
    Concurrent = 3
}

/// <summary>
/// Deterministic vector clock supporting pointwise max merge and causal comparison.
/// </summary>
internal sealed class VectorClock
{
    private readonly SortedDictionary<string, long> _counters = new(StringComparer.Ordinal);

    public VectorClock() { }

    public VectorClock(IEnumerable<KeyValuePair<string, long>> initial)
    {
        foreach (var kv in initial)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            if (kv.Value < 0) throw new ArgumentOutOfRangeException(nameof(initial), "向量时钟计数不能为负。");
            if (kv.Value > 0) _counters[kv.Key.Trim()] = kv.Value;
        }
    }

    public IReadOnlyDictionary<string, long> Entries => _counters;

    public long Get(string nodeId) =>
        !string.IsNullOrWhiteSpace(nodeId) && _counters.TryGetValue(nodeId.Trim(), out var v) ? v : 0;

    public long Increment(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
            throw new ArgumentException("nodeId 不能为空。", nameof(nodeId));
        var key = nodeId.Trim();
        var next = (_counters.TryGetValue(key, out var v) ? v : 0) + 1;
        _counters[key] = next;
        return next;
    }

    public bool MergeWith(VectorClock other)
    {
        bool changed = false;
        foreach (var kv in other._counters)
        {
            if (!_counters.TryGetValue(kv.Key, out var cur) || kv.Value > cur)
            {
                _counters[kv.Key] = kv.Value;
                changed = true;
            }
        }
        return changed;
    }

    public CausalRelation CompareTo(VectorClock other)
    {
        bool less = false;
        bool greater = false;

        foreach (var kv in _counters)
        {
            var ov = other.Get(kv.Key);
            if (kv.Value < ov) less = true;
            else if (kv.Value > ov) greater = true;
        }

        foreach (var kv in other._counters)
        {
            if (_counters.ContainsKey(kv.Key)) continue;
            if (kv.Value > 0) less = true;
        }

        return (less, greater) switch
        {
            (false, false) => CausalRelation.Equal,
            (true, false) => CausalRelation.Before,
            (false, true) => CausalRelation.After,
            (true, true) => CausalRelation.Concurrent
        };
    }

    public VectorClock Clone() => new(_counters);

    public bool StructuralEquals(VectorClock? other)
    {
        if (other is null || _counters.Count != other._counters.Count) return false;
        foreach (var kv in _counters)
        {
            if (!other._counters.TryGetValue(kv.Key, out var ov) || ov != kv.Value)
                return false;
        }
        return true;
    }
}

internal sealed record CrdtMemoryEntry(
    string Key,
    string Title,
    string Content,
    string Category,
    MemoryTier Tier,
    IReadOnlyList<string> Tags,
    HlcTimestamp Timestamp,
    IReadOnlyDictionary<string, long> OriginVersionVector);

internal sealed record CrdtTombstone(
    string Key,
    HlcTimestamp Timestamp,
    string Reason,
    bool IsIrreversible = true);

internal sealed record CrdtSoftRemoval(
    string Key,
    HlcTimestamp Timestamp);

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum CrdtCommitKind
{
    Set = 0,
    Delete = 1,
    Rollback = 2
}

internal sealed record CrdtCommit(
    string CommitId,
    IReadOnlyList<string> ParentIds,
    string NodeId,
    HlcTimestamp Timestamp,
    CrdtCommitKind Kind,
    string Summary,
    IReadOnlyList<string> AffectedKeys,
    string StateHash,
    IReadOnlyDictionary<string, CrdtMemoryEntry> SnapshotEntries);

internal sealed record CrdtWriteResult(
    bool Success,
    string Message,
    bool BlockedByTombstone = false,
    CrdtMemoryEntry? Entry = null,
    string? CommitId = null);

internal sealed record CrdtConflictNotice(
    string Key,
    CrdtMemoryEntry Winner,
    CrdtMemoryEntry Loser);

internal sealed record CrdtMergeResult(
    bool Changed,
    string StateHash,
    int ActiveEntryCount,
    int TombstoneCount,
    IReadOnlyList<string> AddedKeys,
    IReadOnlyList<string> UpdatedKeys,
    IReadOnlyList<string> AppliedTombstoneKeys,
    IReadOnlyList<string> SuppressedResurrectionKeys,
    IReadOnlyList<CrdtConflictNotice> ConcurrentConflicts,
    int MergedCommitCount);

internal sealed record CrdtRollbackResult(
    bool Success,
    string Message,
    string? NewCommitId,
    string? TargetCommitId,
    IReadOnlyList<string> RestoredKeys,
    IReadOnlyList<string> RemovedKeys,
    IReadOnlyList<string> SuppressedRevokedKeys);

internal sealed record CrdtKeyVersion(
    string CommitId,
    string NodeId,
    HlcTimestamp Timestamp,
    CrdtCommitKind Kind,
    bool IsRevoked,
    string? Title,
    string? Content,
    string? Category);

/// <summary>
/// Zero-dependency deterministic LWW-Element-Map CRDT with Hybrid Logical Clock + Vector Clock,
/// strict tombstone-wins irreversible revocation, immutable git-style commit history,
/// revocation-safe rollback, and Loro-compatible JSON snapshot interchange (<c>ftc-memory-crdt/v1</c>).
/// </summary>
internal sealed class CrdtMemoryDocument
{
    public const string LoroSnapshotSchema = "ftc-memory-crdt/v1";
    public const string LoroSnapshotFormat = "loro-compatible-snapshot";
    public const string LoroContainerType = "LoroMap";

    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly HybridLogicalClock _hlc;
    private readonly VectorClock _clock;

    // Lattice state per key: Revoked (_tombstones, absorbing top) > SoftRemoval / Entry (total order by HLC + tie-break).
    private readonly SortedDictionary<string, CrdtMemoryEntry> _entries = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, CrdtTombstone> _tombstones = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _revokedKeys = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, CrdtSoftRemoval> _softRemovals = new(StringComparer.Ordinal);

    // Immutable content-addressed commit DAG.
    private readonly SortedDictionary<string, CrdtCommit> _commits = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _heads = new(StringComparer.Ordinal);

    public string DocId { get; }
    public string NodeId => _hlc.NodeId;

    public CrdtMemoryDocument(
        string nodeId,
        string? docId = null,
        Func<long>? physicalClockMs = null)
        : this(nodeId, docId, physicalClockMs, new VectorClock(), initialHlc: null)
    {
    }

    private CrdtMemoryDocument(
        string nodeId,
        string? docId,
        Func<long>? physicalClockMs,
        VectorClock clock,
        HlcTimestamp? initialHlc)
    {
        DocId = string.IsNullOrWhiteSpace(docId) ? Guid.NewGuid().ToString("N") : docId.Trim();
        _clock = clock;
        _hlc = new HybridLogicalClock(nodeId, physicalClockMs, initialHlc);
    }

    public HlcTimestamp CurrentHlc { get { lock (_gate) return _hlc.Current; } }

    public VectorClock GetVersionVector() { lock (_gate) return _clock.Clone(); }

    public IReadOnlyList<string> GetHeads() { lock (_gate) return _heads.ToList(); }

    public IReadOnlySet<string> GetRevokedKeys() { lock (_gate) return new SortedSet<string>(_revokedKeys, StringComparer.Ordinal); }

    public CrdtMemoryEntry? Get(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var k = key.Trim();
        lock (_gate)
        {
            if (_revokedKeys.Contains(k)) return null;
            return _entries.TryGetValue(k, out var e) ? CloneEntry(e) : null;
        }
    }

    public IReadOnlyList<CrdtMemoryEntry> ListEntries()
    {
        lock (_gate)
        {
            return _entries.Values.Select(CloneEntry).ToList();
        }
    }

    public IReadOnlyList<CrdtTombstone> ListTombstones()
    {
        lock (_gate)
        {
            return _tombstones.Values.ToList();
        }
    }

    public IReadOnlyList<CrdtCommit> GetHistory(bool redactRevokedSnapshots = true)
    {
        lock (_gate)
        {
            return _commits.Values
                .OrderBy(c => c.Timestamp)
                .ThenBy(c => c.CommitId, StringComparer.Ordinal)
                .Select(c => CloneCommit(c, redactRevokedSnapshots ? _revokedKeys : null))
                .ToList();
        }
    }

    public CrdtCommit? GetCommit(string commitId, bool redactRevokedSnapshots = true)
    {
        if (string.IsNullOrWhiteSpace(commitId)) return null;
        lock (_gate)
        {
            return _commits.TryGetValue(commitId.Trim(), out var c)
                ? CloneCommit(c, redactRevokedSnapshots ? _revokedKeys : null)
                : null;
        }
    }

    /// <summary>
    /// Returns all observed commit versions for <paramref name="key"/> in deterministic timestamp order.
    /// For revoked keys, historical content is withheld and only the tombstone/revoked marker is shown.
    /// </summary>
    public IReadOnlyList<CrdtKeyVersion> GetKeyHistory(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return [];
        var k = key.Trim();
        lock (_gate)
        {
            var isRevoked = _revokedKeys.Contains(k);
            var list = new List<CrdtKeyVersion>();
            foreach (var commit in _commits.Values.OrderBy(c => c.Timestamp).ThenBy(c => c.CommitId, StringComparer.Ordinal))
            {
                if (!commit.AffectedKeys.Contains(k, StringComparer.Ordinal)) continue;
                if (commit.Kind == CrdtCommitKind.Delete || isRevoked)
                {
                    list.Add(new CrdtKeyVersion(commit.CommitId, commit.NodeId, commit.Timestamp, commit.Kind, true, null, null, null));
                }
                else if (commit.SnapshotEntries.TryGetValue(k, out var snap))
                {
                    list.Add(new CrdtKeyVersion(commit.CommitId, commit.NodeId, commit.Timestamp, commit.Kind, false, snap.Title, snap.Content, snap.Category));
                }
            }
            return list;
        }
    }

    public CrdtWriteResult Set(
        string key,
        string title,
        string content,
        string category = "preferences",
        MemoryTier tier = MemoryTier.LongTermPreference,
        IEnumerable<string>? tags = null,
        string? summary = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return new CrdtWriteResult(false, "条目 key 不能为空。");
        if (tier == MemoryTier.SessionEphemeral)
            return new CrdtWriteResult(false, "SessionEphemeral 仅限内存，禁止写入 CRDT 文档。");

        var k = key.Trim();
        var cleanTitle = (title ?? string.Empty).Trim();
        var cleanContent = (content ?? string.Empty).Trim();
        var cleanCategory = string.IsNullOrWhiteSpace(category) ? "preferences" : category.Trim();
        var cleanTags = NormalizeTags(tags);

        lock (_gate)
        {
            if (_revokedKeys.Contains(k))
                return new CrdtWriteResult(false, $"条目 {k} 已被不可逆撤销，禁止复活。", BlockedByTombstone: true);

            var ts = _hlc.Tick();
            _clock.Increment(NodeId);
            var vv = CopyVersionVector(_clock.Entries);

            var entry = new CrdtMemoryEntry(k, cleanTitle, cleanContent, cleanCategory, tier, cleanTags, ts, vv);
            _softRemovals.Remove(k);
            _entries[k] = entry;

            var commit = AppendCommitLocked(
                CrdtCommitKind.Set,
                ts,
                string.IsNullOrWhiteSpace(summary) ? $"set:{k}" : summary.Trim(),
                [k]);

            return new CrdtWriteResult(true, "ok", Entry: CloneEntry(entry), CommitId: commit.CommitId);
        }
    }

    /// <summary>
    /// Permanently revokes <paramref name="key"/> by recording an irreversible tombstone and adding it to
    /// the non-resurrectable set. Subsequent writes, merges, or rollbacks cannot resurrect it.
    /// </summary>
    public CrdtTombstone Delete(string key, string reason = "user-deleted", string? summary = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("条目 key 不能为空。", nameof(key));

        var k = key.Trim();
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "user-deleted" : reason.Trim();

        lock (_gate)
        {
            var ts = _hlc.Tick();
            _clock.Increment(NodeId);

            var tombstone = new CrdtTombstone(k, ts, cleanReason, IsIrreversible: true);
            _entries.Remove(k);
            _softRemovals.Remove(k);
            _tombstones[k] = tombstone;
            _revokedKeys.Add(k);

            AppendCommitLocked(
                CrdtCommitKind.Delete,
                ts,
                string.IsNullOrWhiteSpace(summary) ? $"delete:{k}" : summary.Trim(),
                [k]);

            return tombstone;
        }
    }

    /// <summary>
    /// Safely rolls back the active map to the state recorded in <paramref name="targetCommitId"/> by appending
    /// a new immutable rollback commit. Explicitly revoked keys (in <see cref="GetRevokedKeys"/>) are strictly
    /// forbidden from resurrecting.
    /// </summary>
    public CrdtRollbackResult RollbackToCommit(string targetCommitId, string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(targetCommitId))
            return new CrdtRollbackResult(false, "targetCommitId 不能为空。", null, null, [], [], []);

        var tid = targetCommitId.Trim();
        lock (_gate)
        {
            if (!_commits.TryGetValue(tid, out var target))
                return new CrdtRollbackResult(false, $"未找到提交 {tid}。", null, tid, [], [], []);

            var restored = new List<string>();
            var removed = new List<string>();
            var suppressedRevoked = new List<string>();
            var affected = new SortedSet<string>(StringComparer.Ordinal);

            var ts = _hlc.Tick();
            _clock.Increment(NodeId);
            var vv = CopyVersionVector(_clock.Entries);

            // Soft-remove any currently live key absent from target snapshot (not irreversible revocation).
            foreach (var currentKey in _entries.Keys.ToList())
            {
                if (!target.SnapshotEntries.ContainsKey(currentKey))
                {
                    _entries.Remove(currentKey);
                    _softRemovals[currentKey] = new CrdtSoftRemoval(currentKey, ts);
                    removed.Add(currentKey);
                    affected.Add(currentKey);
                }
            }

            // Restore target entries except those explicitly revoked.
            foreach (var kv in target.SnapshotEntries.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var k = kv.Key;
                if (_revokedKeys.Contains(k))
                {
                    suppressedRevoked.Add(k);
                    continue;
                }

                var snap = kv.Value;
                _softRemovals.Remove(k);
                _entries[k] = new CrdtMemoryEntry(k, snap.Title, snap.Content, snap.Category, snap.Tier, snap.Tags.ToList(), ts, vv);
                restored.Add(k);
                affected.Add(k);
            }

            var commitSummary = string.IsNullOrWhiteSpace(reason)
                ? $"rollback:{tid[..Math.Min(12, tid.Length)]}"
                : reason.Trim();

            var newCommit = AppendCommitLocked(CrdtCommitKind.Rollback, ts, commitSummary, affected.ToList());
            return new CrdtRollbackResult(true, "ok", newCommit.CommitId, tid, restored, removed, suppressedRevoked);
        }
    }

    /// <summary>
    /// Deterministically merges <paramref name="remote"/> into this replica (join-semilattice:
    /// commutative, associative, idempotent). Tombstones always win over live entries.
    /// </summary>
    public CrdtMergeResult Merge(CrdtMemoryDocument remote)
    {
        ArgumentNullException.ThrowIfNull(remote);
        if (ReferenceEquals(this, remote))
        {
            lock (_gate)
            {
                return new CrdtMergeResult(false, ComputeStateHashLocked(), _entries.Count, _tombstones.Count, [], [], [], [], [], 0);
            }
        }

        // Snapshot remote cleanly without acquiring two locks simultaneously (avoids deadlock).
        var snap = remote.CaptureInternalSnapshot();
        return MergeSnapshot(snap);
    }

    /// <summary>
    /// Non-mutating deterministic merge returning a new document replica.
    /// </summary>
    public static CrdtMemoryDocument Merge(
        CrdtMemoryDocument left,
        CrdtMemoryDocument right,
        string? resultNodeId = null,
        Func<long>? physicalClockMs = null)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var leftSnap = left.CaptureInternalSnapshot();
        var rightSnap = right.CaptureInternalSnapshot();
        var node = string.IsNullOrWhiteSpace(resultNodeId) ? left.NodeId : resultNodeId.Trim();
        var docId = StringComparer.Ordinal.Compare(left.DocId, right.DocId) <= 0 ? left.DocId : right.DocId;
        var merged = new CrdtMemoryDocument(node, docId, physicalClockMs);
        merged.MergeSnapshot(leftSnap);
        merged.MergeSnapshot(rightSnap);
        return merged;
    }

    public CrdtMemoryDocument Clone(string? newNodeId = null, Func<long>? physicalClockMs = null)
    {
        var snap = CaptureInternalSnapshot();
        var copy = new CrdtMemoryDocument(
            string.IsNullOrWhiteSpace(newNodeId) ? NodeId : newNodeId.Trim(),
            DocId,
            physicalClockMs,
            snap.Clock.Clone(),
            snap.Hlc);
        copy.MergeSnapshot(snap);
        return copy;
    }

    /// <summary>
    /// Deterministic SHA-256 of canonical active entries, irreversible tombstones, soft removals, and vector clock.
    /// </summary>
    public string ComputeStateHash()
    {
        lock (_gate) return ComputeStateHashLocked();
    }

    /// <summary>
    /// Deterministic SHA-256 including the full commit DAG IDs and frontier heads (verifies DAG-level CRDT laws).
    /// </summary>
    public string ComputeFullStateHash()
    {
        lock (_gate)
        {
            var sb = new StringBuilder();
            sb.Append("state:").Append(ComputeStateHashLocked()).Append('\n');
            foreach (var h in _heads)
                sb.Append("head:").Append(h).Append('\n');
            foreach (var c in _commits.Keys)
                sb.Append("commit:").Append(c).Append('\n');
            return WorkRuleGuard.ComputeSha256(sb.ToString());
        }
    }

    public string ExportLoroSnapshotJson(bool includeHistory = true, bool redactRevokedFromHistory = true, DateTimeOffset? exportedAtUtc = null)
    {
        lock (_gate)
        {
            var stateHash = ComputeStateHashLocked();
            var commits = includeHistory
                ? _commits.Values
                    .OrderBy(c => c.CommitId, StringComparer.Ordinal)
                    .Select(c => ToCommitDto(c, redactRevokedFromHistory ? _revokedKeys : null))
                    .ToList()
                : [];

            var dto = new LoroSnapshotDto
            {
                Schema = LoroSnapshotSchema,
                Format = LoroSnapshotFormat,
                ContainerType = LoroContainerType,
                DocId = DocId,
                ExportedByNodeId = NodeId,
                ExportedAtUtc = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToString("O"),
                Frontiers = _heads.ToList(),
                VersionVector = new Dictionary<string, long>(_clock.Entries, StringComparer.Ordinal),
                Hlc = _hlc.Current,
                StateHash = stateHash,
                Entries = _entries.Values.Select(CloneEntry).ToList(),
                Tombstones = _tombstones.Values.ToList(),
                SoftRemovals = _softRemovals.Values.ToList(),
                Commits = commits
            };

            return JsonSerializer.Serialize(dto, SnapshotJsonOptions);
        }
    }

    public static CrdtMemoryDocument ImportLoroSnapshotJson(
        string json,
        string? localNodeId = null,
        Func<long>? physicalClockMs = null)
    {
        var (ok, doc, error) = TryImportLoroSnapshotJson(json, localNodeId, physicalClockMs);
        if (!ok || doc is null)
            throw new InvalidDataException($"Loro 快照校验失败：{error}");
        return doc;
    }

    public static (bool Ok, CrdtMemoryDocument? Document, string Error) TryImportLoroSnapshotJson(
        string? json,
        string? localNodeId = null,
        Func<long>? physicalClockMs = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (false, null, "快照 JSON 为空。");

        LoroSnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<LoroSnapshotDto>(json, SnapshotJsonOptions);
        }
        catch (JsonException ex)
        {
            return (false, null, $"JSON 解析失败：{ex.Message}");
        }

        if (dto is null)
            return (false, null, "快照对象为空。");
        if (!string.Equals(dto.Schema, LoroSnapshotSchema, StringComparison.Ordinal))
            return (false, null, $"不支持的 schema：{dto.Schema}（预期 {LoroSnapshotSchema}）。");
        if (!string.Equals(dto.Format, LoroSnapshotFormat, StringComparison.Ordinal))
            return (false, null, $"不支持的 format：{dto.Format}（预期 {LoroSnapshotFormat}）。");
        if (string.IsNullOrWhiteSpace(dto.DocId))
            return (false, null, "缺少 docId。");
        if (string.IsNullOrWhiteSpace(dto.StateHash))
            return (false, null, "缺少 stateHash。");

        var node = string.IsNullOrWhiteSpace(localNodeId)
            ? (string.IsNullOrWhiteSpace(dto.ExportedByNodeId) ? "imported-node" : dto.ExportedByNodeId.Trim())
            : localNodeId.Trim();

        var clock = new VectorClock();
        if (dto.VersionVector is not null)
        {
            foreach (var kv in dto.VersionVector)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value < 0)
                    return (false, null, $"非法 versionVector 项：{kv.Key}={kv.Value}。");
            }
            clock = new VectorClock(dto.VersionVector);
        }

        var doc = new CrdtMemoryDocument(node, dto.DocId, physicalClockMs, clock, dto.Hlc);

        foreach (var t in dto.Tombstones ?? [])
        {
            if (t is null || string.IsNullOrWhiteSpace(t.Key) || !IsValidTimestamp(t.Timestamp))
                return (false, null, "包含非法 tombstone 记录。");
            var k = t.Key.Trim();
            doc._tombstones[k] = t with { Key = k, IsIrreversible = true };
            doc._revokedKeys.Add(k);
        }

        foreach (var e in dto.Entries ?? [])
        {
            if (e is null || string.IsNullOrWhiteSpace(e.Key) || !IsValidTimestamp(e.Timestamp))
                return (false, null, "包含非法 entry 记录。");
            if (e.Tier == MemoryTier.SessionEphemeral)
                return (false, null, $"快照非法包含仅内存层 SessionEphemeral 条目：{e.Key}。");
            var k = e.Key.Trim();
            if (doc._revokedKeys.Contains(k))
                return (false, null, $"快照试图复活已撤销条目：{k}。");
            var vv = new SortedDictionary<string, long>(StringComparer.Ordinal);
            if (e.OriginVersionVector is not null)
            {
                foreach (var kv in e.OriginVersionVector)
                {
                    if (kv.Value < 0) return (false, null, $"条目 {k} 包含负数向量时钟。");
                    if (kv.Value > 0) vv[kv.Key] = kv.Value;
                }
            }
            doc._entries[k] = new CrdtMemoryEntry(
                k, e.Title ?? string.Empty, e.Content ?? string.Empty,
                string.IsNullOrWhiteSpace(e.Category) ? "preferences" : e.Category,
                e.Tier, NormalizeTags(e.Tags), e.Timestamp, vv);
        }

        foreach (var sr in dto.SoftRemovals ?? [])
        {
            if (sr is null || string.IsNullOrWhiteSpace(sr.Key) || !IsValidTimestamp(sr.Timestamp))
                return (false, null, "包含非法 softRemoval 记录。");
            var k = sr.Key.Trim();
            if (!doc._revokedKeys.Contains(k) && !doc._entries.ContainsKey(k))
                doc._softRemovals[k] = sr with { Key = k };
        }

        var recomputedHash = doc.ComputeStateHash();
        if (!string.Equals(recomputedHash, dto.StateHash.Trim(), StringComparison.OrdinalIgnoreCase))
            return (false, null, $"stateHash 校验不匹配（快照声明 {dto.StateHash}，实际 {recomputedHash}）。");

        foreach (var cd in dto.Commits ?? [])
        {
            if (cd is null || string.IsNullOrWhiteSpace(cd.CommitId) || !IsValidTimestamp(cd.Timestamp))
                return (false, null, "包含非法 commit 记录。");

            var parents = (cd.ParentIds ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
            var affected = (cd.AffectedKeys ?? []).Where(a => !string.IsNullOrWhiteSpace(a)).OrderBy(a => a, StringComparer.Ordinal).ToList();
            var expectedId = ComputeCommitId(parents, cd.NodeId ?? string.Empty, cd.Timestamp, cd.Kind, cd.Summary ?? string.Empty, affected, cd.StateHash ?? string.Empty);
            if (!string.Equals(expectedId, cd.CommitId, StringComparison.Ordinal))
                return (false, null, $"commit {cd.CommitId} 哈希校验失败。");

            var snapEntries = new SortedDictionary<string, CrdtMemoryEntry>(StringComparer.Ordinal);
            if (cd.SnapshotEntries is not null)
            {
                foreach (var kv in cd.SnapshotEntries)
                {
                    if (doc._revokedKeys.Contains(kv.Key) || kv.Value is null || kv.Value.Tier == MemoryTier.SessionEphemeral)
                        continue;
                    snapEntries[kv.Key] = CloneEntry(kv.Value);
                }
            }

            doc._commits[cd.CommitId] = new CrdtCommit(
                cd.CommitId, parents, cd.NodeId ?? string.Empty, cd.Timestamp, cd.Kind,
                cd.Summary ?? string.Empty, affected, cd.StateHash ?? string.Empty, snapEntries);
        }

        doc.RecomputeHeadsLocked();
        if ((dto.Commits is null || dto.Commits.Count == 0) && dto.Frontiers is not null)
        {
            foreach (var f in dto.Frontiers)
            {
                if (!string.IsNullOrWhiteSpace(f)) doc._heads.Add(f.Trim());
            }
        }

        return (true, doc, "ok");
    }

    public CrdtMergeResult MergeFromLoroSnapshotJson(string json)
    {
        var imported = ImportLoroSnapshotJson(json, localNodeId: null);
        return Merge(imported);
    }

    private CrdtMergeResult MergeSnapshot(InternalSnapshot remote)
    {
        var added = new List<string>();
        var updated = new List<string>();
        var appliedTombstones = new List<string>();
        var suppressedResurrections = new List<string>();
        var conflicts = new List<CrdtConflictNotice>();
        int mergedCommits = 0;
        bool changed = false;

        lock (_gate)
        {
            if (remote.Hlc.PhysicalMs > 0 || remote.Hlc.Logical > 0)
                _hlc.Receive(remote.Hlc);

            if (_clock.MergeWith(remote.Clock))
                changed = true;

            // Phase 1: merge irreversible tombstones (absorbing top of lattice).
            foreach (var kv in remote.Tombstones)
            {
                var k = kv.Key;
                var rt = kv.Value;
                if (!_tombstones.TryGetValue(k, out var lt) || CompareTombstone(rt, lt) > 0)
                {
                    _tombstones[k] = rt with { IsIrreversible = true };
                    appliedTombstones.Add(k);
                    changed = true;
                }
                if (_revokedKeys.Add(k)) changed = true;
                if (_entries.Remove(k)) changed = true;
                if (_softRemovals.Remove(k)) changed = true;
            }

            // Phase 2: resolve every key across live entries and soft removals with strict total order.
            var allKeys = new SortedSet<string>(remote.Entries.Keys, StringComparer.Ordinal);
            foreach (var k in remote.SoftRemovals.Keys) allKeys.Add(k);

            foreach (var k in allKeys)
            {
                if (_revokedKeys.Contains(k))
                {
                    if (remote.Entries.ContainsKey(k))
                        suppressedResurrections.Add(k);
                    continue;
                }

                var hasLocalEntry = _entries.TryGetValue(k, out var localEntry);
                var hasLocalSoft = _softRemovals.TryGetValue(k, out var localSoft);
                var hasRemoteEntry = remote.Entries.TryGetValue(k, out var remoteEntry);
                var hasRemoteSoft = remote.SoftRemovals.TryGetValue(k, out var remoteSoft);

                // Pick winning state among present candidates (each side has at most one of entry/soft).
                var candidates = new List<(bool IsSoft, CrdtMemoryEntry? Entry, CrdtSoftRemoval? Soft)>(4);
                if (hasLocalEntry && localEntry is not null) candidates.Add((false, localEntry, null));
                if (hasLocalSoft && localSoft is not null) candidates.Add((true, null, localSoft));
                if (hasRemoteEntry && remoteEntry is not null) candidates.Add((false, remoteEntry, null));
                if (hasRemoteSoft && remoteSoft is not null) candidates.Add((true, null, remoteSoft));

                if (candidates.Count == 0) continue;

                var winner = candidates[0];
                for (int i = 1; i < candidates.Count; i++)
                {
                    if (CompareCandidate(candidates[i], winner) > 0)
                        winner = candidates[i];
                }

                // Detect concurrent live-entry conflict for caller visibility.
                if (!winner.IsSoft && hasLocalEntry && hasRemoteEntry && localEntry is not null && remoteEntry is not null
                    && !EntriesContentEqual(localEntry, remoteEntry))
                {
                    var localVv = new VectorClock(localEntry.OriginVersionVector);
                    var remoteVv = new VectorClock(remoteEntry.OriginVersionVector);
                    if (localVv.CompareTo(remoteVv) == CausalRelation.Concurrent || localEntry.Timestamp.PhysicalMs == remoteEntry.Timestamp.PhysicalMs)
                    {
                        var cmp = CompareEntry(remoteEntry, localEntry);
                        if (cmp > 0) conflicts.Add(new CrdtConflictNotice(k, CloneEntry(remoteEntry), CloneEntry(localEntry)));
                        else if (cmp < 0) conflicts.Add(new CrdtConflictNotice(k, CloneEntry(localEntry), CloneEntry(remoteEntry)));
                    }
                }

                if (winner.IsSoft && winner.Soft is not null)
                {
                    if (_entries.Remove(k)) changed = true;
                    if (!hasLocalSoft || localSoft is null || CompareSoftRemoval(winner.Soft, localSoft) != 0)
                    {
                        _softRemovals[k] = winner.Soft;
                        changed = true;
                    }
                }
                else if (winner.Entry is not null)
                {
                    if (_softRemovals.Remove(k)) changed = true;
                    if (!hasLocalEntry || localEntry is null)
                    {
                        _entries[k] = CloneEntry(winner.Entry);
                        added.Add(k);
                        changed = true;
                    }
                    else if (CompareEntry(winner.Entry, localEntry) != 0)
                    {
                        _entries[k] = CloneEntry(winner.Entry);
                        updated.Add(k);
                        changed = true;
                    }
                }
            }

            // Phase 3: union immutable commit DAG and recompute frontier heads.
            foreach (var kv in remote.Commits)
            {
                if (_commits.ContainsKey(kv.Key)) continue;
                _commits[kv.Key] = CloneCommit(kv.Value, _revokedKeys);
                mergedCommits++;
                changed = true;
            }

            if (mergedCommits > 0)
                RecomputeHeadsLocked();
            else if (_commits.Count == 0 && remote.Heads.Count > 0)
            {
                foreach (var h in remote.Heads)
                {
                    if (_heads.Add(h)) changed = true;
                }
            }

            return new CrdtMergeResult(
                changed,
                ComputeStateHashLocked(),
                _entries.Count,
                _tombstones.Count,
                added,
                updated,
                appliedTombstones,
                suppressedResurrections,
                conflicts,
                mergedCommits);
        }
    }

    private CrdtCommit AppendCommitLocked(CrdtCommitKind kind, HlcTimestamp ts, string summary, IReadOnlyList<string> affectedKeys)
    {
        var parents = _heads.ToList();
        var sortedAffected = affectedKeys.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var stateHash = ComputeStateHashLocked();
        var commitId = ComputeCommitId(parents, NodeId, ts, kind, summary, sortedAffected, stateHash);

        var snap = new SortedDictionary<string, CrdtMemoryEntry>(StringComparer.Ordinal);
        foreach (var kv in _entries)
            snap[kv.Key] = CloneEntry(kv.Value);

        var commit = new CrdtCommit(commitId, parents, NodeId, ts, kind, summary, sortedAffected, stateHash, snap);
        _commits[commitId] = commit;
        _heads.Clear();
        _heads.Add(commitId);
        return commit;
    }

    private void RecomputeHeadsLocked()
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in _commits.Values)
        {
            foreach (var p in c.ParentIds)
                referenced.Add(p);
        }

        _heads.Clear();
        foreach (var id in _commits.Keys)
        {
            if (!referenced.Contains(id))
                _heads.Add(id);
        }
    }

    private string ComputeStateHashLocked()
    {
        var sb = new StringBuilder();
        sb.Append("vv{");
        foreach (var kv in _clock.Entries.OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append(';');
        sb.Append("}\n");

        foreach (var kv in _entries)
        {
            var e = kv.Value;
            sb.Append("E|").Append(e.Key).Append('|').Append(e.Timestamp).Append('|')
              .Append((int)e.Tier).Append('|').Append(e.Category).Append('|')
              .Append(e.Title.Length).Append(':').Append(e.Title).Append('|')
              .Append(e.Content.Length).Append(':').Append(e.Content).Append('|')
              .Append(string.Join(",", e.Tags)).Append('\n');
        }

        foreach (var kv in _tombstones)
        {
            var t = kv.Value;
            sb.Append("T|").Append(t.Key).Append('|').Append(t.Timestamp).Append('|')
              .Append(t.Reason.Length).Append(':').Append(t.Reason).Append('\n');
        }

        foreach (var kv in _softRemovals)
        {
            var sr = kv.Value;
            sb.Append("S|").Append(sr.Key).Append('|').Append(sr.Timestamp).Append('\n');
        }

        return WorkRuleGuard.ComputeSha256(sb.ToString());
    }

    private InternalSnapshot CaptureInternalSnapshot()
    {
        lock (_gate)
        {
            var entries = new SortedDictionary<string, CrdtMemoryEntry>(StringComparer.Ordinal);
            foreach (var kv in _entries) entries[kv.Key] = CloneEntry(kv.Value);
            var tombstones = new SortedDictionary<string, CrdtTombstone>(_tombstones, StringComparer.Ordinal);
            var softs = new SortedDictionary<string, CrdtSoftRemoval>(_softRemovals, StringComparer.Ordinal);
            var commits = new SortedDictionary<string, CrdtCommit>(StringComparer.Ordinal);
            foreach (var kv in _commits) commits[kv.Key] = CloneCommit(kv.Value, _revokedKeys);
            return new InternalSnapshot(_hlc.Current, _clock.Clone(), entries, tombstones, softs, commits, _heads.ToList());
        }
    }

    private static int CompareCandidate(
        (bool IsSoft, CrdtMemoryEntry? Entry, CrdtSoftRemoval? Soft) a,
        (bool IsSoft, CrdtMemoryEntry? Entry, CrdtSoftRemoval? Soft) b)
    {
        var tsA = a.IsSoft ? a.Soft!.Timestamp : a.Entry!.Timestamp;
        var tsB = b.IsSoft ? b.Soft!.Timestamp : b.Entry!.Timestamp;
        var cmp = tsA.CompareTo(tsB);
        if (cmp != 0) return cmp;
        if (a.IsSoft != b.IsSoft) return a.IsSoft ? 1 : -1;
        return a.IsSoft ? 0 : CompareEntry(a.Entry!, b.Entry!);
    }

    private static int CompareEntry(CrdtMemoryEntry a, CrdtMemoryEntry b)
    {
        var cmp = a.Timestamp.CompareTo(b.Timestamp);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(a.Content, b.Content);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(a.Title, b.Title);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(a.Category, b.Category);
        if (cmp != 0) return cmp;
        cmp = a.Tier.CompareTo(b.Tier);
        if (cmp != 0) return cmp;
        int min = Math.Min(a.Tags.Count, b.Tags.Count);
        for (int i = 0; i < min; i++)
        {
            cmp = StringComparer.Ordinal.Compare(a.Tags[i], b.Tags[i]);
            if (cmp != 0) return cmp;
        }
        return a.Tags.Count.CompareTo(b.Tags.Count);
    }

    private static int CompareTombstone(CrdtTombstone a, CrdtTombstone b)
    {
        var cmp = a.Timestamp.CompareTo(b.Timestamp);
        if (cmp != 0) return cmp;
        return StringComparer.Ordinal.Compare(a.Reason, b.Reason);
    }

    private static int CompareSoftRemoval(CrdtSoftRemoval a, CrdtSoftRemoval b) =>
        a.Timestamp.CompareTo(b.Timestamp);

    private static bool EntriesContentEqual(CrdtMemoryEntry a, CrdtMemoryEntry b) =>
        string.Equals(a.Title, b.Title, StringComparison.Ordinal)
        && string.Equals(a.Content, b.Content, StringComparison.Ordinal)
        && string.Equals(a.Category, b.Category, StringComparison.Ordinal)
        && a.Tier == b.Tier
        && a.Tags.SequenceEqual(b.Tags, StringComparer.Ordinal);

    private static bool IsValidTimestamp([NotNullWhen(true)] HlcTimestamp? ts) =>
        ts is not null && ts.Logical >= 0 && !string.IsNullOrWhiteSpace(ts.NodeId);

    private static string ComputeCommitId(
        IReadOnlyList<string> parents,
        string nodeId,
        HlcTimestamp ts,
        CrdtCommitKind kind,
        string summary,
        IReadOnlyList<string> affectedKeys,
        string stateHash)
    {
        var sb = new StringBuilder();
        sb.Append("p:").Append(string.Join(",", parents)).Append('\n');
        sb.Append("n:").Append(nodeId).Append('\n');
        sb.Append("t:").Append(ts).Append('\n');
        sb.Append("k:").Append((int)kind).Append('\n');
        sb.Append("s:").Append(summary.Length).Append(':').Append(summary).Append('\n');
        sb.Append("a:").Append(string.Join(",", affectedKeys)).Append('\n');
        sb.Append("h:").Append(stateHash);
        return WorkRuleGuard.ComputeSha256(sb.ToString());
    }

    private static IReadOnlyList<string> NormalizeTags(IEnumerable<string>? tags) =>
        tags is null
            ? []
            : tags.Where(t => !string.IsNullOrWhiteSpace(t))
                  .Select(t => t.Trim())
                  .Distinct(StringComparer.OrdinalIgnoreCase)
                  .OrderBy(t => t, StringComparer.Ordinal)
                  .ToList();

    private static CrdtMemoryEntry CloneEntry(CrdtMemoryEntry e) => new(
        e.Key,
        e.Title,
        e.Content,
        e.Category,
        e.Tier,
        e.Tags.ToList(),
        e.Timestamp,
        CopyVersionVector(e.OriginVersionVector));

    private static SortedDictionary<string, long> CopyVersionVector(IReadOnlyDictionary<string, long>? source)
    {
        var copy = new SortedDictionary<string, long>(StringComparer.Ordinal);
        if (source is not null)
        {
            foreach (var kv in source)
                copy[kv.Key] = kv.Value;
        }
        return copy;
    }

    private static CrdtCommit CloneCommit(CrdtCommit c, ISet<string>? revokedToRedact)
    {
        var snap = new SortedDictionary<string, CrdtMemoryEntry>(StringComparer.Ordinal);
        foreach (var kv in c.SnapshotEntries)
        {
            if (revokedToRedact is not null && revokedToRedact.Contains(kv.Key))
                continue;
            snap[kv.Key] = CloneEntry(kv.Value);
        }

        return new CrdtCommit(
            c.CommitId,
            c.ParentIds.ToList(),
            c.NodeId,
            c.Timestamp,
            c.Kind,
            c.Summary,
            c.AffectedKeys.ToList(),
            c.StateHash,
            snap);
    }

    private static LoroCommitDto ToCommitDto(CrdtCommit c, ISet<string>? revokedToRedact)
    {
        var snap = new Dictionary<string, CrdtMemoryEntry>(StringComparer.Ordinal);
        foreach (var kv in c.SnapshotEntries.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (revokedToRedact is not null && revokedToRedact.Contains(kv.Key))
                continue;
            snap[kv.Key] = CloneEntry(kv.Value);
        }

        return new LoroCommitDto
        {
            CommitId = c.CommitId,
            ParentIds = c.ParentIds.ToList(),
            NodeId = c.NodeId,
            Timestamp = c.Timestamp,
            Kind = c.Kind,
            Summary = c.Summary,
            AffectedKeys = c.AffectedKeys.ToList(),
            StateHash = c.StateHash,
            SnapshotEntries = snap
        };
    }

    private sealed record InternalSnapshot(
        HlcTimestamp Hlc,
        VectorClock Clock,
        SortedDictionary<string, CrdtMemoryEntry> Entries,
        SortedDictionary<string, CrdtTombstone> Tombstones,
        SortedDictionary<string, CrdtSoftRemoval> SoftRemovals,
        SortedDictionary<string, CrdtCommit> Commits,
        List<string> Heads);

    private sealed class LoroSnapshotDto
    {
        public string Schema { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public string ContainerType { get; set; } = string.Empty;
        public string DocId { get; set; } = string.Empty;
        public string ExportedByNodeId { get; set; } = string.Empty;
        public string ExportedAtUtc { get; set; } = string.Empty;
        public List<string>? Frontiers { get; set; }
        public Dictionary<string, long>? VersionVector { get; set; }
        public HlcTimestamp? Hlc { get; set; }
        public string StateHash { get; set; } = string.Empty;
        public List<CrdtMemoryEntry>? Entries { get; set; }
        public List<CrdtTombstone>? Tombstones { get; set; }
        public List<CrdtSoftRemoval>? SoftRemovals { get; set; }
        public List<LoroCommitDto>? Commits { get; set; }
    }

    private sealed class LoroCommitDto
    {
        public string CommitId { get; set; } = string.Empty;
        public List<string>? ParentIds { get; set; }
        public string NodeId { get; set; } = string.Empty;
        public HlcTimestamp? Timestamp { get; set; }
        public CrdtCommitKind Kind { get; set; }
        public string Summary { get; set; } = string.Empty;
        public List<string>? AffectedKeys { get; set; }
        public string StateHash { get; set; } = string.Empty;
        public Dictionary<string, CrdtMemoryEntry>? SnapshotEntries { get; set; }
    }
}

internal sealed record NotionMirrorPageRecord(
    string Key,
    string Title,
    string Content,
    string Category,
    IReadOnlyList<string> Tags,
    string LastModifiedHlc,
    bool ReadOnlyMirror = true);

internal sealed record NotionMirrorExportPayload(
    string Schema,
    bool IsAuthoritativePrimaryStore,
    string Direction,
    string MirrorRole,
    string SourceDocId,
    string StateHash,
    DateTimeOffset ExportedAtUtc,
    IReadOnlyList<NotionMirrorPageRecord> Pages,
    int ExcludedRevokedCount,
    int RedactedCount);

internal sealed record NotionMirrorImportResult(
    bool Success,
    string Error,
    string Message);

/// <summary>
/// Per Project AETHER 08 §2 S-05, Notion is strictly downgraded to an optional
/// one-way export/display mirror and never acts as the authoritative primary store.
/// </summary>
internal sealed class NotionExportMirrorAdapter
{
    public const string ExportSchema = "ftc-notion-mirror/v1";
    public const string DirectionOneWay = "one-way-export";
    public const string RoleDescription = "optional-one-way-export-display-mirror";

    public bool IsAuthoritativePrimaryStore => false;
    public bool SupportsInboundSync => false;
    public string Direction => DirectionOneWay;
    public string MirrorRole => RoleDescription;

    public NotionMirrorExportPayload BuildExportPayload(
        CrdtMemoryDocument document,
        bool redactSecrets = true,
        DateTimeOffset? exportedAtUtc = null,
        string? userHomeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var entries = document.ListEntries();
        var revokedCount = document.GetRevokedKeys().Count;
        var pages = new List<NotionMirrorPageRecord>(entries.Count);
        int redactedCount = 0;

        foreach (var e in entries)
        {
            if (e.Tier == MemoryTier.SessionEphemeral) continue;
            var title = e.Title;
            var content = e.Content;
            if (redactSecrets)
            {
                var (rt, ct) = MemorySanitizer.RedactForExport(title, userHomeOverride);
                var (rc, cc) = MemorySanitizer.RedactForExport(content, userHomeOverride);
                title = rt;
                content = rc;
                redactedCount += ct + cc;
            }

            pages.Add(new NotionMirrorPageRecord(
                e.Key,
                title,
                content,
                e.Category,
                e.Tags.ToList(),
                e.Timestamp.ToString(),
                ReadOnlyMirror: true));
        }

        return new NotionMirrorExportPayload(
            ExportSchema,
            IsAuthoritativePrimaryStore: false,
            DirectionOneWay,
            RoleDescription,
            document.DocId,
            document.ComputeStateHash(),
            exportedAtUtc ?? DateTimeOffset.UtcNow,
            pages,
            revokedCount,
            redactedCount);
    }

    public PersonalMemoryDocument ToPersonalMemoryDocumentSnapshot(CrdtMemoryDocument document, bool redactSecrets = true)
    {
        var payload = BuildExportPayload(document, redactSecrets);
        var doc = new PersonalMemoryDocument
        {
            Version = 1,
            UpdatedUtc = payload.ExportedAtUtc.UtcDateTime,
            Entries = payload.Pages.Select(p => new PersonalMemoryEntry
            {
                Id = p.Key,
                Category = PersonalMemoryService.ParseCategory(p.Category),
                Title = p.Title,
                Content = p.Content,
                Tags = p.Tags.ToList(),
                Enabled = true,
                Deleted = false,
                Source = "crdt-one-way-mirror"
            }).ToList()
        };
        return doc;
    }

    public NotionMirrorImportResult TryImportFromNotion(CrdtMemoryDocument target, PersonalMemoryDocument remoteNotionDoc) =>
        new(false, "InboundSyncForbidden", "Notion 仅作为可选单向导出/展示镜像（IsAuthoritativePrimaryStore = false），禁止反向写回 CRDT 主记忆库。");
}
