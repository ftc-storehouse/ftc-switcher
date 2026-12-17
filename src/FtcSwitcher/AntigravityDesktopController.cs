using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace FtcSwitcher;

internal sealed record AntigravityDesktopOutcome(bool Success, bool WasRunning, bool HotSwitched, bool Restarted, string Message, bool CredentialsApplied = true);

internal static class AntigravityDesktopController
{
    private static readonly ConcurrentDictionary<uint, (long Tick, bool IsUi, string? ExePath)> ProcessCache = new();

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLinkCoClass { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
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

    public static bool TryGetForegroundOrRetainedAntigravityWindow(IntPtr retainedHandle, out CodexHostWindow hostWindow) =>
        DesktopWin32.TryGetForegroundOrRetainedWindow(retainedHandle, IsAntigravityUiProcessCached, out hostWindow);

    public static bool IsAntigravityRunning() => GetDefaultProfileAntigravityUiProcessIds(forceRefresh: false).Count > 0;

    public static string DetectClientLabel()
    {
        foreach (var pid in GetDefaultProfileAntigravityUiProcessIds(forceRefresh: false))
        {
            if (DesktopWin32.TryGetProcessImagePath(pid) is { Length: > 0 } p)
                return p.Contains("Antigravity IDE", StringComparison.OrdinalIgnoreCase) || p.Contains("antigravity-ide", StringComparison.OrdinalIgnoreCase) ? "Antigravity IDE" : "反重力 2.0";
        }
        return FindInstalledExecutablePath() is { } inst && inst.Contains("IDE", StringComparison.OrdinalIgnoreCase) ? "Antigravity IDE" : "反重力客户端";
    }

    public static string? FindInstalledExecutablePath()
    {
        foreach (var pid in GetDefaultProfileAntigravityUiProcessIds(forceRefresh: false))
        {
            var p = DesktopWin32.TryGetProcessImagePath(pid);
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var c in new[]
        {
            Path.Combine(local, "Programs", "antigravity", "Antigravity.exe"),
            Path.Combine(local, "Programs", "Antigravity", "Antigravity.exe"),
            Path.Combine(local, "Programs", "Antigravity IDE", "Antigravity.exe"),
            Path.Combine(local, "Antigravity", "Antigravity.exe"),
            Path.Combine(pf, "Antigravity", "Antigravity.exe"),
            Path.Combine(pf, "Antigravity IDE", "Antigravity.exe")
        })
            if (File.Exists(c)) return c;
        return null;
    }

    public static async Task<AntigravityDesktopOutcome> ApplyAndRefreshClientAsync(bool preferHotSwitch, bool restartWhenRunning, bool launchWhenNotRunning, Func<bool> applyCredentialsAction)
    {
        ProcessCache.Clear(); ProcessSnapshotCache.Invalidate();
        var uiPids = GetDefaultProfileAntigravityUiProcessIds(forceRefresh: true);
        var wasRunning = uiPids.Count > 0;
        var capturedExe = FindInstalledExecutablePath();
        var preservedArgs = CaptureRestartLaunchArguments(uiPids, capturedExe);

        if (!wasRunning)
        {
            if (!applyCredentialsAction()) return new(false, false, false, false, "写入反重力凭据失败。", false);
            if (!launchWhenNotRunning) return new(true, false, false, false, "反重力客户端未运行，打开后即可生效。");
            var launched = TryLaunchAntigravity(capturedExe, preservedArgs, out var err);
            ProcessSnapshotCache.Invalidate();
            return launched ? new(true, false, false, true, "已启动反重力客户端。") : new(false, false, false, false, $"凭据已同步，但启动反重力客户端失败：{err}", true);
        }

        if (!restartWhenRunning)
        {
            var ok = applyCredentialsAction();
            return new(ok, true, false, false, ok ? "已同步反重力凭据，请手动重启反重力客户端生效。" : "写入反重力凭据失败。", ok);
        }

        if (preferHotSwitch)
        {
            if (!applyCredentialsAction()) return new(false, true, false, false, "写入反重力凭据失败。", false);
            var lsPids = FindDescendantLanguageServerPids(uiPids);
            var killed = new HashSet<uint>();
            foreach (var ls in lsPids) { DesktopWin32.TryKillProcess(ls, false); killed.Add(ls); }
            if (killed.Count > 0)
            {
                await Task.Delay(120).ConfigureAwait(false);
                if (!applyCredentialsAction()) return new(false, true, false, false, "同步反重力凭据失败。", false);
                var dl = DateTime.UtcNow + TimeSpan.FromSeconds(8);
                while (DateTime.UtcNow < dl)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                    if (FindDescendantLanguageServerPids(GetDefaultProfileAntigravityUiProcessIds(true)).Any(p => !killed.Contains(p)))
                        return new(true, true, true, false, "已热重启反重力后台服务。");
                }
            }
        }

        var initialLs = FindDescendantLanguageServerPids(uiPids);
        foreach (var hwnd in DesktopWin32.FindTopLevelWindowsForProcesses(uiPids)) DesktopWin32.PostCloseWindow(hwnd);
        var closeDl = DateTime.UtcNow + TimeSpan.FromMilliseconds(3000);
        while (DateTime.UtcNow < closeDl && (GetDefaultProfileAntigravityUiProcessIds(true).Count > 0 || DesktopWin32.AnyProcessAlive(initialLs)))
            await Task.Delay(80).ConfigureAwait(false);

        var remUi = GetDefaultProfileAntigravityUiProcessIds(true);
        foreach (var pid in FindDescendantLanguageServerPids(remUi).Concat(initialLs).Distinct()) DesktopWin32.TryKillProcess(pid, false);
        foreach (var pid in remUi) DesktopWin32.TryKillProcess(pid, true);
        var killDl = DateTime.UtcNow + TimeSpan.FromMilliseconds(4000);
        while (DateTime.UtcNow < killDl && (GetDefaultProfileAntigravityUiProcessIds(true).Count > 0 || DesktopWin32.AnyProcessAlive(initialLs)))
            await Task.Delay(80).ConfigureAwait(false);

        if (GetDefaultProfileAntigravityUiProcessIds(true).Count > 0 || DesktopWin32.AnyProcessAlive(initialLs))
            return new(false, true, false, false, "反重力旧进程仍在运行，请完全退出客户端后重试。", false);

        await Task.Delay(150).ConfigureAwait(false);
        var applied = applyCredentialsAction();
        var relaunched = TryLaunchAntigravity(capturedExe, preservedArgs, out var relaunchErr);
        ProcessSnapshotCache.Invalidate();
        if (!applied) return new(false, true, false, relaunched, "写入反重力凭据失败。", false);
        return relaunched ? new(true, true, false, true, "已重启反重力客户端。") : new(false, true, false, false, $"凭据已同步，但重启反重力客户端失败：{relaunchErr}", true);
    }

    public static Task<AntigravityDesktopOutcome> RestartOrLaunchManualAsync(bool launchWhenNotRunning) =>
        ApplyAndRefreshClientAsync(false, true, launchWhenNotRunning, static () => true);

    public static Point CalculateBadgeLocation(CodexHostWindow host, Size badgeSize, SwitcherSettings s) =>
        CodexDesktopController.CalculateBadgeLocation(host, badgeSize, new SwitcherSettings { BadgeAnchor = s.AntigravityBadgeAnchor, BadgeOffsetXDip = s.AntigravityBadgeOffsetXDip, BadgeOffsetYDip = s.AntigravityBadgeOffsetYDip });

    public static void CaptureDraggedPlacement(CodexHostWindow host, Point topLeft, Size badgeSize, SwitcherSettings s)
    {
        var tmp = new SwitcherSettings { BadgeAnchor = s.AntigravityBadgeAnchor, BadgeOffsetXDip = s.AntigravityBadgeOffsetXDip, BadgeOffsetYDip = s.AntigravityBadgeOffsetYDip };
        CodexDesktopController.CaptureDraggedPlacement(host, topLeft, badgeSize, tmp);
        s.AntigravityBadgeAnchor = tmp.BadgeAnchor; s.AntigravityBadgeOffsetXDip = tmp.BadgeOffsetXDip; s.AntigravityBadgeOffsetYDip = tmp.BadgeOffsetYDip;
    }

    internal static string? ExtractUserDataDirFromCommandLine(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        const string flag = "--user-data-dir";
        var idx = cmd.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var pos = idx + flag.Length;
        if (pos >= cmd.Length) return null;
        if (cmd[pos] == '=') pos++;
        else if (char.IsWhiteSpace(cmd[pos])) { while (pos < cmd.Length && char.IsWhiteSpace(cmd[pos])) pos++; }
        else return null;
        if (pos >= cmd.Length) return null;
        if (cmd[pos] == '"') { pos++; var endQ = cmd.IndexOf('"', pos); return (endQ > pos ? cmd[pos..endQ] : cmd[pos..]).Trim(); }
        var end = pos;
        while (end < cmd.Length && !char.IsWhiteSpace(cmd[end])) end++;
        return cmd[pos..end].Trim();
    }

    internal static bool IsDefaultProfileCommandLine(string? cmd, string? roamingOverride = null)
    {
        var dir = ExtractUserDataDirFromCommandLine(cmd);
        if (string.IsNullOrWhiteSpace(dir)) return true;
        try
        {
            var norm = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var roaming = roamingOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return new[] { "Antigravity", "Antigravity IDE", "antigravity-ide", "antigravity_ide" }
                .Any(n => norm.Equals(Path.GetFullPath(Path.Combine(roaming, n)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    internal static IReadOnlyList<string> SplitCommandLineArguments(string? cmd, bool includesExecutable)
    {
        var res = new List<string>();
        if (string.IsNullOrWhiteSpace(cmd)) return res;
        for (int i = 0, len = cmd.Length; i < len;)
        {
            while (i < len && char.IsWhiteSpace(cmd[i])) i++;
            if (i >= len) break;
            var sb = new StringBuilder(); var inQ = false;
            while (i < len)
            {
                var c = cmd[i];
                if (c == '"') { if (inQ && i + 1 < len && cmd[i + 1] == '"') { sb.Append('"'); i += 2; continue; } inQ = !inQ; i++; continue; }
                if (!inQ && char.IsWhiteSpace(c)) break;
                sb.Append(c); i++;
            }
            res.Add(sb.ToString());
        }
        if (includesExecutable && res.Count > 0) res.RemoveAt(0);
        return res;
    }

    internal static bool IsMainProcessCommandLine(string? cmd, string? roamingOverride = null)
    {
        if (string.IsNullOrWhiteSpace(cmd) || !IsDefaultProfileCommandLine(cmd, roamingOverride)) return false;
        foreach (var arg in SplitCommandLineArguments(cmd, true))
        {
            if (arg == "--") break;
            if (TryParseSwitch(arg, out var name, out _) && name is "type" or "utility-sub-type" or "node-ipc" or "crashpad-handler" or "clientprocessid" or "ms-enable-electron-run-as-node" or "import")
                return false;
        }
        return true;
    }

    internal static IReadOnlyList<string> ExtractSafeRestartDebugArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return [];
        var end = args.Count;
        for (var i = 0; i < args.Count; i++) if (args[i] == "--") { end = i; break; }
        for (var i = 0; i + 1 < end; i++)
            if (args[i].Equals("--remote-debugging-address=127.0.0.1", StringComparison.OrdinalIgnoreCase) && args[i + 1].StartsWith("--remote-debugging-port=", StringComparison.OrdinalIgnoreCase))
                return [];

        ushort? port = null; string? addr = null;
        for (var i = 0; i < end; i++)
        {
            if (!TryParseSwitch(args[i], out var name, out var val)) continue;
            if (name == "remote-debugging-pipe") return [];
            if (name == "remote-debugging-port")
            {
                if (val is null && i + 1 < end && !args[i + 1].StartsWith('-')) val = args[++i];
                if (string.IsNullOrEmpty(val) || !val.All(char.IsAsciiDigit) || !ushort.TryParse(val, out var p) || port.HasValue) return [];
                port = p;
            }
            else if (name == "remote-debugging-address")
            {
                if (val is null && i + 1 < end && !args[i + 1].StartsWith('-')) val = args[++i];
                if (string.IsNullOrEmpty(val) || !IsLoopbackDebugAddress(val) || addr is not null) return [];
                addr = val;
            }
        }
        return !port.HasValue ? [] : addr is null ? [$"--remote-debugging-port={port.Value}"] : [$"--remote-debugging-port={port.Value}", $"--remote-debugging-address={addr}"];
    }

    internal static IReadOnlyList<string> ReadShortcutRestartDebugArgs(string? expectedExePath, IEnumerable<string>? shortcutPathsOverride = null)
    {
        if (string.IsNullOrWhiteSpace(expectedExePath)) return [];
        string normExp;
        try { normExp = Path.GetFullPath(expectedExePath); } catch { return []; }
        foreach (var lnk in shortcutPathsOverride ?? GetDefaultAntigravityShortcutPaths())
        {
            if (string.IsNullOrWhiteSpace(lnk) || !File.Exists(lnk) || !TryReadWindowsShortcut(lnk, out var target, out var raw) || string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(raw)) continue;
            try { if (!Path.GetFullPath(target).Equals(normExp, StringComparison.OrdinalIgnoreCase)) continue; } catch { continue; }
            var parsed = ExtractSafeRestartDebugArgs(SplitCommandLineArguments(raw, false));
            if (parsed.Count > 0) return parsed;
        }
        return [];
    }

    private static IReadOnlyList<string> CaptureRestartLaunchArguments(HashSet<uint> uiPids, string? exePath)
    {
        foreach (var pid in uiPids)
        {
            var cmd = DesktopWin32.TryGetProcessCommandLine(pid);
            if (!IsMainProcessCommandLine(cmd)) continue;
            var safe = ExtractSafeRestartDebugArgs(SplitCommandLineArguments(cmd, true));
            if (safe.Count > 0) return safe;
        }
        return ReadShortcutRestartDebugArgs(exePath);
    }

    private static IEnumerable<string> GetDefaultAntigravityShortcutPaths()
    {
        var desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var cDesk = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        var progs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(desk)) yield return Path.Combine(desk, "Antigravity.lnk");
        if (!string.IsNullOrWhiteSpace(progs)) { yield return Path.Combine(progs, "Antigravity.lnk"); yield return Path.Combine(progs, "Antigravity", "Antigravity.lnk"); }
        if (!string.IsNullOrWhiteSpace(roam)) yield return Path.Combine(roam, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", "Antigravity.lnk");
        if (!string.IsNullOrWhiteSpace(cDesk)) yield return Path.Combine(cDesk, "Antigravity.lnk");
    }

    internal static bool TryReadWindowsShortcut(string lnkPath, out string? targetPath, out string? arguments)
    {
        targetPath = arguments = null;
        object? com = null;
        try
        {
            com = new ShellLinkCoClass();
            if (com is not IPersistFile pf || com is not IShellLinkW sl) return false;
            pf.Load(lnkPath, 0);
            var tSb = new StringBuilder(1024); sl.GetPath(tSb, tSb.Capacity, IntPtr.Zero, 0);
            var aSb = new StringBuilder(4096); sl.GetArguments(aSb, aSb.Capacity);
            targetPath = tSb.ToString().Trim(); arguments = aSb.ToString().Trim();
            return !string.IsNullOrWhiteSpace(targetPath);
        }
        catch { return false; }
        finally { if (com is not null) try { Marshal.FinalReleaseComObject(com); } catch { } }
    }

    private static bool TryParseSwitch(string arg, out string name, out string? value)
    {
        name = ""; value = null;
        var raw = arg.StartsWith("--") ? arg[2..] : arg.StartsWith('-') || arg.StartsWith('/') ? arg[1..] : null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var eq = raw.IndexOf('=');
        if (eq >= 0) { name = raw[..eq].ToLowerInvariant(); value = raw[(eq + 1)..]; } else name = raw.ToLowerInvariant();
        return name.Length > 0;
    }

    private static bool IsLoopbackDebugAddress(string val)
    {
        if (val.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        var c = val.StartsWith('[') && val.EndsWith(']') && val.Length > 2 ? val[1..^1] : val;
        return IPAddress.TryParse(c, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static bool TryLaunchAntigravity(string? exePath, IReadOnlyList<string> args, out string error)
    {
        error = string.Empty;
        var resolved = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath) ? exePath : FindInstalledExecutablePath();
        if (string.IsNullOrWhiteSpace(resolved)) { error = "未找到 Antigravity.exe 安装路径"; return false; }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = resolved,
                Arguments = args.Count > 0 ? string.Join(" ", args) : "",
                WorkingDirectory = Path.GetDirectoryName(resolved) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = !StartupElevationService.IsCurrentProcessElevated()
            };
            if (!StartupElevationService.TryLaunchAsDesktopUser(psi, out var process))
            {
                error = "未启动反重力进程";
                return false;
            }
            process?.Dispose();
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static List<uint> FindDescendantLanguageServerPids(HashSet<uint> rootUiPids)
    {
        var res = new List<uint>();
        if (rootUiPids.Count == 0) return res;
        var map = DesktopWin32.BuildProcessChildrenMap();
        var q = new Queue<uint>(rootUiPids);
        var seen = new HashSet<uint>(rootUiPids);
        while (q.Count > 0)
        {
            if (!map.TryGetValue(q.Dequeue(), out var kids)) continue;
            foreach (var (cid, cname) in kids)
            {
                if (!seen.Add(cid)) continue;
                if (cname.Contains("language_server", StringComparison.OrdinalIgnoreCase)) res.Add(cid);
                q.Enqueue(cid);
            }
        }
        return res;
    }

    private static HashSet<uint> GetDefaultProfileAntigravityUiProcessIds(bool forceRefresh)
    {
        var all = new HashSet<uint>();
        foreach (var p in ProcessSnapshotCache.GetSnapshot(forceRefresh))
            if (p.Name.Equals("Antigravity", StringComparison.OrdinalIgnoreCase) && IsAntigravityExecutablePath(DesktopWin32.TryGetProcessImagePath((uint)p.Id)))
                all.Add((uint)p.Id);
        if (all.Count == 0) return all;

        var iso = new HashSet<uint>();
        foreach (var prof in MultiInstanceManager.LoadProfiles())
            if (prof.AppKind == MultiInstanceAppKind.Antigravity && prof.LastPid is > 0) iso.Add((uint)prof.LastPid.Value);
        foreach (var pid in all)
            if (DesktopWin32.TryGetProcessCommandLine(pid) is { Length: > 0 } cmd && !IsDefaultProfileCommandLine(cmd)) iso.Add(pid);
        if (iso.Count == 0) return all;

        var map = DesktopWin32.BuildProcessChildrenMap();
        var excluded = new HashSet<uint>(iso);
        var q = new Queue<uint>(iso);
        while (q.Count > 0)
            if (map.TryGetValue(q.Dequeue(), out var kids))
                foreach (var (cid, _) in kids) if (excluded.Add(cid)) q.Enqueue(cid);
        all.ExceptWith(excluded);
        return all;
    }

    private static bool IsAntigravityUiProcessCached(uint pid)
    {
        var now = Environment.TickCount64;
        if (ProcessCache.TryGetValue(pid, out var e) && now - e.Tick < 4000) return e.IsUi;
        if (ProcessCache.Count > 256) ProcessCache.Clear();
        var path = DesktopWin32.TryGetProcessImagePath(pid);
        var isUi = IsAntigravityExecutablePath(path);
        ProcessCache[pid] = (now, isUi, path);
        return isUi;
    }

    internal static bool IsAntigravityExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.GetFileName(path).Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var lower = path.ToLowerInvariant();
        return !lower.Contains("antigravity tools") && !lower.Contains("antigravity-manager") && !lower.Contains("antigravity-updater");
    }
}
