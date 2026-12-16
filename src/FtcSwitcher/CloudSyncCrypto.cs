using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency cryptography helpers for Cloud Sync:
/// - Native Win32 DPAPI (<c>crypt32.dll</c>) for machine/user-scoped local credential protection
/// - PBKDF2-SHA256 (200,000 iterations) + AES-256-GCM authenticated encryption for optional E2E cloud secrets
/// </summary>
internal static class CloudSyncCrypto
{
    public const int Pbkdf2Iterations = 200_000;
    public const int KeySizeBytes = 32;
    public const int SaltSizeBytes = 16;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    private const string VerifierPlaintext = "FTC-SWITCHER-E2E-KEY-CHECK-V1";
    private static readonly byte[] LocalEntropy = Encoding.UTF8.GetBytes("FtcSwitcher.CloudSync.DPAPI.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const uint CryptProtectUiForbidden = 0x01;

    public static string ProtectLocalString(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        return Convert.ToBase64String(ProtectLocalBytes(plainBytes));
    }

    public static string UnprotectLocalString(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return string.Empty;
        try
        {
            var raw = Convert.FromBase64String(protectedBase64.Trim());
            var plain = UnprotectLocalBytes(raw);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static byte[] ProtectLocalBytes(byte[] plainBytes)
    {
        if (plainBytes.Length == 0) return [];
        var inBlob = AllocBlob(plainBytes);
        var entBlob = AllocBlob(LocalEntropy);
        DataBlob outBlob = default;
        try
        {
            if (!CryptProtectData(ref inBlob, "FtcSwitcherCloudSync", ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                throw new CryptographicException($"DPAPI 加密失败 (Win32={Marshal.GetLastWin32Error()})。");
            var res = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
            return res;
        }
        finally
        {
            FreeHGlobalBlob(inBlob);
            FreeHGlobalBlob(entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    public static byte[] UnprotectLocalBytes(byte[] protectedBytes)
    {
        if (protectedBytes.Length == 0) return [];
        var inBlob = AllocBlob(protectedBytes);
        var entBlob = AllocBlob(LocalEntropy);
        DataBlob outBlob = default;
        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                throw new CryptographicException($"DPAPI 解密失败 (Win32={Marshal.GetLastWin32Error()})。");
            var res = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
            return res;
        }
        finally
        {
            FreeHGlobalBlob(inBlob);
            FreeHGlobalBlob(entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    public static byte[] GenerateSalt()
    {
        var salt = new byte[SaltSizeBytes];
        RandomNumberGenerator.Fill(salt);
        return salt;
    }

    public static byte[] DeriveKey(string passphrase, byte[] salt, int iterations = Pbkdf2Iterations)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("同步主密码不能为空。", nameof(passphrase));
        if (salt is null || salt.Length < 8)
            throw new ArgumentException("加密盐值无效。", nameof(salt));
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, KeySizeBytes);
    }

    public static byte[] EncryptEnvelope(byte[] plaintext, byte[] key, string aadRelPath, byte[]? saltForHeader = null)
    {
        if (key is null || key.Length != KeySizeBytes)
            throw new ArgumentException("AES-256 密钥长度必须为 32 字节。", nameof(key));

        var nonce = new byte[NonceSizeBytes];
        RandomNumberGenerator.Fill(nonce);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSizeBytes];
        var aad = Encoding.UTF8.GetBytes((aadRelPath ?? string.Empty).Replace('\\', '/').ToLowerInvariant());

        using (var gcm = new AesGcm(key, TagSizeBytes))
            gcm.Encrypt(nonce, plaintext, ciphertext, tag, aad);

        var env = new EncryptedEnvelope
        {
            V = 1,
            Alg = "AES-256-GCM",
            Kdf = "PBKDF2-SHA256",
            Iter = Pbkdf2Iterations,
            Salt = saltForHeader is { Length: > 0 } ? Convert.ToBase64String(saltForHeader) : null,
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ct = Convert.ToBase64String(ciphertext)
        };
        return AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(env, JsonRead.Compact));
    }

    public static bool TryDecryptEnvelope(byte[] envelopeBytes, byte[] key, string aadRelPath, out byte[] plaintext, out string error)
    {
        plaintext = [];
        error = string.Empty;
        if (key is null || key.Length != KeySizeBytes)
        {
            error = "密钥无效。";
            return false;
        }
        try
        {
            var env = JsonSerializer.Deserialize<EncryptedEnvelope>(envelopeBytes, JsonRead.Compact);
            if (env is null || env.V != 1 || string.IsNullOrWhiteSpace(env.Nonce) || string.IsNullOrWhiteSpace(env.Tag) || env.Ct is null)
            {
                error = "密文封装格式无效。";
                return false;
            }
            var nonce = Convert.FromBase64String(env.Nonce);
            var tag = Convert.FromBase64String(env.Tag);
            var ct = Convert.FromBase64String(env.Ct);
            var pt = new byte[ct.Length];
            var aad = Encoding.UTF8.GetBytes((aadRelPath ?? string.Empty).Replace('\\', '/').ToLowerInvariant());

            using (var gcm = new AesGcm(key, TagSizeBytes))
                gcm.Decrypt(nonce, ct, tag, pt, aad);

            plaintext = pt;
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            error = "主密码错误或密文校验失败。";
            return false;
        }
        catch (Exception ex)
        {
            error = $"解密失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryReadEnvelopeSalt(byte[] envelopeBytes, out byte[] salt)
    {
        salt = [];
        try
        {
            var env = JsonSerializer.Deserialize<EncryptedEnvelope>(envelopeBytes, JsonRead.Compact);
            if (env is null || string.IsNullOrWhiteSpace(env.Salt)) return false;
            salt = Convert.FromBase64String(env.Salt);
            return salt.Length >= 8;
        }
        catch { return false; }
    }

    public static byte[] CreatePassphraseVerifier(byte[] key, byte[] salt) =>
        EncryptEnvelope(Encoding.UTF8.GetBytes(VerifierPlaintext), key, "passphrase-check.enc", salt);

    public static bool VerifyPassphrase(byte[] verifierBytes, string passphrase, out byte[] derivedKey, out byte[] salt)
    {
        derivedKey = [];
        salt = [];
        if (!TryReadEnvelopeSalt(verifierBytes, out salt)) return false;
        var candidate = DeriveKey(passphrase, salt);
        if (!TryDecryptEnvelope(verifierBytes, candidate, "passphrase-check.enc", out var pt, out _))
            return false;
        if (Encoding.UTF8.GetString(pt) != VerifierPlaintext)
            return false;
        derivedKey = candidate;
        return true;
    }

    public static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string ComputeSha256Hex(string utf8Text) =>
        ComputeSha256Hex(AtomicIo.Utf8NoBom.GetBytes(utf8Text));

    public static bool TryGetCachedPassphraseKey(CloudSyncConfig config, out byte[] key)
    {
        key = [];
        if (!config.EncryptMcpSecrets || string.IsNullOrWhiteSpace(config.ProtectedDerivedKey))
            return false;
        try
        {
            var raw = UnprotectLocalBytes(Convert.FromBase64String(config.ProtectedDerivedKey));
            if (raw.Length != KeySizeBytes) return false;
            key = raw;
            return true;
        }
        catch { return false; }
    }

    public static void CachePassphraseKey(CloudSyncConfig config, byte[] key, byte[] salt)
    {
        config.EncryptMcpSecrets = true;
        config.PassphraseSaltBase64 = Convert.ToBase64String(salt);
        config.ProtectedDerivedKey = Convert.ToBase64String(ProtectLocalBytes(key));
    }

    public static void ClearPassphraseKey(CloudSyncConfig config, bool disableEncryption)
    {
        if (disableEncryption) config.EncryptMcpSecrets = false;
        config.ProtectedDerivedKey = string.Empty;
        if (disableEncryption) config.PassphraseSaltBase64 = string.Empty;
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeHGlobalBlob(DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(blob.pbData);
    }

    private sealed class EncryptedEnvelope
    {
        public int V { get; set; }
        public string Alg { get; set; } = string.Empty;
        public string Kdf { get; set; } = string.Empty;
        public int Iter { get; set; }
        public string? Salt { get; set; }
        public string Nonce { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string? Ct { get; set; }
    }
}
