using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace FtcSwitcher;

internal sealed record AntigravityDesktopOutcome(
    bool Success,
    bool WasRunning,
    bool HotSwitched,
    bool Restarted,
    string Message,
    bool CredentialsApplied = true);

/// <summary>
/// Tracks Antigravity desktop windows (Antigravity 2.0+ Electron app and Antigravity IDE)
/// for 144Hz title-bar capsule attachment, and performs Cockpit-style clean switch lifecycle:
/// close default-profile Antigravity processes (preserving isolated multi-instance windows),
/// write credentials with zero shutdown-flush contention, and relaunch.
/// </summary>
internal static class AntigravityDesktopController
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint GaRoot = 2;
    private const uint GwOwner = 4;
    private const int DwmwaCaptionButtonBounds = 5;
    private const int DwmwaExtendedFrameBounds = 9;
    private const uint WmClose = 0x0010;

    private static readonly ConcurrentDictionary<uint, (long CachedTick, bool IsUi, string? ExePath)> ProcessCache = new();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out NativeRect pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess,
        IntPtr lpBaseAddress,
        [Out] byte[] lpBuffer,
        IntPtr dwSize,
        out IntPtr lpNumberOfBytesRead);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr Reserved3;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint DwSize;
        public uint CntUsage;
        public uint Th32ProcessID;
        public IntPtr Th32DefaultHeapID;
        public uint Th32ModuleID;
        public uint CntThreads;
        public uint Th32ParentProcessID;
        public int PcPriClassBase;
        public uint DwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzExeFile;
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
    }

    public static bool TryGetForegroundOrRetainedAntigravityWindow(
        IntPtr retainedHandle,
        out CodexHostWindow hostWindow)
    {
        hostWindow = null!;
        var fg = GetAncestor(GetForegroundWindow(), GaRoot);
        if (fg == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == 0)
        {
            return false;
        }

        if (fgPid == (uint)Environment.ProcessId && retainedHandle != IntPtr.Zero)
        {
            if (TryReadAntigravityWindow(retainedHandle, out hostWindow))
            {
                return true;
            }
        }

        if (!IsAntigravityUiProcessCached(fgPid))
        {
            return false;
        }

        if (TryReadAntigravityWindow(fg, out hostWindow))
        {
            return true;
        }

        var bestHandle = FindBestAntigravityMainWindow(fgPid);
        return bestHandle != IntPtr.Zero && TryReadAntigravityWindow(bestHandle, out hostWindow);
    }

    public static bool IsAntigravityRunning() => GetDefaultProfileAntigravityUiProcessIds().Count > 0;

    public static string DetectClientLabel()
    {
        foreach (var pid in GetDefaultProfileAntigravityUiProcessIds())
        {
            var path = TryGetProcessImagePath(pid);
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path.Contains("Antigravity IDE", StringComparison.OrdinalIgnoreCase)
                    || path.Contains("antigravity-ide", StringComparison.OrdinalIgnoreCase)
                    ? "Antigravity IDE"
                    : "反重力 2.0";
            }
        }

        return FindInstalledExecutablePath() is { } installed
            && installed.Contains("IDE", StringComparison.OrdinalIgnoreCase)
            ? "Antigravity IDE"
            : "反重力客户端";
    }

    public static string? FindInstalledExecutablePath()
    {
        // Prefer currently running default-profile instance's exact executable path first.
        foreach (var pid in GetDefaultProfileAntigravityUiProcessIds())
        {
            var runningPath = TryGetProcessImagePath(pid);
            if (!string.IsNullOrWhiteSpace(runningPath) && File.Exists(runningPath))
            {
                return runningPath;
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var candidate in new[]
        {
            Path.Combine(localAppData, "Programs", "antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "Programs", "Antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "Programs", "Antigravity IDE", "Antigravity.exe"),
            Path.Combine(localAppData, "Antigravity", "Antigravity.exe"),
            Path.Combine(programFiles, "Antigravity", "Antigravity.exe"),
            Path.Combine(programFiles, "Antigravity IDE", "Antigravity.exe")
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Applies account credentials and refreshes the default-profile Antigravity client
    /// using Cockpit Tools's reliable switch order:
    /// 1) Close running default-profile Antigravity processes (leaving isolated multi-instance windows untouched)
    ///    and wait for both Antigravity.exe and descendant language_server.exe to fully exit.
    /// 2) Write credentials atomically with zero shutdown-flush contention.
    /// 3) Relaunch Antigravity.exe so the UI and language_server boot directly into the new account.
    /// </summary>
    public static async Task<AntigravityDesktopOutcome> ApplyAndRefreshClientAsync(
        bool preferHotSwitch,
        bool restartWhenRunning,
        bool launchWhenNotRunning,
        Func<bool> applyCredentialsAction)
    {
        ProcessCache.Clear();
        var uiPids = GetDefaultProfileAntigravityUiProcessIds();
        var wasRunning = uiPids.Count > 0;
        var capturedExe = FindInstalledExecutablePath();
        // Match Cockpit process_antigravity_restart.rs (+ Windows .lnk fallback):
        // capture loopback CDP / debug switches (e.g. --remote-debugging-port=0 used by UI plugins like Obsidian Prism)
        // BEFORE closing Antigravity so relaunching never strips user/plugin launch arguments.
        var preservedArgs = CaptureRestartLaunchArguments(uiPids, capturedExe);

        if (!wasRunning)
        {
            var applied = applyCredentialsAction();
            if (!applied)
            {
                return new AntigravityDesktopOutcome(
                    Success: false,
                    WasRunning: false,
                    HotSwitched: false,
                    Restarted: false,
                    Message: "写入反重力凭据失败。",
                    CredentialsApplied: false);
            }

            if (!launchWhenNotRunning)
            {
                return new AntigravityDesktopOutcome(
                    Success: true,
                    WasRunning: false,
                    HotSwitched: false,
                    Restarted: false,
                    Message: "反重力客户端未运行，打开后即可生效。");
            }

            if (TryLaunchAntigravity(capturedExe, preservedArgs, out var launchErr))
            {
                return new AntigravityDesktopOutcome(true, false, false, true, "已启动反重力客户端。");
            }

            return new AntigravityDesktopOutcome(false, false, false, false, $"凭据已同步，但启动反重力客户端失败：{launchErr}", CredentialsApplied: true);
        }

        if (!restartWhenRunning)
        {
            var applied = applyCredentialsAction();
            return new AntigravityDesktopOutcome(
                Success: applied,
                WasRunning: true,
                HotSwitched: false,
                Restarted: false,
                Message: applied ? "已同步反重力凭据，请手动重启反重力客户端生效。" : "写入反重力凭据失败。",
                CredentialsApplied: applied);
        }

        // Optional legacy hot-switch ONLY when caller explicitly asks for it (default is false, matching Cockpit).
        if (preferHotSwitch)
        {
            if (!applyCredentialsAction())
            {
                return new AntigravityDesktopOutcome(false, true, false, false, "写入反重力凭据失败。", CredentialsApplied: false);
            }

            var lsPids = FindDescendantLanguageServerPids(uiPids);
            if (lsPids.Count > 0)
            {
                var killed = new HashSet<uint>();
                foreach (var lsPid in lsPids)
                {
                    try
                    {
                        using var p = Process.GetProcessById((int)lsPid);
                        p.Kill(entireProcessTree: false);
                        killed.Add(lsPid);
                    }
                    catch
                    {
                    }
                }

                if (killed.Count > 0)
                {
                    await Task.Delay(120).ConfigureAwait(false);
                    applyCredentialsAction();

                    var respawnDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
                    while (DateTime.UtcNow < respawnDeadline)
                    {
                        await Task.Delay(250).ConfigureAwait(false);
                        var currentLs = FindDescendantLanguageServerPids(GetDefaultProfileAntigravityUiProcessIds());
                        if (currentLs.Any(pid => !killed.Contains(pid)))
                        {
                            return new AntigravityDesktopOutcome(
                                Success: true,
                                WasRunning: true,
                                HotSwitched: true,
                                Restarted: false,
                                Message: "已热重启反重力后台服务。");
                        }
                    }
                }
            }
        }

        // Cockpit-style clean close -> atomic credential write -> relaunch.
        var initialLsPids = FindDescendantLanguageServerPids(uiPids);
        foreach (var hwnd in FindTopLevelWindowsForProcesses(uiPids))
        {
            PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        var closeDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(3000);
        while (DateTime.UtcNow < closeDeadline
            && (GetDefaultProfileAntigravityUiProcessIds().Count > 0 || AnyProcessAlive(initialLsPids)))
        {
            await Task.Delay(80).ConfigureAwait(false);
        }

        var remainingUi = GetDefaultProfileAntigravityUiProcessIds();
        var remainingLs = FindDescendantLanguageServerPids(remainingUi);
        foreach (var pid in remainingLs.Concat(initialLsPids).Distinct())
        {
            TryKillProcess(pid, entireTree: false);
        }

        foreach (var pid in remainingUi)
        {
            TryKillProcess(pid, entireTree: true);
        }

        var killDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(4000);
        while (DateTime.UtcNow < killDeadline
            && (GetDefaultProfileAntigravityUiProcessIds().Count > 0 || AnyProcessAlive(initialLsPids)))
        {
            await Task.Delay(80).ConfigureAwait(false);
        }

        // Brief settle pause to let Windows release file & credential handles completely.
        await Task.Delay(150).ConfigureAwait(false);

        var credApplied = applyCredentialsAction();

        // Match Cockpit antigravity_shared_switch.rs: always recover the closed desktop client
        // even if credential write reported an error, preserving loopback debug/plugin args on relaunch.
        var relaunched = TryLaunchAntigravity(capturedExe, preservedArgs, out var relaunchErr);
        if (!credApplied)
        {
            return new AntigravityDesktopOutcome(
                Success: false,
                WasRunning: true,
                HotSwitched: false,
                Restarted: relaunched,
                Message: "写入反重力凭据失败。",
                CredentialsApplied: false);
        }

        if (!relaunched)
        {
            return new AntigravityDesktopOutcome(
                Success: false,
                WasRunning: true,
                HotSwitched: false,
                Restarted: false,
                Message: $"凭据已同步，但重启反重力客户端失败：{relaunchErr}",
                CredentialsApplied: true);
        }

        return new AntigravityDesktopOutcome(
            Success: true,
            WasRunning: true,
            HotSwitched: false,
            Restarted: true,
            Message: "已重启反重力客户端。");
    }

    public static async Task<AntigravityDesktopOutcome> RestartOrLaunchManualAsync(bool launchWhenNotRunning)
    {
        return await ApplyAndRefreshClientAsync(
            preferHotSwitch: false,
            restartWhenRunning: true,
            launchWhenNotRunning: launchWhenNotRunning,
            applyCredentialsAction: static () => true).ConfigureAwait(false);
    }

    public static Point CalculateBadgeLocation(
        CodexHostWindow host,
        Size badgeSize,
        SwitcherSettings settings)
    {
        var tempSettings = new SwitcherSettings
        {
            BadgeAnchor = settings.AntigravityBadgeAnchor,
            BadgeOffsetXDip = settings.AntigravityBadgeOffsetXDip,
            BadgeOffsetYDip = settings.AntigravityBadgeOffsetYDip
        };
        return CodexDesktopController.CalculateBadgeLocation(host, badgeSize, tempSettings);
    }

    public static void CaptureDraggedPlacement(
        CodexHostWindow host,
        Point badgeTopLeft,
        Size badgeSize,
        SwitcherSettings settings)
    {
        var tempSettings = new SwitcherSettings
        {
            BadgeAnchor = settings.AntigravityBadgeAnchor,
            BadgeOffsetXDip = settings.AntigravityBadgeOffsetXDip,
            BadgeOffsetYDip = settings.AntigravityBadgeOffsetYDip
        };
        CodexDesktopController.CaptureDraggedPlacement(host, badgeTopLeft, badgeSize, tempSettings);
        settings.AntigravityBadgeAnchor = tempSettings.BadgeAnchor;
        settings.AntigravityBadgeOffsetXDip = tempSettings.BadgeOffsetXDip;
        settings.AntigravityBadgeOffsetYDip = tempSettings.BadgeOffsetYDip;
    }

    internal static string? ExtractUserDataDirFromCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        const string flag = "--user-data-dir";
        var idx = commandLine.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        var pos = idx + flag.Length;
        if (pos >= commandLine.Length)
        {
            return null;
        }

        if (commandLine[pos] == '=')
        {
            pos++;
        }
        else if (char.IsWhiteSpace(commandLine[pos]))
        {
            while (pos < commandLine.Length && char.IsWhiteSpace(commandLine[pos]))
            {
                pos++;
            }
        }
        else
        {
            return null;
        }

        if (pos >= commandLine.Length)
        {
            return null;
        }

        if (commandLine[pos] == '"')
        {
            pos++;
            var endQuote = commandLine.IndexOf('"', pos);
            return endQuote > pos ? commandLine[pos..endQuote].Trim() : commandLine[pos..].Trim();
        }

        var end = pos;
        while (end < commandLine.Length && !char.IsWhiteSpace(commandLine[end]))
        {
            end++;
        }

        return commandLine[pos..end].Trim();
    }

    internal static bool IsDefaultProfileCommandLine(string? commandLine, string? roamingAppDataDir = null)
    {
        var userDataDir = ExtractUserDataDirFromCommandLine(commandLine);
        if (string.IsNullOrWhiteSpace(userDataDir))
        {
            return true;
        }

        try
        {
            var normalized = Path.GetFullPath(userDataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var roaming = roamingAppDataDir ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (var defName in new[] { "Antigravity", "Antigravity IDE", "antigravity-ide", "antigravity_ide" })
            {
                var candidate = Path.GetFullPath(Path.Combine(roaming, defName))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (normalized.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static IReadOnlyList<string> SplitCommandLineArguments(string? commandLine, bool includesExecutable)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return result;
        }

        var i = 0;
        var len = commandLine.Length;
        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(commandLine[i]))
            {
                i++;
            }

            if (i >= len)
            {
                break;
            }

            var sb = new StringBuilder();
            var inQuotes = false;
            while (i < len)
            {
                var c = commandLine[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < len && commandLine[i + 1] == '"')
                    {
                        sb.Append('"');
                        i += 2;
                        continue;
                    }

                    inQuotes = !inQuotes;
                    i++;
                    continue;
                }

                if (!inQuotes && char.IsWhiteSpace(c))
                {
                    break;
                }

                sb.Append(c);
                i++;
            }

            result.Add(sb.ToString());
        }

        if (includesExecutable && result.Count > 0)
        {
            result.RemoveAt(0);
        }

        return result;
    }

    internal static bool IsMainProcessCommandLine(string? commandLine, string? roamingAppDataDir = null)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || !IsDefaultProfileCommandLine(commandLine, roamingAppDataDir))
        {
            return false;
        }

        var args = SplitCommandLineArguments(commandLine, includesExecutable: true);
        foreach (var arg in args)
        {
            if (arg == "--")
            {
                break;
            }

            if (!TryParseSwitch(arg, out var name, out _))
            {
                continue;
            }

            if (name is "type"
                or "utility-sub-type"
                or "node-ipc"
                or "crashpad-handler"
                or "clientprocessid"
                or "ms-enable-electron-run-as-node"
                or "import")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Extracts safe loopback CDP / debugging switches (such as `--remote-debugging-port=0`
    /// used by UI plugins like Obsidian Prism) following Cockpit's `process_antigravity_restart.rs`.
    /// </summary>
    internal static IReadOnlyList<string> ExtractSafeRestartDebugArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return [];
        }

        var end = args.Count;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--")
            {
                end = i;
                break;
            }
        }

        // Skip Cockpit's temporary Composer launch pair (`--remote-debugging-address=127.0.0.1 --remote-debugging-port=...`).
        for (var i = 0; i + 1 < end; i++)
        {
            if (string.Equals(args[i], "--remote-debugging-address=127.0.0.1", StringComparison.OrdinalIgnoreCase)
                && args[i + 1].StartsWith("--remote-debugging-port=", StringComparison.OrdinalIgnoreCase))
            {
                return [];
            }
        }

        ushort? port = null;
        string? address = null;
        for (var i = 0; i < end; i++)
        {
            if (!TryParseSwitch(args[i], out var name, out var value))
            {
                continue;
            }

            switch (name)
            {
                case "remote-debugging-pipe":
                    return [];
                case "remote-debugging-port":
                    if (value is null && i + 1 < end && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        value = args[++i];
                    }

                    if (string.IsNullOrEmpty(value)
                        || !value.All(char.IsAsciiDigit)
                        || !ushort.TryParse(value, out var parsedPort)
                        || port.HasValue)
                    {
                        return [];
                    }

                    port = parsedPort;
                    break;
                case "remote-debugging-address":
                    if (value is null && i + 1 < end && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        value = args[++i];
                    }

                    if (string.IsNullOrEmpty(value) || !IsLoopbackDebugAddress(value) || address is not null)
                    {
                        return [];
                    }

                    address = value;
                    break;
            }
        }

        if (!port.HasValue)
        {
            return [];
        }

        return address is null
            ? [$"--remote-debugging-port={port.Value}"]
            : [$"--remote-debugging-port={port.Value}", $"--remote-debugging-address={address}"];
    }

    internal static IReadOnlyList<string> ReadShortcutRestartDebugArgs(
        string? expectedExePath,
        IEnumerable<string>? shortcutPathsOverride = null)
    {
        if (string.IsNullOrWhiteSpace(expectedExePath))
        {
            return [];
        }

        string normalizedExpected;
        try
        {
            normalizedExpected = Path.GetFullPath(expectedExePath);
        }
        catch
        {
            return [];
        }

        var candidates = shortcutPathsOverride ?? GetDefaultAntigravityShortcutPaths();
        foreach (var lnkPath in candidates)
        {
            if (string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
            {
                continue;
            }

            if (!TryReadWindowsShortcut(lnkPath, out var targetPath, out var rawArgs)
                || string.IsNullOrWhiteSpace(targetPath)
                || string.IsNullOrWhiteSpace(rawArgs))
            {
                continue;
            }

            try
            {
                if (!string.Equals(Path.GetFullPath(targetPath), normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            var parsed = ExtractSafeRestartDebugArgs(SplitCommandLineArguments(rawArgs, includesExecutable: false));
            if (parsed.Count > 0)
            {
                return parsed;
            }
        }

        return [];
    }

    private static IReadOnlyList<string> CaptureRestartLaunchArguments(HashSet<uint> uiPids, string? exePath)
    {
        // 1. Primary: preserve loopback debug/plugin flags directly from the closing default main process.
        foreach (var pid in uiPids)
        {
            var cmdLine = TryGetProcessCommandLine(pid);
            if (!IsMainProcessCommandLine(cmdLine))
            {
                continue;
            }

            var args = SplitCommandLineArguments(cmdLine, includesExecutable: true);
            var safe = ExtractSafeRestartDebugArgs(args);
            if (safe.Count > 0)
            {
                return safe;
            }
        }

        // 2. Fallback: recover debug/plugin flags (such as Obsidian Prism's --remote-debugging-port=0)
        // from the user's Desktop / Start Menu Antigravity.lnk shortcut if the running instance didn't carry them
        // or Antigravity is being launched from closed.
        return ReadShortcutRestartDebugArgs(exePath);
    }

    private static IEnumerable<string> GetDefaultAntigravityShortcutPaths()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        var startPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (!string.IsNullOrWhiteSpace(desktop))
        {
            yield return Path.Combine(desktop, "Antigravity.lnk");
        }

        if (!string.IsNullOrWhiteSpace(startPrograms))
        {
            yield return Path.Combine(startPrograms, "Antigravity.lnk");
            yield return Path.Combine(startPrograms, "Antigravity", "Antigravity.lnk");
        }

        if (!string.IsNullOrWhiteSpace(roaming))
        {
            yield return Path.Combine(roaming, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", "Antigravity.lnk");
        }

        if (!string.IsNullOrWhiteSpace(commonDesktop))
        {
            yield return Path.Combine(commonDesktop, "Antigravity.lnk");
        }
    }

    internal static bool TryReadWindowsShortcut(string lnkPath, out string? targetPath, out string? arguments)
    {
        targetPath = null;
        arguments = null;
        object? comObj = null;
        try
        {
            comObj = new ShellLinkCoClass();
            if (comObj is not IPersistFile persistFile || comObj is not IShellLinkW shellLink)
            {
                return false;
            }

            persistFile.Load(lnkPath, 0); // STGM_READ
            var targetSb = new StringBuilder(1024);
            shellLink.GetPath(targetSb, targetSb.Capacity, IntPtr.Zero, 0);
            var argsSb = new StringBuilder(4096);
            shellLink.GetArguments(argsSb, argsSb.Capacity);

            targetPath = targetSb.ToString().Trim();
            arguments = argsSb.ToString().Trim();
            return !string.IsNullOrWhiteSpace(targetPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (comObj is not null)
            {
                try { Marshal.FinalReleaseComObject(comObj); } catch { }
            }
        }
    }

    private static bool TryParseSwitch(string arg, out string name, out string? value)
    {
        name = string.Empty;
        value = null;
        string? raw = null;
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            raw = arg[2..];
        }
        else if (arg.StartsWith("-", StringComparison.Ordinal) || arg.StartsWith("/", StringComparison.Ordinal))
        {
            raw = arg[1..];
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var eq = raw.IndexOf('=');
        if (eq >= 0)
        {
            name = raw[..eq].ToLowerInvariant();
            value = raw[(eq + 1)..];
        }
        else
        {
            name = raw.ToLowerInvariant();
        }

        return name.Length > 0;
    }

    private static bool IsLoopbackDebugAddress(string value)
    {
        if (value.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var candidate = value.StartsWith('[') && value.EndsWith(']') && value.Length > 2
            ? value[1..^1]
            : value;
        return IPAddress.TryParse(candidate, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static bool TryLaunchAntigravity(string? exePath, IReadOnlyList<string> launchArgs, out string error)
    {
        error = string.Empty;
        var resolved = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            ? exePath
            : FindInstalledExecutablePath();
        if (string.IsNullOrWhiteSpace(resolved))
        {
            error = "未找到 Antigravity.exe 安装路径";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = resolved,
                Arguments = launchArgs.Count > 0 ? string.Join(" ", launchArgs) : string.Empty,
                WorkingDirectory = Path.GetDirectoryName(resolved) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void TryKillProcess(uint pid, bool entireTree)
    {
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: entireTree);
            }
        }
        catch
        {
        }
    }

    private static bool AnyProcessAlive(IEnumerable<uint> pids)
    {
        foreach (var pid in pids)
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                if (!proc.HasExited)
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    private static List<uint> FindDescendantLanguageServerPids(HashSet<uint> rootUiPids)
    {
        var results = new List<uint>();
        if (rootUiPids.Count == 0)
        {
            return results;
        }

        var childrenByParent = BuildProcessChildrenMap();
        var queue = new Queue<uint>(rootUiPids);
        var visited = new HashSet<uint>(rootUiPids);
        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (!childrenByParent.TryGetValue(curr, out var children))
            {
                continue;
            }

            foreach (var (childPid, childName) in children)
            {
                if (!visited.Add(childPid))
                {
                    continue;
                }

                if (childName.Contains("language_server", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(childPid);
                }

                queue.Enqueue(childPid);
            }
        }

        return results;
    }

    private static Dictionary<uint, List<(uint Pid, string ExeName)>> BuildProcessChildrenMap()
    {
        var childrenByParent = new Dictionary<uint, List<(uint Pid, string ExeName)>>();
        var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
        {
            return childrenByParent;
        }

        try
        {
            var entry = new ProcessEntry32W { DwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    if (!childrenByParent.TryGetValue(entry.Th32ParentProcessID, out var list))
                    {
                        list = [];
                        childrenByParent[entry.Th32ParentProcessID] = list;
                    }

                    list.Add((entry.Th32ProcessID, entry.SzExeFile ?? string.Empty));
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        return childrenByParent;
    }

    private static HashSet<uint> GetDefaultProfileAntigravityUiProcessIds()
    {
        var allUiPids = GetAntigravityUiProcessIds();
        if (allUiPids.Count == 0)
        {
            return allUiPids;
        }

        var isolatedRootPids = new HashSet<uint>();
        foreach (var profile in MultiInstanceManager.LoadProfiles())
        {
            if (profile.AppKind == MultiInstanceAppKind.Antigravity && profile.LastPid is > 0)
            {
                isolatedRootPids.Add((uint)profile.LastPid.Value);
            }
        }

        foreach (var pid in allUiPids)
        {
            var cmdLine = TryGetProcessCommandLine(pid);
            if (!string.IsNullOrWhiteSpace(cmdLine) && !IsDefaultProfileCommandLine(cmdLine))
            {
                isolatedRootPids.Add(pid);
            }
        }

        if (isolatedRootPids.Count == 0)
        {
            return allUiPids;
        }

        // Exclude isolated root PIDs and all of their descendant Electron processes.
        var childrenByParent = BuildProcessChildrenMap();
        var excluded = new HashSet<uint>(isolatedRootPids);
        var queue = new Queue<uint>(isolatedRootPids);
        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (!childrenByParent.TryGetValue(curr, out var children))
            {
                continue;
            }

            foreach (var (childPid, _) in children)
            {
                if (excluded.Add(childPid))
                {
                    queue.Enqueue(childPid);
                }
            }
        }

        allUiPids.ExceptWith(excluded);
        return allUiPids;
    }

    private static HashSet<uint> GetAntigravityUiProcessIds()
    {
        var result = new HashSet<uint>();
        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    var pid = (uint)proc.Id;
                    if (IsAntigravityUiProcessUncached(pid, out _))
                    {
                        result.Add(pid);
                    }
                }
                catch
                {
                }
            }
        }

        return result;
    }

    private static bool IsAntigravityUiProcessCached(uint processId)
    {
        var nowTick = Environment.TickCount64;
        if (ProcessCache.TryGetValue(processId, out var entry) && nowTick - entry.CachedTick < 4000)
        {
            return entry.IsUi;
        }

        if (ProcessCache.Count > 256)
        {
            ProcessCache.Clear();
        }

        var isUi = IsAntigravityUiProcessUncached(processId, out var path);
        ProcessCache[processId] = (nowTick, isUi, path);
        return isUi;
    }

    internal static bool IsAntigravityExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fileName = Path.GetFileName(path);
        // Strictly match Antigravity.exe and exclude Antigravity Tools / WebView2 / Switcher / language_server
        if (!fileName.Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var lower = path.ToLowerInvariant();
        if (lower.Contains("antigravity tools") || lower.Contains("antigravity-manager") || lower.Contains("antigravity-updater"))
        {
            return false;
        }

        return true;
    }

    private static bool IsAntigravityUiProcessUncached(uint processId, out string? path)
    {
        path = TryGetProcessImagePath(processId);
        return IsAntigravityExecutablePath(path);
    }

    private static string? TryGetProcessCommandLine(uint processId)
    {
        if (!Environment.Is64BitProcess)
        {
            return null;
        }

        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, bInheritHandle: false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var pbi = new ProcessBasicInformation();
            if (NtQueryInformationProcess(handle, 0, ref pbi, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0
                || pbi.PebBaseAddress == IntPtr.Zero)
            {
                return null;
            }

            // 64-bit PEB.ProcessParameters is at offset 0x20.
            var ptrBuf = new byte[8];
            if (!ReadProcessMemory(handle, IntPtr.Add(pbi.PebBaseAddress, 0x20), ptrBuf, (IntPtr)8, out _))
            {
                return null;
            }

            var procParamsPtr = new IntPtr(BitConverter.ToInt64(ptrBuf, 0));
            if (procParamsPtr == IntPtr.Zero)
            {
                return null;
            }

            // 64-bit RTL_USER_PROCESS_PARAMETERS.CommandLine (UNICODE_STRING) is at offset 0x70 (16 bytes).
            var uniBuf = new byte[16];
            if (!ReadProcessMemory(handle, IntPtr.Add(procParamsPtr, 0x70), uniBuf, (IntPtr)16, out _))
            {
                return null;
            }

            var lengthBytes = BitConverter.ToUInt16(uniBuf, 0);
            var cmdPtr = new IntPtr(BitConverter.ToInt64(uniBuf, 8));
            if (lengthBytes == 0 || lengthBytes > 32768 || cmdPtr == IntPtr.Zero)
            {
                return null;
            }

            var cmdBuf = new byte[lengthBytes];
            if (!ReadProcessMemory(handle, cmdPtr, cmdBuf, (IntPtr)lengthBytes, out var readBytes) || readBytes == IntPtr.Zero)
            {
                return null;
            }

            return Encoding.Unicode.GetString(cmdBuf, 0, (int)readBytes).TrimEnd('\0');
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static List<IntPtr> FindTopLevelWindowsForProcesses(HashSet<uint> targetPids)
    {
        var handles = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (targetPids.Contains(pid) && GetWindow(hwnd, GwOwner) == IntPtr.Zero)
            {
                handles.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);
        return handles;
    }

    private static IntPtr FindBestAntigravityMainWindow(uint processId)
    {
        IntPtr best = IntPtr.Zero;
        var bestArea = 0L;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != processId || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero)
            {
                return true;
            }

            if (!GetWindowRect(hwnd, out var rect))
            {
                return true;
            }

            var r = rect.ToRectangle();
            var area = (long)Math.Max(0, r.Width) * Math.Max(0, r.Height);
            if (area > bestArea)
            {
                bestArea = area;
                best = hwnd;
            }

            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static bool TryReadAntigravityWindow(IntPtr hwnd, out CodexHostWindow info)
    {
        info = null!;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || !IsAntigravityUiProcessCached(pid))
        {
            return false;
        }

        if (!GetWindowRect(hwnd, out var rawRect))
        {
            return false;
        }

        var windowBounds = rawRect.ToRectangle();
        var extendedBounds = DwmGetWindowAttribute(
            hwnd,
            DwmwaExtendedFrameBounds,
            out var extRect,
            Marshal.SizeOf<NativeRect>()) == 0
            ? extRect.ToRectangle()
            : windowBounds;

        if (extendedBounds.Width < 480 || extendedBounds.Height < 360)
        {
            return false;
        }

        Rectangle? captionButtons = null;
        if (DwmGetWindowAttribute(
                hwnd,
                DwmwaCaptionButtonBounds,
                out var capRect,
                Marshal.SizeOf<NativeRect>()) == 0)
        {
            var rel = capRect.ToRectangle();
            if (rel.Width > 0 && rel.Height > 0 && rel.Right <= windowBounds.Width && rel.Bottom <= windowBounds.Height)
            {
                captionButtons = new Rectangle(
                    windowBounds.X + rel.X,
                    windowBounds.Y + rel.Y,
                    rel.Width,
                    rel.Height);
            }
        }

        uint dpi = 96;
        try
        {
            var readDpi = GetDpiForWindow(hwnd);
            if (readDpi > 0) dpi = readDpi;
        }
        catch
        {
        }

        var workingArea = Screen.FromHandle(hwnd).WorkingArea;
        info = new CodexHostWindow(hwnd, pid, windowBounds, extendedBounds, captionButtons, workingArea, dpi);
        return true;
    }

    private static string? TryGetProcessImagePath(uint processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var size = 2048u;
            var sb = new StringBuilder((int)size);
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
