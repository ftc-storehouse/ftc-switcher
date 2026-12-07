using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AntigravityExtractedOAuth(
    string? AccessToken,
    string RefreshToken,
    long? ExpirySeconds,
    string? Email,
    string? IdToken,
    bool IsGcpTos,
    string? ProjectId);

/// <summary>
/// Zero-dependency Protobuf wire codec for Antigravity IDE / Classic `state.vscdb` entries
/// (`antigravityUnifiedStateSync.oauthToken`, `antigravityUnifiedStateSync.userStatus`,
/// `antigravityUnifiedStateSync.enterprisePreferences`, and legacy `jetskiStateSync.agentManagerInitState`).
/// </summary>
internal static class AntigravityProtobuf
{
    public const string OAuthTokenSentinelKey = "oauthTokenInfoSentinelKey";
    public const string AuthStateWithContextSentinelKey = "authStateWithContextSentinelKey";
    public const string UserStatusSentinelKey = "userStatusSentinelKey";
    public const string EnterpriseGcpProjectIdKey = "enterpriseGcpProjectId";

    public static byte[] EncodeVarint(ulong value)
    {
        var list = new List<byte>(10);
        while (value >= 0x80)
        {
            list.Add((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }

        list.Add((byte)value);
        return list.ToArray();
    }

    public static bool TryReadVarint(ReadOnlySpan<byte> data, int offset, out ulong value, out int nextOffset)
    {
        value = 0;
        nextOffset = offset;
        var shift = 0;
        var pos = offset;

        while (pos < data.Length && shift < 64)
        {
            var b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                nextOffset = pos;
                return true;
            }

            shift += 7;
        }

        return false;
    }

    public static bool TrySkipField(ReadOnlySpan<byte> data, int offset, int wireType, out int nextOffset)
    {
        nextOffset = offset;
        switch (wireType)
        {
            case 0:
                return TryReadVarint(data, offset, out _, out nextOffset);
            case 1:
                if (offset + 8 > data.Length) return false;
                nextOffset = offset + 8;
                return true;
            case 2:
                if (!TryReadVarint(data, offset, out var len, out var contentStart)) return false;
                if (len > (ulong)(data.Length - contentStart)) return false;
                nextOffset = contentStart + (int)len;
                return true;
            case 5:
                if (offset + 4 > data.Length) return false;
                nextOffset = offset + 4;
                return true;
            default:
                return false;
        }
    }

    public static byte[] EncodeLenDelimField(uint fieldNumber, ReadOnlySpan<byte> payload)
    {
        var tag = EncodeVarint(((ulong)fieldNumber << 3) | 2UL);
        var len = EncodeVarint((ulong)payload.Length);
        var buf = new byte[tag.Length + len.Length + payload.Length];
        Buffer.BlockCopy(tag, 0, buf, 0, tag.Length);
        Buffer.BlockCopy(len, 0, buf, tag.Length, len.Length);
        payload.CopyTo(buf.AsSpan(tag.Length + len.Length));
        return buf;
    }

    public static byte[] EncodeStringField(uint fieldNumber, string value) =>
        EncodeLenDelimField(fieldNumber, Encoding.UTF8.GetBytes(value));

    public static byte[] EncodeVarintField(uint fieldNumber, ulong value)
    {
        var tag = EncodeVarint(((ulong)fieldNumber << 3) | 0UL);
        var val = EncodeVarint(value);
        var buf = new byte[tag.Length + val.Length];
        Buffer.BlockCopy(tag, 0, buf, 0, tag.Length);
        Buffer.BlockCopy(val, 0, buf, tag.Length, val.Length);
        return buf;
    }

    public static byte[]? FindField(ReadOnlySpan<byte> data, uint targetField)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            if (!TryReadVarint(data, offset, out var tag, out var afterTag))
            {
                break;
            }

            var wireType = (int)(tag & 7);
            var fieldNum = (uint)(tag >> 3);

            if (fieldNum == targetField && wireType == 2)
            {
                if (!TryReadVarint(data, afterTag, out var len, out var contentStart)
                    || len > (ulong)(data.Length - contentStart))
                {
                    return null;
                }

                return data.Slice(contentStart, (int)len).ToArray();
            }

            if (!TrySkipField(data, afterTag, wireType, out offset))
            {
                break;
            }
        }

        return null;
    }

    public static List<byte[]> FindAllFields(ReadOnlySpan<byte> data, uint targetField)
    {
        var results = new List<byte[]>();
        var offset = 0;
        while (offset < data.Length)
        {
            if (!TryReadVarint(data, offset, out var tag, out var afterTag))
            {
                break;
            }

            var wireType = (int)(tag & 7);
            var fieldNum = (uint)(tag >> 3);

            if (fieldNum == targetField && wireType == 2)
            {
                if (!TryReadVarint(data, afterTag, out var len, out var contentStart)
                    || len > (ulong)(data.Length - contentStart))
                {
                    break;
                }

                results.Add(data.Slice(contentStart, (int)len).ToArray());
                offset = contentStart + (int)len;
            }
            else if (!TrySkipField(data, afterTag, wireType, out offset))
            {
                break;
            }
        }

        return results;
    }

    public static ulong? FindVarintField(ReadOnlySpan<byte> data, uint targetField)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            if (!TryReadVarint(data, offset, out var tag, out var afterTag))
            {
                break;
            }

            var wireType = (int)(tag & 7);
            var fieldNum = (uint)(tag >> 3);

            if (fieldNum == targetField && wireType == 0)
            {
                return TryReadVarint(data, afterTag, out var val, out _) ? val : null;
            }

            if (!TrySkipField(data, afterTag, wireType, out offset))
            {
                break;
            }
        }

        return null;
    }

    public static byte[] CreateOAuthInfo(
        string accessToken,
        string refreshToken,
        long expirySeconds,
        bool isGcpTos,
        string? idToken,
        string? email)
    {
        // Smart correction: consumer personal email addresses must not carry is_gcp_tos=true.
        if (!string.IsNullOrWhiteSpace(email) && isGcpTos)
        {
            var lower = email.Trim().ToLowerInvariant();
            if (lower.EndsWith("@gmail.com", StringComparison.Ordinal)
                || lower.EndsWith("@outlook.com", StringComparison.Ordinal)
                || lower.EndsWith("@hotmail.com", StringComparison.Ordinal)
                || lower.EndsWith("@qq.com", StringComparison.Ordinal)
                || lower.EndsWith("@163.com", StringComparison.Ordinal))
            {
                isGcpTos = false;
            }
        }

        var normalizedSeconds = expirySeconds > 10_000_000_000L ? expirySeconds / 1000L : expirySeconds;
        var tsMsg = Concat(
            EncodeVarintField(1, (ulong)Math.Max(0, normalizedSeconds)),
            EncodeVarintField(2, 0));

        var parts = new List<byte[]>(6)
        {
            EncodeStringField(1, accessToken),
            EncodeStringField(2, "Bearer"),
            EncodeStringField(3, refreshToken),
            EncodeLenDelimField(4, tsMsg)
        };

        if (!string.IsNullOrWhiteSpace(idToken))
        {
            parts.Add(EncodeStringField(5, idToken));
        }

        if (isGcpTos)
        {
            parts.Add(EncodeVarintField(6, 1));
        }

        return Concat(parts);
    }

    public static byte[] CreateMinimalUserStatusPayload(string email) =>
        Concat(EncodeStringField(3, email), EncodeStringField(7, email));

    public static string? TryExtractEmailFromUnifiedUserStatus(string? outerBase64)
    {
        if (string.IsNullOrWhiteSpace(outerBase64))
        {
            return null;
        }

        if (!TryDecodeUnifiedStateEntry(outerBase64, UserStatusSentinelKey, out _, out var payload))
        {
            return null;
        }

        var emailBytes = FindField(payload, 3) ?? FindField(payload, 7);
        if (emailBytes is null || emailBytes.Length == 0)
        {
            return null;
        }

        var email = Encoding.UTF8.GetString(emailBytes).Trim();
        return string.IsNullOrWhiteSpace(email) ? null : email;
    }

    public static byte[] CreateStringValuePayload(string value) =>
        EncodeStringField(3, value);

    public static string CreateUnifiedStateEntry(string sentinelKey, ReadOnlySpan<byte> payload)
    {
        var topic = CreateUnifiedTopicEntry(sentinelKey, payload);
        return Convert.ToBase64String(topic);
    }

    public static byte[] CreateUnifiedTopicEntry(string sentinelKey, ReadOnlySpan<byte> payload)
    {
        var row = EncodeStringField(1, Convert.ToBase64String(payload));
        var entry = Concat(
            EncodeStringField(1, sentinelKey),
            EncodeLenDelimField(2, row));
        return EncodeLenDelimField(1, entry);
    }

    public static byte[] CreateUnifiedRawTopicEntry(string sentinelKey, ReadOnlySpan<byte> rawPayload)
    {
        var row = EncodeLenDelimField(1, rawPayload);
        var entry = Concat(
            EncodeStringField(1, sentinelKey),
            EncodeLenDelimField(2, row));
        return EncodeLenDelimField(1, entry);
    }

    public static byte[] RemoveUnifiedTopicEntry(ReadOnlySpan<byte> data, string targetKey)
    {
        var result = new List<byte>(data.Length);
        var offset = 0;

        while (offset < data.Length)
        {
            var startOffset = offset;
            if (!TryReadVarint(data, offset, out var tag, out var afterTag))
            {
                break;
            }

            var wireType = (int)(tag & 7);
            var fieldNum = (uint)(tag >> 3);
            if (!TrySkipField(data, afterTag, wireType, out var nextOffset))
            {
                break;
            }

            var shouldRemove = false;
            if (fieldNum == 1 && wireType == 2
                && TryReadVarint(data, afterTag, out var len, out var contentStart)
                && len <= (ulong)(data.Length - contentStart))
            {
                var entrySlice = data.Slice(contentStart, (int)len);
                var keyBytes = FindField(entrySlice, 1);
                if (keyBytes is not null && string.Equals(Encoding.UTF8.GetString(keyBytes), targetKey, StringComparison.Ordinal))
                {
                    shouldRemove = true;
                }
            }

            if (!shouldRemove)
            {
                for (var i = startOffset; i < nextOffset; i++)
                {
                    result.Add(data[i]);
                }
            }

            offset = nextOffset;
        }

        return result.ToArray();
    }

    public static bool TryDecodeUnifiedStateEntry(
        string outerBase64,
        string? preferredKey,
        out string sentinelKey,
        out byte[] payload)
    {
        sentinelKey = string.Empty;
        payload = [];
        if (string.IsNullOrWhiteSpace(outerBase64))
        {
            return false;
        }

        byte[] outerBlob;
        try
        {
            outerBlob = Convert.FromBase64String(outerBase64.Trim());
        }
        catch
        {
            return false;
        }

        // 1. Official Topic(Field 1 data map) -> DataEntry(Field 1 key, Field 2 Row) -> Row(Field 1 payload)
        var entries = FindAllFields(outerBlob, 1);
        (string Key, byte[] Payload)? firstValid = null;
        foreach (var entry in entries)
        {
            var keyBytes = FindField(entry, 1);
            var rowBytes = FindField(entry, 2);
            if (keyBytes is null || rowBytes is null)
            {
                continue;
            }

            var keyStr = Encoding.UTF8.GetString(keyBytes);
            var rowPayloadBytes = FindField(rowBytes, 1);
            if (rowPayloadBytes is null)
            {
                continue;
            }

            byte[] decodedPayload;
            var rawText = Encoding.UTF8.GetString(rowPayloadBytes);
            if (TryDecodeBase64Strict(rawText, out var b64Decoded))
            {
                decodedPayload = b64Decoded;
            }
            else
            {
                decodedPayload = rowPayloadBytes;
            }

            if (!string.IsNullOrWhiteSpace(preferredKey) && string.Equals(keyStr, preferredKey, StringComparison.Ordinal))
            {
                sentinelKey = keyStr;
                payload = decodedPayload;
                return true;
            }

            firstValid ??= (keyStr, decodedPayload);
        }

        if (firstValid is { } valid)
        {
            sentinelKey = valid.Key;
            payload = valid.Payload;
            return true;
        }

        // 2. Legacy nested fallback: Outer Field 1 -> Inner(Field 1 key, Field 2 payload)
        var inner = FindField(outerBlob, 1);
        if (inner is not null)
        {
            var keyBytes = FindField(inner, 1);
            var payloadBytes = FindField(inner, 2);
            if (keyBytes is not null && payloadBytes is not null)
            {
                sentinelKey = Encoding.UTF8.GetString(keyBytes);
                var maybeText = Encoding.UTF8.GetString(payloadBytes);
                payload = TryDecodeBase64Strict(maybeText, out var decoded) ? decoded : payloadBytes;
                return true;
            }
        }

        return false;
    }

    public static AntigravityExtractedOAuth? TryExtractOAuthFromUnifiedTopic(string outerBase64)
    {
        if (TryDecodeUnifiedStateEntry(outerBase64, OAuthTokenSentinelKey, out _, out var oauthBytes))
        {
            var parsed = TryParseOAuthInfoMessage(oauthBytes);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        // Fallback: check JSON authStateWithContextSentinelKey
        if (TryDecodeUnifiedStateEntry(outerBase64, AuthStateWithContextSentinelKey, out _, out var rawJsonBytes))
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJsonBytes);
                var root = doc.RootElement;
                if (root.TryGetProperty("token", out var tokenObj) && tokenObj.ValueKind == JsonValueKind.Object)
                {
                    var rt = tokenObj.TryGetProperty("refreshToken", out var rtEl) ? rtEl.GetString() : null;
                    var at = tokenObj.TryGetProperty("accessToken", out var atEl) ? atEl.GetString() : null;
                    long? exp = tokenObj.TryGetProperty("expiry", out var expEl) && expEl.TryGetInt64(out var expVal)
                        ? (expVal > 10_000_000_000L ? expVal / 1000L : expVal)
                        : null;
                    string? project = root.TryGetProperty("context", out var ctxObj)
                        && ctxObj.ValueKind == JsonValueKind.Object
                        && ctxObj.TryGetProperty("project", out var projEl)
                        ? projEl.GetString()
                        : null;

                    if (!string.IsNullOrWhiteSpace(rt))
                    {
                        return new AntigravityExtractedOAuth(at, rt.Trim(), exp, null, null, false, project);
                    }
                }
            }
            catch
            {
            }
        }

        return null;
    }

    public static AntigravityExtractedOAuth? TryExtractOAuthFromLegacyAgentInitState(string outerBase64)
    {
        if (string.IsNullOrWhiteSpace(outerBase64))
        {
            return null;
        }

        try
        {
            var blob = Convert.FromBase64String(outerBase64.Trim());
            var emailBytes = FindField(blob, 2);
            var email = emailBytes is not null ? Encoding.UTF8.GetString(emailBytes) : null;
            var oauthField = FindField(blob, 6);
            if (oauthField is null)
            {
                return null;
            }

            var parsed = TryParseOAuthInfoMessage(oauthField);
            if (parsed is null)
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(parsed.Email) && !string.IsNullOrWhiteSpace(email)
                ? parsed with { Email = email }
                : parsed;
        }
        catch
        {
            return null;
        }
    }

    public static AntigravityExtractedOAuth? TryParseOAuthInfoMessage(ReadOnlySpan<byte> oauthBytes)
    {
        var atBytes = FindField(oauthBytes, 1);
        var rtBytes = FindField(oauthBytes, 3);
        if (rtBytes is null || rtBytes.Length == 0)
        {
            return null;
        }

        var refreshToken = Encoding.UTF8.GetString(rtBytes).Trim();
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return null;
        }

        var accessToken = atBytes is not null ? Encoding.UTF8.GetString(atBytes) : null;
        long? expirySec = null;
        var tsBytes = FindField(oauthBytes, 4);
        if (tsBytes is not null && FindVarintField(tsBytes, 1) is { } seconds)
        {
            expirySec = (long)seconds;
        }

        var idTokenBytes = FindField(oauthBytes, 5);
        var idToken = idTokenBytes is not null ? Encoding.UTF8.GetString(idTokenBytes) : null;
        var isGcpTos = FindVarintField(oauthBytes, 6) == 1;

        return new AntigravityExtractedOAuth(accessToken, refreshToken, expirySec, null, idToken, isGcpTos, null);
    }

    public static byte[] Concat(params byte[][] arrays)
    {
        var total = 0;
        foreach (var arr in arrays) total += arr.Length;
        var result = new byte[total];
        var offset = 0;
        foreach (var arr in arrays)
        {
            Buffer.BlockCopy(arr, 0, result, offset, arr.Length);
            offset += arr.Length;
        }

        return result;
    }

    private static byte[] Concat(List<byte[]> arrays)
    {
        var total = 0;
        foreach (var arr in arrays) total += arr.Length;
        var result = new byte[total];
        var offset = 0;
        foreach (var arr in arrays)
        {
            Buffer.BlockCopy(arr, 0, result, offset, arr.Length);
            offset += arr.Length;
        }

        return result;
    }

    private static bool TryDecodeBase64Strict(string text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(text) || text.Length % 4 != 0)
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (!((ch >= 'A' && ch <= 'Z')
                || (ch >= 'a' && ch <= 'z')
                || (ch >= '0' && ch <= '9')
                || ch == '+' || ch == '/' || ch == '='))
            {
                return false;
            }
        }

        try
        {
            bytes = Convert.FromBase64String(text);
            return bytes.Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
