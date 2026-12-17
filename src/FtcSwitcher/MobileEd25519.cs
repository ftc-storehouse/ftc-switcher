using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

/// <summary>
/// Pure zero-dependency RFC 8032 Ed25519 cryptographic implementation for lifelong device public-key pairing
/// and mutual PC &lt;-&gt; Android authentication across LAN, Tailscale/ZeroTier, WebRTC P2P/TURN, and Named Tunnel WSS.
/// Verified against RFC 8032 Section 7.1 test vectors.
/// </summary>
internal static class MobileEd25519
{
    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    private static readonly BigInteger L = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493");
    private static readonly BigInteger D = Mod(new BigInteger(-121665) * ModInv(121666, P), P);
    private static readonly BigInteger TwoD = Mod(2 * D, P);
    private static readonly BigInteger SqrtM1 = BigInteger.ModPow(2, (P - 1) / 4, P);
    private static readonly BigInteger By = Mod(new BigInteger(4) * ModInv(5, P), P);
    private static readonly BigInteger Bx = RecoverX(By, signBit: 0) ?? throw new InvalidOperationException("Invalid Ed25519 base point");
    private static readonly ExtPoint BasePoint = new(Bx, By, BigInteger.One, Mod(Bx * By, P));
    private static readonly ExtPoint IdentityPoint = new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);

    private readonly record struct ExtPoint(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);

    public static (byte[] PrivateSeed, byte[] PublicKey) GenerateKeyPair()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        return (seed, DerivePublicKey(seed));
    }

    public static byte[] DerivePublicKey(ReadOnlySpan<byte> privateSeed)
    {
        if (privateSeed.Length != 32) throw new ArgumentException("Ed25519 private seed must be 32 bytes.", nameof(privateSeed));
        var h = SHA512.HashData(privateSeed);
        var a = ClampScalar(h.AsSpan(0, 32));
        return EncodePoint(ScalarMult(BasePoint, a));
    }

    public static byte[] Sign(ReadOnlySpan<byte> privateSeed, ReadOnlySpan<byte> message)
    {
        if (privateSeed.Length != 32) throw new ArgumentException("Ed25519 private seed must be 32 bytes.", nameof(privateSeed));
        var h = SHA512.HashData(privateSeed);
        var a = ClampScalar(h.AsSpan(0, 32));
        var prefix = h.AsSpan(32, 32);
        var pub = EncodePoint(ScalarMult(BasePoint, a));

        var rHash = HashConcat(prefix, message);
        var r = Mod(FromLittleEndianUnsigned(rHash), L);
        var rEnc = EncodePoint(ScalarMult(BasePoint, r));

        var kHash = HashConcat(rEnc, pub, message);
        var k = Mod(FromLittleEndianUnsigned(kHash), L);
        var s = Mod(r + k * a, L);

        var sig = new byte[64];
        Buffer.BlockCopy(rEnc, 0, sig, 0, 32);
        ToLittleEndian32(s, sig.AsSpan(32, 32));
        return sig;
    }

    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != 32 || signature.Length != 64) return false;
        if (!TryDecodePoint(publicKey, out var aPt)) return false;
        if (!TryDecodePoint(signature[..32], out var rPt)) return false;

        var s = FromLittleEndianUnsigned(signature[32..64]);
        if (s >= L) return false;

        var kHash = HashConcat(signature[..32], publicKey, message);
        var k = Mod(FromLittleEndianUnsigned(kHash), L);

        // RFC 8032 Section 5.1.7: [8][S]B == [8]R + [8][k]A
        var lhs = ScalarMult(BasePoint, s);
        var rhs = PointAdd(rPt, ScalarMult(aPt, k));
        var lhs8 = PointDouble(PointDouble(PointDouble(lhs)));
        var rhs8 = PointDouble(PointDouble(PointDouble(rhs)));
        return PointEquals(lhs8, rhs8);
    }

    public static string ComputeFingerprint(ReadOnlySpan<byte> publicKey)
    {
        var hash = SHA256.HashData(publicKey);
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }

    public static string BuildAuthPayload(string purpose, string hostId, string deviceId, string nonce, long timestampUnixSec)
        => $"ftc-ed25519-v1|{purpose}|{hostId}|{deviceId}|{nonce}|{timestampUnixSec}";

    public static string BuildHttpAuthPayload(string method, string pathAndQuery, string deviceId, string nonce, long timestampUnixSec)
        => $"ftc-http-v1|{method.ToUpperInvariant()}|{pathAndQuery}|{deviceId}|{nonce}|{timestampUnixSec}";

    public static bool TryDecodeBase64Key(string? b64, int expectedLength, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(b64)) return false;
        try
        {
            var normalized = b64.Trim().Replace('-', '+').Replace('_', '/');
            var pad = normalized.Length % 4;
            if (pad == 2) normalized += "==";
            else if (pad == 3) normalized += "=";
            var raw = Convert.FromBase64String(normalized);
            if (raw.Length != expectedLength) return false;
            bytes = raw;
            return true;
        }
        catch { return false; }
    }

    public static string ToBase64Url(ReadOnlySpan<byte> data)
        => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static BigInteger ClampScalar(ReadOnlySpan<byte> h32)
    {
        Span<byte> clamped = stackalloc byte[32];
        h32.CopyTo(clamped);
        clamped[0] &= 248;
        clamped[31] &= 127;
        clamped[31] |= 64;
        return FromLittleEndianUnsigned(clamped);
    }

    private static byte[] HashConcat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var buf = new byte[a.Length + b.Length];
        a.CopyTo(buf);
        b.CopyTo(buf.AsSpan(a.Length));
        return SHA512.HashData(buf);
    }

    private static byte[] HashConcat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c)
    {
        var buf = new byte[a.Length + b.Length + c.Length];
        a.CopyTo(buf);
        b.CopyTo(buf.AsSpan(a.Length));
        c.CopyTo(buf.AsSpan(a.Length + b.Length));
        return SHA512.HashData(buf);
    }

    private static BigInteger Mod(BigInteger value, BigInteger m)
    {
        var r = value % m;
        return r.Sign < 0 ? r + m : r;
    }

    private static BigInteger ModInv(BigInteger a, BigInteger p) => BigInteger.ModPow(Mod(a, p), p - 2, p);

    private static BigInteger FromLittleEndianUnsigned(ReadOnlySpan<byte> bytes)
        => new(bytes, isUnsigned: true, isBigEndian: false);

    private static void ToLittleEndian32(BigInteger value, Span<byte> dest)
    {
        dest.Clear();
        var raw = value.ToByteArray(isUnsigned: true, isBigEndian: false);
        raw.AsSpan(0, Math.Min(32, raw.Length)).CopyTo(dest);
    }

    private static BigInteger? RecoverX(BigInteger y, int signBit)
    {
        if (y >= P) return null;
        var y2 = Mod(y * y, P);
        var u = Mod(y2 - 1, P);
        var v = Mod(D * y2 + 1, P);
        var x2 = Mod(u * ModInv(v, P), P);
        if (x2.IsZero)
            return signBit != 0 ? null : BigInteger.Zero;

        var x = BigInteger.ModPow(x2, (P + 3) / 8, P);
        if (Mod(x * x - x2, P) != BigInteger.Zero)
            x = Mod(x * SqrtM1, P);
        if (Mod(x * x - x2, P) != BigInteger.Zero)
            return null;

        if ((x.IsEven ? 0 : 1) != signBit)
            x = P - x;
        return x;
    }

    private static byte[] EncodePoint(ExtPoint pt)
    {
        var zInv = ModInv(pt.Z, P);
        var x = Mod(pt.X * zInv, P);
        var y = Mod(pt.Y * zInv, P);
        var encoded = new byte[32];
        ToLittleEndian32(y, encoded);
        if (!x.IsEven) encoded[31] |= 0x80;
        return encoded;
    }

    private static bool TryDecodePoint(ReadOnlySpan<byte> encoded, out ExtPoint pt)
    {
        pt = IdentityPoint;
        if (encoded.Length != 32) return false;
        Span<byte> yBytes = stackalloc byte[32];
        encoded.CopyTo(yBytes);
        var sign = (yBytes[31] & 0x80) != 0 ? 1 : 0;
        yBytes[31] &= 0x7F;
        var y = FromLittleEndianUnsigned(yBytes);
        if (y >= P) return false;
        var x = RecoverX(y, sign);
        if (!x.HasValue) return false;
        pt = new ExtPoint(x.Value, y, BigInteger.One, Mod(x.Value * y, P));
        return true;
    }

    private static ExtPoint PointAdd(ExtPoint p1, ExtPoint p2)
    {
        var a = Mod((p1.Y - p1.X) * (p2.Y - p2.X), P);
        var b = Mod((p1.Y + p1.X) * (p2.Y + p2.X), P);
        var c = Mod(p1.T * TwoD * p2.T, P);
        var d = Mod(p1.Z * 2 * p2.Z, P);
        var e = Mod(b - a, P);
        var f = Mod(d - c, P);
        var g = Mod(d + c, P);
        var h = Mod(b + a, P);
        return new ExtPoint(Mod(e * f, P), Mod(g * h, P), Mod(f * g, P), Mod(e * h, P));
    }

    private static ExtPoint PointDouble(ExtPoint p1)
    {
        var a = Mod(p1.X * p1.X, P);
        var b = Mod(p1.Y * p1.Y, P);
        var c = Mod(2 * p1.Z * p1.Z, P);
        var h = Mod(a + b, P);
        var xPlusY = Mod(p1.X + p1.Y, P);
        var e = Mod(h - Mod(xPlusY * xPlusY, P), P);
        var g = Mod(a - b, P);
        var f = Mod(c + g, P);
        return new ExtPoint(Mod(e * f, P), Mod(g * h, P), Mod(f * g, P), Mod(e * h, P));
    }

    private static ExtPoint ScalarMult(ExtPoint pt, BigInteger scalar)
    {
        var q = IdentityPoint;
        var addend = pt;
        var k = scalar;
        while (k > 0)
        {
            if (!k.IsEven) q = PointAdd(q, addend);
            addend = PointDouble(addend);
            k >>= 1;
        }
        return q;
    }

    private static bool PointEquals(ExtPoint a, ExtPoint b)
    {
        var xEq = Mod(a.X * b.Z - b.X * a.Z, P).IsZero;
        var yEq = Mod(a.Y * b.Z - b.Y * a.Z, P).IsZero;
        return xEq && yEq;
    }
}

internal sealed class MobileHostIdentity
{
    public string HostId { get; set; } = string.Empty;
    public string HostName { get; set; } = Environment.MachineName;
    public string PublicKeyBase64 { get; set; } = string.Empty;
    public string ProtectedPrivateSeedBase64 { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    private byte[]? _cachedSeed;
    private byte[]? _cachedPub;

    public byte[] GetPublicKeyBytes()
    {
        if (_cachedPub is not null) return _cachedPub;
        if (!MobileEd25519.TryDecodeBase64Key(PublicKeyBase64, 32, out var pub))
            throw new InvalidOperationException("Host Ed25519 public key is corrupted.");
        _cachedPub = pub;
        return pub;
    }

    public string Fingerprint => MobileEd25519.ComputeFingerprint(GetPublicKeyBytes());

    public byte[] Sign(ReadOnlySpan<byte> payload)
    {
        _cachedSeed ??= UnprotectSeed(ProtectedPrivateSeedBase64);
        return MobileEd25519.Sign(_cachedSeed, payload);
    }

    public string SignUtf8Base64Url(string text) => MobileEd25519.ToBase64Url(Sign(Encoding.UTF8.GetBytes(text)));

    public static MobileHostIdentity LoadOrCreate(string? appDataOverride = null)
    {
        var path = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "mobile-host-identity.json");
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<MobileHostIdentity>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
                if (loaded is not null && !string.IsNullOrWhiteSpace(loaded.HostId)
                    && MobileEd25519.TryDecodeBase64Key(loaded.PublicKeyBase64, 32, out var pub)
                    && TryUnprotectSeed(loaded.ProtectedPrivateSeedBase64, out var seed))
                {
                    loaded._cachedPub = pub;
                    loaded._cachedSeed = seed;
                    loaded.HostName = string.IsNullOrWhiteSpace(loaded.HostName) ? Environment.MachineName : loaded.HostName;
                    return loaded;
                }
            }
        }
        catch { }

        var (newSeed, newPub) = MobileEd25519.GenerateKeyPair();
        var identity = new MobileHostIdentity
        {
            HostId = "pc-" + MobileEd25519.ComputeFingerprint(newPub),
            HostName = Environment.MachineName,
            PublicKeyBase64 = MobileEd25519.ToBase64Url(newPub),
            ProtectedPrivateSeedBase64 = ProtectSeed(newSeed),
            CreatedUtc = DateTime.UtcNow,
            _cachedSeed = newSeed,
            _cachedPub = newPub
        };
        try { AtomicIo.WriteText(path, JsonSerializer.Serialize(identity, JsonRead.Indented)); } catch { }
        return identity;
    }

    private static string ProtectSeed(byte[] seed)
    {
        try
        {
            var enc = CloudSyncCrypto.ProtectLocalBytes(seed);
            return "dpapi:" + Convert.ToBase64String(enc);
        }
        catch
        {
            return "raw:" + Convert.ToBase64String(seed);
        }
    }

    private static byte[] UnprotectSeed(string stored)
        => TryUnprotectSeed(stored, out var seed) ? seed : throw new InvalidOperationException("Cannot unprotect host Ed25519 seed.");

    private static bool TryUnprotectSeed(string? stored, out byte[] seed)
    {
        seed = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(stored)) return false;
        try
        {
            if (stored.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                var raw = Convert.FromBase64String(stored[6..]);
                var dec = CloudSyncCrypto.UnprotectLocalBytes(raw);
                if (dec.Length == 32) { seed = dec; return true; }
            }
            else if (stored.StartsWith("raw:", StringComparison.Ordinal))
            {
                var raw = Convert.FromBase64String(stored[4..]);
                if (raw.Length == 32) { seed = raw; return true; }
            }
        }
        catch { }
        return false;
    }
}
