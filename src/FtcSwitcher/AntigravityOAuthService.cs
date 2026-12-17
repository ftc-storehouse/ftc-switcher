using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AntigravityOAuthClientConfig(string Key, string Label, string ClientId, string ClientSecret, bool IsGcpEnterprise);
internal sealed record AntigravityTokenResponse(string AccessToken, long ExpiresInSeconds, string TokenType, string? RefreshToken, string? IdToken, string ClientKey, string? GrantedScopes = null);
internal sealed record AntigravityUserInfo(string Email, string? DisplayName, string? PictureUrl, string? UserId = null);
internal sealed record AntigravityOAuthCompletionResult(bool Success, AntigravityTokenResponse? Token, AntigravityUserInfo? UserInfo, string Message);

internal static class AntigravityOAuthService
{
    public const string StandardClientKey = "antigravity_enterprise";
    public const string GcpEnterpriseClientKey = "antigravity_gcp";
    public const string EnvStandardClientId = "FTC_AG_OAUTH_CLIENT_ID";
    public const string EnvStandardClientSecret = "FTC_AG_OAUTH_CLIENT_SECRET";
    public const string EnvGcpClientId = "FTC_AG_GCP_CLIENT_ID";
    public const string EnvGcpClientSecret = "FTC_AG_GCP_CLIENT_SECRET";
    internal const string NativeOAuthUserAgent = "vscode/1.X.X (Antigravity/4.3.0)";
    public const string AiCodeScope = "https://www.googleapis.com/auth/aicode";
    public const long TokenRefreshSkewSeconds = 240;

    internal static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TestHttpHandlerOverride { get; set; }

    private const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string UserInfoUrl = "https://www.googleapis.com/oauth2/v2/userinfo";

    private static readonly string[] DefaultScopes =
    [
        "openid", "https://www.googleapis.com/auth/cloud-platform",
        "https://www.googleapis.com/auth/userinfo.email", "https://www.googleapis.com/auth/userinfo.profile",
        "https://www.googleapis.com/auth/cclog", "https://www.googleapis.com/auth/experimentsandconfigs", AiCodeScope
    ];

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10), UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(20) };

    public static string GetOAuthClientsConfigPath(string? appDataRoot = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRoot), "oauth-clients.json");

    public static string GetMissingConfigMessage(string? appDataRoot = null) =>
        $"未配置本地 Google OAuth 客户端。请在 {GetOAuthClientsConfigPath(appDataRoot)} 或环境变量 {EnvStandardClientId} / {EnvStandardClientSecret} 中配置后使用 OAuth 授权与在线刷新。";

    public static bool ScopeLacksAiCode(string? grantedScopes) =>
        !string.IsNullOrWhiteSpace(grantedScopes)
        && !grantedScopes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(i => i.Equals(AiCodeScope, StringComparison.OrdinalIgnoreCase));

    public static bool IsClientMismatchError(string? errorMessage) =>
        !string.IsNullOrWhiteSpace(errorMessage)
        && (errorMessage.Contains("unauthorized_client", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("invalid_client", StringComparison.OrdinalIgnoreCase));

    public static bool IsPermanentAuthLockError(string? errorMessage) =>
        !string.IsNullOrWhiteSpace(errorMessage)
        && (errorMessage.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("unauthorized_client", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("invalid_client", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("access_denied", StringComparison.OrdinalIgnoreCase));

    private static Task<HttpResponseMessage> SendHttpAsync(HttpRequestMessage req, CancellationToken ct) =>
        TestHttpHandlerOverride is { } h ? h(req, ct) : SharedHttp.SendAsync(req, ct);

    public static string? TryExtractJwtAudience(string? idToken)
    {
        if (string.IsNullOrWhiteSpace(idToken)) return null;
        try
        {
            var parts = idToken.Trim().Split('.');
            if (parts.Length < 2) return null;
            var b64 = parts[1].Replace('-', '+').Replace('_', '/');
            var pad = b64.Length % 4;
            if (pad == 2) b64 += "==";
            else if (pad == 3) b64 += "=";
            else if (pad == 1) return null;
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            using var doc = JsonDocument.Parse(json);
            return JsonRead.Str(doc.RootElement, "aud", "azp")?.Trim();
        }
        catch { return null; }
    }

    public static bool HasMatchingConfiguredClient(string? idToken, string? preferredKey = null, string? appDataRoot = null)
    {
        var clients = GetConfiguredClients(appDataRoot);
        if (clients.Count == 0) return false;
        var aud = TryExtractJwtAudience(idToken);
        if (string.IsNullOrWhiteSpace(aud)) return TryResolveClient(preferredKey, appDataRoot, out _);
        return clients.Any(c => c.ClientId.Equals(aud, StringComparison.OrdinalIgnoreCase));
    }

    public static bool CanRefreshInCurrentEnvironment(string? preferredKey = null, string? appDataRoot = null) =>
        HasConfiguredClient(preferredKey, appDataRoot) || AntigravityNativeCliAuthService.IsAvailable(appDataRoot);

    /// <summary>
    /// Smart unified refresh: uses direct HTTP OAuth refresh when a matching local client is configured;
    /// automatically falls back to official native <c>agy.exe</c> sandboxed refresh whenever no local client
    /// is configured, the account's <c>id_token</c> audience belongs to a different client (e.g. Antigravity
    /// official client vs personal GCP client), or Google returns <c>unauthorized_client</c>.
    /// </summary>
    public static async Task<(AntigravityTokenResponse? Token, string? Error)> RefreshAccessTokenSmartAsync(
        string refreshToken,
        string? preferredClientKey = null,
        string? idToken = null,
        string? emailHint = null,
        bool isGcpTos = false,
        CancellationToken cancellationToken = default,
        string? appDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return (null, "缺少 refresh_token");

        string? directErr = null;
        var hasConfigured = HasConfiguredClient(preferredClientKey, appDataRoot);
        var hasMatching = hasConfigured && HasMatchingConfiguredClient(idToken, preferredClientKey, appDataRoot);

        if (hasMatching)
        {
            var (tok, err) = await RefreshAccessTokenAsync(refreshToken, preferredClientKey, cancellationToken, appDataRoot).ConfigureAwait(false);
            if (tok is not null) return (tok, null);
            directErr = err;
            // Only fall back to native CLI on client mismatch (or when native CLI is available and not a transient cancel)
            if (!IsClientMismatchError(err) || cancellationToken.IsCancellationRequested)
                return (null, err);
        }

        if (AntigravityNativeCliAuthService.IsAvailable(appDataRoot))
        {
            var (nativeTok, nativeErr) = await AntigravityNativeCliAuthService.TryRefreshTokenAsync(
                refreshToken, emailHint, isGcpTos, cancellationToken).ConfigureAwait(false);
            if (nativeTok is not null) return (nativeTok, null);
            return (null, nativeErr ?? directErr ?? "官方 Antigravity CLI 刷新令牌失败");
        }

        if (hasConfigured && !hasMatching)
            return (null, "OAuth 错误 (unauthorized_client): 本地配置的 OAuth 客户端与该账号签发客户端不一致，请清除自定义配置或安装官方 Antigravity CLI (agy.exe)。");

        return (null, directErr ?? GetMissingConfigMessage(appDataRoot));
    }

    public static bool CanReuseAccessTokenOnRefreshError(string? accessToken, long expiryTimestampSeconds, string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(accessToken) || expiryTimestampSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 || string.IsNullOrWhiteSpace(errorMessage))
            return false;
        var lower = errorMessage.ToLowerInvariant();
        if (lower.Contains("invalid_grant") || lower.Contains("invalid_client") || lower.Contains("invalid_token") || lower.Contains("unauthorized_client") || lower.Contains("access_denied"))
            return false;
        return lower.Contains("网络请求失败") || lower.Contains("timed out") || lower.Contains("timeout") || lower.Contains("http 408") || lower.Contains("http 429") || lower.Contains("http 5");
    }

    public static IReadOnlyList<AntigravityOAuthClientConfig> GetConfiguredClients(string? appDataRoot = null)
    {
        var (fStdId, fStdSec, fGcpId, fGcpSec) = ReadClientsFromLocalFile(appDataRoot);
        var stdId = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvStandardClientId), fStdId);
        var stdSec = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvStandardClientSecret), fStdSec);
        var gcpId = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvGcpClientId), fGcpId);
        var gcpSec = FirstNonEmpty(Environment.GetEnvironmentVariable(EnvGcpClientSecret), fGcpSec);

        var list = new List<AntigravityOAuthClientConfig>(2);
        if (!string.IsNullOrWhiteSpace(stdId) && !string.IsNullOrWhiteSpace(stdSec))
            list.Add(new(StandardClientKey, "Antigravity 官方 OAuth (个人 / 企业通用)", stdId, stdSec, false));
        if (!string.IsNullOrWhiteSpace(gcpId) && !string.IsNullOrWhiteSpace(gcpSec))
            list.Add(new(GcpEnterpriseClientKey, "自定义企业 / GCP (Vertex AI)", gcpId, gcpSec, true));
        return list;
    }

    public static bool HasConfiguredClient(string? preferredKey = null, string? appDataRoot = null) => TryResolveClient(preferredKey, appDataRoot, out _);

    public static bool IsGcpEnterpriseClient(string? clientKey)
    {
        if (string.IsNullOrWhiteSpace(clientKey)) return false;
        var l = clientKey.Trim().ToLowerInvariant();
        return l == GcpEnterpriseClientKey || l.Contains("gcp") || l.Contains("vertex");
    }

    public static bool TryResolveClient(string? preferredKey, string? appDataRoot, out AntigravityOAuthClientConfig client)
    {
        client = null!;
        var clients = GetConfiguredClients(appDataRoot);
        if (clients.Count == 0) return false;
        if (!string.IsNullOrWhiteSpace(preferredKey))
        {
            var match = clients.FirstOrDefault(c => c.Key.Equals(preferredKey.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null) { client = match; return true; }
        }
        client = clients[0];
        return true;
    }

    public static string BuildAuthorizationUrl(string redirectUri, string state, string? clientKey = null, string? appDataRoot = null, string? loginHint = null)
    {
        if (!TryResolveClient(clientKey, appDataRoot, out var client))
            throw new InvalidOperationException(GetMissingConfigMessage(appDataRoot));

        var pairs = new List<(string K, string V)>
        {
            ("client_id", client.ClientId), ("redirect_uri", redirectUri), ("response_type", "code"),
            ("scope", string.Join(" ", DefaultScopes)), ("access_type", "offline"), ("prompt", "consent"),
            ("include_granted_scopes", "true"), ("state", state)
        };
        if (!string.IsNullOrWhiteSpace(loginHint) && loginHint.Contains('@')) pairs.Add(("login_hint", loginHint.Trim()));
        return $"{AuthUrl}?{string.Join("&", pairs.Select(kv => $"{Uri.EscapeDataString(kv.K)}={Uri.EscapeDataString(kv.V)}"))}";
    }

    public static async Task<(AntigravityTokenResponse? Token, string? Error)> RefreshAccessTokenAsync(
        string refreshToken, string? preferredClientKey = null, CancellationToken cancellationToken = default, string? appDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return (null, "缺少 refresh_token");
        var clients = OrderCandidateClients(preferredClientKey, appDataRoot);
        if (clients.Count == 0) return (null, GetMissingConfigMessage(appDataRoot));

        string? lastError = null;
        var trimmedRefresh = refreshToken.Trim();

        foreach (var client in clients)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = client.ClientId, ["client_secret"] = client.ClientSecret,
                        ["refresh_token"] = trimmedRefresh, ["grant_type"] = "refresh_token"
                    })
                };
                req.Headers.TryAddWithoutValidation("User-Agent", NativeOAuthUserAgent);
                using var resp = await SendHttpAsync(req, cancellationToken).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (resp.IsSuccessStatusCode)
                {
                    if (TryParseTokenJson(body, client.Key, trimmedRefresh, out var token)) return (token, null);
                    lastError = "Google OAuth 响应缺少 access_token";
                    break;
                }

                lastError = FormatGoogleOAuthError(resp.StatusCode, body);
                var errCode = ExtractGoogleOAuthErrorCode(body);
                if (string.Equals(errCode, "invalid_grant", StringComparison.OrdinalIgnoreCase))
                    return (null, lastError);

                if (errCode is "unauthorized_client" or "invalid_client")
                    continue;
                return (null, lastError);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return (null, "操作已取消"); }
            catch (Exception ex) { lastError = $"网络请求失败：{ex.Message}"; break; }
        }

        return (null, lastError ?? "刷新 Google OAuth 令牌失败");
    }

    public static async Task<(AntigravityTokenResponse? Token, string? Error)> ExchangeAuthCodeAsync(
        string authorizationCode, string redirectUri, string? clientKey = null, CancellationToken cancellationToken = default, string? appDataRoot = null)
    {
        if (!TryResolveClient(clientKey, appDataRoot, out var client)) return (null, GetMissingConfigMessage(appDataRoot));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = client.ClientId, ["client_secret"] = client.ClientSecret,
                    ["code"] = authorizationCode.Trim(), ["redirect_uri"] = redirectUri, ["grant_type"] = "authorization_code"
                })
            };
            req.Headers.TryAddWithoutValidation("User-Agent", NativeOAuthUserAgent);
            using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (null, FormatGoogleOAuthError(resp.StatusCode, body));
            if (!TryParseTokenJson(body, client.Key, null, out var token)) return (null, "授权响应缺少 access_token");
            if (string.IsNullOrWhiteSpace(token.RefreshToken))
                return (null, "Google 未返回 refresh_token。请前往 https://myaccount.google.com/permissions 撤销旧授权后重新授权。");
            return (token, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return (null, "操作已取消"); }
        catch (Exception ex) { return (null, $"换取 OAuth 令牌失败：{ex.Message}"); }
    }

    public static async Task<AntigravityUserInfo?> FetchUserInfoAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await SendHttpAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var r = doc.RootElement;
            var email = JsonRead.Str(r, "email");
            if (string.IsNullOrWhiteSpace(email)) return null;
            var name = JsonRead.Str(r, "name") ?? string.Join(" ", new[] { JsonRead.Str(r, "given_name"), JsonRead.Str(r, "family_name") }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return new AntigravityUserInfo(email.Trim(), string.IsNullOrWhiteSpace(name) ? null : name.Trim(), JsonRead.Str(r, "picture"), JsonRead.Str(r, "id"));
        }
        catch { return null; }
    }

    public static string? ExtractCodeFromManualInput(string rawInput, out string? parsedState)
    {
        parsedState = null;
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 8192) return null;

        // Reject binary/escape control characters, but tolerate line-wraps (\r/\n) from copying wrapped codes on webpages
        if (trimmed.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t')) return null;

        if (trimmed.Contains('?') || trimmed.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed.Replace("\r", "").Replace("\n", "").Trim();
            var query = trimmed[(trimmed.IndexOf('?') + 1)..].Split('#')[0];
            var q = ParseQueryString(query);
            q.TryGetValue("state", out parsedState);
            if (q.ContainsKey("error") || !q.TryGetValue("code", out var code)) return null;
            trimmed = code.Trim();
        }
        else
        {
            // Browser pages wrap long 4/0A... codes across two visual lines; remove whitespace/line-breaks cleanly
            trimmed = new string(trimmed.Where(c => !char.IsWhiteSpace(c)).ToArray());
            trimmed = Uri.UnescapeDataString(trimmed);
        }

        return trimmed.Length > 2 && trimmed.StartsWith("4/", StringComparison.Ordinal)
            && trimmed.Skip(2).All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            ? trimmed : null;
    }

    internal static bool TryValidateManualCode(string raw, string? expectedState, out string code, out string error)
    {
        code = ExtractCodeFromManualInput(raw, out var state) ?? "";
        error = "";
        if (code.Length == 0)
            error = "请粘贴 4/ 开头的授权码或含 code 的回调地址。";
        else if ((state is not null || raw.Contains('?')) && !string.IsNullOrEmpty(expectedState) && state != expectedState)
            error = "回调地址的 state 与本次授权不匹配，请使用当前链接。";
        return error.Length == 0;
    }

    internal static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0) result[Uri.UnescapeDataString(pair[..eq].Replace('+', ' '))] = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return result;
    }

    private static List<AntigravityOAuthClientConfig> OrderCandidateClients(string? preferredKey, string? appDataRoot)
    {
        var all = GetConfiguredClients(appDataRoot);
        var ordered = new List<AntigravityOAuthClientConfig>(all.Count);
        if (!string.IsNullOrWhiteSpace(preferredKey) && all.FirstOrDefault(c => c.Key.Equals(preferredKey.Trim(), StringComparison.OrdinalIgnoreCase)) is { } match)
            ordered.Add(match);
        foreach (var c in all) if (!ordered.Any(x => x.Key.Equals(c.Key, StringComparison.OrdinalIgnoreCase))) ordered.Add(c);
        return ordered;
    }

    public static bool TryParseClientConfigJson(string rawJson, out string? stdId, out string? stdSec, out string? gcpId, out string? gcpSec)
    {
        stdId = stdSec = gcpId = gcpSec = null;
        if (string.IsNullOrWhiteSpace(rawJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return false;

            // Support Google Cloud Console downloaded OAuth Desktop/Web JSON (`installed` / `web`)
            var primary = r.TryGetProperty("installed", out var inst) && inst.ValueKind == JsonValueKind.Object ? inst
                : r.TryGetProperty("web", out var web) && web.ValueKind == JsonValueKind.Object ? web : r;

            stdId = JsonRead.Str(primary, "standardClientId", "standard_client_id", "clientId", "client_id");
            stdSec = JsonRead.Str(primary, "standardClientSecret", "standard_client_secret", "clientSecret", "client_secret");
            gcpId = JsonRead.Str(r, "gcpClientId", "gcp_client_id");
            gcpSec = JsonRead.Str(r, "gcpClientSecret", "gcp_client_secret");
            return (!string.IsNullOrWhiteSpace(stdId) && !string.IsNullOrWhiteSpace(stdSec))
                || (!string.IsNullOrWhiteSpace(gcpId) && !string.IsNullOrWhiteSpace(gcpSec));
        }
        catch { return false; }
    }

    public static string SaveLocalClientsConfig(
        string standardClientId,
        string standardClientSecret,
        string? gcpClientId = null,
        string? gcpClientSecret = null,
        string? appDataRoot = null)
    {
        var path = GetOAuthClientsConfigPath(appDataRoot);
        var payload = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(standardClientId) && !string.IsNullOrWhiteSpace(standardClientSecret))
        {
            payload["standardClientId"] = standardClientId.Trim();
            payload["standardClientSecret"] = standardClientSecret.Trim();
        }
        if (!string.IsNullOrWhiteSpace(gcpClientId) && !string.IsNullOrWhiteSpace(gcpClientSecret))
        {
            payload["gcpClientId"] = gcpClientId.Trim();
            payload["gcpClientSecret"] = gcpClientSecret.Trim();
        }
        AtomicIo.WriteText(path, JsonSerializer.Serialize(payload, JsonRead.Indented));
        return path;
    }

    public static bool DeleteLocalClientsConfig(string? appDataRoot = null)
    {
        var path = GetOAuthClientsConfigPath(appDataRoot);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private static (string? StdId, string? StdSec, string? GcpId, string? GcpSec) ReadClientsFromLocalFile(string? appDataRoot)
    {
        var primaryPath = GetOAuthClientsConfigPath(appDataRoot);
        var candidates = string.IsNullOrWhiteSpace(appDataRoot)
            ? new[] { primaryPath, Path.Combine(AppContext.BaseDirectory, "oauth-clients.json") }
            : new[] { primaryPath };

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                if (TryParseClientConfigJson(AtomicIo.ReadTextShared(path), out var sId, out var sSec, out var gId, out var gSec))
                    return (sId, sSec, gId, gSec);
            }
            catch { }
        }

        // Optional local-only embedded OAuth config (gitignored EmbeddedOAuthClients.json, production only)
        if (string.IsNullOrWhiteSpace(appDataRoot))
        {
            try
            {
                using var s = typeof(AntigravityOAuthService).Assembly.GetManifestResourceStream("FtcSwitcher.EmbeddedOAuthClients.json");
                if (s is not null)
                {
                    using var sr = new StreamReader(s, Encoding.UTF8);
                    if (TryParseClientConfigJson(sr.ReadToEnd(), out var sId, out var sSec, out var gId, out var gSec))
                        return (sId, sSec, gId, gSec);
                }
            }
            catch { }
        }
        return (null, null, null, null);
    }

    private static string? FirstNonEmpty(string? a, string? b) => !string.IsNullOrWhiteSpace(a) ? a.Trim() : (!string.IsNullOrWhiteSpace(b) ? b.Trim() : null);

    private static bool TryParseTokenJson(string json, string clientKey, string? fallbackRefreshToken, out AntigravityTokenResponse token)
    {
        token = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var at = JsonRead.Str(r, "access_token");
            if (string.IsNullOrWhiteSpace(at)) return false;
            token = new AntigravityTokenResponse(
                at.Trim(), JsonRead.Long(r, "expires_in") ?? 3599L, JsonRead.Str(r, "token_type") ?? "Bearer",
                JsonRead.Str(r, "refresh_token") ?? fallbackRefreshToken, JsonRead.Str(r, "id_token"), clientKey, JsonRead.Str(r, "scope"));
            return true;
        }
        catch { return false; }
    }

    private static string? ExtractGoogleOAuthErrorCode(string body)
    {
        try { using var doc = JsonDocument.Parse(body); return JsonRead.Str(doc.RootElement, "error"); }
        catch { return null; }
    }

    private static string FormatGoogleOAuthError(HttpStatusCode status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var err = JsonRead.Str(doc.RootElement, "error");
            var desc = JsonRead.Str(doc.RootElement, "error_description");
            if (!string.IsNullOrWhiteSpace(err)) return string.IsNullOrWhiteSpace(desc) ? $"OAuth 错误 ({err})" : $"OAuth 错误 ({err}): {desc}";
        }
        catch { }
        return $"HTTP {(int)status}: {(body.Length > 180 ? body[..180] : body)}";
    }
}

internal sealed class AntigravityOAuthLoopbackSession : IDisposable
{
    private const string CallbackPath = "/oauth-callback";
    private const int MaxHttpRequestBytes = 32 * 1024;

    private readonly string? _appDataRoot;
    private readonly TcpListener? _ipv4Listener;
    private readonly TcpListener? _ipv6Listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<(string? Code, string? Error)> _codeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    public string ClientKey { get; }
    public string State { get; }
    public int Port { get; }
    public string RedirectUri { get; }
    public string AuthorizationUrl { get; private set; }
    public bool HasCompletedCallback => _codeTcs.Task.IsCompleted;

    public AntigravityOAuthLoopbackSession(string? clientKey = null, string? appDataRoot = null, string? loginHint = null)
    {
        _appDataRoot = appDataRoot;
        if (!AntigravityOAuthService.TryResolveClient(clientKey, appDataRoot, out var resolved))
            throw new InvalidOperationException(AntigravityOAuthService.GetMissingConfigMessage(appDataRoot));

        ClientKey = resolved.Key;
        State = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        (_ipv4Listener, _ipv6Listener, Port) = BindDualStackLoopbackListeners();
        var host = (_ipv4Listener is not null, _ipv6Listener is not null) switch
        {
            (true, true) => "localhost", (true, false) => "127.0.0.1", (false, true) => "[::1]",
            _ => throw new InvalidOperationException("无法绑定本地 OAuth 回调监听端口。")
        };

        RedirectUri = $"http://{host}:{Port}{CallbackPath}";
        AuthorizationUrl = AntigravityOAuthService.BuildAuthorizationUrl(RedirectUri, State, ClientKey, appDataRoot, loginHint);

        if (_ipv4Listener is not null) _ = AcceptLoopAsync(_ipv4Listener, _cts.Token);
        if (_ipv6Listener is not null) _ = AcceptLoopAsync(_ipv6Listener, _cts.Token);
    }

    public string UpdateLoginHint(string? loginHint) =>
        AuthorizationUrl = AntigravityOAuthService.BuildAuthorizationUrl(RedirectUri, State, ClientKey, _appDataRoot, loginHint);

    public void OpenInDefaultBrowser() =>
        Process.Start(new ProcessStartInfo { FileName = AuthorizationUrl, UseShellExecute = true });

    public bool TrySubmitManualInput(string rawInput, out string error)
    {
        if (!AntigravityOAuthService.TryValidateManualCode(rawInput, State, out var code, out error)) return false;
        if (!_codeTcs.TrySetResult((code.Trim(), null))) { error = "当前授权回调已处理，请勿重复提交。"; return false; }
        return true;
    }

    public Task<(string? Code, string? Error)> WaitForCallbackAsync(CancellationToken ct)
    {
        if (ct.CanBeCanceled) ct.Register(() => _codeTcs.TrySetResult((null, "授权已取消")));
        return _codeTcs.Task;
    }

    private static (TcpListener? Ipv4, TcpListener? Ipv6, int Port) BindDualStackLoopbackListeners()
    {
        TcpListener? fbV4 = null, fbV6 = null;
        int fbPort = 0;
        for (var i = 0; i < 5; i++)
        {
            TcpListener? v6 = null, v4 = null;
            try
            {
                v6 = new TcpListener(IPAddress.IPv6Loopback, 0); v6.Start();
                var port = ((IPEndPoint)v6.LocalEndpoint).Port;
                try { v4 = new TcpListener(IPAddress.Loopback, port); v4.Start(); return (v4, v6, port); }
                catch { v4?.Stop(); if (fbV6 is null) { fbV6 = v6; fbPort = port; } else v6.Stop(); }
            }
            catch
            {
                v6?.Stop();
                v4 = new TcpListener(IPAddress.Loopback, 0); v4.Start();
                return (v4, null, ((IPEndPoint)v4.LocalEndpoint).Port);
            }
        }
        if (fbV6 is not null) return (fbV4, fbV6, fbPort);
        var single = new TcpListener(IPAddress.Loopback, 0); single.Start();
        return (single, null, ((IPEndPoint)single.LocalEndpoint).Port);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !_codeTcs.Task.IsCompleted)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); } catch { break; }
                _ = HandleConnectionAsync(client, ct);
            }
        }
        catch { }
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
                var reqText = await ReadHeadersAsync(stream, readCts.Token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(reqText)) return;

                var lineEnd = reqText.IndexOf("\r\n", StringComparison.Ordinal);
                var parts = (lineEnd > 0 ? reqText[..lineEnd] : reqText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) { await WriteRespAsync(stream, "400 Bad Request", "text/plain", "Invalid HTTP request", ct).ConfigureAwait(false); return; }

                if (parts[0].Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    var cors = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(cors, ct).ConfigureAwait(false);
                    return;
                }

                var target = parts[1];
                var (path, queryStr) = Uri.TryCreate(target, UriKind.Absolute, out var abs)
                    ? (abs.AbsolutePath, abs.Query)
                    : (target.IndexOf('?') is >= 0 and var qi ? (target[..qi], target[qi..]) : (target, string.Empty));

                if (!path.Equals(CallbackPath, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteRespAsync(stream, "404 Not Found", "text/plain", "Not Found", ct).ConfigureAwait(false);
                    return;
                }

                var q = AntigravityOAuthService.ParseQueryString(queryStr);
                if (!q.TryGetValue("state", out var retState) || !string.Equals(retState, State, StringComparison.Ordinal))
                {
                    await WriteRespAsync(stream, "400 Bad Request", "text/html", BuildHtml("授权状态校验失败", "State 校验不匹配，请返回 FTC Switcher 重试。", false), ct).ConfigureAwait(false);
                    return;
                }

                if (q.TryGetValue("error", out var oauthErr) && !string.IsNullOrWhiteSpace(oauthErr))
                {
                    await WriteRespAsync(stream, "400 Bad Request", "text/html", BuildHtml("授权未完成", $"Google 返回错误：{WebUtility.HtmlEncode(oauthErr)}", false), ct).ConfigureAwait(false);
                    _codeTcs.TrySetResult((null, $"Google 授权被拒绝：{oauthErr}"));
                    return;
                }

                if (q.TryGetValue("code", out var code) && !string.IsNullOrWhiteSpace(code))
                {
                    await WriteRespAsync(stream, "200 OK", "text/html", BuildHtml("授权成功", "FTC Switcher 已收到 Google OAuth 授权，正在保存账号，可关闭此页面。", true), ct).ConfigureAwait(false);
                    _codeTcs.TrySetResult((code, null));
                    return;
                }

                await WriteRespAsync(stream, "400 Bad Request", "text/html", BuildHtml("授权失败", "缺少授权码 (code)，请返回应用重试。", false), ct).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[2048];
        using var ms = new MemoryStream(4096);
        while (ms.Length < MaxHttpRequestBytes)
        {
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
            var s = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            if (s.Contains("\r\n\r\n", StringComparison.Ordinal)) return s;
        }
        return ms.Length > 0 ? Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length) : string.Empty;
    }

    private static string BuildHtml(string title, string body, bool ok) =>
        $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title} - FTC Switcher</title>" +
        "<style>body{font-family:'Segoe UI',system-ui,sans-serif;background:#0d1117;color:#e8ecf5;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;}" +
        $".card{{background:#161b22;border:1px solid #30363d;border-radius:14px;padding:28px 34px;max-width:440px;text-align:center;}}h2{{margin:0 0 10px;color:{(ok ? "#4ade80" : "#f87171")};font-size:20px;}}p{{margin:0;color:#b2bccd;font-size:14px;line-height:1.6;}}</style></head>" +
        $"<body><div class=\"card\"><h2>{title}</h2><p>{body}</p></div>{(ok ? "<script>setTimeout(()=>window.close(),2000);</script>" : "")}</body></html>";

    private static async Task WriteRespAsync(NetworkStream stream, string status, string contentType, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var hdr = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {contentType}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(hdr, ct).ConfigureAwait(false);
        if (bytes.Length > 0) await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch { }
        try { _ipv4Listener?.Stop(); } catch { }
        try { _ipv6Listener?.Stop(); } catch { }
        _codeTcs.TrySetResult((null, "授权窗口已关闭"));
        _cts.Dispose();
    }
}
