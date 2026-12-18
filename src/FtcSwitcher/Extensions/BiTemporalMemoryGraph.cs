using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FtcSwitcher.Memory;

namespace FtcSwitcher.Extensions;

/// <summary>
/// Error codes returned by <see cref="BiTemporalMemoryGraph"/> governance and ingestion checks.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum BiTemporalGraphError
{
    None = 0,
    InvalidArgument = 1,
    NotFound = 2,
    SessionTierForbidden = 3,
    BlockedCredential = 4,
    BlockedAbsolutePath = 5,
    BlockedExcludedArtifact = 6,
    BlockedCommandLine = 7,
    BlockedDeviceIdentifier = 8,
    BlockedTombstoned = 9
}

/// <summary>
/// A bi-temporal fact edge modeling both event/valid time (<see cref="ValidFromUtc"/>, <see cref="ValidToUtc"/>)
/// and transaction/record time (<see cref="RecordedAtUtc"/>, <see cref="InvalidAtUtc"/>), inspired by Graphiti (06 §3.3 T-19).
/// </summary>
internal sealed record BiTemporalEdge(
    string EdgeId,
    string Subject,
    string Predicate,
    string Object,
    string SummaryText,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset? ValidToUtc,
    DateTimeOffset? InvalidAtUtc,
    DateTimeOffset RecordedAtUtc,
    double Confidence,
    double Salience,
    MemoryTier SourceTier,
    DateTimeOffset LastAccessedUtc,
    int AccessCount = 0,
    bool Archived = false,
    string? SupersededByEdgeId = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<float>? Embedding = null);

/// <summary>
/// Irreversible revocation tombstone preserved across sleep consolidation and single-file reloads.
/// </summary>
internal sealed record BiTemporalTombstone(
    string EdgeId,
    DateTimeOffset RevokedAtUtc,
    string Reason,
    bool Irreversible = true);

/// <summary>
/// Result wrapper for <see cref="BiTemporalMemoryGraph"/> write/revocation operations.
/// </summary>
internal sealed record BiTemporalOperationResult<T>(
    bool Success,
    BiTemporalGraphError Error,
    string Message,
    T? Value = default,
    IReadOnlyList<string>? InvalidatedEdgeIds = null)
{
    public static BiTemporalOperationResult<T> Ok(
        T? value,
        string message = "ok",
        IReadOnlyList<string>? invalidatedEdgeIds = null) =>
        new(true, BiTemporalGraphError.None, message, value, invalidatedEdgeIds ?? []);

    public static BiTemporalOperationResult<T> Fail(BiTemporalGraphError error, string message) =>
        new(false, error, message, default, []);
}

/// <summary>
/// Hybrid retrieval hit combining pure C# Okapi BM25 lexical relevance and cosine vector similarity.
/// </summary>
internal sealed record BiTemporalSearchHit(
    BiTemporalEdge Edge,
    double CombinedScore,
    double Bm25Score,
    double CosineScore);

/// <summary>
/// Configurable thresholds for idle-time sleep consolidation (<see cref="BiTemporalMemoryGraph.RunSleepConsolidation"/>).
/// </summary>
internal sealed record SleepConsolidationOptions(
    TimeSpan? DecayGracePeriod = null,
    double DecayHalfLifeDays = 30.0,
    double SalienceDecayFloor = 0.05,
    double ArchiveSalienceThreshold = 0.15,
    double ArchiveConfidenceThreshold = 0.35,
    int MaxActiveEdges = 512,
    int MaxTotalEdges = 2048)
{
    public static SleepConsolidationOptions Default { get; } = new();

    public TimeSpan EffectiveGracePeriod => DecayGracePeriod ?? TimeSpan.FromDays(7);
}

/// <summary>
/// Diagnostic summary returned after running idle-time sleep consolidation.
/// </summary>
internal sealed record SleepConsolidationReport(
    DateTimeOffset RanAtUtc,
    int DecayedEdgeCount,
    int ArchivedInvalidatedCount,
    int ArchivedLowSalienceCount,
    int MergedRedundantEdgeCount,
    int PrunedEdgeCount,
    int ActiveEdgeCount,
    int ArchivedEdgeCount,
    int PreservedTombstoneCount);

/// <summary>
/// Pure C# zero-NuGet bi-temporal knowledge graph memory (Project AETHER 06 §3.3 T-19).
/// Supports single-file local atomic persistence, conflict auto-invalidation, point-in-time
/// bi-temporal queries, pure C# BM25 + cosine hybrid retrieval, and idle sleep consolidation
/// while preserving irreversible revocation tombstones and blocking credentials / absolute paths / ephemeral tier writes.
/// </summary>
internal sealed class BiTemporalMemoryGraph
{
    public const string StorageSchema = "ftc-bitemporal-graph/v1";

    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex WindowsAbsPathRx = new(
        @"(?<![A-Za-z0-9_])[A-Za-z]:[\\/][^\s""'`,;)\]}]*",
        RegexOptions.None, RxTimeout);

    private static readonly Regex UncPathRx = new(
        @"\\\\[A-Za-z0-9_.\-]+\\[A-Za-z0-9_.\-$]+",
        RegexOptions.None, RxTimeout);

    private static readonly Regex UnixAbsPathRx = new(
        @"(?:^|[\s""'`,;(\[{])/(?:Users|home|root|etc|var|opt|tmp|mnt|Volumes|private)/[^\s""'`,;)\]}]*",
        RegexOptions.None, RxTimeout);

    private static readonly Regex VaultPathRx = new(
        @"(?i)(?:^|[\s""'`,;(\[{/\\])vault[/\\][^\s""'`,;)\]}]*",
        RegexOptions.None, RxTimeout);

    private readonly object _gate = new();
    private readonly string? _storageFilePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, BiTemporalEdge> _edges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BiTemporalTombstone> _tombstones = new(StringComparer.Ordinal);

    public BiTemporalMemoryGraph(
        string? storageFilePath = null,
        Func<DateTimeOffset>? clock = null)
    {
        _storageFilePath = string.IsNullOrWhiteSpace(storageFilePath) ? null : Path.GetFullPath(storageFilePath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (_storageFilePath is not null && File.Exists(_storageFilePath))
            LoadFromFile(_storageFilePath);
    }

    public int EdgeCount
    {
        get { lock (_gate) return _edges.Count; }
    }

    public int TombstoneCount
    {
        get { lock (_gate) return _tombstones.Count; }
    }

    /// <summary>
    /// Adds a bi-temporal fact edge. When <paramref name="exclusivePredicate"/> is <see langword="true"/>,
    /// any currently active edge with the same normalized <c>(Subject, Predicate)</c> and a different
    /// <c>Object</c> whose valid window overlaps is automatically invalidated (<c>InvalidAtUtc = recordedAt</c>)
    /// while preserving full historical traceability.
    /// </summary>
    public BiTemporalOperationResult<BiTemporalEdge> AddFact(
        string subject,
        string predicate,
        string obj,
        MemoryTier sourceTier,
        DateTimeOffset? validFromUtc = null,
        DateTimeOffset? validToUtc = null,
        double confidence = 0.85,
        double salience = 0.80,
        string? summaryText = null,
        string? edgeId = null,
        IReadOnlyList<string>? tags = null,
        IReadOnlyList<float>? embedding = null,
        bool exclusivePredicate = true,
        DateTimeOffset? recordedAtUtc = null)
    {
        if (sourceTier == MemoryTier.SessionEphemeral)
        {
            return BiTemporalOperationResult<BiTemporalEdge>.Fail(
                BiTemporalGraphError.SessionTierForbidden,
                "双时态知识图谱拒绝持久化 SessionEphemeral 临时会话层事实。");
        }

        if (!Enum.IsDefined(sourceTier))
        {
            return BiTemporalOperationResult<BiTemporalEdge>.Fail(
                BiTemporalGraphError.InvalidArgument,
                $"未知记忆来源层：{sourceTier}。");
        }

        var cleanSubject = (subject ?? string.Empty).Trim();
        var cleanPredicate = (predicate ?? string.Empty).Trim();
        var cleanObject = (obj ?? string.Empty).Trim();
        if (cleanSubject.Length == 0 || cleanPredicate.Length == 0 || cleanObject.Length == 0)
        {
            return BiTemporalOperationResult<BiTemporalEdge>.Fail(
                BiTemporalGraphError.InvalidArgument,
                "事实三元组（Subject / Predicate / Object）均不能为空。");
        }

        var now = recordedAtUtc ?? _clock();
        var cleanValidFrom = validFromUtc ?? now;
        if (validToUtc.HasValue && validToUtc.Value < cleanValidFrom)
        {
            return BiTemporalOperationResult<BiTemporalEdge>.Fail(
                BiTemporalGraphError.InvalidArgument,
                "ValidToUtc 不能早于 ValidFromUtc。");
        }

        var cleanSummary = string.IsNullOrWhiteSpace(summaryText)
            ? $"{cleanSubject} {cleanPredicate} {cleanObject}"
            : summaryText.Trim();
        var cleanTags = NormalizeTags(tags);
        var cleanId = string.IsNullOrWhiteSpace(edgeId) ? Guid.NewGuid().ToString("N") : edgeId.Trim();

        if (!ValidateVector(embedding, out var cleanEmbedding, out var vecErr))
            return BiTemporalOperationResult<BiTemporalEdge>.Fail(BiTemporalGraphError.InvalidArgument, vecErr);

        var guard = ValidateFactContent(cleanId, cleanSubject, cleanPredicate, cleanObject, cleanSummary, cleanTags);
        if (guard.Error != BiTemporalGraphError.None)
            return BiTemporalOperationResult<BiTemporalEdge>.Fail(guard.Error, guard.Message);

        var clampedConfidence = ClampUnit(confidence, fallback: 0.5);
        var clampedSalience = ClampUnit(salience, fallback: 0.5);

        lock (_gate)
        {
            if (_tombstones.ContainsKey(cleanId))
            {
                return BiTemporalOperationResult<BiTemporalEdge>.Fail(
                    BiTemporalGraphError.BlockedTombstoned,
                    $"事实边 {cleanId} 已被不可逆撤销，禁止复活。");
            }

            if (_edges.ContainsKey(cleanId))
            {
                return BiTemporalOperationResult<BiTemporalEdge>.Fail(
                    BiTemporalGraphError.InvalidArgument,
                    $"事实边 {cleanId} 已存在，请使用新的边 ID 记录新版本事实。");
            }

            var invalidated = new List<string>();
            if (exclusivePredicate)
            {
                var subjectNorm = NormalizeKey(cleanSubject);
                var predicateNorm = NormalizeKey(cleanPredicate);
                var objectNorm = NormalizeKey(cleanObject);

                foreach (var existing in _edges.Values.ToList())
                {
                    if (existing.Archived || existing.InvalidAtUtc.HasValue)
                        continue;

                    if (!string.Equals(NormalizeKey(existing.Subject), subjectNorm, StringComparison.Ordinal)
                        || !string.Equals(NormalizeKey(existing.Predicate), predicateNorm, StringComparison.Ordinal))
                        continue;

                    if (string.Equals(NormalizeKey(existing.Object), objectNorm, StringComparison.Ordinal))
                        continue;

                    if (!ValidWindowsOverlap(existing.ValidFromUtc, existing.ValidToUtc, cleanValidFrom, validToUtc))
                        continue;

                    // Preserve exact historical ValidFromUtc/ValidToUtc while closing transaction time at `now`.
                    var invalidatedAt = now >= existing.RecordedAtUtc ? now : existing.RecordedAtUtc;
                    _edges[existing.EdgeId] = existing with
                    {
                        InvalidAtUtc = invalidatedAt,
                        SupersededByEdgeId = cleanId
                    };
                    invalidated.Add(existing.EdgeId);
                }
            }

            var edge = new BiTemporalEdge(
                EdgeId: cleanId,
                Subject: cleanSubject,
                Predicate: cleanPredicate,
                Object: cleanObject,
                SummaryText: cleanSummary,
                ValidFromUtc: cleanValidFrom,
                ValidToUtc: validToUtc,
                InvalidAtUtc: null,
                RecordedAtUtc: now,
                Confidence: clampedConfidence,
                Salience: clampedSalience,
                SourceTier: sourceTier,
                LastAccessedUtc: now,
                AccessCount: 0,
                Archived: false,
                SupersededByEdgeId: null,
                Tags: cleanTags,
                Embedding: cleanEmbedding);

            _edges[cleanId] = edge;
            PersistLocked();

            return BiTemporalOperationResult<BiTemporalEdge>.Ok(
                CloneEdge(edge),
                invalidated.Count > 0
                    ? $"已写入事实边 {cleanId}，并自动失效 {invalidated.Count} 条冲突旧事实。"
                    : $"已写入事实边 {cleanId}。",
                invalidated);
        }
    }

    public BiTemporalEdge? GetEdge(string edgeId)
    {
        if (string.IsNullOrWhiteSpace(edgeId)) return null;
        var key = edgeId.Trim();
        lock (_gate)
        {
            if (_tombstones.ContainsKey(key)) return null;
            return _edges.TryGetValue(key, out var edge) ? CloneEdge(edge) : null;
        }
    }

    /// <summary>
    /// Marks a fact edge as accessed at <paramref name="nowUtc"/> to reinforce salience and delay sleep decay.
    /// </summary>
    public bool TouchEdge(string edgeId, DateTimeOffset? nowUtc = null, double salienceBoost = 0.08)
    {
        if (string.IsNullOrWhiteSpace(edgeId)) return false;
        var key = edgeId.Trim();
        var now = nowUtc ?? _clock();

        lock (_gate)
        {
            if (_tombstones.ContainsKey(key) || !_edges.TryGetValue(key, out var existing) || existing.Archived)
                return false;

            var boosted = Math.Clamp(existing.Salience + Math.Max(0.0, salienceBoost), 0.0, 1.0);
            _edges[key] = existing with
            {
                LastAccessedUtc = now > existing.LastAccessedUtc ? now : existing.LastAccessedUtc,
                AccessCount = existing.AccessCount + 1,
                Salience = boosted
            };
            PersistLocked();
            return true;
        }
    }

    /// <summary>
    /// Permanently revokes an edge and records an irreversible tombstone that survives sleep consolidation
    /// and single-file persistence reloads.
    /// </summary>
    public BiTemporalOperationResult<BiTemporalTombstone> RevokeEdge(
        string edgeId,
        string reason = "user-revoked",
        DateTimeOffset? revokedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(edgeId))
            return BiTemporalOperationResult<BiTemporalTombstone>.Fail(BiTemporalGraphError.InvalidArgument, "EdgeId 不能为空。");

        var key = edgeId.Trim();
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "user-revoked" : reason.Trim();
        var now = revokedAtUtc ?? _clock();

        lock (_gate)
        {
            if (_tombstones.TryGetValue(key, out var existing))
                return BiTemporalOperationResult<BiTemporalTombstone>.Ok(existing, "already-revoked");

            _edges.Remove(key);
            var tombstone = new BiTemporalTombstone(key, now, cleanReason, Irreversible: true);
            _tombstones[key] = tombstone;
            PersistLocked();
            return BiTemporalOperationResult<BiTemporalTombstone>.Ok(tombstone, "revoked-with-tombstone");
        }
    }

    public IReadOnlyList<BiTemporalTombstone> GetTombstones()
    {
        lock (_gate)
        {
            return _tombstones.Values
                .OrderBy(t => t.RevokedAtUtc)
                .ThenBy(t => t.EdgeId, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// Point-in-time bi-temporal query: returns all edges matching <paramref name="entity"/>
    /// (as Subject or Object) that were valid at <paramref name="validAtUtc"/> according to
    /// what the graph knew at <paramref name="asOfRecordedUtc"/>.
    /// </summary>
    public IReadOnlyList<BiTemporalEdge> QueryAsOf(
        string entity,
        DateTimeOffset validAtUtc,
        DateTimeOffset asOfRecordedUtc,
        string? predicate = null,
        bool includeArchivedHistorical = true)
    {
        if (string.IsNullOrWhiteSpace(entity))
            return [];

        var targetEntity = NormalizeKey(entity);
        var targetPredicate = string.IsNullOrWhiteSpace(predicate) ? null : NormalizeKey(predicate);

        lock (_gate)
        {
            var matches = new List<BiTemporalEdge>();
            foreach (var edge in _edges.Values)
            {
                if (_tombstones.ContainsKey(edge.EdgeId))
                    continue;

                if (!includeArchivedHistorical && edge.Archived)
                    continue;

                if (!MatchesEntity(edge, targetEntity))
                    continue;

                if (targetPredicate is not null
                    && !string.Equals(NormalizeKey(edge.Predicate), targetPredicate, StringComparison.Ordinal))
                    continue;

                if (!IsKnownAsOf(edge, asOfRecordedUtc))
                    continue;

                if (!IsValidAt(edge, validAtUtc))
                    continue;

                matches.Add(CloneEdge(edge));
            }

            return matches
                .OrderByDescending(e => e.RecordedAtUtc)
                .ThenByDescending(e => e.Confidence)
                .ThenBy(e => e.EdgeId, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// Returns the full historical timeline (including invalidated and archived edges) for traceability audits.
    /// </summary>
    public IReadOnlyList<BiTemporalEdge> GetEntityHistory(
        string entity,
        string? predicate = null,
        bool includeArchived = true)
    {
        if (string.IsNullOrWhiteSpace(entity))
            return [];

        var targetEntity = NormalizeKey(entity);
        var targetPredicate = string.IsNullOrWhiteSpace(predicate) ? null : NormalizeKey(predicate);

        lock (_gate)
        {
            return _edges.Values
                .Where(e => !_tombstones.ContainsKey(e.EdgeId))
                .Where(e => includeArchived || !e.Archived)
                .Where(e => MatchesEntity(e, targetEntity))
                .Where(e => targetPredicate is null || string.Equals(NormalizeKey(e.Predicate), targetPredicate, StringComparison.Ordinal))
                .OrderBy(e => e.RecordedAtUtc)
                .ThenBy(e => e.ValidFromUtc)
                .ThenBy(e => e.EdgeId, StringComparer.Ordinal)
                .Select(CloneEdge)
                .ToList();
        }
    }

    /// <summary>
    /// Hybrid retrieval combining pure C# Okapi BM25 lexical scoring with dense cosine vector similarity.
    /// By default (<paramref name="includeInvalidatedOrExpired"/> = <see langword="false"/>),
    /// invalidated, expired, future-not-yet-valid, and archived facts are excluded so stale facts
    /// never pollute current retrieval.
    /// </summary>
    public IReadOnlyList<BiTemporalSearchHit> SearchHybrid(
        string? queryText,
        IReadOnlyList<float>? queryEmbedding = null,
        DateTimeOffset? asOfUtc = null,
        int topK = 10,
        double textWeight = 0.55,
        double vectorWeight = 0.45,
        bool includeInvalidatedOrExpired = false,
        string? entityFilter = null)
    {
        if (topK <= 0) return [];

        var asOf = asOfUtc ?? _clock();
        var queryTokens = Tokenize(queryText);
        var hasQueryText = queryTokens.Count > 0;
        var hasQueryVec = queryEmbedding is not null && queryEmbedding.Count > 0 && IsFiniteVector(queryEmbedding);
        if (!hasQueryText && !hasQueryVec)
            return [];

        var cleanEntityFilter = string.IsNullOrWhiteSpace(entityFilter) ? null : NormalizeKey(entityFilter);

        List<BiTemporalEdge> candidates;
        lock (_gate)
        {
            candidates = new List<BiTemporalEdge>(_edges.Count);
            foreach (var edge in _edges.Values)
            {
                if (_tombstones.ContainsKey(edge.EdgeId))
                    continue;

                if (cleanEntityFilter is not null && !MatchesEntity(edge, cleanEntityFilter))
                    continue;

                if (!includeInvalidatedOrExpired)
                {
                    if (edge.Archived) continue;
                    if (!IsKnownAsOf(edge, asOf)) continue;
                    if (!IsValidAt(edge, asOf)) continue;
                }

                candidates.Add(CloneEdge(edge));
            }
        }

        if (candidates.Count == 0)
            return [];

        // Precompute tokenized documents and BM25 corpus statistics.
        var docTermFreqs = new List<Dictionary<string, int>>(candidates.Count);
        var docLengths = new int[candidates.Count];
        var docFreq = new Dictionary<string, int>(StringComparer.Ordinal);
        long totalDocLen = 0;

        if (hasQueryText)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var docText = BuildSearchDocument(candidates[i]);
                var tokens = Tokenize(docText);
                docLengths[i] = tokens.Count;
                totalDocLen += tokens.Count;

                var tf = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var tok in tokens)
                    tf[tok] = tf.TryGetValue(tok, out var c) ? c + 1 : 1;

                foreach (var uniqueTok in tf.Keys)
                    docFreq[uniqueTok] = docFreq.TryGetValue(uniqueTok, out var df) ? df + 1 : 1;

                docTermFreqs.Add(tf);
            }
        }

        var uniqueQueryTokens = queryTokens.Distinct(StringComparer.Ordinal).ToList();
        double avgDl = candidates.Count > 0 && totalDocLen > 0 ? (double)totalDocLen / candidates.Count : 1.0;
        const double k1 = 1.5;
        const double b = 0.75;

        double wText = hasQueryText ? Math.Max(0.0, textWeight) : 0.0;
        double wVec = hasQueryVec ? Math.Max(0.0, vectorWeight) : 0.0;
        double wSum = wText + wVec;
        if (wSum <= 1e-12)
        {
            wText = hasQueryText ? 1.0 : 0.0;
            wVec = hasQueryVec ? 1.0 : 0.0;
            wSum = wText + wVec;
        }
        wText /= wSum;
        wVec /= wSum;

        var hits = new List<BiTemporalSearchHit>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            var edge = candidates[i];
            double bm25Norm = 0.0;

            if (hasQueryText && docLengths[i] > 0)
            {
                var tfMap = docTermFreqs[i];
                double rawBm25 = 0.0;
                int dl = docLengths[i];

                foreach (var qt in uniqueQueryTokens)
                {
                    if (!tfMap.TryGetValue(qt, out var tf) || tf <= 0)
                        continue;

                    int df = docFreq.TryGetValue(qt, out var d) ? d : 0;
                    double idf = Math.Log(1.0 + (candidates.Count - df + 0.5) / (df + 0.5));
                    double denom = tf + k1 * (1.0 - b + b * (dl / avgDl));
                    rawBm25 += idf * ((tf * (k1 + 1.0)) / Math.Max(1e-9, denom));
                }

                if (rawBm25 > 0.0)
                    bm25Norm = rawBm25 / (rawBm25 + 1.0);
            }

            double cosine = 0.0;
            if (hasQueryVec && edge.Embedding is { Count: > 0 } emb && emb.Count == queryEmbedding!.Count)
            {
                cosine = Math.Max(0.0, ComputeCosineSimilarity(queryEmbedding, emb));
            }

            double semanticScore = wText * bm25Norm + wVec * cosine;
            if (semanticScore <= 1e-9)
                continue;

            // Gentle reliability/salience modulation keeps exact lexical+vector match on top while favoring strong facts.
            double qualityFactor = 0.80 + 0.12 * edge.Confidence + 0.08 * edge.Salience;
            double combined = semanticScore * qualityFactor;

            hits.Add(new BiTemporalSearchHit(edge, combined, bm25Norm, cosine));
        }

        return hits
            .OrderByDescending(h => h.CombinedScore)
            .ThenByDescending(h => h.Edge.RecordedAtUtc)
            .ThenBy(h => h.Edge.EdgeId, StringComparer.Ordinal)
            .Take(topK)
            .ToList();
    }

    /// <summary>
    /// Idle-time sleep consolidation:
    /// 1) decays salience of untouched facts past the grace period and archives low-salience facts;
    /// 2) archives invalidated or expired facts;
    /// 3) merges redundant active facts sharing the same normalized <c>(Subject, Predicate, Object)</c>;
    /// 4) enforces graph size budgets while strictly preserving all irreversible revocation tombstones.
    /// </summary>
    public SleepConsolidationReport RunSleepConsolidation(
        DateTimeOffset? nowUtc = null,
        SleepConsolidationOptions? options = null)
    {
        var now = nowUtc ?? _clock();
        var opt = options ?? SleepConsolidationOptions.Default;
        var grace = opt.EffectiveGracePeriod;
        var halfLifeDays = Math.Max(1.0, opt.DecayHalfLifeDays);
        var decayFloor = Math.Clamp(opt.SalienceDecayFloor, 0.0, 1.0);
        var archiveSalience = Math.Clamp(opt.ArchiveSalienceThreshold, 0.0, 1.0);
        var archiveConfidence = Math.Clamp(opt.ArchiveConfidenceThreshold, 0.0, 1.0);
        var maxTotal = Math.Max(1, opt.MaxTotalEdges);
        var maxActive = Math.Clamp(opt.MaxActiveEdges, 1, maxTotal);

        int decayedCount = 0;
        int archivedInvalidated = 0;
        int archivedLowSalience = 0;
        int mergedRedundant = 0;
        int prunedCount = 0;

        lock (_gate)
        {
            // Phase 1: archive invalidated or expired edges.
            foreach (var key in _edges.Keys.ToList())
            {
                var edge = _edges[key];
                if (edge.Archived) continue;

                bool isInvalidated = edge.InvalidAtUtc.HasValue && edge.InvalidAtUtc.Value <= now;
                bool isExpired = edge.ValidToUtc.HasValue && edge.ValidToUtc.Value <= now;
                if (isInvalidated || isExpired)
                {
                    _edges[key] = edge with { Archived = true };
                    archivedInvalidated++;
                }
            }

            // Phase 2: merge redundant active edges with identical normalized (Subject, Predicate, Object)
            // BEFORE salience decay so corroborating observations reinforce the canonical edge.
            var activeGroups = _edges.Values
                .Where(e => !e.Archived && !e.InvalidAtUtc.HasValue)
                .GroupBy(
                    e => (NormalizeKey(e.Subject), NormalizeKey(e.Predicate), NormalizeKey(e.Object)),
                    EqualityComparer<(string, string, string)>.Default)
                .Where(g => g.Count() > 1)
                .ToList();

            foreach (var group in activeGroups)
            {
                var members = group
                    .OrderByDescending(e => e.Confidence)
                    .ThenByDescending(e => e.Salience)
                    .ThenByDescending(e => e.RecordedAtUtc)
                    .ThenBy(e => e.EdgeId, StringComparer.Ordinal)
                    .ToList();

                var canonical = members[0];
                var earliestValidFrom = members.Min(e => e.ValidFromUtc);
                DateTimeOffset? mergedValidTo = members.Any(e => e.ValidToUtc is null)
                    ? null
                    : members.Max(e => e.ValidToUtc);
                var latestAccessed = members.Max(e => e.LastAccessedUtc);
                var totalAccess = members.Sum(e => e.AccessCount);
                var boostedConfidence = Math.Clamp(
                    members.Max(e => e.Confidence) + 0.04 * (members.Count - 1),
                    0.0, 1.0);
                var boostedSalience = Math.Clamp(
                    members.Max(e => e.Salience) + 0.05 * (members.Count - 1),
                    0.0, 1.0);
                var mergedTags = members
                    .SelectMany(e => e.Tags ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(t => t, StringComparer.Ordinal)
                    .ToList();
                var mergedEmbedding = MergeEmbeddings(members);

                _edges[canonical.EdgeId] = canonical with
                {
                    ValidFromUtc = earliestValidFrom,
                    ValidToUtc = mergedValidTo,
                    Confidence = boostedConfidence,
                    Salience = boostedSalience,
                    LastAccessedUtc = latestAccessed,
                    AccessCount = totalAccess,
                    Tags = mergedTags,
                    Embedding = mergedEmbedding
                };

                for (int i = 1; i < members.Count; i++)
                {
                    _edges.Remove(members[i].EdgeId);
                    mergedRedundant++;
                }
            }

            // Phase 3: decay untouched active edges past grace period and archive low-salience ones.
            foreach (var key in _edges.Keys.ToList())
            {
                var edge = _edges[key];
                if (edge.Archived) continue;

                var untouched = now - edge.LastAccessedUtc;
                if (untouched > grace)
                {
                    double excessDays = (untouched - grace).TotalDays;
                    double factor = Math.Pow(0.5, excessDays / halfLifeDays);
                    double nextSalience = Math.Max(decayFloor, edge.Salience * factor);

                    if (nextSalience < edge.Salience - 1e-6)
                    {
                        edge = edge with { Salience = nextSalience };
                        decayedCount++;
                    }

                    bool shouldArchive = edge.Salience <= archiveSalience
                        && (edge.Confidence <= archiveConfidence || edge.AccessCount == 0);
                    if (shouldArchive)
                    {
                        edge = edge with { Archived = true };
                        archivedLowSalience++;
                    }

                    _edges[key] = edge;
                }
            }

            // Phase 4: cap active graph size by archiving lowest-priority active edges.
            var activeEdges = _edges.Values.Where(e => !e.Archived).ToList();
            if (activeEdges.Count > maxActive)
            {
                int overflow = activeEdges.Count - maxActive;
                var toArchive = activeEdges
                    .OrderBy(e => e.Salience * e.Confidence)
                    .ThenBy(e => e.LastAccessedUtc)
                    .ThenBy(e => e.RecordedAtUtc)
                    .ThenBy(e => e.EdgeId, StringComparer.Ordinal)
                    .Take(overflow)
                    .ToList();

                foreach (var edge in toArchive)
                {
                    _edges[edge.EdgeId] = edge with { Archived = true };
                    archivedLowSalience++;
                }
            }

            // Phase 4: cap total graph size by pruning oldest archived edges (tombstones are NEVER pruned).
            if (_edges.Count > maxTotal)
            {
                int overflow = _edges.Count - maxTotal;
                var toPrune = _edges.Values
                    .Where(e => e.Archived)
                    .OrderBy(e => e.InvalidAtUtc ?? e.LastAccessedUtc)
                    .ThenBy(e => e.Salience)
                    .ThenBy(e => e.EdgeId, StringComparer.Ordinal)
                    .Take(overflow)
                    .ToList();

                foreach (var edge in toPrune)
                {
                    _edges.Remove(edge.EdgeId);
                    prunedCount++;
                }
            }

            PersistLocked();

            int finalActive = _edges.Values.Count(e => !e.Archived);
            int finalArchived = _edges.Count - finalActive;
            return new SleepConsolidationReport(
                RanAtUtc: now,
                DecayedEdgeCount: decayedCount,
                ArchivedInvalidatedCount: archivedInvalidated,
                ArchivedLowSalienceCount: archivedLowSalience,
                MergedRedundantEdgeCount: mergedRedundant,
                PrunedEdgeCount: prunedCount,
                ActiveEdgeCount: finalActive,
                ArchivedEdgeCount: finalArchived,
                PreservedTombstoneCount: _tombstones.Count);
        }
    }

    public void SaveToFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("保存路径不能为空。", nameof(filePath));

        lock (_gate)
        {
            WriteSnapshotLocked(Path.GetFullPath(filePath));
        }
    }

    public void LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return;

        var text = AtomicIo.ReadTextShared(Path.GetFullPath(filePath));
        var snapshot = JsonSerializer.Deserialize<GraphSnapshotDto>(text, JsonRead.Indented);
        if (snapshot is null)
            return;

        lock (_gate)
        {
            _edges.Clear();
            _tombstones.Clear();

            // Tombstone-first loading guarantees revoked facts can never resurrect from stale files.
            foreach (var t in snapshot.Tombstones ?? [])
            {
                if (t is null || string.IsNullOrWhiteSpace(t.EdgeId)) continue;
                var key = t.EdgeId.Trim();
                _tombstones[key] = t with { EdgeId = key, Irreversible = true };
            }

            foreach (var e in snapshot.Edges ?? [])
            {
                if (e is null || string.IsNullOrWhiteSpace(e.EdgeId)) continue;
                if (e.SourceTier == MemoryTier.SessionEphemeral) continue;
                var key = e.EdgeId.Trim();
                if (_tombstones.ContainsKey(key)) continue;

                var guard = ValidateFactContent(key, e.Subject, e.Predicate, e.Object, e.SummaryText, e.Tags ?? []);
                if (guard.Error != BiTemporalGraphError.None) continue;

                _edges[key] = CloneEdge(e with { EdgeId = key });
            }
        }
    }

    private void PersistLocked()
    {
        if (_storageFilePath is null) return;
        WriteSnapshotLocked(_storageFilePath);
    }

    private void WriteSnapshotLocked(string targetPath)
    {
        var dto = new GraphSnapshotDto(
            Schema: StorageSchema,
            SavedAtUtc: _clock(),
            Edges: _edges.Values.OrderBy(e => e.RecordedAtUtc).ThenBy(e => e.EdgeId, StringComparer.Ordinal).Select(CloneEdge).ToList(),
            Tombstones: _tombstones.Values.OrderBy(t => t.RevokedAtUtc).ThenBy(t => t.EdgeId, StringComparer.Ordinal).ToList());
        AtomicIo.WriteText(targetPath, JsonSerializer.Serialize(dto, JsonRead.Indented));
    }

    private static (BiTemporalGraphError Error, string Message) ValidateFactContent(
        string edgeId,
        string subject,
        string predicate,
        string obj,
        string summaryText,
        IReadOnlyList<string> tags)
    {
        IEnumerable<string> fields = [edgeId, subject, predicate, obj, summaryText];
        foreach (var text in fields.Concat(tags))
        {
            if (string.IsNullOrWhiteSpace(text)) continue;

            if (MemorySanitizer.ReferencesExcludedArtifact(text))
                return (BiTemporalGraphError.BlockedExcludedArtifact, "双时态图谱拒绝写入受排除的本机校准或凭据文件引用。");

            if (MemorySanitizer.ContainsCredential(text))
                return (BiTemporalGraphError.BlockedCredential, "双时态图谱严格拒绝写入凭据、密钥或令牌。");

            if (ContainsAbsoluteOrVaultPath(text))
                return (BiTemporalGraphError.BlockedAbsolutePath, "双时态图谱严格拒绝写入本机绝对路径或 vault/ 路径。");

            if (MemorySanitizer.ContainsDeviceIdentifier(text))
                return (BiTemporalGraphError.BlockedDeviceIdentifier, "双时态图谱拒绝写入设备唯一标识符。");

            if (MemorySanitizer.LooksLikeFullCommandLine(text))
                return (BiTemporalGraphError.BlockedCommandLine, "双时态图谱拒绝写入完整命令行。");
        }

        return (BiTemporalGraphError.None, string.Empty);
    }

    internal static bool ContainsAbsoluteOrVaultPath(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return WindowsAbsPathRx.IsMatch(text)
            || UncPathRx.IsMatch(text)
            || UnixAbsPathRx.IsMatch(text)
            || VaultPathRx.IsMatch(text);
    }

    private static bool IsKnownAsOf(BiTemporalEdge edge, DateTimeOffset asOfRecordedUtc) =>
        edge.RecordedAtUtc <= asOfRecordedUtc
        && (!edge.InvalidAtUtc.HasValue || edge.InvalidAtUtc.Value > asOfRecordedUtc);

    private static bool IsValidAt(BiTemporalEdge edge, DateTimeOffset validAtUtc) =>
        edge.ValidFromUtc <= validAtUtc
        && (!edge.ValidToUtc.HasValue || edge.ValidToUtc.Value > validAtUtc);

    private static bool ValidWindowsOverlap(
        DateTimeOffset aStart,
        DateTimeOffset? aEnd,
        DateTimeOffset bStart,
        DateTimeOffset? bEnd)
    {
        bool aBeforeB = aEnd.HasValue && aEnd.Value <= bStart;
        bool bBeforeA = bEnd.HasValue && bEnd.Value <= aStart;
        return !aBeforeB && !bBeforeA;
    }

    private static bool MatchesEntity(BiTemporalEdge edge, string normalizedEntity) =>
        string.Equals(NormalizeKey(edge.Subject), normalizedEntity, StringComparison.Ordinal)
        || string.Equals(NormalizeKey(edge.Object), normalizedEntity, StringComparison.Ordinal);

    private static string NormalizeKey(string value) =>
        value.Trim().ToLowerInvariant();

    private static double ClampUnit(double value, double fallback) =>
        double.IsNaN(value) || double.IsInfinity(value) ? fallback : Math.Clamp(value, 0.0, 1.0);

    private static bool ValidateVector(IReadOnlyList<float>? embedding, out IReadOnlyList<float>? normalized, out string error)
    {
        error = string.Empty;
        if (embedding is null || embedding.Count == 0)
        {
            normalized = null;
            return true;
        }

        if (embedding.Count > 2048)
        {
            normalized = null;
            error = "向量维度不得超过 2048。";
            return false;
        }

        var copy = new float[embedding.Count];
        for (int i = 0; i < embedding.Count; i++)
        {
            float v = embedding[i];
            if (float.IsNaN(v) || float.IsInfinity(v))
            {
                normalized = null;
                error = "向量分量包含 NaN 或无穷大。";
                return false;
            }
            copy[i] = v;
        }

        normalized = copy;
        return true;
    }

    private static bool IsFiniteVector(IReadOnlyList<float> vec)
    {
        for (int i = 0; i < vec.Count; i++)
        {
            if (float.IsNaN(vec[i]) || float.IsInfinity(vec[i]))
                return false;
        }
        return true;
    }

    private static IReadOnlyList<float>? MergeEmbeddings(List<BiTemporalEdge> members)
    {
        var first = members.FirstOrDefault(m => m.Embedding is { Count: > 0 })?.Embedding;
        if (first is null) return null;

        int dim = first.Count;
        var compatible = members.Where(m => m.Embedding is { Count: > 0 } e && e.Count == dim).ToList();
        if (compatible.Count == 1) return compatible[0].Embedding!.ToArray();

        var acc = new double[dim];
        foreach (var m in compatible)
        {
            var emb = m.Embedding!;
            for (int i = 0; i < dim; i++)
                acc[i] += emb[i];
        }

        var merged = new float[dim];
        for (int i = 0; i < dim; i++)
            merged[i] = (float)(acc[i] / compatible.Count);
        return merged;
    }

    private static double ComputeCosineSimilarity(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        double dot = 0.0, normA = 0.0, normB = 0.0;
        for (int i = 0; i < a.Count; i++)
        {
            double av = a[i];
            double bv = b[i];
            dot += av * bv;
            normA += av * av;
            normB += bv * bv;
        }

        double denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        if (denom <= 1e-12) return 0.0;
        return Math.Clamp(dot / denom, -1.0, 1.0);
    }

    private static string BuildSearchDocument(BiTemporalEdge edge)
    {
        var sb = new StringBuilder(128);
        sb.Append(edge.Subject).Append(' ')
          .Append(edge.Predicate).Append(' ')
          .Append(edge.Object).Append(' ')
          .Append(edge.SummaryText);
        if (edge.Tags is { Count: > 0 })
        {
            foreach (var tag in edge.Tags)
                sb.Append(' ').Append(tag);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Zero-dependency tokenizer supporting ASCII/Latin identifiers and CJK unigrams + bigrams.
    /// </summary>
    internal static List<string> Tokenize(string? text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return tokens;

        var latinBuf = new StringBuilder();
        var cjkBuf = new StringBuilder();

        void FlushLatin()
        {
            if (latinBuf.Length > 0)
            {
                tokens.Add(latinBuf.ToString());
                latinBuf.Clear();
            }
        }

        void FlushCjk()
        {
            if (cjkBuf.Length == 0) return;
            var run = cjkBuf.ToString();
            for (int i = 0; i < run.Length; i++)
            {
                tokens.Add(run.Substring(i, 1));
                if (i + 1 < run.Length)
                    tokens.Add(run.Substring(i, 2));
            }
            cjkBuf.Clear();
        }

        foreach (var ch in text)
        {
            if (IsCjkChar(ch))
            {
                FlushLatin();
                cjkBuf.Append(ch);
            }
            else if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '#' || ch == '+')
            {
                FlushCjk();
                latinBuf.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
            }
            else
            {
                FlushLatin();
                FlushCjk();
            }
        }

        FlushLatin();
        FlushCjk();
        return tokens;
    }

    private static bool IsCjkChar(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF')
        || (ch >= '\u3400' && ch <= '\u4DBF')
        || (ch >= '\u3040' && ch <= '\u30FF')
        || (ch >= '\uAC00' && ch <= '\uD7AF');

    private static IReadOnlyList<string> NormalizeTags(IReadOnlyList<string>? tags) =>
        tags is null
            ? []
            : tags.Where(t => !string.IsNullOrWhiteSpace(t))
                  .Select(t => t.Trim())
                  .Distinct(StringComparer.OrdinalIgnoreCase)
                  .OrderBy(t => t, StringComparer.Ordinal)
                  .ToList();

    private static BiTemporalEdge CloneEdge(BiTemporalEdge edge) => edge with
    {
        Tags = edge.Tags is null ? [] : edge.Tags.ToList(),
        Embedding = edge.Embedding is null ? null : edge.Embedding.ToArray()
    };

    private sealed record GraphSnapshotDto(
        string Schema,
        DateTimeOffset SavedAtUtc,
        List<BiTemporalEdge>? Edges,
        List<BiTemporalTombstone>? Tombstones);
}
