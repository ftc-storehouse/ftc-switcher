using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FtcSwitcher;

internal enum MobileNotifyChannelKind { GenericWebhook = 0, Feishu = 1, Bark = 2, Ntfy = 3, DingTalk = 4, WeCom = 5 }
internal enum MobileNotifyLevel { Info = 0, Success = 1, Warning = 2, Error = 3 }

internal sealed record MobileNotifyResult(bool Success, MobileNotifyChannelKind Channel, string Message);

/// <summary>
/// Zero-dependency multi-channel mobile push notification service.
/// Recommended default: Feishu custom bot webhook (rich interactive card + HMAC-SHA256 sign + direct jump button).
/// Automatically adapts to Bark, ntfy, DingTalk, WeCom, and generic JSON webhooks by URL pattern.
/// </summary>
internal static class MobileNotificationService
{
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(8),
        UseProxy = true
    }) { Timeout = TimeSpan.FromSeconds(15) };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static MobileNotifyChannelKind DetectChannel(string? webhookUrl)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl)) return MobileNotifyChannelKind.GenericWebhook;
        var u = webhookUrl.Trim().ToLowerInvariant();
        if (u.Contains("open.feishu.cn/") || u.Contains("open.larksuite.com/")) return MobileNotifyChannelKind.Feishu;
        if (u.Contains("api.day.app/") || u.Contains("/bark/") || u.EndsWith("/push", StringComparison.Ordinal)) return MobileNotifyChannelKind.Bark;
        if (u.Contains("ntfy.sh/") || u.Contains("/ntfy/")) return MobileNotifyChannelKind.Ntfy;
        if (u.Contains("oapi.dingtalk.com/")) return MobileNotifyChannelKind.DingTalk;
        if (u.Contains("qyapi.weixin.qq.com/")) return MobileNotifyChannelKind.WeCom;
        return MobileNotifyChannelKind.GenericWebhook;
    }

    public static string FormatChannelLabel(MobileNotifyChannelKind kind) => kind switch
    {
        MobileNotifyChannelKind.Feishu => "飞书机器人卡片",
        MobileNotifyChannelKind.Bark => "Bark (iOS 推送)",
        MobileNotifyChannelKind.Ntfy => "ntfy 推送",
        MobileNotifyChannelKind.DingTalk => "钉钉机器人",
        MobileNotifyChannelKind.WeCom => "企业微信机器人",
        _ => "通用 Webhook"
    };

    /// <summary>
    /// Computes Feishu custom bot webhook signature: Base64(HMAC-SHA256(key = "{timestamp}\n{secret}", msg = "")).
    /// </summary>
    public static string ComputeFeishuSign(long timestampSeconds, string secret)
    {
        var key = Encoding.UTF8.GetBytes($"{timestampSeconds}\n{secret}");
        using var hmac = new HMACSHA256(key);
        return Convert.ToBase64String(hmac.ComputeHash(Array.Empty<byte>()));
    }

    /// <summary>
    /// Computes DingTalk custom bot signature: UrlEncode(Base64(HMAC-SHA256(key = secret, msg = "{ms}\n{secret}"))).
    /// </summary>
    public static string ComputeDingTalkSign(long timestampMs, string secret)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var msg = Encoding.UTF8.GetBytes($"{timestampMs}\n{secret}");
        using var hmac = new HMACSHA256(key);
        return Uri.EscapeDataString(Convert.ToBase64String(hmac.ComputeHash(msg)));
    }

    internal static (string RequestUrl, string ContentType, string Body, Dictionary<string, string> ExtraHeaders) BuildRequest(
        string webhookUrl,
        string? secret,
        string title,
        string body,
        MobileNotifyLevel level,
        string? actionUrl = null,
        long? fixedUnixSeconds = null,
        MobileNotifyChannelKind? channelOverride = null)
    {
        var trimmedUrl = webhookUrl.Trim();
        var channel = channelOverride ?? DetectChannel(trimmedUrl);
        var unixSec = fixedUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (channel == MobileNotifyChannelKind.Feishu)
        {
            var template = level switch
            {
                MobileNotifyLevel.Success => "green",
                MobileNotifyLevel.Warning => "orange",
                MobileNotifyLevel.Error => "red",
                _ => "blue"
            };
            var elements = new List<object>
            {
                new { tag = "markdown", content = body }
            };
            if (!string.IsNullOrWhiteSpace(actionUrl))
            {
                elements.Add(new
                {
                    tag = "action",
                    actions = new object[]
                    {
                        new
                        {
                            tag = "button",
                            text = new { tag = "plain_text", content = "📱 打开手机控制台" },
                            type = "primary",
                            url = actionUrl
                        }
                    }
                });
            }

            var payload = new Dictionary<string, object>
            {
                ["msg_type"] = "interactive",
                ["card"] = new
                {
                    config = new { wide_screen_mode = true },
                    header = new
                    {
                        template,
                        title = new { tag = "plain_text", content = title }
                    },
                    elements
                }
            };
            if (!string.IsNullOrWhiteSpace(secret))
            {
                payload["timestamp"] = unixSec.ToString();
                payload["sign"] = ComputeFeishuSign(unixSec, secret.Trim());
            }
            return (trimmedUrl, "application/json", JsonSerializer.Serialize(payload, JsonOpts), headers);
        }

        if (channel == MobileNotifyChannelKind.Bark)
        {
            var payload = new Dictionary<string, object>
            {
                ["title"] = title,
                ["body"] = body,
                ["group"] = "FTC Switcher",
                ["level"] = level == MobileNotifyLevel.Error ? "timeSensitive" : "active"
            };
            if (!string.IsNullOrWhiteSpace(actionUrl)) payload["url"] = actionUrl;
            var postUrl = trimmedUrl;
            if (Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri))
            {
                var segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length == 1 && !segs[0].Equals("push", StringComparison.OrdinalIgnoreCase))
                {
                    payload["device_key"] = segs[0];
                    postUrl = $"{uri.Scheme}://{uri.Authority}/push";
                }
            }
            return (postUrl, "application/json", JsonSerializer.Serialize(payload, JsonOpts), headers);
        }

        if (channel == MobileNotifyChannelKind.Ntfy)
        {
            headers["Title"] = SanitizeHeaderValue(title);
            headers["Priority"] = level switch { MobileNotifyLevel.Error => "high", MobileNotifyLevel.Warning => "default", _ => "default" };
            headers["Tags"] = level switch { MobileNotifyLevel.Success => "white_check_mark", MobileNotifyLevel.Error => "x", MobileNotifyLevel.Warning => "warning", _ => "robot" };
            if (!string.IsNullOrWhiteSpace(actionUrl)) headers["Click"] = actionUrl;
            if (!string.IsNullOrWhiteSpace(secret)) headers["Authorization"] = $"Bearer {secret.Trim()}";
            return (trimmedUrl, "text/plain", body, headers);
        }

        if (channel == MobileNotifyChannelKind.DingTalk)
        {
            var finalUrl = trimmedUrl;
            if (!string.IsNullOrWhiteSpace(secret))
            {
                var ms = unixSec * 1000L;
                var sep = finalUrl.Contains('?') ? "&" : "?";
                finalUrl = $"{finalUrl}{sep}timestamp={ms}&sign={ComputeDingTalkSign(ms, secret.Trim())}";
            }
            var md = string.IsNullOrWhiteSpace(actionUrl) ? $"### {title}\n\n{body}" : $"### {title}\n\n{body}\n\n[📱 打开手机控制台]({actionUrl})";
            var payload = new { msgtype = "markdown", markdown = new { title, text = md } };
            return (finalUrl, "application/json", JsonSerializer.Serialize(payload, JsonOpts), headers);
        }

        if (channel == MobileNotifyChannelKind.WeCom)
        {
            var md = string.IsNullOrWhiteSpace(actionUrl) ? $"**{title}**\n{body}" : $"**{title}**\n{body}\n[📱 打开手机控制台]({actionUrl})";
            var payload = new { msgtype = "markdown", markdown = new { content = md } };
            return (trimmedUrl, "application/json", JsonSerializer.Serialize(payload, JsonOpts), headers);
        }

        var generic = new
        {
            source = "ftc-switcher",
            title,
            body,
            level = level.ToString().ToLowerInvariant(),
            url = actionUrl,
            timestampUtc = DateTimeOffset.FromUnixTimeSeconds(unixSec).ToString("O")
        };
        if (!string.IsNullOrWhiteSpace(secret)) headers["X-FTC-Secret"] = secret.Trim();
        return (trimmedUrl, "application/json", JsonSerializer.Serialize(generic, JsonOpts), headers);
    }

    public static async Task<MobileNotifyResult> SendAsync(
        string? webhookUrl,
        string? secret,
        string title,
        string body,
        MobileNotifyLevel level = MobileNotifyLevel.Info,
        string? actionUrl = null,
        CancellationToken ct = default,
        MobileNotifyChannelKind? channelOverride = null)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
            return new(false, MobileNotifyChannelKind.GenericWebhook, "未配置手机通知 Webhook URL。");

        var channel = channelOverride ?? DetectChannel(webhookUrl);
        if (!Uri.TryCreate(webhookUrl.Trim(), UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            return new(false, channel, "通知 Webhook URL 必须以 http:// 或 https:// 开头。");

        try
        {
            var (reqUrl, contentType, payloadBody, extraHeaders) = BuildRequest(webhookUrl, secret, title, body, level, actionUrl, channelOverride: channel);
            using var req = new HttpRequestMessage(HttpMethod.Post, reqUrl)
            {
                Content = new StringContent(payloadBody, Encoding.UTF8, contentType)
            };
            foreach (var kv in extraHeaders) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
            var respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new(false, channel, $"{FormatChannelLabel(channel)} 推送失败 (HTTP {(int)resp.StatusCode})：{TrimMsg(respText)}");

            if (channel == MobileNotifyChannelKind.Feishu && TryReadIntField(respText, "code") is { } fCode && fCode != 0)
                return new(false, channel, $"飞书返回错误 (code={fCode})：{TrimMsg(respText)}");
            if (channel is MobileNotifyChannelKind.DingTalk or MobileNotifyChannelKind.WeCom && TryReadIntField(respText, "errcode") is { } dCode && dCode != 0)
                return new(false, channel, $"{FormatChannelLabel(channel)} 返回错误 (errcode={dCode})：{TrimMsg(respText)}");

            return new(true, channel, $"已通过 {FormatChannelLabel(channel)} 发送通知。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(false, channel, "通知推送已取消。"); }
        catch (Exception ex) { return new(false, channel, $"{FormatChannelLabel(channel)} 推送异常：{ex.Message}"); }
    }

    private static int? TryReadIntField(string json, string field)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(field, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v))
                return v;
        }
        catch { }
        return null;
    }

    private static string SanitizeHeaderValue(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(ch is >= ' ' and <= '~' ? ch : ' ');
        var cleaned = sb.ToString().Trim();
        return string.IsNullOrEmpty(cleaned) ? "FTC Switcher" : cleaned;
    }

    private static string TrimMsg(string s)
    {
        var t = (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length > 180 ? t[..180] + "…" : t;
    }
}
