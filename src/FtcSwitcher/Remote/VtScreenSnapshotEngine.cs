using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.Remote;

internal enum VtColorKind : byte
{
    Default = 0,
    Indexed16 = 1,
    Indexed256 = 2,
    TrueColorRgb = 3
}

[Flags]
internal enum VtCellAttributes : ushort
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Blink = 1 << 4,
    Inverse = 1 << 5,
    Hidden = 1 << 6,
    Strikethrough = 1 << 7
}

internal readonly record struct VtColor(VtColorKind Kind, byte Index, byte R, byte G, byte B)
{
    public static readonly VtColor Default = new(VtColorKind.Default, 0, 0, 0, 0);

    public static VtColor FromAnsi16(byte index) => new(VtColorKind.Indexed16, (byte)(index & 0x0F), 0, 0, 0);

    public static VtColor FromIndexed256(byte index) => new(VtColorKind.Indexed256, index, 0, 0, 0);

    public static VtColor FromRgb(byte r, byte g, byte b) => new(VtColorKind.TrueColorRgb, 0, r, g, b);

    public uint Pack() => Kind switch
    {
        VtColorKind.Default => 0u,
        VtColorKind.Indexed16 => ((uint)VtColorKind.Indexed16 << 30) | Index,
        VtColorKind.Indexed256 => ((uint)VtColorKind.Indexed256 << 30) | Index,
        VtColorKind.TrueColorRgb => ((uint)VtColorKind.TrueColorRgb << 30) | ((uint)R << 16) | ((uint)G << 8) | B,
        _ => 0u
    };

    public static VtColor Unpack(uint packed)
    {
        var kind = (VtColorKind)(packed >> 30);
        return kind switch
        {
            VtColorKind.Indexed16 => FromAnsi16((byte)(packed & 0x0F)),
            VtColorKind.Indexed256 => FromIndexed256((byte)(packed & 0xFF)),
            VtColorKind.TrueColorRgb => FromRgb((byte)((packed >> 16) & 0xFF), (byte)((packed >> 8) & 0xFF), (byte)(packed & 0xFF)),
            _ => Default
        };
    }
}

internal readonly record struct VtCellStyle(VtCellAttributes Attributes, VtColor Foreground, VtColor Background)
{
    public static readonly VtCellStyle Default = new(VtCellAttributes.None, VtColor.Default, VtColor.Default);

    public string ToEncodedStyleCode()
        => $"{(ushort)Attributes:x4}:{Foreground.Pack():x8}:{Background.Pack():x8}";

    public static bool TryParseStyleCode(string? code, out VtCellStyle style)
    {
        style = Default;
        if (string.IsNullOrWhiteSpace(code)) return false;
        var parts = code.Split(':');
        if (parts.Length != 3) return false;
        if (!ushort.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var attrs)) return false;
        if (!uint.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var fg)) return false;
        if (!uint.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bg)) return false;
        style = new VtCellStyle((VtCellAttributes)attrs, VtColor.Unpack(fg), VtColor.Unpack(bg));
        return true;
    }
}

internal readonly record struct VtCell(char Glyph, VtCellStyle Style)
{
    public static readonly VtCell Blank = new(' ', VtCellStyle.Default);

    public bool IsDefaultBlank => Glyph == ' ' && Style == VtCellStyle.Default;
}

internal sealed record VtStylePaletteEntry(int StyleId, string StyleCode, VtCellStyle Style);

internal sealed record VtStyleRun(int StartCol, int Length, int StyleId);

internal sealed record VtSnapshotLine(string Text, IReadOnlyList<VtStyleRun> StyleRuns, bool Wrapped)
{
    public string GetTrimmedText() => Text.TrimEnd(' ');
}

internal sealed record VtScreenSnapshot(
    long StateEpoch,
    int Cols,
    int Rows,
    int CursorCol,
    int CursorRow,
    bool CursorVisible,
    bool AlternateScreenActive,
    VtCellStyle ActiveStyle,
    IReadOnlyList<VtStylePaletteEntry> StylePalette,
    IReadOnlyList<VtSnapshotLine> Scrollback,
    IReadOnlyList<VtSnapshotLine> ScreenLines,
    DateTimeOffset CapturedUtc)
{
    public string GetScreenLineText(int row, bool trimTrailingSpaces = true)
    {
        if ((uint)row >= (uint)ScreenLines.Count)
            throw new ArgumentOutOfRangeException(nameof(row));
        var text = ScreenLines[row].Text;
        return trimTrailingSpaces ? text.TrimEnd(' ') : text;
    }

    public VtCell GetScreenCell(int row, int col)
    {
        if ((uint)row >= (uint)ScreenLines.Count)
            throw new ArgumentOutOfRangeException(nameof(row));
        return ResolveCell(ScreenLines[row], col);
    }

    public VtCell GetScrollbackCell(int lineIndex, int col)
    {
        if ((uint)lineIndex >= (uint)Scrollback.Count)
            throw new ArgumentOutOfRangeException(nameof(lineIndex));
        return ResolveCell(Scrollback[lineIndex], col);
    }

    public string ToAnsiFrame(bool includeScrollback = true)
        => VtScreenSnapshotEngine.RenderAnsiFrame(this, includeScrollback);

    public byte[] ToAnsiFrameBytes(bool includeScrollback = true)
        => VtScreenSnapshotEngine.RenderAnsiFrameBytes(this, includeScrollback);

    public string ToJson() => JsonSerializer.Serialize(this, JsonRead.Compact);

    public static VtScreenSnapshot? FromJson(string json)
        => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<VtScreenSnapshot>(json, JsonRead.Compact);

    private VtCell ResolveCell(VtSnapshotLine line, int col)
    {
        if (col < 0 || col >= Cols)
            throw new ArgumentOutOfRangeException(nameof(col));

        char glyph = col < line.Text.Length ? line.Text[col] : ' ';
        var style = VtCellStyle.Default;
        for (int i = 0; i < line.StyleRuns.Count; i++)
        {
            var run = line.StyleRuns[i];
            if (col >= run.StartCol && col < run.StartCol + run.Length)
            {
                if ((uint)run.StyleId < (uint)StylePalette.Count)
                    style = StylePalette[run.StyleId].Style;
                break;
            }
        }
        return new VtCell(glyph, style);
    }
}

/// <summary>
/// Lightweight server-side ANSI/VT100/256-color/TrueColor (24-bit RGB) terminal state machine
/// with fixed-capacity ring-buffer scrollback and 1-frame full-color snapshot export/restoration (R-05).
/// Zero external NuGet dependencies.
/// </summary>
internal sealed class VtScreenSnapshotEngine
{
    public const int DefaultCols = 80;
    public const int DefaultRows = 24;
    public const int DefaultMaxScrollbackLines = 2000;
    public const int MinCols = 1;
    public const int MaxCols = 512;
    public const int MinRows = 1;
    public const int MaxRows = 256;
    public const int MaxAllowedScrollbackLines = 20_000;

    private enum ParserState : byte
    {
        Ground = 0,
        Escape = 1,
        EscapeIntermediate = 2,
        CsiEntry = 3,
        OscString = 4,
        OscEsc = 5,
        IgnoreString = 6,
        IgnoreStringEsc = 7
    }

    private sealed class InternalLine
    {
        public VtCell[] Cells;
        public bool Wrapped;

        public InternalLine(int cols)
        {
            Cells = new VtCell[cols];
            Array.Fill(Cells, VtCell.Blank);
        }

        public void Clear(VtCell fill)
        {
            Array.Fill(Cells, fill);
            Wrapped = false;
        }

        public void ClearRange(int startCol, int endColExclusive, VtCell fill)
        {
            int s = Math.Clamp(startCol, 0, Cells.Length);
            int e = Math.Clamp(endColExclusive, s, Cells.Length);
            for (int i = s; i < e; i++)
                Cells[i] = fill;
        }

        public InternalLine Clone()
        {
            var copy = new InternalLine(Cells.Length) { Wrapped = Wrapped };
            Array.Copy(Cells, copy.Cells, Cells.Length);
            return copy;
        }

        public void Resize(int newCols)
        {
            if (Cells.Length == newCols) return;
            var resized = new VtCell[newCols];
            Array.Fill(resized, VtCell.Blank);
            Array.Copy(Cells, resized, Math.Min(Cells.Length, newCols));
            Cells = resized;
        }
    }

    private sealed record SavedScreenState(
        InternalLine[] Screen,
        int CursorCol,
        int CursorRow,
        bool PendingWrap,
        VtCellStyle Style);

    private readonly object _gate = new();
    private readonly Decoder _utf8Decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _csiBuffer = new(64);
    private readonly InternalLine[] _scrollbackRing;

    private InternalLine[] _screen;
    private SavedScreenState? _savedPrimaryScreen;
    private int _cols;
    private int _rows;
    private int _cursorCol;
    private int _cursorRow;
    private bool _cursorVisible = true;
    private bool _autoWrap = true;
    private bool _pendingWrap;
    private bool _alternateScreenActive;
    private VtCellStyle _currentStyle = VtCellStyle.Default;

    private int _savedCursorCol;
    private int _savedCursorRow;
    private bool _savedPendingWrap;
    private VtCellStyle _savedCursorStyle = VtCellStyle.Default;

    private int _scrollbackHead;
    private int _scrollbackCount;
    private long _stateEpoch;
    private ParserState _parserState = ParserState.Ground;

    public VtScreenSnapshotEngine(
        int cols = DefaultCols,
        int rows = DefaultRows,
        int maxScrollbackLines = DefaultMaxScrollbackLines)
    {
        _cols = Math.Clamp(cols, MinCols, MaxCols);
        _rows = Math.Clamp(rows, MinRows, MaxRows);
        MaxScrollbackLines = Math.Clamp(maxScrollbackLines, 0, MaxAllowedScrollbackLines);
        _scrollbackRing = MaxScrollbackLines > 0 ? new InternalLine[MaxScrollbackLines] : Array.Empty<InternalLine>();
        _screen = AllocateScreen(_cols, _rows);
    }

    public int Cols { get { lock (_gate) return _cols; } }
    public int Rows { get { lock (_gate) return _rows; } }
    public int MaxScrollbackLines { get; }
    public int ScrollbackCount { get { lock (_gate) return _scrollbackCount; } }
    public long StateEpoch { get { lock (_gate) return _stateEpoch; } }

    public long Feed(string? text)
    {
        if (string.IsNullOrEmpty(text)) return StateEpoch;
        return Feed(text.AsSpan());
    }

    public long FeedUtf8(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty) return StateEpoch;
        lock (_gate)
        {
            int maxChars = Encoding.UTF8.GetMaxCharCount(utf8Bytes.Length);
            char[] charBuf = new char[maxChars];
            int charCount = _utf8Decoder.GetChars(utf8Bytes, charBuf, flush: false);
            if (charCount > 0)
            {
                ProcessCharsLocked(charBuf.AsSpan(0, charCount));
                _stateEpoch++;
            }
            return _stateEpoch;
        }
    }

    public long Feed(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty) return StateEpoch;
        lock (_gate)
        {
            ProcessCharsLocked(chars);
            _stateEpoch++;
            return _stateEpoch;
        }
    }

    public long Resize(int cols, int rows)
    {
        int targetCols = Math.Clamp(cols, MinCols, MaxCols);
        int targetRows = Math.Clamp(rows, MinRows, MaxRows);
        lock (_gate)
        {
            if (targetCols == _cols && targetRows == _rows)
                return _stateEpoch;

            // If shrinking vertically and the cursor would be pushed off the bottom,
            // scroll excess top lines into scrollback so the active cursor row stays visible.
            if (targetRows < _rows && _cursorRow >= targetRows)
            {
                int overflow = _cursorRow - targetRows + 1;
                int maxScroll = Math.Min(overflow, _rows - targetRows);
                for (int i = 0; i < maxScroll; i++)
                {
                    if (!_alternateScreenActive)
                        PushScrollbackLocked(_screen[i]);
                }

                var shifted = new InternalLine[_rows];
                for (int r = 0; r < _rows - maxScroll; r++)
                    shifted[r] = _screen[r + maxScroll];
                for (int r = _rows - maxScroll; r < _rows; r++)
                    shifted[r] = new InternalLine(_cols);
                _screen = shifted;
                _cursorRow = Math.Max(0, _cursorRow - maxScroll);
            }

            var nextScreen = new InternalLine[targetRows];
            int copyRows = Math.Min(_rows, targetRows);
            for (int r = 0; r < copyRows; r++)
            {
                var line = _screen[r];
                line.Resize(targetCols);
                nextScreen[r] = line;
            }
            for (int r = copyRows; r < targetRows; r++)
                nextScreen[r] = new InternalLine(targetCols);

            _screen = nextScreen;
            _cols = targetCols;
            _rows = targetRows;
            _cursorCol = Math.Clamp(_cursorCol, 0, _cols - 1);
            _cursorRow = Math.Clamp(_cursorRow, 0, _rows - 1);
            _pendingWrap = false;
            _stateEpoch++;
            return _stateEpoch;
        }
    }

    public long Reset(bool clearScrollback = true)
    {
        lock (_gate)
        {
            _alternateScreenActive = false;
            _savedPrimaryScreen = null;
            _screen = AllocateScreen(_cols, _rows);
            _cursorCol = 0;
            _cursorRow = 0;
            _cursorVisible = true;
            _autoWrap = true;
            _pendingWrap = false;
            _currentStyle = VtCellStyle.Default;
            _savedCursorCol = 0;
            _savedCursorRow = 0;
            _savedPendingWrap = false;
            _savedCursorStyle = VtCellStyle.Default;
            _parserState = ParserState.Ground;
            _csiBuffer.Clear();
            _utf8Decoder.Reset();
            if (clearScrollback)
            {
                _scrollbackHead = 0;
                _scrollbackCount = 0;
            }
            _stateEpoch++;
            return _stateEpoch;
        }
    }

    public VtScreenSnapshot ExportSnapshot(int? maxScrollbackToInclude = null)
    {
        lock (_gate)
        {
            var palette = new List<VtStylePaletteEntry>
            {
                new(0, VtCellStyle.Default.ToEncodedStyleCode(), VtCellStyle.Default)
            };
            var paletteMap = new Dictionary<VtCellStyle, int>
            {
                [VtCellStyle.Default] = 0
            };

            int scrollCount = _scrollbackCount;
            if (maxScrollbackToInclude.HasValue)
                scrollCount = Math.Clamp(maxScrollbackToInclude.Value, 0, _scrollbackCount);

            var scrollback = new List<VtSnapshotLine>(scrollCount);
            int startOffset = _scrollbackCount - scrollCount;
            for (int i = startOffset; i < _scrollbackCount; i++)
            {
                int ringIdx = (_scrollbackHead + i) % MaxScrollbackLines;
                scrollback.Add(BuildSnapshotLine(_scrollbackRing[ringIdx], _cols, palette, paletteMap));
            }

            var screenLines = new List<VtSnapshotLine>(_rows);
            for (int r = 0; r < _rows; r++)
                screenLines.Add(BuildSnapshotLine(_screen[r], _cols, palette, paletteMap));

            return new VtScreenSnapshot(
                StateEpoch: _stateEpoch,
                Cols: _cols,
                Rows: _rows,
                CursorCol: _cursorCol,
                CursorRow: _cursorRow,
                CursorVisible: _cursorVisible,
                AlternateScreenActive: _alternateScreenActive,
                ActiveStyle: _currentStyle,
                StylePalette: palette,
                Scrollback: scrollback,
                ScreenLines: screenLines,
                CapturedUtc: DateTimeOffset.UtcNow);
        }
    }

    public static string RenderAnsiFrame(VtScreenSnapshot snapshot, bool includeScrollback = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var sb = new StringBuilder(Math.Max(256, snapshot.Cols * snapshot.Rows * 2));
        // Reset style, clear scrollback + viewport, home cursor
        sb.Append("\x1b[0m\x1b[3J\x1b[2J\x1b[H");

        var emittedStyle = VtCellStyle.Default;

        if (includeScrollback && snapshot.Scrollback.Count > 0)
        {
            for (int i = 0; i < snapshot.Scrollback.Count; i++)
            {
                RenderLineToAnsi(sb, snapshot.Scrollback[i], snapshot.Cols, snapshot.StylePalette, ref emittedStyle);
                if (emittedStyle != VtCellStyle.Default)
                {
                    sb.Append("\x1b[0m");
                    emittedStyle = VtCellStyle.Default;
                }
                sb.Append("\r\n");
            }
        }

        for (int r = 0; r < snapshot.ScreenLines.Count; r++)
        {
            RenderLineToAnsi(sb, snapshot.ScreenLines[r], snapshot.Cols, snapshot.StylePalette, ref emittedStyle);
            if (r < snapshot.ScreenLines.Count - 1)
            {
                if (emittedStyle != VtCellStyle.Default)
                {
                    sb.Append("\x1b[0m");
                    emittedStyle = VtCellStyle.Default;
                }
                sb.Append("\r\n");
            }
        }

        if (emittedStyle != snapshot.ActiveStyle)
            AppendSgrTransition(sb, snapshot.ActiveStyle);

        int curRow = Math.Clamp(snapshot.CursorRow, 0, Math.Max(0, snapshot.Rows - 1)) + 1;
        int curCol = Math.Clamp(snapshot.CursorCol, 0, Math.Max(0, snapshot.Cols - 1)) + 1;
        sb.Append("\x1b[").Append(curRow).Append(';').Append(curCol).Append('H');
        sb.Append(snapshot.CursorVisible ? "\x1b[?25h" : "\x1b[?25l");
        return sb.ToString();
    }

    public static byte[] RenderAnsiFrameBytes(VtScreenSnapshot snapshot, bool includeScrollback = true)
        => AtomicIo.Utf8NoBom.GetBytes(RenderAnsiFrame(snapshot, includeScrollback));

    private static void RenderLineToAnsi(
        StringBuilder sb,
        VtSnapshotLine line,
        int targetCols,
        IReadOnlyList<VtStylePaletteEntry> palette,
        ref VtCellStyle emittedStyle)
    {
        int len = Math.Min(targetCols, line.Text.Length);
        if (len == 0) return;

        var cellStyles = new VtCellStyle[len];
        Array.Fill(cellStyles, VtCellStyle.Default);
        for (int i = 0; i < line.StyleRuns.Count; i++)
        {
            var run = line.StyleRuns[i];
            if ((uint)run.StyleId >= (uint)palette.Count) continue;
            var style = palette[run.StyleId].Style;
            int s = Math.Clamp(run.StartCol, 0, len);
            int e = Math.Clamp(run.StartCol + run.Length, s, len);
            for (int c = s; c < e; c++)
                cellStyles[c] = style;
        }

        int lastSignificant = -1;
        for (int c = len - 1; c >= 0; c--)
        {
            if (line.Text[c] != ' ' || cellStyles[c] != VtCellStyle.Default)
            {
                lastSignificant = c;
                break;
            }
        }

        if (lastSignificant < 0) return;

        for (int c = 0; c <= lastSignificant; c++)
        {
            var desired = cellStyles[c];
            if (desired != emittedStyle)
            {
                AppendSgrTransition(sb, desired);
                emittedStyle = desired;
            }
            sb.Append(line.Text[c]);
        }
    }

    private static void AppendSgrTransition(StringBuilder sb, VtCellStyle style)
    {
        if (style == VtCellStyle.Default)
        {
            sb.Append("\x1b[0m");
            return;
        }

        sb.Append("\x1b[0");
        var a = style.Attributes;
        if ((a & VtCellAttributes.Bold) != 0) sb.Append(";1");
        if ((a & VtCellAttributes.Dim) != 0) sb.Append(";2");
        if ((a & VtCellAttributes.Italic) != 0) sb.Append(";3");
        if ((a & VtCellAttributes.Underline) != 0) sb.Append(";4");
        if ((a & VtCellAttributes.Blink) != 0) sb.Append(";5");
        if ((a & VtCellAttributes.Inverse) != 0) sb.Append(";7");
        if ((a & VtCellAttributes.Hidden) != 0) sb.Append(";8");
        if ((a & VtCellAttributes.Strikethrough) != 0) sb.Append(";9");

        AppendColorSgr(sb, style.Foreground, isBackground: false);
        AppendColorSgr(sb, style.Background, isBackground: true);
        sb.Append('m');
    }

    private static void AppendColorSgr(StringBuilder sb, VtColor color, bool isBackground)
    {
        switch (color.Kind)
        {
            case VtColorKind.Indexed16:
                if (color.Index < 8)
                    sb.Append(';').Append((isBackground ? 40 : 30) + color.Index);
                else
                    sb.Append(';').Append((isBackground ? 100 : 90) + (color.Index - 8));
                break;
            case VtColorKind.Indexed256:
                sb.Append(isBackground ? ";48;5;" : ";38;5;").Append(color.Index);
                break;
            case VtColorKind.TrueColorRgb:
                sb.Append(isBackground ? ";48;2;" : ";38;2;")
                    .Append(color.R).Append(';')
                    .Append(color.G).Append(';')
                    .Append(color.B);
                break;
        }
    }

    private static VtSnapshotLine BuildSnapshotLine(
        InternalLine line,
        int targetCols,
        List<VtStylePaletteEntry> palette,
        Dictionary<VtCellStyle, int> paletteMap)
    {
        int cellCount = Math.Min(line.Cells.Length, targetCols);
        var chars = new char[targetCols];
        var runs = new List<VtStyleRun>();

        int currentRunStyleId = -1;
        int currentRunStart = 0;

        for (int c = 0; c < targetCols; c++)
        {
            var cell = c < cellCount ? line.Cells[c] : VtCell.Blank;
            chars[c] = cell.Glyph;
            int styleId = GetOrAddPaletteStyle(cell.Style, palette, paletteMap);

            if (styleId == 0)
            {
                if (currentRunStyleId > 0)
                {
                    runs.Add(new VtStyleRun(currentRunStart, c - currentRunStart, currentRunStyleId));
                    currentRunStyleId = -1;
                }
            }
            else if (styleId != currentRunStyleId)
            {
                if (currentRunStyleId > 0)
                    runs.Add(new VtStyleRun(currentRunStart, c - currentRunStart, currentRunStyleId));
                currentRunStyleId = styleId;
                currentRunStart = c;
            }
        }

        if (currentRunStyleId > 0)
            runs.Add(new VtStyleRun(currentRunStart, targetCols - currentRunStart, currentRunStyleId));

        return new VtSnapshotLine(new string(chars), runs, line.Wrapped);
    }

    private static int GetOrAddPaletteStyle(
        VtCellStyle style,
        List<VtStylePaletteEntry> palette,
        Dictionary<VtCellStyle, int> paletteMap)
    {
        if (paletteMap.TryGetValue(style, out int id))
            return id;
        id = palette.Count;
        paletteMap[style] = id;
        palette.Add(new VtStylePaletteEntry(id, style.ToEncodedStyleCode(), style));
        return id;
    }

    // ==================== VT100/ANSI State Machine ====================

    private void ProcessCharsLocked(ReadOnlySpan<char> chars)
    {
        for (int i = 0; i < chars.Length; i++)
        {
            char ch = chars[i];
            switch (_parserState)
            {
                case ParserState.Ground:
                    ProcessGroundCharLocked(ch);
                    break;
                case ParserState.Escape:
                    ProcessEscapeCharLocked(ch);
                    break;
                case ParserState.EscapeIntermediate:
                    if (ch >= 0x30 && ch <= 0x7E)
                        _parserState = ParserState.Ground;
                    else if (ch == '\x1B')
                        _parserState = ParserState.Escape;
                    break;
                case ParserState.CsiEntry:
                    ProcessCsiCharLocked(ch);
                    break;
                case ParserState.OscString:
                    if (ch == '\a')
                        _parserState = ParserState.Ground;
                    else if (ch == '\x1B')
                        _parserState = ParserState.OscEsc;
                    break;
                case ParserState.OscEsc:
                    _parserState = ch == '\\' ? ParserState.Ground : ParserState.OscString;
                    break;
                case ParserState.IgnoreString:
                    if (ch == '\x1B')
                        _parserState = ParserState.IgnoreStringEsc;
                    break;
                case ParserState.IgnoreStringEsc:
                    _parserState = ch == '\\' ? ParserState.Ground : ParserState.IgnoreString;
                    break;
            }
        }
    }

    private void ProcessGroundCharLocked(char ch)
    {
        switch (ch)
        {
            case '\x1B':
                _parserState = ParserState.Escape;
                return;
            case '\r':
                _cursorCol = 0;
                _pendingWrap = false;
                return;
            case '\n':
            case '\v':
            case '\f':
                LineFeedLocked();
                return;
            case '\b':
                _pendingWrap = false;
                if (_cursorCol > 0) _cursorCol--;
                return;
            case '\t':
                _pendingWrap = false;
                _cursorCol = Math.Min(_cols - 1, ((_cursorCol / 8) + 1) * 8);
                return;
            case '\a':
            case '\0':
            case '\x7F':
                return;
        }

        if (ch < ' ')
            return;

        if (_pendingWrap)
        {
            _screen[_cursorRow].Wrapped = true;
            _cursorCol = 0;
            LineFeedLocked();
        }

        _screen[_cursorRow].Cells[_cursorCol] = new VtCell(ch, _currentStyle);
        if (_cursorCol == _cols - 1)
        {
            if (_autoWrap) _pendingWrap = true;
        }
        else
        {
            _cursorCol++;
        }
    }

    private void ProcessEscapeCharLocked(char ch)
    {
        switch (ch)
        {
            case '[':
                _csiBuffer.Clear();
                _parserState = ParserState.CsiEntry;
                return;
            case ']':
                _parserState = ParserState.OscString;
                return;
            case 'P': // DCS
            case '_': // APC
            case '^': // PM
            case 'X': // SOS
                _parserState = ParserState.IgnoreString;
                return;
            case '7': // DECSC
                SaveCursorLocked();
                _parserState = ParserState.Ground;
                return;
            case '8': // DECRC
                RestoreCursorLocked();
                _parserState = ParserState.Ground;
                return;
            case 'D': // IND
                LineFeedLocked();
                _parserState = ParserState.Ground;
                return;
            case 'E': // NEL
                _cursorCol = 0;
                LineFeedLocked();
                _parserState = ParserState.Ground;
                return;
            case 'M': // RI (Reverse Index)
                _pendingWrap = false;
                if (_cursorRow == 0) ScrollDownLocked(1);
                else _cursorRow--;
                _parserState = ParserState.Ground;
                return;
            case 'c': // RIS (Full reset)
                _screen = AllocateScreen(_cols, _rows);
                _cursorCol = 0;
                _cursorRow = 0;
                _pendingWrap = false;
                _currentStyle = VtCellStyle.Default;
                _cursorVisible = true;
                _parserState = ParserState.Ground;
                return;
            case '(':
            case ')':
            case '*':
            case '+':
            case '#':
                _parserState = ParserState.EscapeIntermediate;
                return;
            default:
                _parserState = ParserState.Ground;
                return;
        }
    }

    private void ProcessCsiCharLocked(char ch)
    {
        // Execute embedded C0 controls during CSI without aborting sequence
        if (ch < 0x20)
        {
            if (ch == '\x1B')
            {
                _csiBuffer.Clear();
                _parserState = ParserState.Escape;
            }
            else if (ch is '\b' or '\r' or '\n' or '\t')
            {
                ProcessGroundCharLocked(ch);
            }
            return;
        }

        if (ch >= 0x40 && ch <= 0x7E)
        {
            ExecuteCsiLocked(_csiBuffer.ToString(), ch);
            _csiBuffer.Clear();
            _parserState = ParserState.Ground;
            return;
        }

        if (_csiBuffer.Length < 256)
            _csiBuffer.Append(ch);
    }

    private void ExecuteCsiLocked(string rawParams, char finalByte)
    {
        bool isPrivate = false;
        string paramBody = rawParams;
        if (paramBody.Length > 0 && paramBody[0] is '?' or '>' or '!' or '=')
        {
            isPrivate = paramBody[0] == '?';
            paramBody = paramBody[1..];
        }

        // Strip trailing intermediate bytes (0x20..0x2F)
        int endIdx = paramBody.Length;
        while (endIdx > 0 && paramBody[endIdx - 1] is >= (char)0x20 and <= (char)0x2F)
            endIdx--;
        if (endIdx < paramBody.Length)
            paramBody = paramBody[..endIdx];

        if (isPrivate)
        {
            if (finalByte is 'h' or 'l')
                ExecuteDecPrivateModeLocked(paramBody, set: finalByte == 'h');
            return;
        }

        switch (finalByte)
        {
            case 'm':
                ApplySgrLocked(paramBody);
                break;

            case 'H':
            case 'f':
            {
                var p = ParseIntParams(paramBody);
                int row = Math.Clamp((p.Length >= 1 && p[0] > 0 ? p[0] : 1) - 1, 0, _rows - 1);
                int col = Math.Clamp((p.Length >= 2 && p[1] > 0 ? p[1] : 1) - 1, 0, _cols - 1);
                _cursorRow = row;
                _cursorCol = col;
                _pendingWrap = false;
                break;
            }

            case 'A': // CUU
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _cursorRow = Math.Max(0, _cursorRow - n);
                _pendingWrap = false;
                break;
            }

            case 'B': // CUD
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _cursorRow = Math.Min(_rows - 1, _cursorRow + n);
                _pendingWrap = false;
                break;
            }

            case 'C': // CUF
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _cursorCol = Math.Min(_cols - 1, _cursorCol + n);
                _pendingWrap = false;
                break;
            }

            case 'D': // CUB
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _cursorCol = Math.Max(0, _cursorCol - n);
                _pendingWrap = false;
                break;
            }

            case 'E': // CNL
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _cursorRow = Math.Min(_rows - 1, _cursorRow + n);
                _cursorCol = 0;
                _pendingWrap = false;
                break;
            }

            case 'F': // CPL
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _cursorRow = Math.Max(0, _cursorRow - n);
                _cursorCol = 0;
                _pendingWrap = false;
                break;
            }

            case 'G': // CHA
            case '`':
            {
                int col = Math.Clamp(GetFirstPositiveParam(paramBody, 1) - 1, 0, _cols - 1);
                _cursorCol = col;
                _pendingWrap = false;
                break;
            }

            case 'd': // VPA
            {
                int row = Math.Clamp(GetFirstPositiveParam(paramBody, 1) - 1, 0, _rows - 1);
                _cursorRow = row;
                _pendingWrap = false;
                break;
            }

            case 'J': // ED
            {
                var p = ParseIntParams(paramBody);
                int mode = p.Length > 0 ? p[0] : 0;
                EraseInDisplayLocked(mode);
                break;
            }

            case 'K': // EL
            {
                var p = ParseIntParams(paramBody);
                int mode = p.Length > 0 ? p[0] : 0;
                EraseInLineLocked(mode);
                break;
            }

            case 'X': // ECH
            {
                int n = GetFirstPositiveParam(paramBody, 1);
                _pendingWrap = false;
                _screen[_cursorRow].ClearRange(_cursorCol, _cursorCol + n, GetEraseCellLocked());
                break;
            }

            case 'P': // DCH
            {
                int n = Math.Min(GetFirstPositiveParam(paramBody, 1), _cols - _cursorCol);
                _pendingWrap = false;
                var cells = _screen[_cursorRow].Cells;
                var fill = GetEraseCellLocked();
                for (int c = _cursorCol; c < _cols - n; c++)
                    cells[c] = cells[c + n];
                for (int c = _cols - n; c < _cols; c++)
                    cells[c] = fill;
                break;
            }

            case '@': // ICH
            {
                int n = Math.Min(GetFirstPositiveParam(paramBody, 1), _cols - _cursorCol);
                _pendingWrap = false;
                var cells = _screen[_cursorRow].Cells;
                var fill = GetEraseCellLocked();
                for (int c = _cols - 1; c >= _cursorCol + n; c--)
                    cells[c] = cells[c - n];
                for (int c = _cursorCol; c < _cursorCol + n; c++)
                    cells[c] = fill;
                break;
            }

            case 'L': // IL
            {
                int n = Math.Min(GetFirstPositiveParam(paramBody, 1), _rows - _cursorRow);
                _pendingWrap = false;
                for (int r = _rows - 1; r >= _cursorRow + n; r--)
                    _screen[r] = _screen[r - n];
                for (int r = _cursorRow; r < _cursorRow + n; r++)
                    _screen[r] = CreateFilledLineLocked();
                break;
            }

            case 'M': // DL
            {
                int n = Math.Min(GetFirstPositiveParam(paramBody, 1), _rows - _cursorRow);
                _pendingWrap = false;
                for (int r = _cursorRow; r < _rows - n; r++)
                    _screen[r] = _screen[r + n];
                for (int r = _rows - n; r < _rows; r++)
                    _screen[r] = CreateFilledLineLocked();
                break;
            }

            case 'S': // SU
                ScrollUpLocked(GetFirstPositiveParam(paramBody, 1));
                break;

            case 'T': // SD
                ScrollDownLocked(GetFirstPositiveParam(paramBody, 1));
                break;

            case 's':
                SaveCursorLocked();
                break;

            case 'u':
                RestoreCursorLocked();
                break;
        }
    }

    private void ExecuteDecPrivateModeLocked(string paramBody, bool set)
    {
        var modes = ParseIntParams(paramBody);
        for (int i = 0; i < modes.Length; i++)
        {
            switch (modes[i])
            {
                case 7:
                    _autoWrap = set;
                    break;
                case 25:
                    _cursorVisible = set;
                    break;
                case 47:
                case 1047:
                case 1049:
                    if (set && !_alternateScreenActive)
                    {
                        var cloned = new InternalLine[_rows];
                        for (int r = 0; r < _rows; r++) cloned[r] = _screen[r].Clone();
                        _savedPrimaryScreen = new SavedScreenState(cloned, _cursorCol, _cursorRow, _pendingWrap, _currentStyle);
                        _screen = AllocateScreen(_cols, _rows);
                        _cursorCol = 0;
                        _cursorRow = 0;
                        _pendingWrap = false;
                        _alternateScreenActive = true;
                    }
                    else if (!set && _alternateScreenActive)
                    {
                        if (_savedPrimaryScreen is not null)
                        {
                            _screen = AllocateScreen(_cols, _rows);
                            int copyRows = Math.Min(_rows, _savedPrimaryScreen.Screen.Length);
                            for (int r = 0; r < copyRows; r++)
                            {
                                var line = _savedPrimaryScreen.Screen[r].Clone();
                                line.Resize(_cols);
                                _screen[r] = line;
                            }
                            _cursorCol = Math.Clamp(_savedPrimaryScreen.CursorCol, 0, _cols - 1);
                            _cursorRow = Math.Clamp(_savedPrimaryScreen.CursorRow, 0, _rows - 1);
                            _pendingWrap = _savedPrimaryScreen.PendingWrap;
                            _currentStyle = _savedPrimaryScreen.Style;
                            _savedPrimaryScreen = null;
                        }
                        _alternateScreenActive = false;
                    }
                    break;
            }
        }
    }

    private void ApplySgrLocked(string paramBody)
    {
        if (string.IsNullOrEmpty(paramBody))
        {
            _currentStyle = VtCellStyle.Default;
            return;
        }

        // Normalize colon-delimited subparameters (e.g. 38:2:r:g:b or 38:2::r:g:b) while handling standard semicolons
        var tokens = paramBody.Split(';');
        var attrs = _currentStyle.Attributes;
        var fg = _currentStyle.Foreground;
        var bg = _currentStyle.Background;

        for (int i = 0; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            if (tok.Contains(':', StringComparison.Ordinal))
            {
                ApplyColonSgrToken(tok, ref fg, ref bg);
                continue;
            }

            int code = string.IsNullOrEmpty(tok) ? 0 : ParseNonNegativeInt(tok);
            switch (code)
            {
                case 0:
                    attrs = VtCellAttributes.None;
                    fg = VtColor.Default;
                    bg = VtColor.Default;
                    break;
                case 1: attrs |= VtCellAttributes.Bold; break;
                case 2: attrs |= VtCellAttributes.Dim; break;
                case 3: attrs |= VtCellAttributes.Italic; break;
                case 4: attrs |= VtCellAttributes.Underline; break;
                case 5:
                case 6: attrs |= VtCellAttributes.Blink; break;
                case 7: attrs |= VtCellAttributes.Inverse; break;
                case 8: attrs |= VtCellAttributes.Hidden; break;
                case 9: attrs |= VtCellAttributes.Strikethrough; break;

                case 21:
                case 22: attrs &= ~(VtCellAttributes.Bold | VtCellAttributes.Dim); break;
                case 23: attrs &= ~VtCellAttributes.Italic; break;
                case 24: attrs &= ~VtCellAttributes.Underline; break;
                case 25: attrs &= ~VtCellAttributes.Blink; break;
                case 27: attrs &= ~VtCellAttributes.Inverse; break;
                case 28: attrs &= ~VtCellAttributes.Hidden; break;
                case 29: attrs &= ~VtCellAttributes.Strikethrough; break;

                case >= 30 and <= 37:
                    fg = VtColor.FromAnsi16((byte)(code - 30));
                    break;
                case 38:
                    i = ParseExtendedColor(tokens, i, ref fg);
                    break;
                case 39:
                    fg = VtColor.Default;
                    break;

                case >= 40 and <= 47:
                    bg = VtColor.FromAnsi16((byte)(code - 40));
                    break;
                case 48:
                    i = ParseExtendedColor(tokens, i, ref bg);
                    break;
                case 49:
                    bg = VtColor.Default;
                    break;

                case >= 90 and <= 97:
                    fg = VtColor.FromAnsi16((byte)(8 + (code - 90)));
                    break;
                case >= 100 and <= 107:
                    bg = VtColor.FromAnsi16((byte)(8 + (code - 100)));
                    break;
            }
        }

        _currentStyle = new VtCellStyle(attrs, fg, bg);
    }

    private static int ParseExtendedColor(string[] tokens, int idx, ref VtColor target)
    {
        if (idx + 1 >= tokens.Length) return idx;
        int mode = ParseNonNegativeInt(tokens[idx + 1]);
        if (mode == 5 && idx + 2 < tokens.Length)
        {
            byte colorIndex = (byte)Math.Clamp(ParseNonNegativeInt(tokens[idx + 2]), 0, 255);
            target = VtColor.FromIndexed256(colorIndex);
            return idx + 2;
        }
        if (mode == 2 && idx + 4 < tokens.Length)
        {
            byte r = (byte)Math.Clamp(ParseNonNegativeInt(tokens[idx + 2]), 0, 255);
            byte g = (byte)Math.Clamp(ParseNonNegativeInt(tokens[idx + 3]), 0, 255);
            byte b = (byte)Math.Clamp(ParseNonNegativeInt(tokens[idx + 4]), 0, 255);
            target = VtColor.FromRgb(r, g, b);
            return idx + 4;
        }
        return idx;
    }

    private static void ApplyColonSgrToken(string token, ref VtColor fg, ref VtColor bg)
    {
        var sub = token.Split(':');
        if (sub.Length < 3) return;
        int head = ParseNonNegativeInt(sub[0]);
        if (head is not (38 or 48)) return;
        int mode = ParseNonNegativeInt(sub[1]);
        VtColor? parsed = null;

        if (mode == 5 && sub.Length >= 3)
        {
            parsed = VtColor.FromIndexed256((byte)Math.Clamp(ParseNonNegativeInt(sub[2]), 0, 255));
        }
        else if (mode == 2)
        {
            // Both 38:2:r:g:b (5 parts) and ISO 8613-6 38:2:cs:r:g:b (6 parts)
            int rgbOffset = sub.Length >= 6 ? 3 : 2;
            if (sub.Length >= rgbOffset + 3)
            {
                byte r = (byte)Math.Clamp(ParseNonNegativeInt(sub[rgbOffset]), 0, 255);
                byte g = (byte)Math.Clamp(ParseNonNegativeInt(sub[rgbOffset + 1]), 0, 255);
                byte b = (byte)Math.Clamp(ParseNonNegativeInt(sub[rgbOffset + 2]), 0, 255);
                parsed = VtColor.FromRgb(r, g, b);
            }
        }

        if (parsed.HasValue)
        {
            if (head == 38) fg = parsed.Value;
            else bg = parsed.Value;
        }
    }

    private void EraseInDisplayLocked(int mode)
    {
        _pendingWrap = false;
        var fill = GetEraseCellLocked();
        switch (mode)
        {
            case 0: // Cursor to end of screen
                _screen[_cursorRow].ClearRange(_cursorCol, _cols, fill);
                for (int r = _cursorRow + 1; r < _rows; r++)
                    _screen[r].Clear(fill);
                break;
            case 1: // Start of screen to cursor inclusive
                for (int r = 0; r < _cursorRow; r++)
                    _screen[r].Clear(fill);
                _screen[_cursorRow].ClearRange(0, _cursorCol + 1, fill);
                break;
            case 2: // Entire screen
                for (int r = 0; r < _rows; r++)
                    _screen[r].Clear(fill);
                break;
            case 3: // Scrollback history
                _scrollbackHead = 0;
                _scrollbackCount = 0;
                break;
        }
    }

    private void EraseInLineLocked(int mode)
    {
        _pendingWrap = false;
        var fill = GetEraseCellLocked();
        switch (mode)
        {
            case 0:
                _screen[_cursorRow].ClearRange(_cursorCol, _cols, fill);
                break;
            case 1:
                _screen[_cursorRow].ClearRange(0, _cursorCol + 1, fill);
                break;
            case 2:
                _screen[_cursorRow].Clear(fill);
                break;
        }
    }

    private void LineFeedLocked()
    {
        _pendingWrap = false;
        if (_cursorRow >= _rows - 1)
            ScrollUpLocked(1);
        else
            _cursorRow++;
    }

    private void ScrollUpLocked(int lines)
    {
        int count = Math.Clamp(lines, 1, _rows);
        for (int i = 0; i < count; i++)
        {
            if (!_alternateScreenActive)
                PushScrollbackLocked(_screen[i]);
        }

        for (int r = 0; r < _rows - count; r++)
            _screen[r] = _screen[r + count];
        for (int r = _rows - count; r < _rows; r++)
            _screen[r] = CreateFilledLineLocked();
    }

    private void ScrollDownLocked(int lines)
    {
        int count = Math.Clamp(lines, 1, _rows);
        for (int r = _rows - 1; r >= count; r--)
            _screen[r] = _screen[r - count];
        for (int r = 0; r < count; r++)
            _screen[r] = CreateFilledLineLocked();
    }

    private void PushScrollbackLocked(InternalLine line)
    {
        if (MaxScrollbackLines <= 0) return;
        var snapshotCopy = line.Clone();
        if (_scrollbackCount < MaxScrollbackLines)
        {
            int idx = (_scrollbackHead + _scrollbackCount) % MaxScrollbackLines;
            _scrollbackRing[idx] = snapshotCopy;
            _scrollbackCount++;
        }
        else
        {
            _scrollbackRing[_scrollbackHead] = snapshotCopy;
            _scrollbackHead = (_scrollbackHead + 1) % MaxScrollbackLines;
        }
    }

    private void SaveCursorLocked()
    {
        _savedCursorCol = _cursorCol;
        _savedCursorRow = _cursorRow;
        _savedPendingWrap = _pendingWrap;
        _savedCursorStyle = _currentStyle;
    }

    private void RestoreCursorLocked()
    {
        _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
        _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
        _pendingWrap = _savedPendingWrap;
        _currentStyle = _savedCursorStyle;
    }

    private VtCell GetEraseCellLocked()
        => _currentStyle.Background.Kind == VtColorKind.Default
            ? VtCell.Blank
            : new VtCell(' ', new VtCellStyle(VtCellAttributes.None, VtColor.Default, _currentStyle.Background));

    private InternalLine CreateFilledLineLocked()
    {
        var line = new InternalLine(_cols);
        var fill = GetEraseCellLocked();
        if (fill != VtCell.Blank)
            line.Clear(fill);
        return line;
    }

    private static InternalLine[] AllocateScreen(int cols, int rows)
    {
        var screen = new InternalLine[rows];
        for (int r = 0; r < rows; r++)
            screen[r] = new InternalLine(cols);
        return screen;
    }

    private static int[] ParseIntParams(string paramBody)
    {
        if (string.IsNullOrEmpty(paramBody)) return Array.Empty<int>();
        var parts = paramBody.Split(';');
        var values = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            values[i] = ParseNonNegativeInt(parts[i]);
        return values;
    }

    private static int GetFirstPositiveParam(string paramBody, int defaultValue)
    {
        if (string.IsNullOrEmpty(paramBody)) return defaultValue;
        int sep = paramBody.IndexOf(';');
        string first = sep >= 0 ? paramBody[..sep] : paramBody;
        int v = ParseNonNegativeInt(first);
        return v > 0 ? v : defaultValue;
    }

    private static int ParseNonNegativeInt(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        int acc = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is < '0' or > '9') break;
            acc = Math.Min(1_000_000, acc * 10 + (c - '0'));
        }
        return acc;
    }
}
