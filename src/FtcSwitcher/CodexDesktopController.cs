using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record CodexHostWindow(
    IntPtr Handle,
    uint ProcessId,
    Rectangle WindowBounds,
    Rectangle ExtendedFrameBounds,
    Rectangle? CaptionButtonBounds,
    Rectangle WorkingArea,
    uint Dpi)
{
    public Rectangle VisibleBounds => ExtendedFrameBounds.Width > 0 && ExtendedFrameBounds.Height > 0 ? ExtendedFrameBounds : WindowBounds;
}

internal sealed record SessionActivityCheck(bool IsLikelyBusy, double? SecondsSinceLastWrite, string? SessionFileName);
internal sealed record DesktopActionOutcome(bool Success, bool WasRunning, bool Launched, string Message);

internal static class CodexDesktopController
{
    private const string DefaultCodexAumid = "OpenAI.Codex_2p2nqsd0c76g0!App";
    private static readonly ConcurrentDictionary<uint, (long Tick, bool IsUi, bool IsPkg)> ProcessKindCache = new();
    private static readonly Regex ThreadIdFromPathRegex = new(@"(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\.jsonl$");

    public static void MoveTopMostNoActivate(IntPtr hwnd, int x, int y) => DesktopWin32.MoveTopMostNoActivate(hwnd, x, y);

    public static int StopCcSwitchProcesses()
    {
        var stopped = 0;
        foreach (var p in ProcessSnapshotCache.GetSnapshot(forceRefresh: true))
        {
            if (!p.Name.Equals("cc-switch", StringComparison.OrdinalIgnoreCase) && !p.Name.Equals("CC Switch", StringComparison.OrdinalIgnoreCase)) continue;
            var path = DesktopWin32.TryGetProcessImagePath((uint)p.Id);
            if (path is not null && !path.EndsWith("cc-switch.exe", StringComparison.OrdinalIgnoreCase)) continue;
            DesktopWin32.TryKillProcess((uint)p.Id, entireTree: true);
            stopped++;
        }
        if (stopped > 0) ProcessSnapshotCache.Invalidate();
        return stopped;
    }

    public static int SyncLocalThreadProviders(string codexHome, string targetProviderId)
    {
        if (string.IsNullOrWhiteSpace(codexHome) || !Directory.Exists(codexHome)) return 0;
        var safeProvider = targetProviderId.Replace("'", "''", StringComparison.Ordinal);

        try
        {
            var sql = $"UPDATE threads SET model_provider = '{safeProvider}', creator_user_id = NULL, creator_account_id = NULL WHERE model_provider IS NOT '{safeProvider}' OR creator_user_id IS NOT NULL OR creator_account_id IS NOT NULL;";
            foreach (var db in Directory.EnumerateFiles(codexHome, "state_*.sqlite", SearchOption.TopDirectoryOnly))
                AntigravitySqliteHelper.TryExecSql(db, sql);
        }
        catch { }

        var modifiedOffsets = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in new[] { "sessions", "archived_sessions" })
        {
            var dir = Path.Combine(codexHome, sub);
            if (!Directory.Exists(dir)) continue;
            try
            {
                Parallel.ForEach(Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.AllDirectories).ToArray(), file =>
                {
                    if (TrySanitizeRolloutForCrossAccount(file, targetProviderId, out var tid, out var len) && !string.IsNullOrWhiteSpace(tid))
                        modifiedOffsets[tid] = len;
                });
            }
            catch { }
        }

        if (!modifiedOffsets.IsEmpty)
        {
            try
            {
                var sb = new StringBuilder("BEGIN TRANSACTION;");
                foreach (var kv in modifiedOffsets)
                    sb.Append($"UPDATE thread_history_projection_state SET next_rollout_byte_offset = {kv.Value} WHERE thread_id = '{kv.Key.Replace("'", "''", StringComparison.Ordinal)}';");
                sb.Append("COMMIT;");
                var sql = sb.ToString();
                foreach (var db in Directory.EnumerateFiles(codexHome, "thread_history_*.sqlite", SearchOption.TopDirectoryOnly))
                    AntigravitySqliteHelper.TryExecSql(db, sql);
            }
            catch { }
        }

        return modifiedOffsets.Count;
    }

    internal static bool TrySanitizeRolloutForCrossAccount(string path, string targetProvider, out string? threadId, out long newByteLength)
    {
        threadId = ThreadIdFromPathRegex.Match(path) is { Success: true } m ? m.Groups["id"].Value : null;
        newByteLength = 0;
        try
        {
            var needsRewrite = false;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true, 65536))
            {
                int idx = 0; string? line;
                while ((line = sr.ReadLine()) is not null)
                {
                    if (idx++ == 0) { if (LineZeroNeedsUpdate(line, targetProvider, ref threadId)) { needsRewrite = true; break; } }
                    else if (line.Contains("\"encrypted_content\"", StringComparison.Ordinal) && !line.Contains("\"encrypted_content\":null", StringComparison.Ordinal) && !line.Contains("\"encrypted_content\": null", StringComparison.Ordinal))
                    { needsRewrite = true; break; }
                }
            }
            if (!needsRewrite) return false;

            var tmp = path + ".cms." + Guid.NewGuid().ToString("N") + ".tmp";
            var modified = false;
            try
            {
                using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(src, Encoding.UTF8, true, 65536))
                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                using (var sw = new StreamWriter(dst, AtomicIo.Utf8NoBom, 65536) { NewLine = "\n" })
                {
                    int idx = 0; string? line;
                    while ((line = sr.ReadLine()) is not null)
                    {
                        if (idx++ == 0) { var u = TransformSessionMetaLine(line, targetProvider, ref threadId, out var c); if (c) modified = true; sw.WriteLine(u); }
                        else if (line.Contains("\"encrypted_content\"", StringComparison.Ordinal))
                        {
                            if (TransformEncryptedContentLine(line, out var t, out var c)) { if (c) modified = true; sw.WriteLine(t); }
                            else modified = true;
                        }
                        else sw.WriteLine(line);
                    }
                    sw.Flush(); newByteLength = dst.Length;
                }

                if (!modified) { try { File.Delete(tmp); } catch { } return false; }
                var origUtc = File.GetLastWriteTimeUtc(path);
                File.Move(tmp, path, overwrite: true);
                File.SetLastWriteTimeUtc(path, origUtc);
                return true;
            }
            catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } return false; }
        }
        catch { return false; }
    }

    private static bool LineZeroNeedsUpdate(string line0, string targetProvider, ref string? threadId)
    {
        try
        {
            if (JsonNode.Parse(line0) is not JsonObject root || root["type"]?.GetValue<string>() != "session_meta" || root["payload"] is not JsonObject p) return false;
            threadId ??= p["id"]?.GetValue<string>() ?? p["session_id"]?.GetValue<string>();
            return !string.Equals(p["model_provider"]?.GetValue<string>(), targetProvider, StringComparison.Ordinal)
                || (p["account_scoped"]?.GetValue<bool>() ?? false) || p["creator_user_id"] is not null || p["creator_account_id"] is not null;
        }
        catch { return false; }
    }

    private static string TransformSessionMetaLine(string line0, string targetProvider, ref string? threadId, out bool changed)
    {
        changed = false;
        try
        {
            if (JsonNode.Parse(line0) is not JsonObject root || root["type"]?.GetValue<string>() != "session_meta" || root["payload"] is not JsonObject p) return line0;
            threadId ??= p["id"]?.GetValue<string>() ?? p["session_id"]?.GetValue<string>();
            if (!string.Equals(p["model_provider"]?.GetValue<string>(), targetProvider, StringComparison.Ordinal)) { p["model_provider"] = targetProvider; changed = true; }
            if (p["account_scoped"]?.GetValue<bool>() == true) { p["account_scoped"] = false; changed = true; }
            if (p.Remove("creator_user_id")) changed = true;
            if (p.Remove("creator_account_id")) changed = true;
            return changed ? root.ToJsonString(JsonRead.Compact) : line0;
        }
        catch { return line0; }
    }

    private static bool TransformEncryptedContentLine(string line, out string transformedLine, out bool changed)
    {
        transformedLine = line; changed = false;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject root || root["payload"] is not JsonObject p) return true;
            var topType = root["type"]?.GetValue<string>();
            if (topType == "response_item")
            {
                var itemType = p["type"]?.GetValue<string>();
                var hasEnc = p["encrypted_content"] is JsonValue ev && ev.TryGetValue<string>(out var es) && !string.IsNullOrEmpty(es);
                if (hasEnc && itemType is "reasoning" or "compaction" or "compaction_summary") { changed = true; return false; }
                if (StripEncryptedBlocks(p["content"] as JsonArray)) changed = true;
                if (hasEnc) { p["encrypted_content"] = null; changed = true; }
                if (changed) transformedLine = root.ToJsonString(JsonRead.Compact);
                return true;
            }
            if (topType == "compacted" && p["replacement_history"] is JsonArray hist)
            {
                for (var i = hist.Count - 1; i >= 0; i--)
                {
                    if (hist[i] is not JsonObject item) continue;
                    var hasEnc = item["encrypted_content"] is JsonValue ev && ev.TryGetValue<string>(out var es) && !string.IsNullOrEmpty(es);
                    if (hasEnc && item["type"]?.GetValue<string>() is "reasoning" or "compaction" or "compaction_summary") { hist.RemoveAt(i); changed = true; continue; }
                    if (StripEncryptedBlocks(item["content"] as JsonArray)) changed = true;
                    if (hasEnc) { item["encrypted_content"] = null; changed = true; }
                }
                if (changed) transformedLine = root.ToJsonString(JsonRead.Compact);
            }
        }
        catch { }
        return true;
    }

    private static bool StripEncryptedBlocks(JsonArray? arr)
    {
        if (arr is null) return false;
        var mod = false;
        for (var i = arr.Count - 1; i >= 0; i--)
            if (arr[i] is JsonObject b && b["type"]?.GetValue<string>() == "encrypted_content") { arr.RemoveAt(i); mod = true; }
        return mod;
    }

    public static bool TryGetForegroundOrRetainedCodexWindow(IntPtr retainedHandle, out CodexHostWindow hostWindow) =>
        DesktopWin32.TryGetForegroundOrRetainedWindow(retainedHandle, IsCodexDesktopUiProcessCached, out hostWindow);

    public static bool IsCodexDesktopRunning()
    {
        var snap = ProcessSnapshotCache.GetSnapshot();
        foreach (var p in snap)
            if ((p.Name.Equals("Codex", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase))
                && IsCodexDesktopUiProcessCached((uint)p.Id)) return true;
        return false;
    }

    public static SessionActivityCheck CheckRecentSessionActivity(string codexHome, TimeSpan activeThreshold)
    {
        var root = Path.Combine(codexHome, "sessions");
        if (!Directory.Exists(root)) return new(false, null, null);
        var dirs = new[] { DateTime.Now, DateTime.UtcNow, DateTime.Now.AddDays(-1) }
            .Select(d => Path.Combine(root, d.Year.ToString("0000"), d.Month.ToString("00"), d.Day.ToString("00")))
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        DateTime newest = DateTime.MinValue; string? newestFile = null;
        try
        {
            var files = dirs.Length > 0 ? dirs.SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl", SearchOption.TopDirectoryOnly)) : Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories);
            foreach (var f in files)
            {
                try { var wt = File.GetLastWriteTimeUtc(f); if (wt > newest) { newest = wt; newestFile = Path.GetFileName(f); } } catch { }
            }
        }
        catch { return new(false, null, null); }
        if (newest == DateTime.MinValue) return new(false, null, null);
        var elapsed = DateTime.UtcNow - newest;
        return new(elapsed <= activeThreshold, Math.Max(0, elapsed.TotalSeconds), newestFile);
    }

    public static async Task<DesktopActionOutcome> RestartOrLaunchCodexDesktopAsync(bool launchWhenNotRunning = false, Action? onAfterStoppedBeforeRelaunch = null)
    {
        ProcessKindCache.Clear(); ProcessSnapshotCache.Invalidate();
        var uiPids = GetCodexDesktopProcessIds(false);
        var pkgPids = GetCodexDesktopProcessIds(true);
        var wasRunning = uiPids.Count > 0 || pkgPids.Count > 0;

        if (!wasRunning && !launchWhenNotRunning)
        {
            onAfterStoppedBeforeRelaunch?.Invoke();
            return new(true, false, false, "Codex 桌面端当前未运行，下次打开即按新模式生效。");
        }

        if (wasRunning)
        {
            foreach (var hwnd in DesktopWin32.FindTopLevelWindowsForProcesses(uiPids)) DesktopWin32.PostCloseWindow(hwnd);
            var dl = DateTime.UtcNow + TimeSpan.FromMilliseconds(850);
            while (DateTime.UtcNow < dl && GetCodexDesktopProcessIds(false).Count > 0) await Task.Delay(50).ConfigureAwait(false);

            foreach (var pid in GetCodexDesktopProcessIds(true))
                if (IsCodexDesktopPackageProcessUncached(pid)) DesktopWin32.TryKillProcess(pid, false);

            var kdl = DateTime.UtcNow + TimeSpan.FromMilliseconds(900);
            while (DateTime.UtcNow < kdl && GetCodexDesktopProcessIds(true).Count > 0) await Task.Delay(50).ConfigureAwait(false);
            await Task.Delay(80).ConfigureAwait(false);
            ProcessSnapshotCache.Invalidate();
        }

        onAfterStoppedBeforeRelaunch?.Invoke();
        if (!wasRunning && !launchWhenNotRunning && uiPids.Count == 0) return new(true, false, false, "已清理后台残留 Codex 服务进程。");
        if (!TryLaunchCodexDesktopApp(out var err)) return new(false, wasRunning, false, $"重新启动 Codex 桌面端失败：{err}");
        ProcessSnapshotCache.Invalidate();
        return new(true, wasRunning, true, uiPids.Count > 0 ? "已重启 Codex 桌面端。" : "已启动 Codex 桌面端。");
    }

    public static Point CalculateBadgeLocation(CodexHostWindow host, Size badgeSize, SwitcherSettings s)
    {
        var dpi = host.Dpi == 0 ? 96u : host.Dpi;
        int Dip(double v) => (int)Math.Round(v * dpi / 96d, MidpointRounding.AwayFromZero);
        var (vis, work) = (host.VisibleBounds, host.WorkingArea);
        int x, y;
        switch (s.BadgeAnchor)
        {
            case BadgeAnchorCorner.TitleBarRight:
                var capL = host.CaptionButtonBounds?.Left ?? (vis.Right - Dip(138));
                var capT = host.CaptionButtonBounds?.Top ?? vis.Top;
                var capH = host.CaptionButtonBounds is { Height: > 0 } cb ? cb.Height : Dip(36);
                x = capL - Dip(s.BadgeOffsetXDip) - badgeSize.Width;
                y = capT + (capH - badgeSize.Height) / 2 + Dip(s.BadgeOffsetYDip);
                break;
            case BadgeAnchorCorner.TopLeft: x = vis.Left + Dip(s.BadgeOffsetXDip); y = vis.Top + Dip(s.BadgeOffsetYDip); break;
            case BadgeAnchorCorner.TopRight: x = vis.Right - Dip(s.BadgeOffsetXDip) - badgeSize.Width; y = vis.Top + Dip(s.BadgeOffsetYDip); break;
            case BadgeAnchorCorner.BottomRight: x = vis.Right - Dip(s.BadgeOffsetXDip) - badgeSize.Width; y = vis.Bottom - Dip(s.BadgeOffsetYDip) - badgeSize.Height; break;
            case BadgeAnchorCorner.BottomLeft: x = vis.Left + Dip(s.BadgeOffsetXDip); y = vis.Bottom - Dip(s.BadgeOffsetYDip) - badgeSize.Height; break;
            default: x = vis.Left + Dip(180); y = vis.Top + Dip(6); break;
        }
        int minX = Math.Max(work.Left, vis.Left + Dip(8)), maxX = Math.Min(work.Right, vis.Right - Dip(8)) - badgeSize.Width;
        int minY = Math.Max(work.Top, vis.Top + Dip(2)), maxY = Math.Min(work.Bottom, vis.Bottom - Dip(8)) - badgeSize.Height;
        if (maxX >= minX) x = Math.Clamp(x, minX, maxX);
        if (maxY >= minY) y = Math.Clamp(y, minY, maxY);
        return new Point(x, y);
    }

    public static void CaptureDraggedPlacement(CodexHostWindow host, Point topLeft, Size badgeSize, SwitcherSettings s)
    {
        var dpi = host.Dpi == 0 ? 96u : host.Dpi;
        double ToDip(double px) => Math.Round(px * 96d / dpi, 1);
        var vis = host.VisibleBounds;
        var capH = host.CaptionButtonBounds is { Height: > 0 } cb ? cb.Height : (int)Math.Round(36 * dpi / 96d);
        if (topLeft.Y <= vis.Top + Math.Max(capH + (int)(20 * dpi / 96d), (int)(56 * dpi / 96d)))
        {
            var capL = host.CaptionButtonBounds?.Left ?? (vis.Right - (int)Math.Round(138 * dpi / 96d));
            var capT = host.CaptionButtonBounds?.Top ?? vis.Top;
            s.BadgeAnchor = BadgeAnchorCorner.TitleBarRight;
            s.BadgeOffsetXDip = Math.Max(-120, ToDip(capL - (topLeft.X + badgeSize.Width)));
            s.BadgeOffsetYDip = ToDip(topLeft.Y - (capT + (capH - badgeSize.Height) / 2.0));
            return;
        }
        var (cx, cy, mx, my) = (topLeft.X + badgeSize.Width / 2.0, topLeft.Y + badgeSize.Height / 2.0, vis.Left + vis.Width / 2.0, vis.Top + vis.Height / 2.0);
        s.BadgeAnchor = cy < my ? (cx < mx ? BadgeAnchorCorner.TopLeft : BadgeAnchorCorner.TopRight) : (cx < mx ? BadgeAnchorCorner.BottomLeft : BadgeAnchorCorner.BottomRight);
        s.BadgeOffsetXDip = Math.Max(4, ToDip(cx < mx ? topLeft.X - vis.Left : vis.Right - (topLeft.X + badgeSize.Width)));
        s.BadgeOffsetYDip = Math.Max(4, ToDip(cy < my ? topLeft.Y - vis.Top : vis.Bottom - (topLeft.Y + badgeSize.Height)));
    }

    private static bool TryLaunchCodexDesktopApp(out string error)
    {
        error = string.Empty;
        try
        {
            var psi = new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"shell:AppsFolder\\{DefaultCodexAumid}", UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            StartupElevationService.TryLaunchAsDesktopUser(psi, out _);
            return true;
        }
        catch (Exception ex) { error = ex.Message; }
        if (CodexConfigService.FindCodexCliExecutable() is { } cli)
        {
            try
            {
                var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
                if (cli.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "cmd.exe"; psi.Arguments = $"/d /s /c \"\"{cli}\" app\""; }
                else { psi.FileName = cli; psi.ArgumentList.Add("app"); }
                StartupElevationService.TryLaunchAsDesktopUser(psi, out _); error = string.Empty; return true;
            }
            catch (Exception ex) { error = ex.Message; }
        }
        return false;
    }

    private static HashSet<uint> GetCodexDesktopProcessIds(bool includeHelpers)
    {
        var res = new HashSet<uint>();
        foreach (var p in ProcessSnapshotCache.GetSnapshot(forceRefresh: true))
        {
            if (!includeHelpers && !p.Name.Equals("Codex", StringComparison.OrdinalIgnoreCase) && !p.Name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase)) continue;
            var pid = (uint)p.Id;
            if (includeHelpers ? IsCodexDesktopPackageProcessUncached(pid) : IsCodexDesktopUiProcessUncached(pid)) res.Add(pid);
        }
        return res;
    }

    private static bool IsCodexDesktopUiProcessCached(uint pid)
    {
        var now = Environment.TickCount64;
        if (ProcessKindCache.TryGetValue(pid, out var e) && now - e.Tick < 4000) return e.IsUi;
        if (ProcessKindCache.Count > 256) ProcessKindCache.Clear();
        var isUi = IsCodexDesktopUiProcessUncached(pid);
        ProcessKindCache[pid] = (now, isUi, isUi || IsCodexDesktopPackageProcessUncached(pid));
        return isUi;
    }

    private static bool IsCodexDesktopUiProcessUncached(uint pid)
    {
        var path = DesktopWin32.TryGetProcessImagePath(pid);
        if (string.IsNullOrWhiteSpace(path)) return false;
        var fn = Path.GetFileName(path);
        if (path.Contains(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
            return fn.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase) || fn.Equals("Codex.exe", StringComparison.OrdinalIgnoreCase);
        return fn.Equals("Codex.exe", StringComparison.OrdinalIgnoreCase) && !path.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase) && !path.Contains(@"\npm\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCodexDesktopPackageProcessUncached(uint pid)
    {
        var path = DesktopWin32.TryGetProcessImagePath(pid);
        return !string.IsNullOrWhiteSpace(path) && (path.Contains(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) || IsCodexDesktopUiProcessUncached(pid));
    }
}
