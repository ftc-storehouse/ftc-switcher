using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed record NativeCliLoginCaptureResult(bool Success, AntigravityTokenResponse? Token, string? Email, string Message);

/// <summary>
/// Bridges to the officially installed Google Antigravity CLI (<c>agy.exe</c>) inside a strictly
/// isolated temporary sandbox (<c>USERPROFILE</c> + <c>SSH_CONNECTION</c> file-token mode) so
/// FTC Switcher can independently refresh official Antigravity/Cockpit refresh_tokens and sign in
/// new accounts WITHOUT requiring Cockpit Tools or hardcoding any OAuth client secrets in source.
/// </summary>
internal static class AntigravityNativeCliAuthService
{
    private static readonly SemaphoreSlim RefreshConcurrency = new(3, 3);
    private static readonly Regex OAuthUrlRegex = new(@"https://accounts\.google\.com/o/oauth2/(?:v2/)?auth\?[^\s""'<>]+", RegexOptions.IgnoreCase);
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
            sandboxRoot = CreateIsolatedSandbox(out var tokenFilePath);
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

    internal static string CreateIsolatedSandbox(out string tokenFilePath)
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
        // SSH_CONNECTION forces file-based token storage inside sandboxRoot, completely isolating from Windows Credential Manager & main Antigravity!
        psi.Environment["SSH_CONNECTION"] = "127.0.0.1 1234 127.0.0.1 22";
        // Disable agy.exe background self-updater (--bg-updater / --version) to completely eliminate Windows Terminal flash windows.
        // Verified via agy.exe binary check: os.Getenv("AGY_CLI_DISABLE_AUTO_UPDATE") == "true" (strictly 4-byte "true", NOT "1"!).
        psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        psi.Environment["AGY_DISABLE_AUTO_UPDATE"] = "true";
        psi.Environment["NO_UPDATE_NOTIFIER"] = "1";
        psi.Environment["CI"] = "true";
        return psi;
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

    internal static string? TryExtractOAuthUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = OAuthUrlRegex.Match(text);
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
/// Interactive native official Antigravity OAuth login session backed by <c>agy.exe</c> in an isolated sandbox.
/// Generates an official Google OAuth URL (with PKCE and full <c>aicode</c> scopes) without needing
/// Cockpit Tools or any local Google Cloud OAuth client configuration.
/// </summary>
internal sealed class AntigravityNativeCliLoginSession : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _tokenFilePath;
    private readonly Process _process;
    private readonly HiddenChildProcessJob? _childJob;
    private readonly string _baseAuthUrl;
    private int _disposed;

    public string AuthorizationUrl { get; private set; }
    public bool IsProcessAlive { get { try { return !_process.HasExited; } catch { return false; } } }

    private AntigravityNativeCliLoginSession(string sandboxRoot, string tokenFilePath, Process process, HiddenChildProcessJob? childJob, string baseAuthUrl, string? loginHint)
    {
        _sandboxRoot = sandboxRoot;
        _tokenFilePath = tokenFilePath;
        _process = process;
        _childJob = childJob;
        _baseAuthUrl = baseAuthUrl;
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

        string? sandboxRoot = null;
        Process? proc = null;
        HiddenChildProcessJob? childJob = null;
        try
        {
            sandboxRoot = AntigravityNativeCliAuthService.CreateIsolatedSandbox(out var tokenFilePath);
            var psi = AntigravityNativeCliAuthService.BuildIsolatedStartInfo(exe, "-p \".\"", sandboxRoot, redirectStdin: true);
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

            void InspectLine(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                lock (errBuf) { if (errBuf.Length < 1024) errBuf.AppendLine(line); }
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
            if (string.IsNullOrWhiteSpace(url))
            {
                AntigravityNativeCliAuthService.KillProcessQuietly(proc);
                childJob?.Dispose();
                proc.Dispose();
                AntigravityNativeCliAuthService.CleanupIsolatedSandbox(sandboxRoot);
                string diag;
                lock (errBuf) diag = errBuf.ToString().Trim();
                return (null, string.IsNullOrWhiteSpace(diag)
                    ? "获取官方 OAuth 登录链接超时，请重试。"
                    : $"官方 CLI 未返回登录链接：{(diag.Length > 160 ? diag[..160] : diag)}");
            }

            return (new AntigravityNativeCliLoginSession(sandboxRoot, tokenFilePath, proc, childJob, url, loginHint), null);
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

    public string UpdateLoginHint(string? loginHint) =>
        AuthorizationUrl = AntigravityNativeCliAuthService.AppendLoginHint(_baseAuthUrl, loginHint);

    public void OpenInDefaultBrowser() =>
        Process.Start(new ProcessStartInfo { FileName = AuthorizationUrl, UseShellExecute = true });

    public async Task<NativeCliLoginCaptureResult> SubmitAuthorizationCodeAsync(string rawCodeOrUrl, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return new(false, null, null, "登录会话已关闭，请重新点击「开始 OAuth 授权」。");
        if (!IsProcessAlive) return new(false, null, null, "官方 OAuth 等待已超时（约 60 秒），请重新点击「开始 OAuth 授权」生成新链接。");

        var code = AntigravityOAuthService.ExtractCodeFromManualInput(rawCodeOrUrl, out _);
        if (string.IsNullOrWhiteSpace(code))
            return new(false, null, null, "请粘贴浏览器页面显示的授权码或完整回调地址。");

        try
        {
            await _process.StandardInput.WriteLineAsync(code.Trim().AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 20_000 && !ct.IsCancellationRequested)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
                if (AntigravityNativeCliAuthService.TryParseAgyTokenFile(_tokenFilePath, null, false, requireFreshAccessToken: false, out var tok, out var email)
                    && tok is not null && !string.IsNullOrWhiteSpace(tok.RefreshToken))
                {
                    // Kill immediately BEFORE agy.exe sends any prompt (0 inference tokens spent!)
                    AntigravityNativeCliAuthService.KillProcessQuietly(_process);
                    return new(true, tok, email, "已通过官方 Antigravity OAuth 完成授权！");
                }
                if (!IsProcessAlive) break;
            }

            // One last read in case file flushed right as process exited
            if (AntigravityNativeCliAuthService.TryParseAgyTokenFile(_tokenFilePath, null, false, requireFreshAccessToken: false, out var lastTok, out var lastEmail)
                && lastTok is not null && !string.IsNullOrWhiteSpace(lastTok.RefreshToken))
            {
                return new(true, lastTok, lastEmail, "已通过官方 Antigravity OAuth 完成授权！");
            }

            return new(false, null, null, "授权码换取令牌失败或已超时，请重新生成链接后再试。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(false, null, null, "操作已取消。");
        }
        catch (Exception ex)
        {
            return new(false, null, null, $"提交官方授权码失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        AntigravityNativeCliAuthService.KillProcessQuietly(_process);
        try { _childJob?.Dispose(); } catch { }
        try { _process.Dispose(); } catch { }
        AntigravityNativeCliAuthService.CleanupIsolatedSandbox(_sandboxRoot);
    }
}
