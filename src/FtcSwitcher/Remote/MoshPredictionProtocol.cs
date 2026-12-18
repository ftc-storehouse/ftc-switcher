using System.Text.RegularExpressions;

namespace FtcSwitcher.Remote;

internal enum MoshPredictionState
{
    Active = 0,
    SuppressedExplicit = 1,
    SuppressedControlSequence = 2,
    SuppressedNoEchoDetected = 3
}

internal enum MoshLocalKeyAction
{
    Printable = 0,
    Backspace = 1,
    Enter = 2,
    ControlOrNavigation = 3
}

internal readonly record struct MoshPredictedCell(int Row, int Col, char Glyph, long InputSeq);

internal sealed record MoshPredictedOverlay(
    long BaseStateEpoch,
    long AckedInputSeq,
    long LatestInputSeq,
    int Cols,
    int Rows,
    int CursorRow,
    int CursorCol,
    IReadOnlyList<string> RenderedLines,
    IReadOnlyList<MoshPredictedCell> SpeculativeCells,
    MoshPredictionState State,
    bool HasPendingPredictions,
    int PendingCount,
    long ConfirmedPredictionsCount,
    long RollbackCount)
{
    public string GetLine(int row, bool trimTrailingSpaces = true)
    {
        if ((uint)row >= (uint)RenderedLines.Count)
            throw new ArgumentOutOfRangeException(nameof(row));
        return trimTrailingSpaces ? RenderedLines[row].TrimEnd(' ') : RenderedLines[row];
    }
}

internal sealed record MoshInputPacket(
    long InputSeq,
    string Data,
    MoshLocalKeyAction Action,
    bool LocallyPredicted,
    MoshPredictedOverlay Overlay);

internal sealed record MoshAuthoritativeUpdateResult(
    long AckInputSeq,
    long StateEpoch,
    int CommittedCount,
    bool MismatchDetected,
    int RolledBackCount,
    bool EchoSuppressionTriggered,
    MoshPredictionState State,
    string? Reason,
    MoshPredictedOverlay Overlay);

/// <summary>
/// Mosh-style weak-network local predictive echo state machine (R-05).
/// Assigns monotonic <c>InputSeq</c> to local keystrokes for 0ms speculative echo of printable keys
/// and backspace, commits predictions on server <c>AckInputSeq</c> + authoritative snapshot,
/// auto-pauses during password/no-echo modes (explicit flag, control sequences, or consecutive no-echo probing),
/// and immediately discards &amp; rolls back any mismatched prediction to the authoritative snapshot.
/// </summary>
internal sealed class MoshPredictionProtocol
{
    private static readonly Regex PasswordPromptRx = new(
        @"(password|passphrase|passcode|pin|secret\s*key|token|密码|口令)\s*[:：]\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly record struct SimOp(bool IsBackspace, char Glyph);

    private sealed class PendingEntry
    {
        public required long InputSeq { get; init; }
        public required MoshLocalKeyAction Action { get; init; }
        public required string RawInput { get; init; }
        public required SimOp[] Ops { get; init; }
        public required bool IsBarrier { get; init; }
        public bool WasPredicted { get; set; }
    }

    private sealed record SimulationResult(
        char[][] Grid,
        int CursorRow,
        int CursorCol,
        List<MoshPredictedCell> SpeculativeCells,
        HashSet<int> TouchedRows)
    {
        public string GetTrimmedLine(int row) => new string(Grid[row]).TrimEnd(' ');
    }

    private readonly object _gate = new();
    private readonly List<PendingEntry> _pending = new();

    private VtScreenSnapshot _authoritativeSnapshot;
    private long _nextInputSeq;
    private long _ackedInputSeq;
    private long _confirmedPredictionsCount;
    private long _rollbackCount;

    private bool _explicitEchoSuppressed;
    private bool _controlSeqEchoSuppressed;
    private bool _hiddenAttrSuppressed;
    private bool _passwordPromptSuppressed;
    private bool _noEchoDetectedSuppressed;
    private int _consecutiveNoEchoCount;

    public int NoEchoSuppressionThreshold { get; }

    public MoshPredictionProtocol(VtScreenSnapshot initialSnapshot, int noEchoSuppressionThreshold = 2)
    {
        ArgumentNullException.ThrowIfNull(initialSnapshot);
        _authoritativeSnapshot = initialSnapshot;
        NoEchoSuppressionThreshold = Math.Clamp(noEchoSuppressionThreshold, 1, 10);
        UpdatePromptAndStyleSuppressionLocked(initialSnapshot);
    }

    public long LatestInputSeq { get { lock (_gate) return _nextInputSeq; } }
    public long AckedInputSeq { get { lock (_gate) return _ackedInputSeq; } }
    public long ConfirmedPredictionsCount { get { lock (_gate) return _confirmedPredictionsCount; } }
    public long RollbackCount { get { lock (_gate) return _rollbackCount; } }

    public MoshPredictionState State
    {
        get
        {
            lock (_gate)
                return ComputeStateLocked();
        }
    }

    public MoshPredictedOverlay GetOverlay()
    {
        lock (_gate)
            return BuildOverlayLocked();
    }

    public void SetEchoSuppressed(bool suppressed)
    {
        lock (_gate)
        {
            _explicitEchoSuppressed = suppressed;
            if (suppressed)
            {
                ClearSpeculativeFlagsLocked();
            }
            else
            {
                _noEchoDetectedSuppressed = false;
                _consecutiveNoEchoCount = 0;
            }
        }
    }

    public void ResumePrediction()
    {
        lock (_gate)
        {
            _explicitEchoSuppressed = false;
            _controlSeqEchoSuppressed = false;
            _hiddenAttrSuppressed = false;
            _passwordPromptSuppressed = false;
            _noEchoDetectedSuppressed = false;
            _consecutiveNoEchoCount = 0;
        }
    }

    /// <summary>
    /// Inspects raw ANSI/VT output from the server for echo-suppression control sequences
    /// (SGR 8 conceal/hidden, ANSI CSI 12h/12l SRM local echo toggle, OSC 1337 Echo=0/1).
    /// </summary>
    public bool InspectServerControlSequences(string? rawAnsiChunk)
    {
        if (string.IsNullOrEmpty(rawAnsiChunk)) return false;
        lock (_gate)
        {
            bool changed = InspectControlSequencesLocked(rawAnsiChunk);
            if (_controlSeqEchoSuppressed)
                ClearSpeculativeFlagsLocked();
            return changed;
        }
    }

    public MoshInputPacket EnqueueLocalInput(string input)
    {
        if (string.IsNullOrEmpty(input))
            throw new ArgumentException("Local input cannot be null or empty.", nameof(input));

        lock (_gate)
        {
            long seq = ++_nextInputSeq;
            var (action, ops, isBarrier) = ClassifyInput(input);

            bool hasUnackedBarrier = _pending.Any(p => p.IsBarrier);
            bool canPredict = ComputeStateLocked() == MoshPredictionState.Active
                && !isBarrier
                && !hasUnackedBarrier
                && ops.Length > 0
                && !_authoritativeSnapshot.AlternateScreenActive;

            var entry = new PendingEntry
            {
                InputSeq = seq,
                Action = action,
                RawInput = input,
                Ops = ops,
                IsBarrier = isBarrier,
                WasPredicted = canPredict
            };

            // Avoid predicting past the right margin where terminal wrap semantics vary
            if (canPredict)
            {
                var before = SimulateLocked(_authoritativeSnapshot, _pending, _pending.Count);
                if (!CanSafelyApplyOps(before.CursorCol, _authoritativeSnapshot.Cols, ops))
                    entry.WasPredicted = false;
            }

            _pending.Add(entry);
            var overlay = BuildOverlayLocked();
            return new MoshInputPacket(seq, input, action, entry.WasPredicted, overlay);
        }
    }

    public MoshAuthoritativeUpdateResult ApplyAuthoritativeFrame(
        VtScreenSnapshot authoritativeSnapshot,
        long ackInputSeq,
        bool? echoSuppressed = null,
        string? rawAnsiChunk = null)
    {
        ArgumentNullException.ThrowIfNull(authoritativeSnapshot);

        lock (_gate)
        {
            if (ackInputSeq < _ackedInputSeq && authoritativeSnapshot.StateEpoch <= _authoritativeSnapshot.StateEpoch)
            {
                return new MoshAuthoritativeUpdateResult(
                    AckInputSeq: _ackedInputSeq,
                    StateEpoch: _authoritativeSnapshot.StateEpoch,
                    CommittedCount: 0,
                    MismatchDetected: false,
                    RolledBackCount: 0,
                    EchoSuppressionTriggered: false,
                    State: ComputeStateLocked(),
                    Reason: "已忽略过期服务端帧。",
                    Overlay: BuildOverlayLocked());
            }

            var prevSnapshot = _authoritativeSnapshot;
            var prevState = ComputeStateLocked();

            if (!string.IsNullOrEmpty(rawAnsiChunk))
                InspectControlSequencesLocked(rawAnsiChunk);

            if (echoSuppressed.HasValue)
            {
                _explicitEchoSuppressed = echoSuppressed.Value;
                if (!echoSuppressed.Value)
                {
                    _noEchoDetectedSuppressed = false;
                    _consecutiveNoEchoCount = 0;
                }
            }

            UpdatePromptAndStyleSuppressionLocked(authoritativeSnapshot);

            var ackedEntries = new List<PendingEntry>();
            var remainingEntries = new List<PendingEntry>();
            for (int i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].InputSeq <= ackInputSeq)
                    ackedEntries.Add(_pending[i]);
                else
                    remainingEntries.Add(_pending[i]);
            }

            int ackedPredictedCount = ackedEntries.Count(e => e.WasPredicted);
            int remainingPredictedCount = remainingEntries.Count(e => e.WasPredicted);
            bool ackedContainedEnter = ackedEntries.Any(e => e.Action == MoshLocalKeyAction.Enter);

            int committedCount = 0;
            bool mismatchDetected = false;
            int rolledBackCount = 0;
            bool echoSuppressionTriggered = false;
            string? reason = null;

            if (ackedPredictedCount > 0)
            {
                var expected = SimulateLocked(prevSnapshot, ackedEntries, ackedEntries.Count);
                bool matches = DoesSnapshotMatchSimulation(authoritativeSnapshot, expected);

                if (matches)
                {
                    committedCount = ackedPredictedCount;
                    _confirmedPredictionsCount += ackedPredictedCount;
                    _consecutiveNoEchoCount = 0;
                    _authoritativeSnapshot = authoritativeSnapshot;
                    _ackedInputSeq = Math.Max(_ackedInputSeq, ackInputSeq);

                    _pending.Clear();
                    if (ComputeStateLocked() == MoshPredictionState.Active)
                    {
                        _pending.AddRange(remainingEntries);
                    }
                    else if (remainingPredictedCount > 0)
                    {
                        // Echo suppression activated on this authoritative frame; drop remaining speculative visuals.
                        foreach (var rem in remainingEntries) rem.WasPredicted = false;
                        _pending.AddRange(remainingEntries);
                    }
                    else
                    {
                        _pending.AddRange(remainingEntries);
                    }
                }
                else
                {
                    mismatchDetected = true;
                    rolledBackCount = ackedPredictedCount + remainingPredictedCount;
                    _rollbackCount++;

                    // Check whether server echoed NOTHING (no-echo password/secret prompt probing)
                    bool screenUnchanged = IsCursorAndTouchedRowsUnchanged(prevSnapshot, authoritativeSnapshot, expected.TouchedRows);
                    int ackedPrintableOps = ackedEntries
                        .Where(e => e.WasPredicted)
                        .Sum(e => e.Ops.Count(o => !o.IsBackspace));

                    if (screenUnchanged && ackedPrintableOps > 0)
                    {
                        _consecutiveNoEchoCount += ackedPrintableOps;
                        if (_consecutiveNoEchoCount >= NoEchoSuppressionThreshold && !_noEchoDetectedSuppressed)
                        {
                            _noEchoDetectedSuppressed = true;
                            echoSuppressionTriggered = true;
                            reason = $"连续 {_consecutiveNoEchoCount} 个字符无回显，已自动暂停本地预测并回滚至权威快照。";
                        }
                        else
                        {
                            reason = "服务端未回显预测字符，已丢弃失配预测并回滚至权威快照。";
                        }
                    }
                    else
                    {
                        _consecutiveNoEchoCount = 0;
                        reason = "服务端权威行或光标与本地预测不一致，已立即丢弃失配预测并回滚。";
                    }

                    _authoritativeSnapshot = authoritativeSnapshot;
                    _ackedInputSeq = Math.Max(_ackedInputSeq, ackInputSeq);
                    _pending.Clear();
                }
            }
            else
            {
                // No predicted entries were acked in this frame.
                // Check if spontaneous server output invalidated still-pending predictions.
                bool hasPendingPredicted = remainingPredictedCount > 0;
                if (hasPendingPredicted)
                {
                    bool baseMoved = prevSnapshot.CursorRow != authoritativeSnapshot.CursorRow
                        || prevSnapshot.CursorCol != authoritativeSnapshot.CursorCol
                        || prevSnapshot.Cols != authoritativeSnapshot.Cols
                        || prevSnapshot.Rows != authoritativeSnapshot.Rows
                        || !string.Equals(
                            prevSnapshot.GetScreenLineText(Math.Clamp(prevSnapshot.CursorRow, 0, prevSnapshot.Rows - 1)),
                            authoritativeSnapshot.GetScreenLineText(Math.Clamp(authoritativeSnapshot.CursorRow, 0, authoritativeSnapshot.Rows - 1)),
                            StringComparison.Ordinal);

                    if (baseMoved || ComputeStateLocked() != MoshPredictionState.Active)
                    {
                        mismatchDetected = baseMoved;
                        rolledBackCount = remainingPredictedCount;
                        if (baseMoved) _rollbackCount++;
                        reason = baseMoved
                            ? "服务端异步更新了当前行或光标，已丢弃未确认预测并回滚至权威快照。"
                            : "已进入无回显抑制模式，暂停未确认预测。";
                        _pending.Clear();
                    }
                    else
                    {
                        _pending.Clear();
                        _pending.AddRange(remainingEntries);
                    }
                }
                else
                {
                    _pending.Clear();
                    _pending.AddRange(remainingEntries);
                }

                // If user submitted Enter during no-echo mode and server moved to a new non-password line, recover prediction.
                if (_noEchoDetectedSuppressed && ackedContainedEnter && !_explicitEchoSuppressed && !_controlSeqEchoSuppressed && !_hiddenAttrSuppressed && !_passwordPromptSuppressed)
                {
                    bool movedLine = authoritativeSnapshot.CursorRow != prevSnapshot.CursorRow
                        || !string.Equals(
                            authoritativeSnapshot.GetScreenLineText(authoritativeSnapshot.CursorRow),
                            prevSnapshot.GetScreenLineText(Math.Clamp(prevSnapshot.CursorRow, 0, prevSnapshot.Rows - 1)),
                            StringComparison.Ordinal);
                    if (movedLine)
                    {
                        _noEchoDetectedSuppressed = false;
                        _consecutiveNoEchoCount = 0;
                    }
                }

                _authoritativeSnapshot = authoritativeSnapshot;
                _ackedInputSeq = Math.Max(_ackedInputSeq, ackInputSeq);
            }

            var newState = ComputeStateLocked();
            if (prevState == MoshPredictionState.Active && newState != MoshPredictionState.Active)
            {
                echoSuppressionTriggered = true;
                reason ??= newState switch
                {
                    MoshPredictionState.SuppressedExplicit => "收到显式 EchoSuppressed 信号，已暂停预测回显。",
                    MoshPredictionState.SuppressedControlSequence => "检测到隐藏/密码无回显控制序列或提示，已暂停预测回显。",
                    MoshPredictionState.SuppressedNoEchoDetected => "连续无回显探测触发，已暂停预测回显。",
                    _ => reason
                };
            }

            return new MoshAuthoritativeUpdateResult(
                AckInputSeq: _ackedInputSeq,
                StateEpoch: _authoritativeSnapshot.StateEpoch,
                CommittedCount: committedCount,
                MismatchDetected: mismatchDetected,
                RolledBackCount: rolledBackCount,
                EchoSuppressionTriggered: echoSuppressionTriggered,
                State: newState,
                Reason: reason,
                Overlay: BuildOverlayLocked());
        }
    }

    private MoshPredictionState ComputeStateLocked()
    {
        if (_explicitEchoSuppressed) return MoshPredictionState.SuppressedExplicit;
        if (_controlSeqEchoSuppressed || _hiddenAttrSuppressed || _passwordPromptSuppressed) return MoshPredictionState.SuppressedControlSequence;
        if (_noEchoDetectedSuppressed) return MoshPredictionState.SuppressedNoEchoDetected;
        return MoshPredictionState.Active;
    }

    private void ClearSpeculativeFlagsLocked()
    {
        for (int i = 0; i < _pending.Count; i++)
            _pending[i].WasPredicted = false;
    }

    private void UpdatePromptAndStyleSuppressionLocked(VtScreenSnapshot snap)
    {
        _hiddenAttrSuppressed = snap.ActiveStyle.Attributes.HasFlag(VtCellAttributes.Hidden);

        if (snap.Rows > 0 && snap.CursorRow >= 0 && snap.CursorRow < snap.Rows)
        {
            string line = snap.ScreenLines[snap.CursorRow].Text;
            int prefixLen = Math.Clamp(snap.CursorCol, 0, line.Length);
            string prefix = line[..prefixLen];
            _passwordPromptSuppressed = PasswordPromptRx.IsMatch(prefix);
        }
        else
        {
            _passwordPromptSuppressed = false;
        }
    }

    private bool InspectControlSequencesLocked(string rawAnsi)
    {
        bool before = _controlSeqEchoSuppressed;
        // Scan in order so later reset sequences override earlier conceal sequences in the same chunk.
        int i = 0;
        while (i < rawAnsi.Length)
        {
            if (rawAnsi[i] != '\x1B' || i + 1 >= rawAnsi.Length)
            {
                i++;
                continue;
            }

            char next = rawAnsi[i + 1];
            if (next == '[')
            {
                int start = i + 2;
                int j = start;
                while (j < rawAnsi.Length && rawAnsi[j] is < (char)0x40 or > (char)0x7E)
                    j++;
                if (j < rawAnsi.Length)
                {
                    string body = rawAnsi[start..j];
                    char final = rawAnsi[j];
                    if (final == 'm')
                    {
                        if (string.IsNullOrEmpty(body))
                        {
                            _controlSeqEchoSuppressed = false;
                        }
                        else
                        {
                            var tokens = body.Split(';');
                            for (int t = 0; t < tokens.Length; t++)
                            {
                                string tok = tokens[t];
                                if (tok is "38" or "48")
                                {
                                    // Skip extended 256-color (38;5;n) and TrueColor (38;2;r;g;b) arguments
                                    // so color value 8 or 0 never masquerades as SGR 8 conceal or SGR 0 reset.
                                    if (t + 1 < tokens.Length)
                                    {
                                        if (tokens[t + 1] == "5" && t + 2 < tokens.Length) t += 2;
                                        else if (tokens[t + 1] == "2" && t + 4 < tokens.Length) t += 4;
                                    }
                                    continue;
                                }
                                if (tok is "8") _controlSeqEchoSuppressed = true;
                                else if (tok is "0" or "28" or "") _controlSeqEchoSuppressed = false;
                            }
                        }
                    }
                    else if (body == "12" && final == 'h')
                    {
                        // ANSI SRM (Send/Receive Mode): local echo off
                        _controlSeqEchoSuppressed = true;
                    }
                    else if (body == "12" && final == 'l')
                    {
                        _controlSeqEchoSuppressed = false;
                    }
                    i = j + 1;
                    continue;
                }
            }
            else if (next == ']')
            {
                int start = i + 2;
                int j = start;
                while (j < rawAnsi.Length && rawAnsi[j] != '\a' && !(rawAnsi[j] == '\x1B' && j + 1 < rawAnsi.Length && rawAnsi[j + 1] == '\\'))
                    j++;
                string osc = rawAnsi[start..j];
                if (osc.Contains("Echo=0", StringComparison.OrdinalIgnoreCase))
                    _controlSeqEchoSuppressed = true;
                else if (osc.Contains("Echo=1", StringComparison.OrdinalIgnoreCase))
                    _controlSeqEchoSuppressed = false;
                i = j < rawAnsi.Length ? (rawAnsi[j] == '\a' ? j + 1 : j + 2) : j;
                continue;
            }

            i += 2;
        }

        return _controlSeqEchoSuppressed != before;
    }

    private MoshPredictedOverlay BuildOverlayLocked()
    {
        var sim = SimulateLocked(_authoritativeSnapshot, _pending, _pending.Count);
        var lines = new string[sim.Grid.Length];
        for (int r = 0; r < sim.Grid.Length; r++)
            lines[r] = new string(sim.Grid[r]);

        int pendingPredicted = _pending.Count(p => p.WasPredicted);
        return new MoshPredictedOverlay(
            BaseStateEpoch: _authoritativeSnapshot.StateEpoch,
            AckedInputSeq: _ackedInputSeq,
            LatestInputSeq: _nextInputSeq,
            Cols: _authoritativeSnapshot.Cols,
            Rows: _authoritativeSnapshot.Rows,
            CursorRow: sim.CursorRow,
            CursorCol: sim.CursorCol,
            RenderedLines: lines,
            SpeculativeCells: sim.SpeculativeCells,
            State: ComputeStateLocked(),
            HasPendingPredictions: pendingPredicted > 0,
            PendingCount: pendingPredicted,
            ConfirmedPredictionsCount: _confirmedPredictionsCount,
            RollbackCount: _rollbackCount);
    }

    private static SimulationResult SimulateLocked(
        VtScreenSnapshot baseSnap,
        IReadOnlyList<PendingEntry> entries,
        int count)
    {
        int rows = baseSnap.Rows;
        int cols = baseSnap.Cols;
        var grid = new char[rows][];
        for (int r = 0; r < rows; r++)
        {
            var rowChars = new char[cols];
            Array.Fill(rowChars, ' ');
            string src = r < baseSnap.ScreenLines.Count ? baseSnap.ScreenLines[r].Text : string.Empty;
            int copy = Math.Min(cols, src.Length);
            src.AsSpan(0, copy).CopyTo(rowChars);
            grid[r] = rowChars;
        }

        int curRow = Math.Clamp(baseSnap.CursorRow, 0, Math.Max(0, rows - 1));
        int curCol = Math.Clamp(baseSnap.CursorCol, 0, Math.Max(0, cols - 1));
        var speculative = new List<MoshPredictedCell>();
        var touchedRows = new HashSet<int>();

        int limit = Math.Min(count, entries.Count);
        for (int i = 0; i < limit; i++)
        {
            var entry = entries[i];
            if (!entry.WasPredicted) continue;

            touchedRows.Add(curRow);
            for (int k = 0; k < entry.Ops.Length; k++)
            {
                var op = entry.Ops[k];
                if (op.IsBackspace)
                {
                    if (curCol > 0)
                    {
                        curCol--;
                        grid[curRow][curCol] = ' ';
                        // Remove prior speculative cell at this coordinate if present
                        for (int s = speculative.Count - 1; s >= 0; s--)
                        {
                            if (speculative[s].Row == curRow && speculative[s].Col == curCol)
                                speculative.RemoveAt(s);
                        }
                    }
                }
                else if (curCol < cols)
                {
                    grid[curRow][curCol] = op.Glyph;
                    for (int s = speculative.Count - 1; s >= 0; s--)
                    {
                        if (speculative[s].Row == curRow && speculative[s].Col == curCol)
                            speculative.RemoveAt(s);
                    }
                    speculative.Add(new MoshPredictedCell(curRow, curCol, op.Glyph, entry.InputSeq));
                    if (curCol + 1 < cols)
                        curCol++;
                }
            }
        }

        return new SimulationResult(grid, curRow, curCol, speculative, touchedRows);
    }

    private static bool CanSafelyApplyOps(int currentCol, int cols, SimOp[] ops)
    {
        int col = currentCol;
        for (int i = 0; i < ops.Length; i++)
        {
            if (ops[i].IsBackspace)
            {
                if (col <= 0) return false;
                col--;
            }
            else
            {
                // Reserve final column boundary to avoid ambiguous terminal auto-wrap divergence
                if (col >= cols - 1) return false;
                col++;
            }
        }
        return true;
    }

    private static bool DoesSnapshotMatchSimulation(VtScreenSnapshot actual, SimulationResult expected)
    {
        if (actual.CursorRow != expected.CursorRow || actual.CursorCol != expected.CursorCol)
            return false;

        foreach (int row in expected.TouchedRows)
        {
            if ((uint)row >= (uint)actual.ScreenLines.Count || (uint)row >= (uint)expected.Grid.Length)
                return false;
            string actualLine = actual.GetScreenLineText(row, trimTrailingSpaces: true);
            string expectedLine = expected.GetTrimmedLine(row);
            if (!string.Equals(actualLine, expectedLine, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool IsCursorAndTouchedRowsUnchanged(
        VtScreenSnapshot before,
        VtScreenSnapshot after,
        HashSet<int> touchedRows)
    {
        if (before.CursorRow != after.CursorRow || before.CursorCol != after.CursorCol)
            return false;
        if (before.Rows != after.Rows || before.Cols != after.Cols)
            return false;

        foreach (int row in touchedRows)
        {
            if ((uint)row >= (uint)before.ScreenLines.Count || (uint)row >= (uint)after.ScreenLines.Count)
                return false;
            if (!string.Equals(
                before.GetScreenLineText(row, trimTrailingSpaces: true),
                after.GetScreenLineText(row, trimTrailingSpaces: true),
                StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static (MoshLocalKeyAction Action, SimOp[] Ops, bool IsBarrier) ClassifyInput(string input)
    {
        if (input is "\r" or "\n" or "\r\n")
            return (MoshLocalKeyAction.Enter, Array.Empty<SimOp>(), true);

        if (input.Contains('\x1B', StringComparison.Ordinal))
            return (MoshLocalKeyAction.ControlOrNavigation, Array.Empty<SimOp>(), true);

        var ops = new List<SimOp>(input.Length);
        bool sawPrintable = false;
        bool sawBackspace = false;

        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (ch is '\b' or '\x7F')
            {
                ops.Add(new SimOp(IsBackspace: true, Glyph: ' '));
                sawBackspace = true;
            }
            else if (ch >= ' ' && !char.IsControl(ch))
            {
                ops.Add(new SimOp(IsBackspace: false, Glyph: ch));
                sawPrintable = true;
            }
            else if (ch is '\r' or '\n')
            {
                return (MoshLocalKeyAction.Enter, Array.Empty<SimOp>(), true);
            }
            else
            {
                return (MoshLocalKeyAction.ControlOrNavigation, Array.Empty<SimOp>(), true);
            }
        }

        if (ops.Count == 0)
            return (MoshLocalKeyAction.ControlOrNavigation, Array.Empty<SimOp>(), true);

        var action = sawBackspace && !sawPrintable
            ? MoshLocalKeyAction.Backspace
            : MoshLocalKeyAction.Printable;
        return (action, ops.ToArray(), false);
    }
}
