namespace FtcSwitcher;

internal enum CompanionTaskStatus
{
    Idle = 0,
    Unknown = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
    AwaitingApproval = 5
}

internal enum CompanionEventConfidence
{
    Heuristic = 0,
    Explicit = 1
}

internal readonly record struct CompanionTaskEvent(
    string Tool,
    string WorkspaceAlias,
    string SessionId,
    string TurnId,
    long Seq,
    CompanionTaskStatus Status,
    CompanionEventConfidence Confidence,
    DateTime ObservedUtc,
    DateTime? ExpiresAtUtc = null,
    string? Summary = null,
    string? SourceProtocol = null,
    string? ToolName = null,
    string? TraceId = null,
    string? SpanId = null);

internal readonly record struct CompanionAggregatedSnapshot(
    CompanionTaskStatus EffectiveStatus,
    string? PrimaryTool,
    string? PrimarySessionId,
    string? PrimaryWorkspaceAlias,
    string? PrimarySummary,
    int PendingApprovalCount,
    int ActiveSessionCount,
    bool HasExplicitNewCompletion,
    string? CompletedSessionId);

/// <summary>
/// Thread-safe, bounded multi-session event aggregator for trusted companion notifications.
/// Enforces deduplication, monotonic sequence per (Tool, SessionId, TurnId), priority arbitration
/// (<c>AwaitingApproval &gt; Failed &gt; Running &gt; Unknown &gt; Succeeded &gt; Idle</c>),
/// expiration pruning, and zero false completions on silence or disconnect.
/// </summary>
internal sealed class CompanionEventAggregator
{
    public const int MaxSessions = 64;
    private const int MaxRememberedCompletions = 256;

    private readonly object _gate = new();
    private readonly Dictionary<SessionKey, SessionEntry> _sessions = new();
    private readonly Dictionary<TurnKey, long> _lastSeqByTurn = new();
    private readonly HashSet<TurnKey> _emittedCompletions = new();
    private readonly Queue<TurnKey> _completionOrder = new();
    private readonly Queue<(string SessionId, TurnKey Key)> _pendingCompletions = new();

    private readonly record struct SessionKey(string Tool, string SessionId);
    private readonly record struct TurnKey(string Tool, string SessionId, string TurnId);

    private sealed class SessionEntry
    {
        public CompanionTaskEvent Latest;
    }

    public bool Ingest(in CompanionTaskEvent ev)
    {
        var tool = Normalize(ev.Tool);
        var sessionId = Normalize(ev.SessionId);
        var turnId = Normalize(ev.TurnId);
        if (tool.Length == 0 || sessionId.Length == 0)
            return false;

        var sKey = new SessionKey(tool, sessionId);
        var tKey = new TurnKey(tool, sessionId, turnId);

        lock (_gate)
        {
            if (_lastSeqByTurn.TryGetValue(tKey, out long lastSeq) && ev.Seq <= lastSeq)
                return false;

            _lastSeqByTurn[tKey] = ev.Seq;
            if (_lastSeqByTurn.Count > MaxSessions * 8)
            {
                // Keep turn sequence table bounded
                var activeSessionKeys = new HashSet<SessionKey>(_sessions.Keys);
                var toRemove = _lastSeqByTurn.Keys
                    .Where(k => !activeSessionKeys.Contains(new SessionKey(k.Tool, k.SessionId)) && k != tKey)
                    .Take(MaxSessions * 2)
                    .ToList();
                foreach (var k in toRemove)
                    _lastSeqByTurn.Remove(k);
            }

            if (!_sessions.TryGetValue(sKey, out var entry))
            {
                if (_sessions.Count >= MaxSessions)
                    EvictOldestSessionLocked();
                entry = new SessionEntry();
                _sessions[sKey] = entry;
            }

            entry.Latest = ev;

            if (ev.Status == CompanionTaskStatus.Succeeded
                && ev.Confidence == CompanionEventConfidence.Explicit
                && _emittedCompletions.Add(tKey))
            {
                _completionOrder.Enqueue(tKey);
                _pendingCompletions.Enqueue((ev.SessionId, tKey));
                while (_completionOrder.Count > MaxRememberedCompletions)
                {
                    var old = _completionOrder.Dequeue();
                    _emittedCompletions.Remove(old);
                }
            }

            return true;
        }
    }

    public void ExpireSession(string tool, string sessionId)
    {
        var sKey = new SessionKey(Normalize(tool), Normalize(sessionId));
        lock (_gate)
        {
            _sessions.Remove(sKey);
        }
    }

    public CompanionAggregatedSnapshot Snapshot(DateTime nowUtc)
    {
        lock (_gate)
        {
            var expired = new List<SessionKey>();
            foreach (var kv in _sessions)
            {
                var exp = kv.Value.Latest.ExpiresAtUtc;
                if (exp.HasValue && exp.Value <= nowUtc)
                    expired.Add(kv.Key);
            }
            foreach (var k in expired)
                _sessions.Remove(k);

            int pendingApprovals = 0;
            int activeSessions = 0;
            CompanionTaskEvent? primary = null;
            int bestPriority = -1;

            foreach (var entry in _sessions.Values)
            {
                var ev = entry.Latest;
                if (ev.Status == CompanionTaskStatus.AwaitingApproval)
                    pendingApprovals++;
                if (ev.Status is CompanionTaskStatus.AwaitingApproval or CompanionTaskStatus.Failed or CompanionTaskStatus.Running)
                    activeSessions++;

                int prio = GetPriority(ev.Status);
                if (primary is null
                    || prio > bestPriority
                    || (prio == bestPriority && ev.ObservedUtc > primary.Value.ObservedUtc))
                {
                    bestPriority = prio;
                    primary = ev;
                }
            }

            bool hasNewCompletion = false;
            string? completedSessionId = null;
            if (_pendingCompletions.Count > 0)
            {
                var next = _pendingCompletions.Dequeue();
                hasNewCompletion = true;
                completedSessionId = next.SessionId;
            }

            if (primary is null)
            {
                return new CompanionAggregatedSnapshot(
                    EffectiveStatus: CompanionTaskStatus.Idle,
                    PrimaryTool: null,
                    PrimarySessionId: null,
                    PrimaryWorkspaceAlias: null,
                    PrimarySummary: null,
                    PendingApprovalCount: 0,
                    ActiveSessionCount: 0,
                    HasExplicitNewCompletion: hasNewCompletion,
                    CompletedSessionId: completedSessionId);
            }

            return new CompanionAggregatedSnapshot(
                EffectiveStatus: primary.Value.Status,
                PrimaryTool: primary.Value.Tool,
                PrimarySessionId: primary.Value.SessionId,
                PrimaryWorkspaceAlias: primary.Value.WorkspaceAlias,
                PrimarySummary: primary.Value.Summary,
                PendingApprovalCount: pendingApprovals,
                ActiveSessionCount: activeSessions,
                HasExplicitNewCompletion: hasNewCompletion,
                CompletedSessionId: completedSessionId);
        }
    }

    private void EvictOldestSessionLocked()
    {
        SessionKey? victim = null;
        DateTime oldest = DateTime.MaxValue;
        bool victimIsApproval = true;

        foreach (var kv in _sessions)
        {
            bool isApproval = kv.Value.Latest.Status == CompanionTaskStatus.AwaitingApproval;
            DateTime obs = kv.Value.Latest.ObservedUtc;
            if (victim is null
                || (victimIsApproval && !isApproval)
                || (victimIsApproval == isApproval && obs < oldest))
            {
                victim = kv.Key;
                victimIsApproval = isApproval;
                oldest = obs;
            }
        }

        if (victim.HasValue)
            _sessions.Remove(victim.Value);
    }

    private static int GetPriority(CompanionTaskStatus status) => status switch
    {
        CompanionTaskStatus.AwaitingApproval => 5,
        CompanionTaskStatus.Failed => 4,
        CompanionTaskStatus.Running => 3,
        CompanionTaskStatus.Unknown => 2,
        CompanionTaskStatus.Succeeded => 1,
        _ => 0
    };

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();
}
