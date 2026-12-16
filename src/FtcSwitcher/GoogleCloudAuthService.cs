using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record CloudOAuthResult(bool Success, CloudSyncAccountState? Account, string Message);

/// <summary>
/// Independent Google OAuth 2.0 (Desktop loopback + PKCE S256) authentication service for
/// FTC Switcher Cloud Sync. Completely decoupled from Antigravity/Codex work accounts so
/// switching work accounts never logs out your personal Google Drive sync identity.
/// Requests only the non-sensitive <c>drive.file</c> scope (access limited strictly to
/// files/folders created by FTC Switcher).
/// </summary>
internal static class GoogleCloudAuthService
{
    public const string EnvClientId = "FTC_CLOUD_OAUTH_CLIENT_ID";
    public const string EnvClientSecret = "FTC_CLOUD_OAUTH_CLIENT_SECRET";
    public const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";

    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string UserInfoEndpoint = "https://www.googleapis.com/oauth2/v2/userinfo";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";

    private static readonly string[] Scopes =
    [
        "openid",
        "https://www.googleapis.com/auth/userinfo.email",
        "https://www.googleapis.com/auth/userinfo.profile",
        DriveFileScope
    ];

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(12),
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(25) };

    public static CloudSyncOAuthClientConfig? LoadOAuthClientConfig(string? appDataOverride = null)
    {
        var envId = Environment.GetEnvironmentVariable(EnvClientId)?.Trim();
        var envSec = Environment.GetEnvironmentVariable(EnvClientSecret)?.Trim();
        if (!string.IsNullOrWhiteSpace(envId) && !string.IsNullOrWhiteSpace(envSec))
            return new CloudSyncOAuthClientConfig { ClientId = envId, ClientSecret = envSec };

        var path = CloudSyncPaths.GetOAuthClientPath(appDataOverride);
        try
        {
            if (File.Exists(path))
            {
                var cfg = JsonSerializer.Deserialize<CloudSyncOAuthClientConfig>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
                if (cfg is { IsValid: true }) return cfg;
            }
        }
        catch { }

        return null;
    }

    public static bool SaveOAuthClientConfig(string clientId, string clientSecret, string? appDataOverride = null)
    {
        var cfg = new CloudSyncOAuthClientConfig
        {
            ClientId = (clientId ?? string.Empty).Trim(),
            ClientSecret = (clientSecret ?? string.Empty).Trim()
        };
        if (!cfg.IsValid) return false;
        try
        {
            AtomicIo.WriteText(CloudSyncPaths.GetOAuthClientPath(appDataOverride), JsonSerializer.Serialize(cfg, JsonRead.Indented));
            return true;
        }
        catch { return false; }
    }

    public static CloudSyncAccountState? LoadAccount(string? appDataOverride = null)
    {
        var path = CloudSyncPaths.GetAuthPath(appDataOverride);
        try
        {
            if (!File.Exists(path)) return null;
            var acc = JsonSerializer.Deserialize<CloudSyncAccountState>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
            return acc is { IsSignedIn: true } ? acc : null;
        }
        catch { return null; }
    }

    public static void SaveAccount(CloudSyncAccountState account, string? appDataOverride = null)
    {
        account.UpdatedUtc = DateTime.UtcNow;
        AtomicIo.WriteText(CloudSyncPaths.GetAuthPath(appDataOverride), JsonSerializer.Serialize(account, JsonRead.Indented));
    }

    public static async Task SignOutAsync(bool revokeRemote = true, string? appDataOverride = null)
    {
        var existing = LoadAccount(appDataOverride);
        if (revokeRemote && existing is not null)
        {
            var rt = CloudSyncCrypto.UnprotectLocalString(existing.ProtectedRefreshToken);
            if (!string.IsNullOrWhiteSpace(rt))
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{RevokeEndpoint}?token={Uri.EscapeDataString(rt)}");
                    using var _ = await SharedHttp.SendAsync(req).ConfigureAwait(false);
                }
                catch { }
            }
        }

        var authPath = CloudSyncPaths.GetAuthPath(appDataOverride);
        try { if (File.Exists(authPath)) File.Delete(authPath); } catch { }
    }

    public static (string CodeVerifier, string CodeChallenge) GeneratePkcePair()
    {
        var bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        var verifier = Base64UrlEncode(bytes);
        var challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    public static string BuildAuthorizationUrl(
        CloudSyncOAuthClientConfig client,
        string redirectUri,
        string state,
        string codeChallenge,
        string? loginHint = null)
    {
        var pairs = new List<(string K, string V)>
        {
            ("client_id", client.ClientId),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", string.Join(" ", Scopes)),
            ("access_type", "offline"),
            ("prompt", "consent"),
            ("code_challenge", codeChallenge),
            ("code_challenge_method", "S256"),
            ("state", state)
        };
        if (!string.IsNullOrWhiteSpace(loginHint) && loginHint.Contains('@'))
            pairs.Add(("login_hint", loginHint.Trim()));
        return $"{AuthEndpoint}?{string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.K)}={Uri.EscapeDataString(p.V)}"))}";
    }

    /// <summary>
    /// Runs the full desktop browser Google OAuth 2.0 + PKCE login flow on a random localhost port.
    /// </summary>
    public static async Task<CloudOAuthResult> SignInInteractiveAsync(
        Action<string>? onStatus = null,
        string? loginHint = null,
        CancellationToken ct = default,
        string? appDataOverride = null)
    {
        var client = LoadOAuthClientConfig(appDataOverride);
        if (client is null || !client.IsValid)
            return new(false, null, "尚未配置 Google Drive OAuth 客户端（Client ID / Client Secret）。请先点击「配置 OAuth 客户端」完成 1 分钟一次性免费设置。");

        var port = AllocateFreeTcpPort();
        var redirectUri = $"http://127.0.0.1:{port}/ftc-cloud-callback";
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var (verifier, challenge) = GeneratePkcePair();
        var authUrl = BuildAuthorizationUrl(client, redirectUri, state, challenge, loginHint);

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try { listener.Start(); }
        catch (Exception ex) { return new(false, null, $"无法启动本地 OAuth 回调监听端口：{ex.Message}"); }

        onStatus?.Invoke("正在打开默认浏览器进行 Google 云端授权…");
        try
        {
            Process.Start(new ProcessStartInfo { FileName = authUrl, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            return new(false, null, $"无法打开默认浏览器：{ex.Message}");
        }

        string? authCode = null;
        string? authError = null;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

            while (!timeoutCts.IsCancellationRequested && authCode is null && authError is null)
            {
                var ctxTask = listener.GetContextAsync();
                var finished = await Task.WhenAny(ctxTask, Task.Delay(Timeout.Infinite, timeoutCts.Token)).ConfigureAwait(false);
                if (finished != ctxTask)
                    return new(false, null, ct.IsCancellationRequested ? "已取消 Google 登录。" : "等待浏览器授权超时（3 分钟），请重试。");

                var ctx = await ctxTask.ConfigureAwait(false);
                var req = ctx.Request;
                if (req.Url is null || !req.Url.AbsolutePath.StartsWith("/ftc-cloud-callback", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteBrowserHtmlAsync(ctx.Response, 404, "Not Found", "无效回调路径。").ConfigureAwait(false);
                    continue;
                }

                var query = ParseQueryString(req.Url.Query);
                query.TryGetValue("state", out var retState);
                query.TryGetValue("code", out var retCode);
                query.TryGetValue("error", out var retErr);

                if (!string.IsNullOrWhiteSpace(retErr))
                {
                    authError = $"Google 拒绝或取消了授权：{retErr}";
                    await WriteBrowserHtmlAsync(ctx.Response, 400, "授权未完成", authError).ConfigureAwait(false);
                    break;
                }

                if (!string.Equals(retState, state, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(retCode))
                {
                    authError = "OAuth state 校验失败或缺少授权码。";
                    await WriteBrowserHtmlAsync(ctx.Response, 400, "授权校验失败", authError).ConfigureAwait(false);
                    break;
                }

                authCode = retCode;
                await WriteBrowserHtmlAsync(
                    ctx.Response,
                    200,
                    "FTC Switcher 云同步授权成功",
                    "已完成 Google Drive（最小权限 drive.file）登录，现在可以关闭此页面并返回 FTC Switcher。").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return new(false, null, "已取消 Google 登录。");
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }

        if (!string.IsNullOrWhiteSpace(authError) || string.IsNullOrWhiteSpace(authCode))
            return new(false, null, authError ?? "未收到 Google 授权码。");

        onStatus?.Invoke("已收到授权码，正在交换令牌并获取账号信息…");
        return await CompleteAuthorizationCodeAsync(client, authCode, redirectUri, verifier, ct, appDataOverride).ConfigureAwait(false);
    }

    public static async Task<CloudOAuthResult> CompleteAuthorizationCodeAsync(
        CloudSyncOAuthClientConfig client,
        string code,
        string redirectUri,
        string codeVerifier,
        CancellationToken ct = default,
        string? appDataOverride = null,
        HttpClient? httpOverride = null)
    {
        var http = httpOverride ?? SharedHttp;
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = client.ClientId,
                ["client_secret"] = client.ClientSecret,
                ["code"] = code.Trim(),
                ["code_verifier"] = codeVerifier,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code"
            });

            using var resp = await http.PostAsync(TokenEndpoint, content, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new(false, null, $"交换 Google 令牌失败 (HTTP {(int)resp.StatusCode})：{ExtractGoogleOAuthError(body)}");

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var accessToken = JsonRead.Str(root, "access_token") ?? string.Empty;
            var refreshToken = JsonRead.Str(root, "refresh_token") ?? string.Empty;
            var expiresIn = JsonRead.Long(root, "expires_in") ?? 3600L;
            var grantedScopes = JsonRead.Str(root, "scope");

            if (string.IsNullOrWhiteSpace(accessToken))
                return new(false, null, "Google 返回的令牌中缺少 access_token。");
            if (string.IsNullOrWhiteSpace(refreshToken))
                return new(false, null, "Google 未返回 refresh_token，请在 Google 账号第三方权限中移除旧授权后重新登录。");

            var (email, name, picture, userId) = await FetchUserInfoAsync(accessToken, ct, http).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(email))
                return new(false, null, "无法获取 Google 账号邮箱信息。");

            var existing = LoadAccount(appDataOverride);
            var account = new CloudSyncAccountState
            {
                Email = email.Trim(),
                DisplayName = name,
                PictureUrl = picture,
                UserId = userId,
                ProtectedAccessToken = CloudSyncCrypto.ProtectLocalString(accessToken),
                ProtectedRefreshToken = CloudSyncCrypto.ProtectLocalString(refreshToken),
                ExpiryUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, expiresIn),
                GrantedScopes = grantedScopes,
                DriveRootFolderId = existing is not null && existing.Email.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? existing.DriveRootFolderId
                    : null,
                SignedInUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            SaveAccount(account, appDataOverride);
            return new(true, account, $"已成功登录云同步账号：{account.Email}");
        }
        catch (Exception ex)
        {
            return new(false, null, $"Google 令牌交换异常：{ex.Message}");
        }
    }

    public static async Task<(string? AccessToken, string? Error)> GetValidAccessTokenAsync(
        CancellationToken ct = default,
        string? appDataOverride = null,
        HttpClient? httpOverride = null)
    {
        var account = LoadAccount(appDataOverride);
        if (account is null)
            return (null, "尚未登录 Google 云同步账号。");

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var cachedAccess = CloudSyncCrypto.UnprotectLocalString(account.ProtectedAccessToken);
        if (!string.IsNullOrWhiteSpace(cachedAccess) && account.ExpiryUnixSeconds > now + 180)
            return (cachedAccess, null);

        var refreshToken = CloudSyncCrypto.UnprotectLocalString(account.ProtectedRefreshToken);
        if (string.IsNullOrWhiteSpace(refreshToken))
            return (null, "本地云同步凭据已损坏或不可解，请重新登录 Google 账号。");

        var client = LoadOAuthClientConfig(appDataOverride);
        if (client is null || !client.IsValid)
            return (null, "缺少 Google Drive OAuth 客户端配置（oauth-client.json），无法刷新令牌。");

        var http = httpOverride ?? SharedHttp;
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = client.ClientId,
                ["client_secret"] = client.ClientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            });

            using var resp = await http.PostAsync(TokenEndpoint, content, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var err = ExtractGoogleOAuthError(body);
                if (err.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
                    return (null, "Google 登录已过期或被撤销（若 OAuth 应用仍处于 Testing 状态，refresh_token 仅 7 天有效；请在控制台设为 Production 后重新登录）。");
                return (null, $"刷新 Google 云端令牌失败 (HTTP {(int)resp.StatusCode})：{err}");
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var newAccess = JsonRead.Str(root, "access_token");
            var expiresIn = JsonRead.Long(root, "expires_in") ?? 3600L;
            var newRefresh = JsonRead.Str(root, "refresh_token");
            if (string.IsNullOrWhiteSpace(newAccess))
                return (null, "刷新响应缺少 access_token。");

            account.ProtectedAccessToken = CloudSyncCrypto.ProtectLocalString(newAccess);
            if (!string.IsNullOrWhiteSpace(newRefresh))
                account.ProtectedRefreshToken = CloudSyncCrypto.ProtectLocalString(newRefresh);
            account.ExpiryUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, expiresIn);
            SaveAccount(account, appDataOverride);
            return (newAccess, null);
        }
        catch (Exception ex)
        {
            return (null, $"连接 Google OAuth 失败（请检查网络或代理）：{ex.Message}");
        }
    }

    private static async Task<(string? Email, string? Name, string? Picture, string? UserId)> FetchUserInfoAsync(
        string accessToken, CancellationToken ct, HttpClient http)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return (null, null, null, null);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var r = doc.RootElement;
        return (JsonRead.Str(r, "email"), JsonRead.Str(r, "name"), JsonRead.Str(r, "picture"), JsonRead.Str(r, "id", "sub"));
    }

    private static string ExtractGoogleOAuthError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var err = JsonRead.Str(doc.RootElement, "error");
            var desc = JsonRead.Str(doc.RootElement, "error_description");
            if (!string.IsNullOrWhiteSpace(err) && !string.IsNullOrWhiteSpace(desc)) return $"{err}: {desc}";
            if (!string.IsNullOrWhiteSpace(err)) return err;
        }
        catch { }
        return body.Length > 180 ? body[..180] : body;
    }

    private static int AllocateFreeTcpPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return dict;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var k = Uri.UnescapeDataString(part[..eq].Replace('+', ' '));
            var v = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            dict[k] = v;
        }
        return dict;
    }

    private static async Task WriteBrowserHtmlAsync(HttpListenerResponse resp, int statusCode, string title, string message)
    {
        resp.StatusCode = statusCode;
        resp.ContentType = "text/html; charset=utf-8";
        var html = $$"""
            <!doctype html>
            <html lang="zh-CN"><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>body{font-family:'Segoe UI','Microsoft YaHei UI',sans-serif;background:#f7f5f0;color:#222;display:flex;align-items:center;justify-content:center;height:100vh;margin:0}
            .card{background:#fff;border-radius:16px;padding:28px 34px;box-shadow:0 8px 30px rgba(0,0,0,.08);max-width:460px;text-align:center}
            h2{margin:0 0 10px;font-size:20px;color:#1d6f42}p{margin:0;line-height:1.6;color:#555;font-size:14px}</style></head>
            <body><div class="card"><h2>{{WebUtility.HtmlEncode(title)}}</h2><p>{{WebUtility.HtmlEncode(message)}}</p></div></body></html>
            """;
        var bytes = Encoding.UTF8.GetBytes(html);
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.Close();
    }
}
