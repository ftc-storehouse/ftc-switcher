using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FtcSwitcher;

internal sealed record NativeCliLoginCaptureResult(bool Success, AntigravityTokenResponse? Token, string? Email, string Message);
internal sealed record OfficialCliUsageResult(
    bool Success,
    AntigravityQuotaSnapshot? Snapshot,
    string? ErrorMessage,
    bool IsHardLocked = false,
    bool IsAuthError = false,
    bool IsRateLimited = false);

/// <summary>
/// Bridges to the officially installed Google Antigravity CLI (<c>agy.exe</c>) inside a strictly
/// isolated temporary sandbox (<c>USERPROFILE</c> + <c>SSH_CONNECTION</c> file-token mode) so
/// FTC Switcher can independently refresh official Antigravity/Cockpit refresh_tokens and sign in
/// new accounts WITHOUT requiring Cockpit Tools or hardcoding any OAuth client secrets in source.
/// </summary>
internal static class AntigravityNativeCliAuthService
{
    private static readonly SemaphoreSlim RefreshConcurrency = new(3, 3);
    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)", RegexOptions.Compiled);
    private static readonly Regex OAuthUrlRegex = new(@"https://accounts\.google\.com/o/oauth2/(?:v2/)?auth\?[^\s""'<>\x00-\x1F\x7F]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static string? _cachedAgyPath;
    private static long _cachedAgyCheckedTick;

    public static bool IsAvailable(string? appDataOverride = null) =>
        string.IsNullOrWhiteSpace(appDataOverride) && !string.IsNullOrWhiteSpace(FindAgyExecutablePath());

    public static string? FindAgyExecutablePath()
    {
        var now = Environment.TickCount64;
        if (_cachedAgyCheckedTick > 0 && now - _cachedAgyCheckedTick < 15_000)
            return _cachedAgyPath;

        var found = ProbeAgyExecutablePath();
        _cachedAgyPath = found;
        _cachedAgyCheckedTick = now;
        return found;
    }

    private static string? ProbeAgyExecutablePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var directCandidates = new[]
        {
            Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "agy.exe"),
            Path.Combine(userProfile, ".local", "bin", "agy.exe"),
            Path.Combine(userProfile, ".gemini", "antigravity", "bin", "agy.exe"),
            Path.Combine(localAppData, "Programs", "antigravity", "resources", "bin", "agy.exe")
        };
        foreach (var c in directCandidates)
            if (File.Exists(c)) return c;

        // WinGet package directory (Google.AntigravityCLI_*)
        try
        {
            var wingetPkgs = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetPkgs))
            {
                foreach (var dir in Directory.EnumerateDirectories(wingetPkgs, "Google.AntigravityCLI_*"))
                {
                    var direct = Path.Combine(dir, "agy.exe");
                    if (File.Exists(direct)) return direct;
                    var nested = Directory.EnumerateFiles(dir, "agy.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(nested) && File.Exists(nested)) return nested;
                }
            }
        }
        catch { }

        // PATH scan
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var trimmed = segment.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(trimmed)) continue;
                var p = Path.Combine(trimmed, "agy.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }

        return null;
    }

    /// <summary>
    /// Refreshes an Antigravity refresh_token natively via official <c>agy.exe usage --json</c>
    /// in an isolated temporary sandbox (never touches the main Antigravity window or Windows Credential Manager).
    /// </summary>
    public static async Task<(AntigravityTokenResponse? Token, string? Error)> TryRefreshTokenAsync(
        string refreshToken,
        string? emailHint = null,
        bool isGcpTos = false,
        CancellationToken ct = default,
        string? agyExeOverride = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return (null, "缺少 refresh_token");
        var exe = !string.IsNullOrWhiteSpace(agyExeOverride) ? agyExeOverride : FindAgyExecutablePath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return (null, "未检测到本机官方 Antigravity CLI (agy.exe)。");

        await RefreshConcurrency.WaitAsync(ct).ConfigureAwait(false);
        string? sandboxRoot = null;
        Process? proc = null;
        HiddenChildProcessJob? childJob = null;
        try
        {
            sandboxRoot = CreateIsolatedSandbox(out var tokenFilePath, emailHint, refreshToken.Trim());
            var seedPayload = BuildAgyCliTokenPayload(refreshToken.Trim(), emailHint, isGcpTos);
            AtomicIo.WriteText(tokenFilePath, seedPayload);

            var psi = BuildIsolatedStartInfo(exe, "usage --json", sandboxRoot, redirectStdin: false);
            childJob = new HiddenChildProcessJob();
            proc = Process.Start(psi);
            if (proc is null) return (null, "无法启动官方 Antigravity CLI (agy.exe)。");
            childJob.TryAssign(proc);

            // Drain stdout/stderr asynchronously to prevent pipe deadlock
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);

            var sw = Stopwatch.StartNew();
            const int timeoutMs = 16_000;
            AntigravityTokenResponse? renewed = null;

            while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
            {
                await Task.Delay(110, ct).ConfigureAwait(false);
                if (TryReadRenewedTokenFile(tokenFilePath, refreshToken.Trim(), isGcpTos, out var parsed) && parsed is not null)
                {
                    renewed = parsed;
                    break;
                }
                if (proc.HasExited)
                {
                    // Final check right after exit
                    if (TryReadRenewedTokenFile(tokenFilePath, refreshToken.Trim(), isGcpTos, out var finalParsed) && finalParsed is not null)
                        renewed = finalParsed;
                    break;
                }
            }

            KillProcessQuietly(proc);
            if (renewed is not null) return (renewed, null);

            var stderr = string.Empty;
            try { if (errTask.IsCompletedSuccessfully) stderr = errTask.Result.Trim(); } catch { }
            var errMsg = string.IsNullOrWhiteSpace(stderr)
                ? "官方 Antigravity CLI 未能续期该令牌（可能已吊销或网络不可达）。"
                : $"官方 Antigravity CLI 续期失败：{(stderr.Length > 180 ? stderr[..180] : stderr)}";
            return (null, errMsg);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, "操作已取消");
        }
        catch (Exception ex)
        {
            return (null, $"官方 Antigravity CLI 续期异常：{ex.Message}");
        }
        finally
        {
            KillProcessQuietly(proc);
            childJob?.Dispose();
            proc?.Dispose();
            CleanupIsolatedSandbox(sandboxRoot);
            RefreshConcurrency.Release();
        }
    }

    /// <summary>
    /// Queries quota for the currently signed-in desktop Antigravity account by invoking the unmodified official
    /// <c>agy.exe usage --json</c> in the real user profile (never spoofing temp HOME / installation_id or killing mid-flight).
    /// </summary>
    public static async Task<OfficialCliUsageResult> QueryActiveOfficialUsageAsync(
        CancellationToken ct = default,
        string? agyExeOverride = null,
        string? fallbackTier = null,
        string? fallbackProjectId = null,
        bool? fallbackIsGcpTos = null)
    {
        var exe = !string.IsNullOrWhiteSpace(agyExeOverride) ? agyExeOverride : FindAgyExecutablePath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return new(false, null, "未检测到本机官方 Antigravity CLI (agy.exe)。");

        Process? proc = null;
        HiddenChildProcessJob? childJob = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "usage --json",
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            TryPropagateSystemProxy(psi.Environment);
            psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
            psi.Environment["AGY_DISABLE_AUTO_UPDATE"] = "true";
            psi.Environment["NO_UPDATE_NOTIFIER"] = "1";

            childJob = new HiddenChildProcessJob();
            proc = Process.Start(psi);
            if (proc is null) return new(false, null, "无法启动官方 Antigravity CLI (agy.exe)。");
            childJob.TryAssign(proc);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = (await outTask.ConfigureAwait(false)).Trim();
            var stderr = (await errTask.ConfigureAwait(false)).Trim();

            if (TryParseOfficialUsageJson(stdout, stderr, fallbackTier, fallbackProjectId, fallbackIsGcpTos,
                out var snap, out var errReason, out var isHardLocked, out var isAuthErr, out var isRateLimited))
            {
                return new(true, snap, isHardLocked ? errReason : null, isHardLocked, isAuthErr, isRateLimited);
            }
            return new(false, snap, errReason ?? (proc.ExitCode != 0 ? $"官方 CLI 返回退出码 {proc.ExitCode}" : "官方 CLI 未返回有效配额数据"), isHardLocked, isAuthErr, isRateLimited);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(false, null, "操作已取消");
        }
        catch (OperationCanceledException)
        {
            return new(false, null, "官方 CLI 查询额度超时", IsRateLimited: true);
        }
        catch (Exception ex)
        {
            return new(false, null, $"官方 CLI 查询额度异常：{ex.Message}");
        }
        finally
        {
            KillProcessQuietly(proc);
            childJob?.Dispose();
            proc?.Dispose();
        }
    }

    internal static bool TryParseOfficialUsageJson(
        string? stdout,
        string? stderr,
        string? fallbackTier,
        string? fallbackProjectId,
        bool? fallbackIsGcpTos,
        out AntigravityQuotaSnapshot? snapshot,
        out string? errorReason,
        out bool isHardLocked,
        out bool isAuthError,
        out bool isRateLimited)
    {
        snapshot = null;
        errorReason = null;
        isHardLocked = false;
        isAuthError = false;
        isRateLimited = false;

        var rawOut = (stdout ?? string.Empty).Trim();
        var rawErr = (stderr ?? string.Empty).Trim();
        var combinedLower = (rawOut + "\n" + rawErr).ToLowerInvariant();

        if (combinedLower.Contains("tos_violation") || combinedLower.Contains("terms of service") || combinedLower.Contains("suspended"))
        {
            isHardLocked = true;
            errorReason = "账号已被封禁 (TOS)";
            snapshot = new(0, null, 0, null, 0, null, fallbackTier, fallbackProjectId, true, errorReason, QuotaRequestGuard.UtcNow, null, fallbackIsGcpTos);
            return false;
        }
        if (combinedLower.Contains("validation_required") || combinedLower.Contains("verify your account"))
        {
            isHardLocked = true;
            errorReason = "需要人机验证";
            snapshot = new(null, null, null, null, null, null, fallbackTier, fallbackProjectId, true, errorReason, QuotaRequestGuard.UtcNow, null, fallbackIsGcpTos);
            return false;
        }
        if (combinedLower.Contains("invalid_grant") || combinedLower.Contains("not authenticated") || combinedLower.Contains("authentication required"))
        {
            isAuthError = true;
            isHardLocked = combinedLower.Contains("invalid_grant");
            errorReason = isHardLocked ? "OAuth 授权已失效 (invalid_grant)，需重新授权" : "官方 CLI 当前未登录";
            return false;
        }
        if (combinedLower.Contains("429") || combinedLower.Contains("resource_exhausted") || combinedLower.Contains("rate limit"))
        {
            isRateLimited = true;
            errorReason = "请求过于频繁 (HTTP 429)";
            return false;
        }

        if (string.IsNullOrWhiteSpace(rawOut)) return false;
        var jsonStart = rawOut.IndexOf('{');
        if (jsonStart < 0) return false;
        var jsonText = rawOut[jsonStart..];

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var status = JsonRead.Str(root, "status") ?? "";
            var errField = JsonRead.Str(root, "error");
            if (!status.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                errorReason = !string.IsNullOrWhiteSpace(errField) ? errField : "官方 CLI 返回失败状态";
                return false;
            }

            if (!root.TryGetProperty("command", out var cmd) || cmd.ValueKind != JsonValueKind.Object
                || !cmd.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return false;

            var buckets = new List<AntigravityQuotaBucket>();
            foreach (var g in groups.EnumerateArray())
            {
                if (g.ValueKind != JsonValueKind.Object) continue;
                var gName = JsonRead.Str(g, "name", "displayName");
                if (!g.TryGetProperty("buckets", out var bs) || bs.ValueKind != JsonValueKind.Array) continue;
                foreach (var b in bs.EnumerateArray())
                {
                    if (b.ValueKind != JsonValueKind.Object) continue;
                    if (JsonRead.Bool(b, "disabled") == true) continue;
                    var bid = JsonRead.Str(b, "id", "bucketId") ?? "";
                    var lb = bid.Trim().ToLowerInvariant();
                    if (lb.Length == 0 || lb is "argon:weekly" or "argon:5h" || (lb.StartsWith("gemini-argon-") && (lb.EndsWith("-weekly") || lb.EndsWith("-5h"))))
                        continue;
                    var win = JsonRead.Str(b, "window") ?? "";
                    var rstStr = JsonRead.Str(b, "reset_time", "resetTime");
                    double? rem = JsonRead.Double(b, "remaining_fraction", "remainingFraction") is { } rf
                        ? Math.Clamp(rf, 0, 1)
                        : (!string.IsNullOrWhiteSpace(rstStr) && win.Length > 0 ? 0.0 : null);
                    if (!rem.HasValue) continue;
                    var rstUnix = JsonRead.UnixSeconds(b, "reset_time", "resetTime");
                    if (rstUnix is <= 0) rstUnix = null;
                    buckets.Add(new(bid, win, Math.Round(rem.Value * 100.0, 1), rstUnix, JsonRead.Str(b, "name", "displayName") ?? gName));
                }
            }

            if (buckets.Count == 0) return false;
            var (fh, fhR, wk, wkR) = AntigravityQuotaService.SummarizeBuckets(buckets);
            snapshot = new(fh, fhR, wk, wkR, fh ?? wk, fhR ?? wkR, fallbackTier, fallbackProjectId, false, null, QuotaRequestGuard.UtcNow, buckets, fallbackIsGcpTos);
            return true;
        }
        catch (Exception ex)
        {
            errorReason = $"解析官方 CLI 配额 JSON 失败：{ex.Message}";
            return false;
        }
    }

    internal static string GetOrCreateStableInstallationId(string? emailHint, string? refreshToken, string? appDataOverride = null)
    {
        var seed = !string.IsNullOrWhiteSpace(emailHint)
            ? emailHint.Trim().ToLowerInvariant()
            : !string.IsNullOrWhiteSpace(refreshToken)
                ? refreshToken.Trim()
                : "default";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..16].ToLowerInvariant();
        try
        {
            var path = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cache", "agy-installation-ids.json");
            Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(path))
            {
                try { map = JsonSerializer.Deserialize<Dictionary<string, string>>(AtomicIo.ReadTextShared(path)) ?? map; }
                catch { }
            }
            if (map.TryGetValue(key, out var existing) && Guid.TryParse(existing, out _))
                return existing;
            var created = Guid.NewGuid().ToString("D");
            map[key] = created;
            AtomicIo.WriteText(path, JsonSerializer.Serialize(map, JsonRead.Indented));
            return created;
        }
        catch
        {
            // Deterministic UUID-shaped fallback if cache dir is unavailable
            var h = SHA256.HashData(Encoding.UTF8.GetBytes("ftc-agy-install:" + seed));
            var g = h[..16];
            g[6] = (byte)((g[6] & 0x0F) | 0x40);
            g[8] = (byte)((g[8] & 0x3F) | 0x80);
            return new Guid(g).ToString("D");
        }
    }

    internal static string CreateIsolatedSandbox(out string tokenFilePath, string? emailHint = null, string? refreshToken = null)
    {
        var root = Path.Combine(Path.GetTempPath(), $"ftc-agy-{Guid.NewGuid().ToString("N")[..10]}");
        var cfgDir = Path.Combine(root, ".gemini", "config");
        var cliDir = Path.Combine(root, ".gemini", "antigravity-cli");
        var roamingDir = Path.Combine(root, "AppData", "Roaming", "Antigravity");
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(cliDir);
        Directory.CreateDirectory(roamingDir);

        // Skip one-time migrations & plugin/MCP initialization for ~1s startup
        File.WriteAllText(Path.Combine(cfgDir, ".migrated"), "1", AtomicIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(cfgDir, "config.json"), "{}", AtomicIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(cfgDir, "mcp_config.json"), "{}", AtomicIo.Utf8NoBom);

        // Preserve a stable per-account installation_id across runs to avoid appearing as a brand-new device each time
        if (!string.IsNullOrWhiteSpace(emailHint) || !string.IsNullOrWhiteSpace(refreshToken))
        {
            try
            {
                var installId = GetOrCreateStableInstallationId(emailHint, refreshToken);
                File.WriteAllText(Path.Combine(cliDir, "installation_id"), installId, AtomicIo.Utf8NoBom);
            }
            catch { }
        }

        // Junction host agy builtin folder if present so agy.exe skips unpacking 500+ builtin files
        var hostBuiltin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity-cli", "builtin");
        if (Directory.Exists(hostBuiltin))
            MultiInstanceManager.TryEnsureDirectoryJunction(Path.Combine(cliDir, "builtin"), hostBuiltin, root);

        // Pre-seed fresh updater timestamp as secondary defense against background self-update
        try
        {
            var updDir = Path.Combine(cliDir, "updater");
            Directory.CreateDirectory(updDir);
            File.WriteAllText(Path.Combine(updDir, "last_check.timestamp"), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), AtomicIo.Utf8NoBom);
        }
        catch { }

        tokenFilePath = Path.Combine(cliDir, "antigravity-oauth-token");
        return root;
    }

    internal static void CleanupIsolatedSandbox(string? sandboxRoot)
    {
        if (string.IsNullOrWhiteSpace(sandboxRoot) || !Directory.Exists(sandboxRoot)) return;
        try
        {
            // CRITICAL: Always unlink NTFS junctions (e.g. builtin) BEFORE deleting the temp sandbox!
            MultiInstanceManager.RemoveDirectoryJunctionsSafely(sandboxRoot);
            Directory.Delete(sandboxRoot, true);
        }
        catch { }
    }

    internal static ProcessStartInfo BuildIsolatedStartInfo(string exePath, string arguments, string sandboxRoot, bool redirectStdin)
    {
        var fullRoot = Path.GetFullPath(sandboxRoot);
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            WorkingDirectory = fullRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = redirectStdin,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["USERPROFILE"] = fullRoot;
        psi.Environment["HOME"] = fullRoot;
        if (fullRoot.Length >= 2 && fullRoot[1] == ':')
        {
            psi.Environment["HOMEDRIVE"] = fullRoot[..2];
            psi.Environment["HOMEPATH"] = fullRoot[2..];
        }
        psi.Environment["APPDATA"] = Path.Combine(fullRoot, "AppData", "Roaming");
        psi.Environment["GEMINI_HOME"] = Path.Combine(fullRoot, ".gemini");
        psi.Environment["ANTIGRAVITY_CLI_CONFIG_DIR"] = Path.Combine(fullRoot, ".gemini", "antigravity-cli");
        // Double-locked file-based token storage inside sandboxRoot, completely isolating from Windows Credential Manager & main Antigravity!
        psi.Environment["SSH_CONNECTION"] = "127.0.0.1 1234 127.0.0.1 22";
        psi.Environment["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"] = "1";
        // Propagate Windows system HTTP(S) proxy to Go net/http if active and env vars are not already set.
        TryPropagateSystemProxy(psi.Environment);
        // Disable agy.exe background self-updater (--bg-updater / --version) to completely eliminate Windows Terminal flash windows.
        // Verified via agy.exe binary check: os.Getenv("AGY_CLI_DISABLE_AUTO_UPDATE") == "true" (strictly 4-byte "true", NOT "1"!).
        psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        psi.Environment["AGY_DISABLE_AUTO_UPDATE"] = "true";
        psi.Environment["NO_UPDATE_NOTIFIER"] = "1";
        psi.Environment["CI"] = "true";
        return psi;
    }

    private static void TryPropagateSystemProxy(IDictionary<string, string?> env)
    {
        try
        {
            var hasHttps = env.TryGetValue("HTTPS_PROXY", out var v1) && !string.IsNullOrWhiteSpace(v1)
                || env.TryGetValue("https_proxy", out var v2) && !string.IsNullOrWhiteSpace(v2);
            if (hasHttps) return;

            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key is null) return;
            var enabled = key.GetValue("ProxyEnable");
            if (enabled is null || Convert.ToInt32(enabled, CultureInfo.InvariantCulture) == 0) return;
            var server = key.GetValue("ProxyServer")?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(server)) return;

            // Handle both "127.0.0.1:7890" and protocol-scoped "http=127.0.0.1:7890;https=127.0.0.1:7890"
            string? resolved = null;
            if (server.Contains('='))
            {
                foreach (var part in server.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    var scheme = part[..eq].Trim().ToLowerInvariant();
                    var addr = part[(eq + 1)..].Trim();
                    if (scheme == "https" && !string.IsNullOrWhiteSpace(addr)) { resolved = addr; break; }
                    if (scheme is "http" or "socks" && resolved is null && !string.IsNullOrWhiteSpace(addr)) resolved = addr;
                }
            }
            else
            {
                resolved = server;
            }
            if (string.IsNullOrWhiteSpace(resolved)) return;
            if (!resolved.Contains("://", StringComparison.Ordinal))
                resolved = "http://" + resolved;

            env["HTTPS_PROXY"] = resolved;
            if (!env.TryGetValue("HTTP_PROXY", out var h1) || string.IsNullOrWhiteSpace(h1))
                env["HTTP_PROXY"] = resolved;
        }
        catch { }
    }

    internal static string BuildAgyCliTokenPayload(string refreshToken, string? emailHint, bool isGcpTos)
    {
        var doc = new Dictionary<string, object?>
        {
            ["token"] = new Dictionary<string, object?>
            {
                ["access_token"] = "__ftc_force_refresh__",
                ["token_type"] = "Bearer",
                ["refresh_token"] = refreshToken,
                ["expiry"] = "2020-01-01T00:00:00Z"
            },
            ["auth_method"] = isGcpTos ? "enterprise" : "consumer"
        };
        if (!string.IsNullOrWhiteSpace(emailHint))
            doc["id_token_email"] = emailHint.Trim();
        return JsonSerializer.Serialize(doc, JsonRead.Compact);
    }

    internal static bool TryReadRenewedTokenFile(string tokenFilePath, string? fallbackRefreshToken, bool isGcpTos, out AntigravityTokenResponse? token) =>
        TryParseAgyTokenFile(tokenFilePath, fallbackRefreshToken, isGcpTos, requireFreshAccessToken: true, out token, out _);

    internal static bool TryParseAgyTokenFile(
        string tokenFilePath,
        string? fallbackRefreshToken,
        bool isGcpTos,
        bool requireFreshAccessToken,
        out AntigravityTokenResponse? token,
        out string? email)
    {
        token = null;
        email = null;
        if (!File.Exists(tokenFilePath)) return false;
        try
        {
            var raw = AtomicIo.ReadTextShared(tokenFilePath).Trim();
            if (raw.Length < 10 || !raw.StartsWith('{')) return false;
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var tokObj = root.TryGetProperty("token", out var te) && te.ValueKind == JsonValueKind.Object ? te : root;
            var at = JsonRead.Str(tokObj, "access_token", "accessToken")?.Trim();
            var rt = JsonRead.Str(tokObj, "refresh_token", "refreshToken")?.Trim() ?? fallbackRefreshToken?.Trim();
            if (string.IsNullOrWhiteSpace(at) || at == "__ftc_force_refresh__" || at.Length < 20)
                return false;

            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var expUnix = JsonRead.UnixSeconds(tokObj, "expiry", "expiry_timestamp", "expires_at") ?? 0L;
            if (requireFreshAccessToken && expUnix <= nowUnix + 60)
                return false;

            var expiresIn = expUnix > nowUnix ? Math.Max(60L, expUnix - nowUnix) : 3599L;
            var idToken = JsonRead.Str(root, "id_token", "idToken") ?? JsonRead.Str(tokObj, "id_token", "idToken");
            email = JsonRead.Str(root, "id_token_email", "email") ?? JsonRead.Str(tokObj, "email");
            var authMethod = JsonRead.Str(root, "auth_method") ?? "";
            var clientKey = isGcpTos || authMethod.Contains("enterprise", StringComparison.OrdinalIgnoreCase) || authMethod.Contains("gcp", StringComparison.OrdinalIgnoreCase)
                ? AntigravityOAuthService.GcpEnterpriseClientKey
                : AntigravityOAuthService.StandardClientKey;

            token = new AntigravityTokenResponse(
                at,
                expiresIn,
                JsonRead.Str(tokObj, "token_type", "tokenType") ?? "Bearer",
                rt,
                idToken?.Trim(),
                clientKey,
                AntigravityOAuthService.AiCodeScope);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string StripAnsi(string text)
        => string.IsNullOrEmpty(text) ? string.Empty : AnsiEscapeRegex.Replace(text, "\n");

    internal static string? TryExtractOAuthUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = StripAnsi(text);
        var m = OAuthUrlRegex.Match(clean);
        return m.Success ? m.Value.Trim().TrimEnd('.', ',', ';', ')') : null;
    }

    internal static string AppendLoginHint(string authUrl, string? loginHint)
    {
        if (string.IsNullOrWhiteSpace(authUrl) || string.IsNullOrWhiteSpace(loginHint) || !loginHint.Contains('@'))
            return authUrl;
        // Strip existing login_hint if any, then append cleanly
        var clean = Regex.Replace(authUrl, @"([?&])login_hint=[^&]*(&?)", m =>
            m.Groups[1].Value == "?" && m.Groups[2].Value == "&" ? "?" : (m.Groups[2].Value == "&" ? "&" : ""), RegexOptions.IgnoreCase);
        var sep = clean.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{clean}{sep}login_hint={Uri.EscapeDataString(loginHint.Trim())}";
    }

    internal static void KillProcessQuietly(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1000);
            }
        }
        catch { }
    }
}

/// <summary>
/// Interactive native official Antigravity OAuth login session backed by <c>agy.exe</c> inside an
/// isolated sandbox attached to a Windows ConPTY pseudo-terminal.
/// Running inside ConPTY is critical: modern <c>agy.exe</c> (<c>printmode.go</c>) requires a TTY stdin
/// to activate its manual authorization-code reader; redirected anonymous pipes are silently ignored.
/// </summary>
internal sealed class AntigravityNativeCliLoginSession : IDisposable
{
    private const uint PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int STARTF_USESTDHANDLES = 0x00000100;
    private const uint STILL_ACTIVE = 259;

    private readonly string _sandboxRoot;
    private readonly string _tokenFilePath;
    private readonly HiddenChildProcessJob? _childJob;
    private readonly string _baseAuthUrl;
    private readonly long _started = Environment.TickCount64;
    private readonly object _diagLock = new();
    private readonly StringBuilder _diagOutput = new();

    // ConPTY mode handles (preferred — real TTY so agy.exe reads pasted authorization codes immediately)
    private IntPtr _hPc;
    private IntPtr _hProcess;
    private IntPtr _hThread;
    private FileStream? _ptyWriter;
    private FileStream? _ptyReader;

    // Legacy redirected-pipe fallback (only used if CreatePseudoConsole is unavailable on legacy OS)
    private Process? _fallbackProcess;

    private long? _submittedAt;
    public bool CodeSubmitted => _submittedAt.HasValue;
    public int SecondsLeft => Math.Max(0, 60 - (int)((Environment.TickCount64 - _started) / 1000));
    public string? State => AntigravityOAuthService.ParseQueryString(new Uri(_baseAuthUrl).Query).GetValueOrDefault("state");
    private int _disposed;

    public string AuthorizationUrl { get; private set; }
    public bool IsConPtyBacked => _hPc != IntPtr.Zero;
    public bool IsProcessAlive
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            if (_hProcess != IntPtr.Zero)
                return GetExitCodeProcess(_hProcess, out var code) && code == STILL_ACTIVE;
            try { return _fallbackProcess is not null && !_fallbackProcess.HasExited; }
            catch { return false; }
        }
    }

    private AntigravityNativeCliLoginSession(
        string sandboxRoot,
        string tokenFilePath,
        HiddenChildProcessJob? childJob,
        string baseAuthUrl,
        string? loginHint,
        IntPtr hPc,
        IntPtr hProcess,
        IntPtr hThread,
        FileStream? ptyWriter,
        FileStream? ptyReader,
        Process? fallbackProcess,
        string initialDiag)
    {
        _sandboxRoot = sandboxRoot;
        _tokenFilePath = tokenFilePath;
        _childJob = childJob;
        _baseAuthUrl = baseAuthUrl;
        _hPc = hPc;
        _hProcess = hProcess;
        _hThread = hThread;
        _ptyWriter = ptyWriter;
        _ptyReader = ptyReader;
        _fallbackProcess = fallbackProcess;
        if (!string.IsNullOrEmpty(initialDiag)) _diagOutput.Append(initialDiag);
        AuthorizationUrl = AntigravityNativeCliAuthService.AppendLoginHint(baseAuthUrl, loginHint);
    }

    public static async Task<(AntigravityNativeCliLoginSession? Session, string? Error)> StartAsync(
        string? loginHint = null,
        CancellationToken ct = default,
        string? agyExeOverride = null)
    {
        var exe = !string.IsNullOrWhiteSpace(agyExeOverride) ? agyExeOverride : AntigravityNativeCliAuthService.FindAgyExecutablePath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return (null, "未检测到本机官方 Antigravity CLI (agy.exe)。请先安装 Antigravity CLI 或配置本地 OAuth 客户端。");

        var conPtyAttempt = await StartViaConPtyAsync(exe, loginHint, ct).ConfigureAwait(false);
        if (conPtyAttempt.Session is not null || !conPtyAttempt.ShouldFallbackToPipe)
            return (conPtyAttempt.Session, conPtyAttempt.Error);

        return await StartViaRedirectedPipeAsync(exe, loginHint, ct).ConfigureAwait(false);
    }

    private static async Task<(AntigravityNativeCliLoginSession? Session, string? Error, bool ShouldFallbackToPipe)> StartViaConPtyAsync(
        string exe,
        string? loginHint,
        CancellationToken ct)
    {
        string? sandboxRoot = null;
        HiddenChildProcessJob? childJob = null;
        IntPtr hPc = IntPtr.Zero, hProcess = IntPtr.Zero, hThread = IntPtr.Zero;
        IntPtr inWrite = IntPtr.Zero, outRead = IntPtr.Zero;
        FileStream? ptyWriter = null;
        FileStream? ptyReader = null;
        IntPtr attrList = IntPtr.Zero;
        IntPtr envBlockPtr = IntPtr.Zero;

        try
        {
            sandboxRoot = AntigravityNativeCliAuthService.CreateIsolatedSandbox(out var tokenFilePath);
            var psi = AntigravityNativeCliAuthService.BuildIsolatedStartInfo(exe, "--input-format stream-json --output-format stream-json", sandboxRoot, redirectStdin: true);

            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = false };
            if (!CreatePipe(out var inRead, out inWrite, ref sa, 0))
                return (null, null, true);
            if (!CreatePipe(out outRead, out var outWrite, ref sa, 0))
            {
                CloseHandle(inRead); CloseHandle(inWrite); inWrite = IntPtr.Zero;
                return (null, null, true);
            }

            // Wide 1024-column ConPTY prevents Windows ConPTY from line-wrapping long Google OAuth URLs.
            var hr = CreatePseudoConsole(new COORD { X = 1024, Y = 40 }, inRead, outWrite, 0, out hPc);
            CloseHandle(inRead);
            CloseHandle(outWrite);
            if (hr != 0 || hPc == IntPtr.Zero)
                return (null, null, true);

            var lpSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
            attrList = Marshal.AllocHGlobal(lpSize);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref lpSize)
                || !UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hPc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                return (null, null, true);

            var envBlock = BuildUnicodeEnvironmentBlock(psi.Environment);
            envBlockPtr = Marshal.StringToHGlobalUni(envBlock);

            var si = new STARTUPINFOEXW();
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEXW>();
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            si.lpAttributeList = attrList;

            var cmdLine = $"\"{exe}\" {psi.Arguments}";
            if (!CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                    envBlockPtr, Path.GetFullPath(sandboxRoot), ref si, out var pi))
                return (null, null, true);

            hProcess = pi.hProcess;
            hThread = pi.hThread;

            childJob = new HiddenChildProcessJob();
            childJob.TryAssignHandle(hProcess);

            ptyWriter = new FileStream(new SafeFileHandle(inWrite, ownsHandle: true), FileAccess.Write, 4096, isAsync: false);
            inWrite = IntPtr.Zero;
            ptyReader = new FileStream(new SafeFileHandle(outRead, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);
            outRead = IntPtr.Zero;

            var urlTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var diagLock = new object();
            var diagBuf = new StringBuilder();
            var readerRef = ptyReader;
            var procRef = hProcess;
            AntigravityNativeCliLoginSession? createdSession = null;

            _ = Task.Run(() =>
            {
                var buf = new byte[4096];
                var decoder = Encoding.UTF8.GetDecoder();
                var chars = new char[4096];
                var accum = new StringBuilder();
                try
                {
                    while (true)
                    {
                        var n = readerRef.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        var cc = decoder.GetChars(buf, 0, n, chars, 0, flush: false);
                        if (cc <= 0) continue;
                        var clean = AntigravityNativeCliAuthService.StripAnsi(new string(chars, 0, cc));
                        if (string.IsNullOrEmpty(clean)) continue;

                        if (Volatile.Read(ref createdSession) is { } liveSession)
                            liveSession.AppendDiagnostic(clean);
                        else
                        {
                            lock (diagLock)
                            {
                                if (diagBuf.Length < 4096) diagBuf.Append(clean);
                            }
                        }

                        if (!urlTcs.Task.IsCompleted)
                        {
                            accum.Append(clean);
                            var found = AntigravityNativeCliAuthService.TryExtractOAuthUrl(accum.ToString());
                            if (!string.IsNullOrWhiteSpace(found))
                                urlTcs.TrySetResult(found);
                        }
                    }
                }
                catch { }
                finally
                {
                    urlTcs.TrySetResult(null);
                }
            }, CancellationToken.None);

            // Also cancel URL wait immediately if child process exits before printing URL
            _ = Task.Run(() =>
            {
                try
                {
                    WaitForSingleObject(procRef, 13_000);
                    urlTcs.TrySetResult(null);
                }
                catch { }
            }, CancellationToken.None);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));
            using var reg = timeoutCts.Token.Register(() => urlTcs.TrySetResult(null));

            var url = await urlTcs.Task.ConfigureAwait(false);
            string initDiag;
            lock (diagLock) initDiag = diagBuf.ToString();

            if (string.IsNullOrWhiteSpace(url))
            {
                CleanupRawHandles(ref hPc, ref hProcess, ref hThread, ref ptyWriter, ref ptyReader, ref inWrite, ref outRead, childJob, sandboxRoot);
                var trimmedDiag = initDiag.Trim();
                return (null, string.IsNullOrWhiteSpace(trimmedDiag)
                    ? "获取官方 OAuth 登录链接超时，请重试。"
                    : $"官方 CLI 未返回登录链接：{(trimmedDiag.Length > 160 ? trimmedDiag[..160] : trimmedDiag)}", false);
            }

            var session = new AntigravityNativeCliLoginSession(
                sandboxRoot, tokenFilePath, childJob, url, loginHint,
                hPc, hProcess, hThread, ptyWriter, ptyReader, null, initDiag);
            Volatile.Write(ref createdSession, session);
            // Ownership transferred to session
            sandboxRoot = null; childJob = null;
            hPc = hProcess = hThread = IntPtr.Zero;
            ptyWriter = ptyReader = null;
            return (session, null, false);
        }
        catch (Exception ex)
        {
            CleanupRawHandles(ref hPc, ref hProcess, ref hThread, ref ptyWriter, ref ptyReader, ref inWrite, ref outRead, childJob, sandboxRoot);
            return (null, $"启动官方 OAuth 登录失败：{ex.Message}", true);
        }
        finally
        {
            if (envBlockPtr != IntPtr.Zero) Marshal.FreeHGlobal(envBlockPtr);
            if (attrList != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attrList);
                Marshal.FreeHGlobal(attrList);
            }
            if (inWrite != IntPtr.Zero) CloseHandle(inWrite);
            if (outRead != IntPtr.Zero) CloseHandle(outRead);
            if (sandboxRoot is not null)
                CleanupRawHandles(ref hPc, ref hProcess, ref hThread, ref ptyWriter, ref ptyReader, ref inWrite, ref outRead, childJob, sandboxRoot);
        }
    }

    private static async Task<(AntigravityNativeCliLoginSession? Session, string? Error)> StartViaRedirectedPipeAsync(
        string exe,
        string? loginHint,
        CancellationToken ct)
    {
        string? sandboxRoot = null;
        Process? proc = null;
        HiddenChildProcessJob? childJob = null;
        try
        {
            sandboxRoot = AntigravityNativeCliAuthService.CreateIsolatedSandbox(out var tokenFilePath);
            var psi = AntigravityNativeCliAuthService.BuildIsolatedStartInfo(exe, "--input-format stream-json --output-format stream-json", sandboxRoot, redirectStdin: true);
            childJob = new HiddenChildProcessJob();
            proc = Process.Start(psi);
            if (proc is null)
            {
                childJob.Dispose();
                AntigravityNativeCliAuthService.CleanupIsolatedSandbox(sandboxRoot);
                return (null, "无法启动官方 Antigravity CLI 登录进程。");
            }
            childJob.TryAssign(proc);

            var urlTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errBuf = new StringBuilder();
            AntigravityNativeCliLoginSession? createdSession = null;

            void InspectLine(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                if (Volatile.Read(ref createdSession) is { } live)
                    live.AppendDiagnostic(line + "\n");
                else
                    lock (errBuf) { if (errBuf.Length < 2048) errBuf.AppendLine(line); }
                var url = AntigravityNativeCliAuthService.TryExtractOAuthUrl(line);
                if (!string.IsNullOrWhiteSpace(url)) urlTcs.TrySetResult(url);
            }

            proc.ErrorDataReceived += (_, e) => InspectLine(e.Data);
            proc.OutputDataReceived += (_, e) => InspectLine(e.Data);
            proc.Exited += (_, _) => urlTcs.TrySetResult(null);
            proc.EnableRaisingEvents = true;
            proc.BeginErrorReadLine();
            proc.BeginOutputReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));
            using var reg = timeoutCts.Token.Register(() => urlTcs.TrySetResult(null));

            var url = await urlTcs.Task.ConfigureAwait(false);
            string diag;
            lock (errBuf) diag = errBuf.ToString().Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                AntigravityNativeCliAuthService.KillProcessQuietly(proc);
                childJob?.Dispose();
                proc.Dispose();
                AntigravityNativeCliAuthService.CleanupIsolatedSandbox(sandboxRoot);
                return (null, string.IsNullOrWhiteSpace(diag)
                    ? "获取官方 OAuth 登录链接超时，请重试。"
                    : $"官方 CLI 未返回登录链接：{(diag.Length > 160 ? diag[..160] : diag)}");
            }

            var session = new AntigravityNativeCliLoginSession(
                sandboxRoot, tokenFilePath, childJob, url, loginHint,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, null, null, proc, diag);
            Volatile.Write(ref createdSession, session);
            return (session, null);
        }
        catch (Exception ex)
        {
            AntigravityNativeCliAuthService.KillProcessQuietly(proc);
            childJob?.Dispose();
            proc?.Dispose();
            AntigravityNativeCliAuthService.CleanupIsolatedSandbox(sandboxRoot);
            return (null, $"启动官方 OAuth 登录失败：{ex.Message}");
        }
    }

    private void AppendDiagnostic(string text)
    {
        lock (_diagLock)
        {
            _diagOutput.Append(text);
            if (_diagOutput.Length > 8192)
                _diagOutput.Remove(0, _diagOutput.Length - 4096);
        }
    }

    public string GetDiagnosticSnapshot()
    {
        lock (_diagLock) return _diagOutput.ToString();
    }

    public string UpdateLoginHint(string? loginHint) =>
        AuthorizationUrl = AntigravityNativeCliAuthService.AppendLoginHint(_baseAuthUrl, loginHint);

    public void OpenInDefaultBrowser() =>
        Process.Start(new ProcessStartInfo { FileName = AuthorizationUrl, UseShellExecute = true });

    // All calls originate on the dialog thread. Both browser delivery and ConPTY stdin
    // submission complete through the same sandbox token file, even after a CLI exit.
    public NativeCliLoginCaptureResult? PollLogin()
    {
        var exited = !IsProcessAlive;
        if (AntigravityNativeCliAuthService.TryParseAgyTokenFile(_tokenFilePath, null, false,
                requireFreshAccessToken: true, out var token, out var email)
            && token is not null && !string.IsNullOrWhiteSpace(token.RefreshToken))
            return new(true, token, email, "已收到官方授权。");

        if (exited || (_submittedAt is long start && Environment.TickCount64 - start >= 25_000))
        {
            var reason = BuildFailureMessage(exited);
            return new(false, null, null, reason);
        }
        return null;
    }

    private string BuildFailureMessage(bool exited)
    {
        var diag = GetDiagnosticSnapshot();
        var logTail = ReadCliLogErrorTail();
        var combined = (diag + "\n" + logTail).ToLowerInvariant();

        if (combined.Contains("tos_violation", StringComparison.Ordinal))
            return "该 Google 账号受服务条款限制，无法完成 Antigravity 授权。";
        if (combined.Contains("invalid_grant", StringComparison.Ordinal) || combined.Contains("code_verifier", StringComparison.Ordinal))
            return "授权码无效、已过期或与当前链接不匹配，请使用新链接重新授权。";
        if (combined.Contains("dial tcp", StringComparison.Ordinal) || combined.Contains("timeout", StringComparison.Ordinal) && combined.Contains("oauth2", StringComparison.Ordinal)
            || combined.Contains("proxyconnect", StringComparison.Ordinal) || combined.Contains("tls handshake", StringComparison.Ordinal)
            || combined.Contains("eof", StringComparison.Ordinal) && combined.Contains("oauth2", StringComparison.Ordinal))
            return "官方 CLI 访问 Google OAuth 网络失败，请检查代理或网络连接后重试。";

        if (CodeSubmitted)
            return exited
                ? "授权码校验未通过（可能已过期或网络受阻），请用新链接重新登录。"
                : "等待官方换取令牌超时，请检查网络/代理并用新链接重试。";

        return "官方授权链接已过期，请用新链接重新登录。";
    }

    private string ReadCliLogErrorTail()
    {
        try
        {
            var logPath = Path.Combine(_sandboxRoot, ".gemini", "antigravity-cli", "cli.log");
            if (!File.Exists(logPath)) return string.Empty;
            var text = AtomicIo.ReadTextShared(logPath);
            var lines = text.Split('\n');
            return string.Join("\n", lines.Where(l =>
                l.Contains("browser.go", StringComparison.OrdinalIgnoreCase)
                || l.Contains("printmode.go", StringComparison.OrdinalIgnoreCase)
                || l.Contains("oauth", StringComparison.OrdinalIgnoreCase)
                || l.Contains("token exchange", StringComparison.OrdinalIgnoreCase)).TakeLast(10));
        }
        catch { return string.Empty; }
    }

    public bool TrySubmitAuthorizationCode(string raw, out string error)
    {
        if (!AntigravityOAuthService.TryValidateManualCode(raw, State, out var code, out error)) return false;
        if (CodeSubmitted) { error = "已提交，正在等待官方授权结果。"; return false; }
        try
        {
            if (_ptyWriter is not null)
            {
                // ConPTY translates '\r' to VK_RETURN for both Go TTY readers and .NET Console.ReadLine().
                var bytes = Encoding.UTF8.GetBytes(code + "\r");
                _ptyWriter.Write(bytes, 0, bytes.Length);
                _ptyWriter.Flush();
            }
            else if (_fallbackProcess is not null)
            {
                _fallbackProcess.StandardInput.WriteLine(code);
                _fallbackProcess.StandardInput.Flush();
            }
            else
            {
                error = "官方授权会话已结束，请重新开始授权。";
                return false;
            }
            _submittedAt = Environment.TickCount64;
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            error = "官方授权会话已结束，正在检查结果。";
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        IntPtr dummy1 = IntPtr.Zero, dummy2 = IntPtr.Zero;
        if (_fallbackProcess is not null)
        {
            AntigravityNativeCliAuthService.KillProcessQuietly(_fallbackProcess);
            try { _fallbackProcess.Dispose(); } catch { }
            _fallbackProcess = null;
        }
        CleanupRawHandles(ref _hPc, ref _hProcess, ref _hThread, ref _ptyWriter, ref _ptyReader, ref dummy1, ref dummy2, _childJob, _sandboxRoot);
    }

    private static string BuildUnicodeEnvironmentBlock(IDictionary<string, string?> env)
    {
        var sb = new StringBuilder(4096);
        foreach (var kv in env.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(kv.Key) || kv.Value is null) continue;
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0');
        return sb.ToString();
    }

    private static void CleanupRawHandles(
        ref IntPtr hPc,
        ref IntPtr hProcess,
        ref IntPtr hThread,
        ref FileStream? ptyWriter,
        ref FileStream? ptyReader,
        ref IntPtr inWrite,
        ref IntPtr outRead,
        HiddenChildProcessJob? childJob,
        string? sandboxRoot)
    {
        try { ptyWriter?.Dispose(); } catch { }
        try { ptyReader?.Dispose(); } catch { }
        ptyWriter = null;
        ptyReader = null;
        if (inWrite != IntPtr.Zero) { try { CloseHandle(inWrite); } catch { } inWrite = IntPtr.Zero; }
        if (outRead != IntPtr.Zero) { try { CloseHandle(outRead); } catch { } outRead = IntPtr.Zero; }
        if (hProcess != IntPtr.Zero)
        {
            try { TerminateProcess(hProcess, 0); } catch { }
            try { WaitForSingleObject(hProcess, 800); } catch { }
        }
        if (hPc != IntPtr.Zero)
        {
            try { ClosePseudoConsole(hPc); } catch { }
            hPc = IntPtr.Zero;
        }
        try { childJob?.Dispose(); } catch { }
        if (hProcess != IntPtr.Zero) { try { CloseHandle(hProcess); } catch { } hProcess = IntPtr.Zero; }
        if (hThread != IntPtr.Zero) { try { CloseHandle(hThread); } catch { } hThread = IntPtr.Zero; }
        AntigravityNativeCliAuthService.CleanupIsolatedSandbox(sandboxRoot);
    }

    // ==================== Win32 ConPTY P/Invoke ====================

    [StructLayout(LayoutKind.Sequential)] private struct COORD { public short X; public short Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct STARTUPINFOEXW { public STARTUPINFOW StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern void ClosePseudoConsole(IntPtr hPC);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName, string lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment,
        string? lpCurrentDirectory, ref STARTUPINFOEXW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr hObject);
}
