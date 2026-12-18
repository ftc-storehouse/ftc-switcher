using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FtcSwitcher.Remote;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher;

internal sealed record MobilePtyOutputEvent(string PtyId, string Data, long Seq, DateTime TimestampUtc);
internal sealed record MobilePtyExitEvent(string PtyId, int ExitCode, DateTime TimestampUtc);
internal sealed record MobilePtySummary(string PtyId, string Title, string Shell, string WorkingDir, int Cols, int Rows, bool IsAlive, int Pid, DateTime CreatedUtc);
internal sealed record MobileApprovalDetectedEvent(string PtyId, string Snippet, DateTime TimestampUtc);

/// <summary>
/// Windows native ConPTY (CreatePseudoConsole) interactive terminal manager.
/// Supports full VT100/ANSI output, interactive y/N, arrow keys, Tab, Ctrl+C, dynamic resize, and approval detection.
/// Zero idle RAM/CPU when no ConPTY session is open.
/// </summary>
internal sealed class MobileConPtyService : IDisposable
{
    private const uint PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int STARTF_USESTDHANDLES = 0x00000100;
    private const int MaxScrollbackChars = 65536;

    private static readonly Regex ApprovalPromptRx = new(
        @"(\[y/N\]|\[Y/n\]|\(y/n\)|\(Y/n\)|\(y/N\)|Do you want to proceed|Allow (once|always|this)|Approve (this|command|tool)|Press Enter to continue|是否继续|确认执行)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ConcurrentDictionary<string, PtySession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event EventHandler<MobilePtyOutputEvent>? OutputReceived;
    public event EventHandler<MobilePtyExitEvent>? SessionExited;
    public event EventHandler<MobileApprovalDetectedEvent>? ApprovalPromptDetected;

    public int ActiveCount => _sessions.Values.Count(s => s.IsAlive);

    public IReadOnlyList<MobilePtySummary> ListSessions() =>
        _sessions.Values.OrderByDescending(s => s.CreatedUtc).Select(s => s.ToSummary()).ToList();

    public (bool Success, string Message, MobilePtySummary? Summary, string Scrollback) OpenSession(
        string? workingDir = null,
        string? shellOverride = null,
        int cols = 100,
        int rows = 30,
        string? title = null)
    {
        if (_disposed) return (false, "ConPTY 服务已释放。", null, "");
        if (_sessions.Count >= 8)
        {
            foreach (var dead in _sessions.Values.Where(s => !s.IsAlive).ToList())
                if (_sessions.TryRemove(dead.PtyId, out var removed)) removed.Dispose();
            if (_sessions.Count >= 8) return (false, "同时打开的终端数量已达上限 (8)。", null, "");
        }

        var wd = !string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir.Trim())
            ? Path.GetFullPath(workingDir.Trim())
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shell = ResolveShellCommand(shellOverride);
        cols = Math.Clamp(cols, 20, 240);
        rows = Math.Clamp(rows, 8, 100);
        var ptyId = "pty-" + Guid.NewGuid().ToString("N")[..8];
        var label = string.IsNullOrWhiteSpace(title) ? $"{Path.GetFileName(shell)} · {Path.GetFileName(wd)}" : title.Trim();

        try
        {
            var sess = PtySession.Start(ptyId, label, shell, wd, (short)cols, (short)rows, OnPtyOutput, OnPtyExit);
            _sessions[ptyId] = sess;
            return (true, $"已打开 ConPTY 终端 ({Path.GetFileName(shell)})。", sess.ToSummary(), "");
        }
        catch (Exception ex)
        {
            return (false, $"启动 ConPTY 失败：{ex.Message}", null, "");
        }
    }

    public bool WriteInput(string ptyId, string data)
    {
        if (string.IsNullOrEmpty(data) || !_sessions.TryGetValue(ptyId, out var sess)) return false;
        return sess.WriteInput(data);
    }

    public bool Resize(string ptyId, int cols, int rows)
    {
        if (!_sessions.TryGetValue(ptyId, out var sess)) return false;
        return sess.Resize((short)Math.Clamp(cols, 20, 240), (short)Math.Clamp(rows, 8, 100));
    }

    public string GetScrollback(string ptyId) =>
        _sessions.TryGetValue(ptyId, out var sess) ? sess.GetScrollback() : string.Empty;

    public bool TryCaptureScreenSnapshot(string ptyId, out VtScreenSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(ptyId) || !_sessions.TryGetValue(ptyId, out var sess))
            return false;
        return sess.TryCaptureScreenSnapshot(out snapshot);
    }

    public bool TryCaptureAnsiSnapshot(string ptyId, out string ansiFrame, out long stateEpoch, out int cols, out int rows)
    {
        ansiFrame = string.Empty;
        stateEpoch = 0;
        cols = 0;
        rows = 0;
        if (!TryCaptureScreenSnapshot(ptyId, out var snapshot) || snapshot is null)
            return false;
        ansiFrame = snapshot.ToAnsiFrame(includeScrollback: true);
        stateEpoch = snapshot.StateEpoch;
        cols = snapshot.Cols;
        rows = snapshot.Rows;
        return true;
    }

    public bool CloseSession(string ptyId)
    {
        if (!_sessions.TryRemove(ptyId, out var sess)) return false;
        sess.Dispose();
        return true;
    }

    public void CloseAll()
    {
        foreach (var kv in _sessions) kv.Value.Dispose();
        _sessions.Clear();
    }

    private void OnPtyOutput(PtySession sess, string chunk, long seq)
    {
        OutputReceived?.Invoke(this, new MobilePtyOutputEvent(sess.PtyId, chunk, seq, DateTime.UtcNow));

        // Debounced interactive confirmation detection (at most once per 4s per PTY)
        var plain = StripAnsi(chunk);
        if (ApprovalPromptRx.IsMatch(plain))
        {
            var now = Environment.TickCount64;
            if (now - sess.LastApprovalDetectTicks > 4000)
            {
                sess.LastApprovalDetectTicks = now;
                var snippet = plain.Trim();
                if (snippet.Length > 240) snippet = snippet[^240..];
                ApprovalPromptDetected?.Invoke(this, new MobileApprovalDetectedEvent(sess.PtyId, snippet, DateTime.UtcNow));
            }
        }
    }

    private void OnPtyExit(PtySession sess, int exitCode)
    {
        SessionExited?.Invoke(this, new MobilePtyExitEvent(sess.PtyId, exitCode, DateTime.UtcNow));
    }

    public static string ResolveShellCommand(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var r = requested.Trim().ToLowerInvariant();
            if (r is "cmd" or "cmd.exe") return Path.Combine(Environment.SystemDirectory, "cmd.exe");
            if (r is "powershell" or "powershell.exe") return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (r is "pwsh" or "pwsh.exe")
            {
                var p = FindInPath("pwsh.exe");
                if (p is not null) return p;
            }
            if (File.Exists(requested.Trim())) return requested.Trim();
        }
        var pwsh = FindInPath("pwsh.exe");
        if (pwsh is not null) return pwsh;
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return File.Exists(ps) ? ps : Path.Combine(Environment.SystemDirectory, "cmd.exe");
    }

    private static string? FindInPath(string exe)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cand = Path.Combine(dir.Trim(), exe);
                if (File.Exists(cand)) return cand;
            }
            catch { }
        }
        return null;
    }

    private static string StripAnsi(string s)
        => Regex.Replace(s, @"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)", string.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAll();
    }

    // ==================== Native ConPTY Session ====================

    private sealed class PtySession : IDisposable
    {
        private readonly object _lock = new();
        private readonly StringBuilder _scrollback = new();
        private readonly CancellationTokenSource _cts = new();

        private VtScreenSnapshotEngine? _vtEngine;
        private IntPtr _hPc;
        private IntPtr _hProcess;
        private IntPtr _hThread;
        private FileStream? _writer;
        private FileStream? _reader;
        private long _seq;
        private bool _disposed;
        private volatile bool _alive = true;

        public string PtyId { get; }
        public string Title { get; }
        public string Shell { get; }
        public string WorkingDir { get; }
        public short Cols { get; private set; }
        public short Rows { get; private set; }
        public int Pid { get; }
        public DateTime CreatedUtc { get; } = DateTime.UtcNow;
        public bool IsAlive => _alive && !_disposed;
        public long LastApprovalDetectTicks;

        private PtySession(string ptyId, string title, string shell, string workingDir, short cols, short rows,
            int pid, IntPtr hPc, IntPtr hProcess, IntPtr hThread, FileStream writer, FileStream reader)
        {
            PtyId = ptyId;
            Title = title;
            Shell = shell;
            WorkingDir = workingDir;
            Cols = cols;
            Rows = rows;
            Pid = pid;
            _hPc = hPc;
            _hProcess = hProcess;
            _hThread = hThread;
            _writer = writer;
            _reader = reader;
            _vtEngine = new VtScreenSnapshotEngine(cols, rows);
        }

        public static PtySession Start(
            string ptyId, string title, string shellPath, string workingDir, short cols, short rows,
            Action<PtySession, string, long> onOutput, Action<PtySession, int> onExit)
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = false };
            if (!CreatePipe(out var inRead, out var inWrite, ref sa, 0))
                throw new InvalidOperationException($"CreatePipe(in) 失败 (Win32={Marshal.GetLastWin32Error()})");
            if (!CreatePipe(out var outRead, out var outWrite, ref sa, 0))
            {
                CloseHandle(inRead); CloseHandle(inWrite);
                throw new InvalidOperationException($"CreatePipe(out) 失败 (Win32={Marshal.GetLastWin32Error()})");
            }

            var hr = CreatePseudoConsole(new COORD { X = cols, Y = rows }, inRead, outWrite, 0, out var hPc);
            if (hr != 0)
            {
                CloseHandle(inRead); CloseHandle(inWrite); CloseHandle(outRead); CloseHandle(outWrite);
                throw new InvalidOperationException($"CreatePseudoConsole 失败 (HRESULT=0x{hr:X8})");
            }

            // ConPTY duplicates the pipe ends internally; close our copy of child ends immediately
            CloseHandle(inRead);
            CloseHandle(outWrite);

            IntPtr attrList = IntPtr.Zero;
            try
            {
                var lpSize = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
                attrList = Marshal.AllocHGlobal(lpSize);
                if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref lpSize))
                    throw new InvalidOperationException($"InitializeProcThreadAttributeList 失败 (Win32={Marshal.GetLastWin32Error()})");

                if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hPc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    throw new InvalidOperationException($"UpdateProcThreadAttribute 失败 (Win32={Marshal.GetLastWin32Error()})");

                var si = new STARTUPINFOEXW();
                si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEXW>();
                si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
                si.lpAttributeList = attrList;

                var cmdLine = BuildShellCommandLine(shellPath);
                var ok = CreateProcessW(
                    null,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                    IntPtr.Zero,
                    workingDir,
                    ref si,
                    out var pi);

                if (!ok)
                {
                    var err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException($"CreateProcessW 启动终端失败 (Win32={err})");
                }

                var writer = new FileStream(new SafeFileHandle(inWrite, ownsHandle: true), FileAccess.Write, 4096, isAsync: false);
                var reader = new FileStream(new SafeFileHandle(outRead, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);

                var sess = new PtySession(ptyId, title, shellPath, workingDir, cols, rows, pi.dwProcessId, hPc, pi.hProcess, pi.hThread, writer, reader);
                sess.BeginReadLoop(onOutput, onExit);
                return sess;
            }
            catch
            {
                ClosePseudoConsole(hPc);
                CloseHandle(inWrite);
                CloseHandle(outRead);
                throw;
            }
            finally
            {
                if (attrList != IntPtr.Zero)
                {
                    DeleteProcThreadAttributeList(attrList);
                    Marshal.FreeHGlobal(attrList);
                }
            }
        }

        private static string BuildShellCommandLine(string shellPath)
        {
            var name = Path.GetFileName(shellPath).ToLowerInvariant();
            if (name is "pwsh.exe" or "powershell.exe")
                return $"\"{shellPath}\" -NoLogo";
            if (name == "cmd.exe")
                return $"\"{shellPath}\" /K chcp 65001 >nul";
            return $"\"{shellPath}\"";
        }

        private void BeginReadLoop(Action<PtySession, string, long> onOutput, Action<PtySession, int> onExit)
        {
            _ = Task.Run(() =>
            {
                var buf = new byte[4096];
                var decoder = Encoding.UTF8.GetDecoder();
                var chars = new char[4096];
                try
                {
                    while (!_cts.IsCancellationRequested && _reader is not null)
                    {
                        var read = _reader.Read(buf, 0, buf.Length);
                        if (read <= 0) break;
                        var charCount = decoder.GetChars(buf, 0, read, chars, 0, flush: false);
                        if (charCount <= 0) continue;
                        var text = new string(chars, 0, charCount);
                        long seq;
                        lock (_lock)
                        {
                            _scrollback.Append(text);
                            if (_scrollback.Length > MaxScrollbackChars)
                                _scrollback.Remove(0, _scrollback.Length - MaxScrollbackChars);
                            _vtEngine?.Feed(text);
                            seq = ++_seq;
                        }
                        onOutput(this, text, seq);
                    }
                }
                catch { }
                finally
                {
                    _alive = false;
                    int exitCode = 0;
                    if (_hProcess != IntPtr.Zero)
                    {
                        WaitForSingleObject(_hProcess, 500);
                        GetExitCodeProcess(_hProcess, out exitCode);
                    }
                    onExit(this, exitCode);
                }
            }, CancellationToken.None);
        }

        public bool WriteInput(string data)
        {
            lock (_lock)
            {
                if (_disposed || !_alive || _writer is null) return false;
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(data);
                    _writer.Write(bytes, 0, bytes.Length);
                    _writer.Flush();
                    return true;
                }
                catch { return false; }
            }
        }

        public bool Resize(short cols, short rows)
        {
            lock (_lock)
            {
                if (_disposed || !_alive || _hPc == IntPtr.Zero) return false;
                var hr = ResizePseudoConsole(_hPc, new COORD { X = cols, Y = rows });
                if (hr == 0)
                {
                    Cols = cols;
                    Rows = rows;
                    _vtEngine?.Resize(cols, rows);
                    return true;
                }
                return false;
            }
        }

        public string GetScrollback()
        {
            lock (_lock) return _scrollback.ToString();
        }

        public bool TryCaptureScreenSnapshot(out VtScreenSnapshot? snapshot)
        {
            lock (_lock)
            {
                if (_disposed || _vtEngine is null)
                {
                    snapshot = null;
                    return false;
                }
                snapshot = _vtEngine.ExportSnapshot();
                return true;
            }
        }

        public MobilePtySummary ToSummary() => new(PtyId, Title, Path.GetFileName(Shell), WorkingDir, Cols, Rows, IsAlive, Pid, CreatedUtc);

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _alive = false;
                try { _cts.Cancel(); } catch { }
                try { _writer?.Dispose(); } catch { }
                try { _reader?.Dispose(); } catch { }
                _writer = null;
                _reader = null;
                _vtEngine = null;
                _scrollback.Clear();
                if (_hPc != IntPtr.Zero)
                {
                    try { ClosePseudoConsole(_hPc); } catch { }
                    _hPc = IntPtr.Zero;
                }
                if (_hProcess != IntPtr.Zero)
                {
                    try { TerminateProcess(_hProcess, 0); } catch { }
                    try { CloseHandle(_hProcess); } catch { }
                    _hProcess = IntPtr.Zero;
                }
                if (_hThread != IntPtr.Zero)
                {
                    try { CloseHandle(_hThread); } catch { }
                    _hThread = IntPtr.Zero;
                }
                _cts.Dispose();
            }
        }
    }

    // ==================== Win32 ConPTY P/Invoke ====================

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X; public short Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEXW
    {
        public STARTUPINFOW StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEXW lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out int lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
