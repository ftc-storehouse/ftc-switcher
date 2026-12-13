using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record AntigravityExtractedOAuth(string? AccessToken, string RefreshToken, long? ExpirySeconds, string? Email, string? IdToken, bool IsGcpTos, string? ProjectId);

/// <summary>
/// Zero-dependency Protobuf wire codec for Antigravity IDE / Classic `state.vscdb` entries.
/// </summary>
internal static class AntigravityProtobuf
{
    public const string OAuthTokenSentinelKey = "oauthTokenInfoSentinelKey";
    public const string AuthStateWithContextSentinelKey = "authStateWithContextSentinelKey";
    public const string UserStatusSentinelKey = "userStatusSentinelKey";
    public const string EnterpriseGcpProjectIdKey = "enterpriseGcpProjectId";

    public static byte[] EncodeVarint(ulong v)
    {
        Span<byte> buf = stackalloc byte[10]; int n = 0;
        while (v >= 0x80) { buf[n++] = (byte)((v & 0x7F) | 0x80); v >>= 7; }
        buf[n++] = (byte)v;
        return buf[..n].ToArray();
    }

    public static bool TryReadVarint(ReadOnlySpan<byte> data, int offset, out ulong value, out int nextOffset)
    {
        value = 0; nextOffset = offset;
        for (int pos = offset, shift = 0; pos < data.Length && shift < 64; shift += 7)
        {
            var b = data[pos++]; value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) { nextOffset = pos; return true; }
        }
        return false;
    }

    public static bool TrySkipField(ReadOnlySpan<byte> data, int offset, int wireType, out int nextOffset)
    {
        nextOffset = offset;
        switch (wireType)
        {
            case 0: return TryReadVarint(data, offset, out _, out nextOffset);
            case 1: if (offset + 8 > data.Length) return false; nextOffset = offset + 8; return true;
            case 2: if (!TryReadVarint(data, offset, out var len, out var s) || len > (ulong)(data.Length - s)) return false; nextOffset = s + (int)len; return true;
            case 5: if (offset + 4 > data.Length) return false; nextOffset = offset + 4; return true;
            default: return false;
        }
    }

    public static byte[] EncodeLenDelimField(uint fieldNum, ReadOnlySpan<byte> payload)
    {
        var tag = EncodeVarint(((ulong)fieldNum << 3) | 2UL);
        var len = EncodeVarint((ulong)payload.Length);
        var buf = new byte[tag.Length + len.Length + payload.Length];
        tag.CopyTo(buf, 0); len.CopyTo(buf, tag.Length); payload.CopyTo(buf.AsSpan(tag.Length + len.Length));
        return buf;
    }

    public static byte[] EncodeStringField(uint fieldNum, string val) => EncodeLenDelimField(fieldNum, Encoding.UTF8.GetBytes(val));

    public static byte[] EncodeVarintField(uint fieldNum, ulong val) => Concat(EncodeVarint(((ulong)fieldNum << 3) | 0UL), EncodeVarint(val));

    public static byte[]? FindField(ReadOnlySpan<byte> data, uint targetField)
    {
        for (var off = 0; off < data.Length;)
        {
            if (!TryReadVarint(data, off, out var tag, out var after)) break;
            int wt = (int)(tag & 7); uint fn = (uint)(tag >> 3);
            if (fn == targetField && wt == 2)
                return TryReadVarint(data, after, out var len, out var s) && len <= (ulong)(data.Length - s) ? data.Slice(s, (int)len).ToArray() : null;
            if (!TrySkipField(data, after, wt, out off)) break;
        }
        return null;
    }

    public static List<byte[]> FindAllFields(ReadOnlySpan<byte> data, uint targetField)
    {
        var list = new List<byte[]>();
        for (var off = 0; off < data.Length;)
        {
            if (!TryReadVarint(data, off, out var tag, out var after)) break;
            int wt = (int)(tag & 7); uint fn = (uint)(tag >> 3);
            if (fn == targetField && wt == 2)
            {
                if (!TryReadVarint(data, after, out var len, out var s) || len > (ulong)(data.Length - s)) break;
                list.Add(data.Slice(s, (int)len).ToArray()); off = s + (int)len;
            }
            else if (!TrySkipField(data, after, wt, out off)) break;
        }
        return list;
    }

    public static ulong? FindVarintField(ReadOnlySpan<byte> data, uint targetField)
    {
        for (var off = 0; off < data.Length;)
        {
            if (!TryReadVarint(data, off, out var tag, out var after)) break;
            int wt = (int)(tag & 7); uint fn = (uint)(tag >> 3);
            if (fn == targetField && wt == 0) return TryReadVarint(data, after, out var v, out _) ? v : null;
            if (!TrySkipField(data, after, wt, out off)) break;
        }
        return null;
    }

    public static byte[] CreateOAuthInfo(string accessToken, string refreshToken, long expirySeconds, bool isGcpTos, string? idToken, string? email)
    {
        if (!string.IsNullOrWhiteSpace(email) && isGcpTos)
        {
            var l = email.Trim().ToLowerInvariant();
            if (l.EndsWith("@gmail.com") || l.EndsWith("@outlook.com") || l.EndsWith("@hotmail.com") || l.EndsWith("@qq.com") || l.EndsWith("@163.com")) isGcpTos = false;
        }
        var sec = expirySeconds > 10_000_000_000L ? expirySeconds / 1000L : expirySeconds;
        var ts = Concat(EncodeVarintField(1, (ulong)Math.Max(0, sec)), EncodeVarintField(2, 0));
        var parts = new List<byte[]>(6) { EncodeStringField(1, accessToken), EncodeStringField(2, "Bearer"), EncodeStringField(3, refreshToken), EncodeLenDelimField(4, ts) };
        if (!string.IsNullOrWhiteSpace(idToken)) parts.Add(EncodeStringField(5, idToken));
        if (isGcpTos) parts.Add(EncodeVarintField(6, 1));
        return Concat(parts.ToArray());
    }

    public static byte[] CreateMinimalUserStatusPayload(string email) => Concat(EncodeStringField(3, email), EncodeStringField(7, email));

    public static string? TryExtractEmailFromUnifiedUserStatus(string? outerBase64)
    {
        if (string.IsNullOrWhiteSpace(outerBase64) || !TryDecodeUnifiedStateEntry(outerBase64, UserStatusSentinelKey, out _, out var pay)) return null;
        var eb = FindField(pay, 3) ?? FindField(pay, 7);
        var email = eb is { Length: > 0 } ? Encoding.UTF8.GetString(eb).Trim() : null;
        return string.IsNullOrWhiteSpace(email) ? null : email;
    }

    public static byte[] CreateStringValuePayload(string val) => EncodeStringField(3, val);
    public static string CreateUnifiedStateEntry(string key, ReadOnlySpan<byte> pay) => Convert.ToBase64String(CreateUnifiedTopicEntry(key, pay));
    public static byte[] CreateUnifiedTopicEntry(string key, ReadOnlySpan<byte> pay) => EncodeLenDelimField(1, Concat(EncodeStringField(1, key), EncodeLenDelimField(2, EncodeStringField(1, Convert.ToBase64String(pay)))));
    public static byte[] CreateUnifiedRawTopicEntry(string key, ReadOnlySpan<byte> raw) => EncodeLenDelimField(1, Concat(EncodeStringField(1, key), EncodeLenDelimField(2, EncodeLenDelimField(1, raw))));

    public static byte[] RemoveUnifiedTopicEntry(ReadOnlySpan<byte> data, string targetKey)
    {
        var res = new List<byte>(data.Length);
        for (var off = 0; off < data.Length;)
        {
            var start = off;
            if (!TryReadVarint(data, off, out var tag, out var after)) break;
            int wt = (int)(tag & 7); uint fn = (uint)(tag >> 3);
            if (!TrySkipField(data, after, wt, out var next)) break;
            var drop = fn == 1 && wt == 2 && TryReadVarint(data, after, out var len, out var s) && len <= (ulong)(data.Length - s)
                && FindField(data.Slice(s, (int)len), 1) is { } kb && Encoding.UTF8.GetString(kb) == targetKey;
            if (!drop) for (var i = start; i < next; i++) res.Add(data[i]);
            off = next;
        }
        return res.ToArray();
    }

    public static bool TryDecodeUnifiedStateEntry(string outerBase64, string? preferredKey, out string sentinelKey, out byte[] payload)
    {
        sentinelKey = ""; payload = [];
        if (string.IsNullOrWhiteSpace(outerBase64)) return false;
        byte[] blob; try { blob = Convert.FromBase64String(outerBase64.Trim()); } catch { return false; }

        (string K, byte[] P)? first = null;
        foreach (var entry in FindAllFields(blob, 1))
        {
            var kb = FindField(entry, 1); var rb = FindField(entry, 2);
            if (kb is null || rb is null || FindField(rb, 1) is not { } rpb) continue;
            var ks = Encoding.UTF8.GetString(kb);
            var dp = TryDecodeBase64Strict(Encoding.UTF8.GetString(rpb), out var dec) ? dec : rpb;
            if (!string.IsNullOrWhiteSpace(preferredKey) && ks == preferredKey) { sentinelKey = ks; payload = dp; return true; }
            first ??= (ks, dp);
        }
        if (first is { } v) { sentinelKey = v.K; payload = v.P; return true; }

        if (FindField(blob, 1) is { } inner && FindField(inner, 1) is { } ik && FindField(inner, 2) is { } ip)
        {
            sentinelKey = Encoding.UTF8.GetString(ik);
            payload = TryDecodeBase64Strict(Encoding.UTF8.GetString(ip), out var dec) ? dec : ip;
            return true;
        }
        return false;
    }

    public static AntigravityExtractedOAuth? TryExtractOAuthFromUnifiedTopic(string outerBase64)
    {
        if (TryDecodeUnifiedStateEntry(outerBase64, OAuthTokenSentinelKey, out _, out var ob) && TryParseOAuthInfoMessage(ob) is { } p) return p;
        if (TryDecodeUnifiedStateEntry(outerBase64, AuthStateWithContextSentinelKey, out _, out var jb))
        {
            try
            {
                using var doc = JsonDocument.Parse(jb);
                var r = doc.RootElement;
                if (r.TryGetProperty("token", out var tok) && tok.ValueKind == JsonValueKind.Object && JsonRead.Str(tok, "refreshToken") is { } rt)
                {
                    var proj = r.TryGetProperty("context", out var ctx) ? JsonRead.Str(ctx, "project") : null;
                    return new(JsonRead.Str(tok, "accessToken"), rt.Trim(), JsonRead.UnixSeconds(tok, "expiry"), null, null, false, proj);
                }
            }
            catch { }
        }
        return null;
    }

    public static AntigravityExtractedOAuth? TryExtractOAuthFromLegacyAgentInitState(string outerBase64)
    {
        if (string.IsNullOrWhiteSpace(outerBase64)) return null;
        try
        {
            var blob = Convert.FromBase64String(outerBase64.Trim());
            var email = FindField(blob, 2) is { } eb ? Encoding.UTF8.GetString(eb) : null;
            if (FindField(blob, 6) is not { } of || TryParseOAuthInfoMessage(of) is not { } p) return null;
            return string.IsNullOrWhiteSpace(p.Email) && !string.IsNullOrWhiteSpace(email) ? p with { Email = email } : p;
        }
        catch { return null; }
    }

    public static AntigravityExtractedOAuth? TryParseOAuthInfoMessage(ReadOnlySpan<byte> ob)
    {
        if (FindField(ob, 3) is not { Length: > 0 } rtb) return null;
        var rt = Encoding.UTF8.GetString(rtb).Trim();
        if (string.IsNullOrWhiteSpace(rt)) return null;
        var at = FindField(ob, 1) is { } atb ? Encoding.UTF8.GetString(atb) : null;
        long? exp = FindField(ob, 4) is { } tsb && FindVarintField(tsb, 1) is { } sec ? (long)sec : null;
        var idt = FindField(ob, 5) is { } idb ? Encoding.UTF8.GetString(idb) : null;
        return new(at, rt, exp, null, idt, FindVarintField(ob, 6) == 1, null);
    }

    public static byte[] Concat(params byte[][] arrays)
    {
        var total = 0; foreach (var a in arrays) total += a.Length;
        var res = new byte[total]; var off = 0;
        foreach (var a in arrays) { Buffer.BlockCopy(a, 0, res, off, a.Length); off += a.Length; }
        return res;
    }

    private static bool TryDecodeBase64Strict(string s, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(s) || s.Length % 4 != 0) return false;
        foreach (var ch in s) if (!((ch is >= 'A' and <= 'Z') || (ch is >= 'a' and <= 'z') || (ch is >= '0' and <= '9') || ch is '+' or '/' or '=')) return false;
        try { bytes = Convert.FromBase64String(s); return bytes.Length > 0; } catch { return false; }
    }
}
