using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AntigravityOAuthClientConfig(
    string Key,
    string Label,
    string ClientId,
    string ClientSecret,
    bool IsGcpEnterprise);

internal sealed record AntigravityTokenResponse(
    string AccessToken,
    long ExpiresInSeconds,
    string TokenType,
    string? RefreshToken,
    string? IdToken,
    string ClientKey);

internal sealed record AntigravityUserInfo(
    string Email,
    string? DisplayName,
    string? PictureUrl);

internal sealed record AntigravityOAuthCompletionResult(
    bool Success,
    AntigravityTokenResponse? Token,
    AntigravityUserInfo? UserInfo,
    string Message);

internal static class AntigravityOAuthService
{
    public const string StandardClientKey = "antigravity_enterprise";
    public const string GcpEnterpriseClientKey = "antigravity_gcp";

    public const string EnvStandardClientId = "FTC_AG_OAUTH_CLIENT_ID";
    public const string EnvStandardClientSecret = "FTC_AG_OAUTH_CLIENT_SECRET";
    public const string EnvGcpClientId = "FTC_AG_GCP_CLIENT_ID";
    public const string EnvGcpClientSecret = "FTC_AG_GCP_CLIENT_SECRET";

    private const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string UserInfoUrl = "https://www.googleapis.com/oauth2/v2/userinfo";

    private static readonly string[] DefaultScopes =
    [
        "openid",
        "https://www.googleapis.com/auth/cloud-platform",
        "https://www.googleapis.com/auth/userinfo.email",
        "https://www.googleapis.com/auth/userinfo.profile",
        "https://www.googleapis.com/auth/cclog",
        "https://www.googleapis.com/auth/experimentsandconfigs",
        "https://www.googleapis.com/auth/aicode"
    ];

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    public static string GetOAuthClientsConfigPath(string? appDataRoot = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRoot), "oauth-clients.json");

    public static string GetMissingConfigMessage(string? appDataRoot = null) =>
        $"未配置本地 Google OAuth 客户端。请在 {GetOAuthClientsConfigPath(appDataRoot)} 或环境变量 {EnvStandardClientId} / {EnvStandardClientSecret} 中配置后使用 OAuth 授权与在线刷新。";

    public static IReadOnlyList<AntigravityOAuthClientConfig> GetConfiguredClients(string? appDataRoot = null)
    {
        var (fileStdId, fileStdSecret, fileGcpId, fileGcpSecret) = ReadClientsFromLocalFile(appDataRoot);

        var stdId = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvStandardClientId), fileStdId);
        var stdSecret = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvStandardClientSecret), fileStdSecret);
        var gcpId = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvGcpClientId), fileGcpId);
        var gcpSecret = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvGcpClientSecret), fileGcpSecret);

        var list = new List<AntigravityOAuthClientConfig>(2);
        if (!string.IsNullOrWhiteSpace(stdId) && !string.IsNullOrWhiteSpace(stdSecret))
        {
            list.Add(new AntigravityOAuthClientConfig(
                StandardClientKey,
                "个人账号 (Antigravity Standard)",
                stdId,
                stdSecret,
                IsGcpEnterprise: false));
        }

        if (!string.IsNullOrWhiteSpace(gcpId) && !string.IsNullOrWhiteSpace(gcpSecret))
        {
            list.Add(new AntigravityOAuthClientConfig(
                GcpEnterpriseClientKey,
                "企业 / GCP (Vertex AI)",
                gcpId,
                gcpSecret,
                IsGcpEnterprise: true));
        }

        return list;
    }

    public static bool HasConfiguredClient(string? preferredKey = null, string? appDataRoot = null) =>
        TryResolveClient(preferredKey, appDataRoot, out _);

    public static bool IsGcpEnterpriseClient(string? clientKey)
    {
        if (string.IsNullOrWhiteSpace(clientKey))
        {
            return false;
        }

        var lower = clientKey.Trim().ToLowerInvariant();
        return lower == GcpEnterpriseClientKey || lower.Contains("gcp") || lower.Contains("vertex");
    }

    public static bool TryResolveClient(string? preferredKey, string? appDataRoot, out AntigravityOAuthClientConfig client)
    {
        client = null!;
        var clients = GetConfiguredClients(appDataRoot);
        if (clients.Count == 0)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(preferredKey))
        {
            var normalized = preferredKey.Trim();
            var match = clients.FirstOrDefault(c => c.Key.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                client = match;
                return true;
            }
        }

        client = clients[0];
        return true;
    }

    public static string BuildAuthorizationUrl(string redirectUri, string state, string? clientKey = null, string? appDataRoot = null)
    {
        if (!TryResolveClient(clientKey, appDataRoot, out var client))
        {
            throw new InvalidOperationException(GetMissingConfigMessage(appDataRoot));
        }

        var scopeStr = string.Join(" ", DefaultScopes);
        var query = string.Join("&", new (string K, string V)[]
        {
            ("client_id", client.ClientId),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", scopeStr),
            ("access_type", "offline"),
            ("prompt", "consent"),
            ("include_granted_scopes", "true"),
            ("state", state)
        }.Select(kv => $"{Uri.EscapeDataString(kv.K)}={Uri.EscapeDataString(kv.V)}"));

        return $"{AuthUrl}?{query}";
    }

    public static async Task<(AntigravityTokenResponse? Token, string? Error)> RefreshAccessTokenAsync(
        string refreshToken,
        string? preferredClientKey = null,
        CancellationToken cancellationToken = default,
        string? appDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return (null, "缺少 refresh_token");
        }

        var clients = OrderCandidateClients(preferredClientKey, appDataRoot);
        if (clients.Count == 0)
        {
            return (null, GetMissingConfigMessage(appDataRoot));
        }

        string? lastError = null;

        foreach (var client in clients)
        {
            try
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = client.ClientId,
                    ["client_secret"] = client.ClientSecret,
                    ["refresh_token"] = refreshToken.Trim(),
                    ["grant_type"] = "refresh_token"
                });

                using var response = await SharedHttp.PostAsync(TokenUrl, content, cancellationToken).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    if (TryParseTokenJson(body, client.Key, refreshToken.Trim(), out var token))
                    {
                        return (token, null);
                    }

                    lastError = "Google OAuth 响应缺少 access_token";
                    continue;
                }

                lastError = FormatGoogleOAuthError(response.StatusCode, body);
                var lower = body.ToLowerInvariant();
                if (lower.Contains("unauthorized_client", StringComparison.Ordinal)
                    || lower.Contains("invalid_client", StringComparison.Ordinal))
                {
                    continue; // Try alternate client (Standard <-> Enterprise GCP)
                }

                // Other 400 errors (e.g. invalid_grant) could still be client-specific, try next client once.
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                {
                    continue;
                }

                break;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return (null, "操作已取消");
            }
            catch (Exception ex)
            {
                lastError = $"网络请求失败：{ex.Message}";
            }
        }

        return (null, lastError ?? "刷新 Google OAuth 令牌失败");
    }

    public static async Task<(AntigravityTokenResponse? Token, string? Error)> ExchangeAuthCodeAsync(
        string authorizationCode,
        string redirectUri,
        string? clientKey = null,
        CancellationToken cancellationToken = default,
        string? appDataRoot = null)
    {
        if (!TryResolveClient(clientKey, appDataRoot, out var client))
        {
            return (null, GetMissingConfigMessage(appDataRoot));
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = client.ClientId,
                ["client_secret"] = client.ClientSecret,
                ["code"] = authorizationCode.Trim(),
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code"
            });

            using var response = await SharedHttp.PostAsync(TokenUrl, content, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, FormatGoogleOAuthError(response.StatusCode, body));
            }

            if (!TryParseTokenJson(body, client.Key, fallbackRefreshToken: null, out var token))
            {
                return (null, "授权响应缺少 access_token");
            }

            if (string.IsNullOrWhiteSpace(token.RefreshToken))
            {
                return (null, "Google 未返回 refresh_token。请前往 Google 账号权限页撤销后重新授权。");
            }

            return (token, null);
        }
        catch (Exception ex)
        {
            return (null, $"换取 OAuth 令牌失败：{ex.Message}");
        }
    }

    public static async Task<AntigravityUserInfo?> FetchUserInfoAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var email = root.TryGetProperty("email", out var emEl) && emEl.ValueKind == JsonValueKind.String
                ? emEl.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(email))
            {
                return null;
            }

            var name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString()?.Trim()
                : null;
            var picture = root.TryGetProperty("picture", out var pEl) && pEl.ValueKind == JsonValueKind.String
                ? pEl.GetString()?.Trim()
                : null;
            return new AntigravityUserInfo(email, string.IsNullOrWhiteSpace(name) ? null : name, picture);
        }
        catch
        {
            return null;
        }
    }

    public static string? ExtractCodeFromManualInput(string rawInput, out string? parsedState)
    {
        parsedState = null;
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            var query = ParseQueryString(uri.Query);
            query.TryGetValue("state", out parsedState);
            if (query.TryGetValue("code", out var codeVal) && !string.IsNullOrWhiteSpace(codeVal))
            {
                return codeVal;
            }
        }

        if (trimmed.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            var qIdx = trimmed.IndexOf('?');
            var qPart = qIdx >= 0 ? trimmed[qIdx..] : trimmed;
            var query = ParseQueryString(qPart);
            query.TryGetValue("state", out parsedState);
            if (query.TryGetValue("code", out var codeVal) && !string.IsNullOrWhiteSpace(codeVal))
            {
                return codeVal;
            }
        }

        return trimmed;
    }

    internal static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var q = query.TrimStart('?');
        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
            var val = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result[key] = val;
        }

        return result;
    }

    private static List<AntigravityOAuthClientConfig> OrderCandidateClients(string? preferredClientKey, string? appDataRoot)
    {
        var all = GetConfiguredClients(appDataRoot);
        var ordered = new List<AntigravityOAuthClientConfig>(all.Count);
        if (!string.IsNullOrWhiteSpace(preferredClientKey))
        {
            var match = all.FirstOrDefault(c => c.Key.Equals(preferredClientKey.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                ordered.Add(match);
            }
        }

        foreach (var c in all)
        {
            if (!ordered.Any(x => x.Key.Equals(c.Key, StringComparison.OrdinalIgnoreCase)))
            {
                ordered.Add(c);
            }
        }

        return ordered;
    }

    private static (string? StdId, string? StdSecret, string? GcpId, string? GcpSecret) ReadClientsFromLocalFile(string? appDataRoot)
    {
        var path = GetOAuthClientsConfigPath(appDataRoot);
        if (!File.Exists(path))
        {
            return (null, null, null, null);
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null, null, null);
            }

            string? ReadProp(params string[] names)
            {
                foreach (var n in names)
                {
                    if (root.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.String)
                    {
                        var val = el.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            return val;
                        }
                    }
                }

                return null;
            }

            return (
                ReadProp("standardClientId", "standard_client_id", "clientId", "client_id"),
                ReadProp("standardClientSecret", "standard_client_secret", "clientSecret", "client_secret"),
                ReadProp("gcpClientId", "gcp_client_id"),
                ReadProp("gcpClientSecret", "gcp_client_secret"));
        }
        catch
        {
            return (null, null, null, null);
        }
    }

    private static string? FirstNonEmpty(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() : (!string.IsNullOrWhiteSpace(second) ? second.Trim() : null);

    private static bool TryParseTokenJson(
        string json,
        string clientKey,
        string? fallbackRefreshToken,
        out AntigravityTokenResponse token)
    {
        token = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var accessToken = root.TryGetProperty("access_token", out var atEl) && atEl.ValueKind == JsonValueKind.String
                ? atEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return false;
            }

            var expiresIn = root.TryGetProperty("expires_in", out var exEl) && exEl.TryGetInt64(out var exVal)
                ? exVal
                : 3599L;
            var tokenType = root.TryGetProperty("token_type", out var ttEl) && ttEl.ValueKind == JsonValueKind.String
                ? ttEl.GetString() ?? "Bearer"
                : "Bearer";
            var refreshToken = root.TryGetProperty("refresh_token", out var rtEl) && rtEl.ValueKind == JsonValueKind.String
                ? rtEl.GetString()
                : null;
            var idToken = root.TryGetProperty("id_token", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString()
                : null;

            token = new AntigravityTokenResponse(
                accessToken,
                expiresIn,
                tokenType,
                string.IsNullOrWhiteSpace(refreshToken) ? fallbackRefreshToken : refreshToken.Trim(),
                string.IsNullOrWhiteSpace(idToken) ? null : idToken,
                clientKey);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatGoogleOAuthError(HttpStatusCode status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var err = root.TryGetProperty("error", out var eEl) && eEl.ValueKind == JsonValueKind.String ? eEl.GetString() : null;
            var desc = root.TryGetProperty("error_description", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(err))
            {
                return string.IsNullOrWhiteSpace(desc) ? $"OAuth 错误 ({err})" : $"OAuth 错误 ({err}): {desc}";
            }
        }
        catch
        {
        }

        return $"HTTP {(int)status}: {(body.Length > 180 ? body[..180] : body)}";
    }
}

/// <summary>
/// Ephemeral localhost TCP callback server for Google OAuth2 authorization without needing Windows URLACL/admin rights.
/// </summary>
internal sealed class AntigravityOAuthLoopbackSession : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<(string? Code, string? Error)> _codeTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    public string ClientKey { get; }
    public string State { get; }
    public string RedirectUri { get; }
    public string AuthorizationUrl { get; }

    public AntigravityOAuthLoopbackSession(string? clientKey = null, string? appDataRoot = null)
    {
        if (!AntigravityOAuthService.TryResolveClient(clientKey, appDataRoot, out var resolved))
        {
            throw new InvalidOperationException(AntigravityOAuthService.GetMissingConfigMessage(appDataRoot));
        }

        ClientKey = resolved.Key;
        State = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        RedirectUri = $"http://localhost:{port}/oauth-callback";
        AuthorizationUrl = AntigravityOAuthService.BuildAuthorizationUrl(RedirectUri, State, ClientKey, appDataRoot);

        _ = AcceptLoopAsync(_cts.Token);
    }

    public void OpenInDefaultBrowser()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = AuthorizationUrl,
            UseShellExecute = true
        });
    }

    public Task<(string? Code, string? Error)> WaitForCallbackAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => _codeTcs.TrySetResult((null, "授权已取消")));
        }

        return _codeTcs.Task;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !_codeTcs.Task.IsCompleted)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = HandleConnectionAsync(client, ct);
            }
        }
        catch
        {
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                using var stream = client.GetStream();
                var buffer = new byte[8192];
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    return;
                }

                var requestText = Encoding.UTF8.GetString(buffer, 0, read);
                var firstLineEnd = requestText.IndexOf("\r\n", StringComparison.Ordinal);
                var requestLine = firstLineEnd > 0 ? requestText[..firstLineEnd] : requestText;
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    await WriteHttpResponseAsync(stream, "400 Bad Request", "Invalid HTTP request", ct).ConfigureAwait(false);
                    return;
                }

                var target = parts[1];
                var qIdx = target.IndexOf('?');
                var path = qIdx >= 0 ? target[..qIdx] : target;
                var queryStr = qIdx >= 0 ? target[qIdx..] : string.Empty;

                if (!path.Equals("/oauth-callback", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteHttpResponseAsync(stream, "204 No Content", string.Empty, ct).ConfigureAwait(false);
                    return;
                }

                var query = AntigravityOAuthService.ParseQueryString(queryStr);
                query.TryGetValue("state", out var returnedState);
                if (!string.Equals(returnedState, State, StringComparison.Ordinal))
                {
                    await WriteHttpResponseAsync(stream, "400 Bad Request", "<h3>State 校验不匹配，请重新发起授权。</h3>", ct).ConfigureAwait(false);
                    return;
                }

                if (query.TryGetValue("error", out var oauthErr) && !string.IsNullOrWhiteSpace(oauthErr))
                {
                    await WriteHttpResponseAsync(stream, "200 OK", BuildHtmlPage("授权未完成", $"Google 返回错误：{WebUtility.HtmlEncode(oauthErr)}，可关闭此页面。"), ct).ConfigureAwait(false);
                    _codeTcs.TrySetResult((null, $"Google 授权被拒绝：{oauthErr}"));
                    return;
                }

                if (query.TryGetValue("code", out var code) && !string.IsNullOrWhiteSpace(code))
                {
                    await WriteHttpResponseAsync(stream, "200 OK", BuildHtmlPage("授权成功", "FTC Switcher 已收到 Google OAuth 授权，正在保存账号。你可以关闭此标签页。"), ct).ConfigureAwait(false);
                    _codeTcs.TrySetResult((code, null));
                    return;
                }

                await WriteHttpResponseAsync(stream, "400 Bad Request", "<h3>缺少授权码 (code)。</h3>", ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static string BuildHtmlPage(string title, string body) =>
        $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title} - FTC Switcher</title>" +
        "<style>body{font-family:'Segoe UI',system-ui,sans-serif;background:#12151c;color:#e8ecf5;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;}" +
        ".card{background:#1c212c;border:1px solid #2e3647;border-radius:14px;padding:28px 34px;max-width:420px;text-align:center;box-shadow:0 12px 32px rgba(0,0,0,.35);}" +
        "h2{margin:0 0 10px;color:#10b981;font-size:20px;}p{margin:0;color:#b2bccd;font-size:14px;line-height:1.6;}</style>" +
        $"</head><body><div class=\"card\"><h2>{title}</h2><p>{body}</p></div></body></html>";

    private static async Task WriteHttpResponseAsync(NetworkStream stream, string status, string html, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(html);
        var header = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _codeTcs.TrySetResult((null, "授权窗口已关闭"));
        _cts.Dispose();
    }
}
