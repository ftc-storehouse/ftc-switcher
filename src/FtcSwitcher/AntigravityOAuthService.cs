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
    string ClientKey,
    string? GrantedScopes = null);

internal sealed record AntigravityUserInfo(
    string Email,
    string? DisplayName,
    string? PictureUrl,
    string? UserId = null);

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

    // Local oauth-clients.json or environment variables supply the Google OAuth desktop client credentials.
    // Never hardcode client IDs or secrets in source control.
    internal const string NativeOAuthUserAgent = "vscode/1.X.X (Antigravity/4.3.0)";
    public const string AiCodeScope = "https://www.googleapis.com/auth/aicode";
    public const long TokenRefreshSkewSeconds = 900;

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
        AiCodeScope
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

    public static bool ScopeLacksAiCode(string? grantedScopes)
    {
        if (string.IsNullOrWhiteSpace(grantedScopes))
        {
            return false;
        }

        return !grantedScopes
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(item => item.Equals(AiCodeScope, StringComparison.OrdinalIgnoreCase));
    }

    public static bool CanReuseAccessTokenOnRefreshError(
        string? accessToken,
        long expiryTimestampSeconds,
        string? errorMessage)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (string.IsNullOrWhiteSpace(accessToken) || expiryTimestampSeconds <= now + 30)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        var lower = errorMessage.ToLowerInvariant();
        if (lower.Contains("invalid_grant", StringComparison.Ordinal)
            || lower.Contains("invalid_client", StringComparison.Ordinal)
            || lower.Contains("invalid_token", StringComparison.Ordinal)
            || lower.Contains("unauthorized_client", StringComparison.Ordinal)
            || lower.Contains("access_denied", StringComparison.Ordinal))
        {
            return false;
        }

        return lower.Contains("网络请求失败", StringComparison.Ordinal)
            || lower.Contains("timed out", StringComparison.Ordinal)
            || lower.Contains("timeout", StringComparison.Ordinal)
            || lower.Contains("http 408", StringComparison.Ordinal)
            || lower.Contains("http 429", StringComparison.Ordinal)
            || lower.Contains("http 5", StringComparison.Ordinal);
    }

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
                "Antigravity 官方 OAuth (个人 / 企业通用)",
                stdId,
                stdSecret,
                IsGcpEnterprise: false));
        }

        if (!string.IsNullOrWhiteSpace(gcpId) && !string.IsNullOrWhiteSpace(gcpSecret))
        {
            list.Add(new AntigravityOAuthClientConfig(
                GcpEnterpriseClientKey,
                "自定义企业 / GCP (Vertex AI)",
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
        var trimmedRefresh = refreshToken.Trim();

        foreach (var client in clients)
        {
            // Match Cockpit oauth.rs: retry transient invalid_grant once after 500ms backoff.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
                    {
                        Content = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["client_id"] = client.ClientId,
                            ["client_secret"] = client.ClientSecret,
                            ["refresh_token"] = trimmedRefresh,
                            ["grant_type"] = "refresh_token"
                        })
                    };
                    req.Headers.TryAddWithoutValidation("User-Agent", NativeOAuthUserAgent);

                    using var response = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
                    var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                    if (response.IsSuccessStatusCode)
                    {
                        if (TryParseTokenJson(body, client.Key, trimmedRefresh, out var token))
                        {
                            return (token, null);
                        }

                        lastError = "Google OAuth 响应缺少 access_token";
                        break;
                    }

                    lastError = FormatGoogleOAuthError(response.StatusCode, body);
                    var errorCode = ExtractGoogleOAuthErrorCode(body);
                    if (attempt == 0 && string.Equals(errorCode, "invalid_grant", StringComparison.OrdinalIgnoreCase))
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (string.Equals(errorCode, "unauthorized_client", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(errorCode, "invalid_client", StringComparison.OrdinalIgnoreCase)
                        || response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                    {
                        break; // Try next configured client if available
                    }

                    return (null, lastError);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return (null, "操作已取消");
                }
                catch (Exception ex)
                {
                    lastError = $"网络请求失败：{ex.Message}";
                    break;
                }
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
            using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = client.ClientId,
                    ["client_secret"] = client.ClientSecret,
                    ["code"] = authorizationCode.Trim(),
                    ["redirect_uri"] = redirectUri,
                    ["grant_type"] = "authorization_code"
                })
            };
            req.Headers.TryAddWithoutValidation("User-Agent", NativeOAuthUserAgent);

            using var response = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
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
                return (null, "Google 未返回 refresh_token。请前往 https://myaccount.google.com/permissions 撤销旧授权后重新授权。");
            }

            return (token, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (null, "操作已取消");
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
            var email = ReadJsonString(root, "email");
            if (string.IsNullOrWhiteSpace(email))
            {
                return null;
            }

            var name = ReadJsonString(root, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                var given = ReadJsonString(root, "given_name");
                var family = ReadJsonString(root, "family_name");
                name = string.Join(" ", new[] { given, family }.Where(s => !string.IsNullOrWhiteSpace(s)));
            }

            var picture = ReadJsonString(root, "picture");
            var id = ReadJsonString(root, "id");
            return new AntigravityUserInfo(
                email,
                string.IsNullOrWhiteSpace(name) ? null : name,
                string.IsNullOrWhiteSpace(picture) ? null : picture,
                string.IsNullOrWhiteSpace(id) ? null : id);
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

        if (trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.Contains("code=", StringComparison.OrdinalIgnoreCase))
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
                    var val = ReadJsonString(root, n);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        return val;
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

    private static string? ReadJsonString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;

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
            var accessToken = ReadJsonString(root, "access_token");
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return false;
            }

            var expiresIn = root.TryGetProperty("expires_in", out var exEl) && exEl.TryGetInt64(out var exVal)
                ? exVal
                : 3599L;
            var tokenType = ReadJsonString(root, "token_type") ?? "Bearer";
            var refreshToken = ReadJsonString(root, "refresh_token");
            var idToken = ReadJsonString(root, "id_token");
            var scope = ReadJsonString(root, "scope");

            token = new AntigravityTokenResponse(
                accessToken,
                expiresIn,
                tokenType,
                string.IsNullOrWhiteSpace(refreshToken) ? fallbackRefreshToken : refreshToken,
                string.IsNullOrWhiteSpace(idToken) ? null : idToken,
                clientKey,
                string.IsNullOrWhiteSpace(scope) ? null : scope);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? ExtractGoogleOAuthErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return ReadJsonString(doc.RootElement, "error");
        }
        catch
        {
            return null;
        }
    }

    private static string FormatGoogleOAuthError(HttpStatusCode status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var err = ReadJsonString(root, "error");
            var desc = ReadJsonString(root, "error_description");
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
/// Dual-stack ephemeral localhost TCP callback server for Google OAuth2 authorization
/// (borrowing Cockpit Tools's oauth_server.rs pattern: binds both [::1] and 127.0.0.1 on the
/// same port before advertising localhost, reads full HTTP headers, handles OPTIONS/404,
/// and supports manual callback URL submission).
/// </summary>
internal sealed class AntigravityOAuthLoopbackSession : IDisposable
{
    private const string CallbackPath = "/oauth-callback";
    private const int MaxHttpRequestBytes = 32 * 1024;

    private readonly TcpListener? _ipv4Listener;
    private readonly TcpListener? _ipv6Listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<(string? Code, string? Error)> _codeTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    public string ClientKey { get; }
    public string State { get; }
    public int Port { get; }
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

        (_ipv4Listener, _ipv6Listener, Port) = BindDualStackLoopbackListeners();
        var host = (_ipv4Listener is not null, _ipv6Listener is not null) switch
        {
            (true, true) => "localhost",
            (true, false) => "127.0.0.1",
            (false, true) => "[::1]",
            _ => throw new InvalidOperationException("无法绑定本地 OAuth 回调监听端口。")
        };

        RedirectUri = $"http://{host}:{Port}{CallbackPath}";
        AuthorizationUrl = AntigravityOAuthService.BuildAuthorizationUrl(RedirectUri, State, ClientKey, appDataRoot);

        if (_ipv4Listener is not null)
        {
            _ = AcceptLoopAsync(_ipv4Listener, _cts.Token);
        }

        if (_ipv6Listener is not null)
        {
            _ = AcceptLoopAsync(_ipv6Listener, _cts.Token);
        }
    }

    public void OpenInDefaultBrowser()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = AuthorizationUrl,
            UseShellExecute = true
        });
    }

    public bool TrySubmitManualInput(string rawInput, out string error)
    {
        error = string.Empty;
        var code = AntigravityOAuthService.ExtractCodeFromManualInput(rawInput, out var parsedState);
        if (string.IsNullOrWhiteSpace(code))
        {
            error = "请粘贴回调 URL 或有效的授权码 (code)。";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(parsedState) && !string.Equals(parsedState, State, StringComparison.Ordinal))
        {
            error = "回调链接的 state 与当前授权会话不匹配，请使用本次生成的授权链接。";
            return false;
        }

        if (!_codeTcs.TrySetResult((code.Trim(), null)))
        {
            error = "当前授权回调已处理，请勿重复提交。";
            return false;
        }

        return true;
    }

    public Task<(string? Code, string? Error)> WaitForCallbackAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => _codeTcs.TrySetResult((null, "授权已取消")));
        }

        return _codeTcs.Task;
    }

    private static (TcpListener? Ipv4, TcpListener? Ipv6, int Port) BindDualStackLoopbackListeners()
    {
        TcpListener? fallbackIpv4 = null;
        TcpListener? fallbackIpv6 = null;
        int fallbackPort = 0;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            TcpListener? ipv6 = null;
            TcpListener? ipv4 = null;
            int port;

            try
            {
                ipv6 = new TcpListener(IPAddress.IPv6Loopback, 0);
                ipv6.Start();
                port = ((IPEndPoint)ipv6.LocalEndpoint).Port;

                try
                {
                    ipv4 = new TcpListener(IPAddress.Loopback, port);
                    ipv4.Start();
                    return (ipv4, ipv6, port);
                }
                catch
                {
                    ipv4?.Stop();
                    if (fallbackIpv6 is null)
                    {
                        fallbackIpv6 = ipv6;
                        fallbackPort = port;
                    }
                    else
                    {
                        ipv6.Stop();
                    }
                }
            }
            catch
            {
                ipv6?.Stop();
                ipv4 = new TcpListener(IPAddress.Loopback, 0);
                ipv4.Start();
                port = ((IPEndPoint)ipv4.LocalEndpoint).Port;
                return (ipv4, null, port);
            }
        }

        if (fallbackIpv6 is not null)
        {
            return (fallbackIpv4, fallbackIpv6, fallbackPort);
        }

        var singleIpv4 = new TcpListener(IPAddress.Loopback, 0);
        singleIpv4.Start();
        return (singleIpv4, null, ((IPEndPoint)singleIpv4.LocalEndpoint).Port);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !_codeTcs.Task.IsCompleted)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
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
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));
                using var stream = client.GetStream();

                var requestText = await ReadHttpRequestHeadersAsync(stream, readCts.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(requestText))
                {
                    return;
                }

                var firstLineEnd = requestText.IndexOf("\r\n", StringComparison.Ordinal);
                var requestLine = firstLineEnd > 0 ? requestText[..firstLineEnd] : requestText;
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    await WriteHttpResponseAsync(stream, "400 Bad Request", "Invalid HTTP request", ct).ConfigureAwait(false);
                    return;
                }

                var method = parts[0];
                if (method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    const string cors =
                        "HTTP/1.1 200 OK\r\n" +
                        "Access-Control-Allow-Origin: *\r\n" +
                        "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                        "Access-Control-Allow-Headers: Content-Type\r\n" +
                        "Content-Length: 0\r\nConnection: close\r\n\r\n";
                    var corsBytes = Encoding.ASCII.GetBytes(cors);
                    await stream.WriteAsync(corsBytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }

                var target = parts[1];
                string path;
                string queryStr;
                if (Uri.TryCreate(target, UriKind.Absolute, out var absUri))
                {
                    path = absUri.AbsolutePath;
                    queryStr = absUri.Query;
                }
                else
                {
                    var qIdx = target.IndexOf('?');
                    path = qIdx >= 0 ? target[..qIdx] : target;
                    queryStr = qIdx >= 0 ? target[qIdx..] : string.Empty;
                }

                if (!path.Equals(CallbackPath, StringComparison.OrdinalIgnoreCase))
                {
                    await WritePlainTextResponseAsync(stream, "404 Not Found", "Not Found", ct).ConfigureAwait(false);
                    return;
                }

                var query = AntigravityOAuthService.ParseQueryString(queryStr);
                if (query.TryGetValue("error", out var oauthErr) && !string.IsNullOrWhiteSpace(oauthErr))
                {
                    await WriteHttpResponseAsync(
                        stream,
                        "400 Bad Request",
                        BuildHtmlPage("授权未完成", $"Google 返回错误：{WebUtility.HtmlEncode(oauthErr)}，可关闭此页面。", isSuccess: false),
                        ct).ConfigureAwait(false);
                    _codeTcs.TrySetResult((null, $"Google 授权被拒绝：{oauthErr}"));
                    return;
                }

                query.TryGetValue("state", out var returnedState);
                if (!string.Equals(returnedState, State, StringComparison.Ordinal))
                {
                    await WriteHttpResponseAsync(
                        stream,
                        "400 Bad Request",
                        BuildHtmlPage("授权状态校验失败", "State 校验不匹配，请返回 FTC Switcher 重新发起授权。", isSuccess: false),
                        ct).ConfigureAwait(false);
                    return;
                }

                if (query.TryGetValue("code", out var code) && !string.IsNullOrWhiteSpace(code))
                {
                    await WriteHttpResponseAsync(
                        stream,
                        "200 OK",
                        BuildHtmlPage("授权成功", "FTC Switcher 已收到 Google OAuth 授权，正在保存账号。你可以关闭此标签页。", isSuccess: true),
                        ct).ConfigureAwait(false);
                    _codeTcs.TrySetResult((code, null));
                    return;
                }

                await WriteHttpResponseAsync(
                    stream,
                    "400 Bad Request",
                    BuildHtmlPage("授权失败", "缺少授权码 (code)，请返回应用重试。", isSuccess: false),
                    ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static async Task<string> ReadHttpRequestHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[2048];
        using var ms = new MemoryStream(4096);
        while (ms.Length < MaxHttpRequestBytes)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            ms.Write(buffer, 0, read);
            var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }

        return ms.Length > 0 ? Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length) : string.Empty;
    }

    private static string BuildHtmlPage(string title, string body, bool isSuccess)
    {
        var color = isSuccess ? "#4ade80" : "#f87171";
        var closeScript = isSuccess ? "<script>setTimeout(function(){window.close();},2000);</script>" : string.Empty;
        return $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title} - FTC Switcher</title>" +
            "<style>body{font-family:'Segoe UI',system-ui,sans-serif;background:#0d1117;color:#e8ecf5;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;}" +
            ".card{background:#161b22;border:1px solid #30363d;border-radius:14px;padding:28px 34px;max-width:440px;text-align:center;box-shadow:0 12px 32px rgba(0,0,0,.45);}" +
            $"h2{{margin:0 0 10px;color:{color};font-size:20px;}}p{{margin:0;color:#b2bccd;font-size:14px;line-height:1.6;}}</style>" +
            $"</head><body><div class=\"card\"><h2>{title}</h2><p>{body}</p></div>{closeScript}</body></html>";
    }

    private static async Task WritePlainTextResponseAsync(NetworkStream stream, string status, string text, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(text);
        var header = $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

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
        try { _ipv4Listener?.Stop(); } catch { }
        try { _ipv6Listener?.Stop(); } catch { }
        _codeTcs.TrySetResult((null, "授权窗口已关闭"));
        _cts.Dispose();
    }
}
