using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency cryptography helpers for Cloud Sync:
/// - Native Win32 DPAPI (<c>crypt32.dll</c>) for machine/user-scoped local credential protection
/// - SR-0 v2: 2SKD (<c>Argon2id</c> RFC 9106 + optional 128-bit Secret Key), HKDF-SHA256 subkeys,
///   per-object DEK envelope encryption (AES-256-GCM), and filename/directory ciphertext encapsulation
/// - Legacy v1: PBKDF2-SHA256 (200,000 iterations) + AES-256-GCM retained for read-only decryption & migration
/// </summary>
internal readonly record struct Argon2Params(int MemoryKiB, int Iterations, int Parallelism)
{
    public static Argon2Params Default => new(
        Argon2idKdf.DefaultMemorySizeKiB,
        Argon2idKdf.DefaultIterations,
        Argon2idKdf.DefaultParallelism);
}

internal static class CloudSyncCrypto
{
    public const int Pbkdf2Iterations = 200_000;
    public const int MinPassphraseLength = 12;
    public const int SecretKeySizeBytes = 16; // 128-bit
    public const int KeySizeBytes = 32;
    public const int SaltSizeBytes = 16;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const int FormatVersionLegacy = 1;
    public const int FormatVersionV2 = 2;
    public const string KdfPbkdf2 = "PBKDF2-SHA256";
    public const string KdfArgon2id = "Argon2id";
    public const string KdfArgon2id2Skd = "Argon2id-2SKD";
    public const string SecretKeyPrefix = "FTC2";

    private const string VerifierPlaintext = "FTC-SWITCHER-E2E-KEY-CHECK-V1";
    private const string VerifierPlaintextV2 = "FTC-SWITCHER-E2E-KEY-CHECK-V2";
    private static readonly byte[] Argon2AdV2 = Encoding.UTF8.GetBytes("FTC-SWITCHER-2SKD-V2");
    private static readonly byte[] HkdfInfoKek = Encoding.UTF8.GetBytes("ftc-switcher-kek-v2");
    private static readonly byte[] HkdfInfoPath = Encoding.UTF8.GetBytes("ftc-switcher-path-v2");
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
        return TryVerifyPassphraseAny(
            verifierBytes,
            passphrase,
            secretKey: null,
            out derivedKey,
            out _,
            out salt,
            out _,
            out _,
            out _,
            out _,
            out _,
            out _);
    }

    // ==================== SR-0 v2: 2SKD (Argon2id + 128-bit Secret Key), DEK Envelope & Path Encryption ====================

    public static bool ValidateNewPassphrase(string? passphrase, out string error)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < MinPassphraseLength)
        {
            error = $"同步主密码长度至少为 {MinPassphraseLength} 位。";
            return false;
        }
        error = string.Empty;
        return true;
    }

    public static string GenerateSecretKey()
    {
        var raw = new byte[SecretKeySizeBytes];
        try
        {
            RandomNumberGenerator.Fill(raw);
            return FormatSecretKey(raw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    public static string FormatSecretKey(ReadOnlySpan<byte> keyBytes)
    {
        if (keyBytes.Length != SecretKeySizeBytes)
            throw new ArgumentException($"Secret Key 必须为 {SecretKeySizeBytes} 字节（128-bit）。", nameof(keyBytes));
        var hex = Convert.ToHexString(keyBytes); // 32 uppercase hex chars
        var sb = new StringBuilder(SecretKeyPrefix.Length + 32 + 8);
        sb.Append(SecretKeyPrefix);
        for (int i = 0; i < 32; i += 4)
        {
            sb.Append('-');
            sb.Append(hex, i, 4);
        }
        return sb.ToString();
    }

    public static bool TryParseSecretKey(string? formatted, out byte[] secretKeyBytes)
    {
        secretKeyBytes = [];
        if (string.IsNullOrWhiteSpace(formatted)) return false;

        var cleaned = new StringBuilder(36);
        foreach (char c in formatted.Trim())
        {
            if (char.IsWhiteSpace(c) || c == '-' || c == '_') continue;
            cleaned.Append(char.ToUpperInvariant(c));
        }
        var text = cleaned.ToString();
        if (text.StartsWith(SecretKeyPrefix, StringComparison.Ordinal))
            text = text[SecretKeyPrefix.Length..];

        if (text.Length != SecretKeySizeBytes * 2)
            return false;

        try
        {
            var raw = Convert.FromHexString(text);
            if (raw.Length != SecretKeySizeBytes) return false;
            secretKeyBytes = raw;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static (byte[] Kek, byte[] PathKey, string KeyId) DeriveMasterKeysV2(
        string passphrase,
        byte[] salt,
        byte[]? secretKey,
        Argon2Params? parameters = null)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("同步主密码不能为空。", nameof(passphrase));
        if (salt is null || salt.Length < 8)
            throw new ArgumentException("加密盐值无效。", nameof(salt));
        if (secretKey is { Length: > 0 } && secretKey.Length != SecretKeySizeBytes)
            throw new ArgumentException($"Secret Key 必须为 {SecretKeySizeBytes} 字节。", nameof(secretKey));

        var p = parameters ?? Argon2Params.Default;
        var pwBytes = Encoding.UTF8.GetBytes(passphrase);
        byte[]? master = null;
        try
        {
            master = Argon2idKdf.DeriveKey(
                pwBytes,
                salt,
                tagLength: KeySizeBytes,
                memorySizeKiB: p.MemoryKiB,
                iterations: p.Iterations,
                parallelism: p.Parallelism,
                secret: secretKey is { Length: > 0 } ? secretKey : ReadOnlySpan<byte>.Empty,
                associatedData: Argon2AdV2);

            var kek = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, KeySizeBytes, salt, HkdfInfoKek);
            var pathKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, KeySizeBytes, salt, HkdfInfoPath);
            var keyId = ComputeKeyId(kek);
            return (kek, pathKey, keyId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pwBytes);
            if (master is not null) CryptographicOperations.ZeroMemory(master);
        }
    }

    public static string ComputeKeyId(byte[] kek)
    {
        var hash = SHA256.HashData(kek);
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static WrappedDekInfo WrapDek(byte[] dek, byte[] kek, string aadRelPath, string? keyId = null)
    {
        if (dek is null || dek.Length != KeySizeBytes)
            throw new ArgumentException("DEK 长度必须为 32 字节。", nameof(dek));
        if (kek is null || kek.Length != KeySizeBytes)
            throw new ArgumentException("KEK 长度必须为 32 字节。", nameof(kek));

        var nonce = new byte[NonceSizeBytes];
        RandomNumberGenerator.Fill(nonce);
        var ct = new byte[dek.Length];
        var tag = new byte[TagSizeBytes];
        var aad = Encoding.UTF8.GetBytes("dek:" + NormalizeAadPath(aadRelPath));

        using (var gcm = new AesGcm(kek, TagSizeBytes))
            gcm.Encrypt(nonce, dek, ct, tag, aad);

        return new WrappedDekInfo
        {
            Alg = "AES-256-GCM",
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ct = Convert.ToBase64String(ct),
            KeyId = keyId
        };
    }

    public static bool TryUnwrapDek(WrappedDekInfo? wrapped, byte[] kek, string aadRelPath, out byte[] dek, out string error)
    {
        dek = [];
        error = string.Empty;
        if (wrapped is null || string.IsNullOrWhiteSpace(wrapped.Nonce) || string.IsNullOrWhiteSpace(wrapped.Tag) || string.IsNullOrWhiteSpace(wrapped.Ct))
        {
            error = "缺少有效的 DEK 封装信息。";
            return false;
        }
        if (kek is null || kek.Length != KeySizeBytes)
        {
            error = "KEK 无效。";
            return false;
        }

        try
        {
            var nonce = Convert.FromBase64String(wrapped.Nonce);
            var tag = Convert.FromBase64String(wrapped.Tag);
            var ct = Convert.FromBase64String(wrapped.Ct);
            if (ct.Length != KeySizeBytes)
            {
                error = "DEK 长度无效。";
                return false;
            }
            var pt = new byte[KeySizeBytes];
            var aad = Encoding.UTF8.GetBytes("dek:" + NormalizeAadPath(aadRelPath));
            using (var gcm = new AesGcm(kek, TagSizeBytes))
                gcm.Decrypt(nonce, ct, tag, pt, aad);
            dek = pt;
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            error = "主密码或 Secret Key 错误，无法解包对象密钥。";
            return false;
        }
        catch (Exception ex)
        {
            error = $"解包对象密钥失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryRewrapDek(
        WrappedDekInfo oldWrapped,
        byte[] oldKek,
        byte[] newKek,
        string aadRelPath,
        string? newKeyId,
        out WrappedDekInfo? newWrapped,
        out string error)
    {
        newWrapped = null;
        if (!TryUnwrapDek(oldWrapped, oldKek, aadRelPath, out var dek, out error))
            return false;
        try
        {
            newWrapped = WrapDek(dek, newKek, aadRelPath, newKeyId);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public static (byte[] EnvelopeBytes, WrappedDekInfo WrappedDek) EncryptEnvelopeV2(
        byte[] plaintext,
        byte[] kek,
        string aadRelPath,
        string? keyId = null,
        string? kdfLabel = null)
    {
        if (kek is null || kek.Length != KeySizeBytes)
            throw new ArgumentException("KEK 长度必须为 32 字节。", nameof(kek));

        var dek = new byte[KeySizeBytes];
        try
        {
            RandomNumberGenerator.Fill(dek);
            var wrapped = WrapDek(dek, kek, aadRelPath, keyId);

            var nonce = new byte[NonceSizeBytes];
            RandomNumberGenerator.Fill(nonce);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagSizeBytes];
            var aad = Encoding.UTF8.GetBytes(NormalizeAadPath(aadRelPath));

            using (var gcm = new AesGcm(dek, TagSizeBytes))
                gcm.Encrypt(nonce, plaintext, ciphertext, tag, aad);

            var env = new EncryptedEnvelope
            {
                V = FormatVersionV2,
                Alg = "AES-256-GCM",
                Kdf = string.IsNullOrWhiteSpace(kdfLabel) ? KdfArgon2id : kdfLabel,
                Enc = "DEK",
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag),
                Ct = Convert.ToBase64String(ciphertext)
            };
            return (AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(env, JsonRead.Compact)), wrapped);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public static bool TryDecryptEnvelopeV2(
        byte[] envelopeBytes,
        WrappedDekInfo wrappedDek,
        byte[] kek,
        string aadRelPath,
        out byte[] plaintext,
        out string error)
    {
        plaintext = [];
        if (!TryUnwrapDek(wrappedDek, kek, aadRelPath, out var dek, out error))
            return false;

        try
        {
            var env = JsonSerializer.Deserialize<EncryptedEnvelope>(envelopeBytes, JsonRead.Compact);
            if (env is null || env.V != FormatVersionV2 || string.IsNullOrWhiteSpace(env.Nonce) || string.IsNullOrWhiteSpace(env.Tag) || env.Ct is null)
            {
                error = "v2 密文封装格式无效。";
                return false;
            }
            var nonce = Convert.FromBase64String(env.Nonce);
            var tag = Convert.FromBase64String(env.Tag);
            var ct = Convert.FromBase64String(env.Ct);
            var pt = new byte[ct.Length];
            var aad = Encoding.UTF8.GetBytes(NormalizeAadPath(aadRelPath));

            using (var gcm = new AesGcm(dek, TagSizeBytes))
                gcm.Decrypt(nonce, ct, tag, pt, aad);

            plaintext = pt;
            error = string.Empty;
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            error = "v2 密文校验失败（对象可能被篡改或路径不匹配）。";
            return false;
        }
        catch (Exception ex)
        {
            error = $"v2 解密失败：{ex.Message}";
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public static string GenerateOpaqueStorageRelPath()
    {
        var raw = RandomNumberGenerator.GetBytes(16);
        var hex = Convert.ToHexString(raw).ToLowerInvariant();
        return $"objects/{hex[..2]}/{hex}.enc";
    }

    public static string EncryptRelPath(string logicalRelPath, byte[] pathKey, string storageRelPath)
    {
        if (pathKey is null || pathKey.Length != KeySizeBytes)
            throw new ArgumentException("路径加密密钥长度必须为 32 字节。", nameof(pathKey));

        var pt = Encoding.UTF8.GetBytes(logicalRelPath.Replace('\\', '/').Trim('/'));
        var nonce = new byte[NonceSizeBytes];
        RandomNumberGenerator.Fill(nonce);
        var ct = new byte[pt.Length];
        var tag = new byte[TagSizeBytes];
        var aad = Encoding.UTF8.GetBytes("path:" + NormalizeAadPath(storageRelPath));

        using (var gcm = new AesGcm(pathKey, TagSizeBytes))
            gcm.Encrypt(nonce, pt, ct, tag, aad);

        var packed = new byte[NonceSizeBytes + TagSizeBytes + ct.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, NonceSizeBytes);
        Buffer.BlockCopy(tag, 0, packed, NonceSizeBytes, TagSizeBytes);
        Buffer.BlockCopy(ct, 0, packed, NonceSizeBytes + TagSizeBytes, ct.Length);
        return Convert.ToBase64String(packed).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecryptRelPath(string encryptedRelPath, byte[] pathKey, string storageRelPath, out string logicalRelPath)
    {
        logicalRelPath = string.Empty;
        if (string.IsNullOrWhiteSpace(encryptedRelPath) || pathKey is null || pathKey.Length != KeySizeBytes)
            return false;
        try
        {
            var b64 = encryptedRelPath.Replace('-', '+').Replace('_', '/');
            var mod = b64.Length % 4;
            if (mod == 2) b64 += "==";
            else if (mod == 3) b64 += "=";
            else if (mod == 1) return false;

            var packed = Convert.FromBase64String(b64);
            if (packed.Length < NonceSizeBytes + TagSizeBytes) return false;

            var nonce = packed.AsSpan(0, NonceSizeBytes);
            var tag = packed.AsSpan(NonceSizeBytes, TagSizeBytes);
            var ct = packed.AsSpan(NonceSizeBytes + TagSizeBytes);
            var pt = new byte[ct.Length];
            var aad = Encoding.UTF8.GetBytes("path:" + NormalizeAadPath(storageRelPath));

            using (var gcm = new AesGcm(pathKey, TagSizeBytes))
                gcm.Decrypt(nonce, ct, tag, pt, aad);

            logicalRelPath = Encoding.UTF8.GetString(pt);
            return !string.IsNullOrWhiteSpace(logicalRelPath);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] CreatePassphraseVerifierV2(
        byte[] kek,
        byte[] salt,
        Argon2Params parameters,
        bool secretKeyRequired,
        string keyId)
    {
        if (kek is null || kek.Length != KeySizeBytes)
            throw new ArgumentException("KEK 长度必须为 32 字节。", nameof(kek));

        var pt = Encoding.UTF8.GetBytes(VerifierPlaintextV2);
        var nonce = new byte[NonceSizeBytes];
        RandomNumberGenerator.Fill(nonce);
        var ct = new byte[pt.Length];
        var tag = new byte[TagSizeBytes];
        var aad = Encoding.UTF8.GetBytes("passphrase-check.enc");

        using (var gcm = new AesGcm(kek, TagSizeBytes))
            gcm.Encrypt(nonce, pt, ct, tag, aad);

        var env = new EncryptedEnvelope
        {
            V = FormatVersionV2,
            Alg = "AES-256-GCM",
            Kdf = secretKeyRequired ? KdfArgon2id2Skd : KdfArgon2id,
            Salt = Convert.ToBase64String(salt),
            M = parameters.MemoryKiB,
            T = parameters.Iterations,
            P = parameters.Parallelism,
            Sk = secretKeyRequired,
            Kid = keyId,
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ct = Convert.ToBase64String(ct)
        };
        return AtomicIo.Utf8NoBom.GetBytes(JsonSerializer.Serialize(env, JsonRead.Compact));
    }

    public static bool TryReadVerifierMetadata(byte[] verifierBytes, out int formatVersion, out bool secretKeyRequired, out string kdf)
    {
        formatVersion = 0;
        secretKeyRequired = false;
        kdf = string.Empty;
        try
        {
            var env = JsonSerializer.Deserialize<EncryptedEnvelope>(verifierBytes, JsonRead.Compact);
            if (env is null || (env.V != FormatVersionLegacy && env.V != FormatVersionV2))
                return false;
            formatVersion = env.V;
            secretKeyRequired = env.V == FormatVersionV2 && env.Sk;
            kdf = env.Kdf ?? string.Empty;
            return true;
        }
        catch { return false; }
    }

    public static bool TryVerifyPassphraseAny(
        byte[] verifierBytes,
        string passphrase,
        string? secretKey,
        out byte[] kek,
        out byte[] pathKey,
        out byte[] salt,
        out int formatVersion,
        out Argon2Params? argon2Params,
        out bool secretKeyRequired,
        out string keyId,
        out bool missingSecretKey,
        out string error)
    {
        kek = [];
        pathKey = [];
        salt = [];
        formatVersion = 0;
        argon2Params = null;
        secretKeyRequired = false;
        keyId = string.Empty;
        missingSecretKey = false;
        error = string.Empty;

        if (string.IsNullOrEmpty(passphrase))
        {
            error = "请输入同步主密码。";
            return false;
        }

        EncryptedEnvelope? env;
        try
        {
            env = JsonSerializer.Deserialize<EncryptedEnvelope>(verifierBytes, JsonRead.Compact);
        }
        catch
        {
            error = "主密码校验文件格式无效。";
            return false;
        }

        if (env is null || string.IsNullOrWhiteSpace(env.Salt))
        {
            error = "主密码校验文件缺少盐值。";
            return false;
        }

        try { salt = Convert.FromBase64String(env.Salt); }
        catch { error = "主密码校验文件盐值无效。"; return false; }
        if (salt.Length < 8) { error = "主密码校验文件盐值过短。"; return false; }

        if (env.V == FormatVersionLegacy)
        {
            formatVersion = FormatVersionLegacy;
            var iters = env.Iter >= 1_000 && env.Iter <= 10_000_000 ? env.Iter : Pbkdf2Iterations;
            var candidate = DeriveKey(passphrase, salt, iters);
            if (!TryDecryptEnvelope(verifierBytes, candidate, "passphrase-check.enc", out var pt, out _))
            {
                CryptographicOperations.ZeroMemory(candidate);
                error = "主密码不正确，请重试。";
                return false;
            }
            if (Encoding.UTF8.GetString(pt) != VerifierPlaintext)
            {
                CryptographicOperations.ZeroMemory(candidate);
                error = "主密码校验失败。";
                return false;
            }
            kek = candidate;
            keyId = ComputeKeyId(kek);
            return true;
        }

        if (env.V == FormatVersionV2)
        {
            formatVersion = FormatVersionV2;
            secretKeyRequired = env.Sk;
            if (env.P < 1 || env.P > 64 || env.T < 1 || env.T > 100 || env.M < 8 * env.P || env.M > 1_048_576)
            {
                error = "Argon2id 参数超出安全范围。";
                return false;
            }
            if (string.IsNullOrWhiteSpace(env.Nonce) || string.IsNullOrWhiteSpace(env.Tag) || env.Ct is null)
            {
                error = "v2 主密码校验文件格式无效。";
                return false;
            }

            byte[]? skBytes = null;
            if (secretKeyRequired)
            {
                if (string.IsNullOrWhiteSpace(secretKey))
                {
                    missingSecretKey = true;
                    error = "此云端保险库已启用 2SKD 双密钥保护，请同时提供 128-bit Secret Key。";
                    return false;
                }
                if (!TryParseSecretKey(secretKey, out skBytes))
                {
                    error = "Secret Key 格式无效（应为 128-bit 十六进制，如 FTC2-XXXX-...）。";
                    return false;
                }
            }

            var p = new Argon2Params(env.M, env.T, env.P);
            byte[] candKek = [];
            byte[] candPath = [];
            try
            {
                (candKek, candPath, var candKid) = DeriveMasterKeysV2(passphrase, salt, skBytes, p);
                var nonce = Convert.FromBase64String(env.Nonce);
                var tag = Convert.FromBase64String(env.Tag);
                var ct = Convert.FromBase64String(env.Ct);
                var pt = new byte[ct.Length];
                var aad = Encoding.UTF8.GetBytes("passphrase-check.enc");

                using (var gcm = new AesGcm(candKek, TagSizeBytes))
                    gcm.Decrypt(nonce, ct, tag, pt, aad);

                if (Encoding.UTF8.GetString(pt) != VerifierPlaintextV2)
                {
                    CryptographicOperations.ZeroMemory(candKek);
                    CryptographicOperations.ZeroMemory(candPath);
                    error = "主密码或 Secret Key 校验失败。";
                    return false;
                }

                kek = candKek;
                pathKey = candPath;
                argon2Params = p;
                keyId = string.IsNullOrWhiteSpace(env.Kid) ? candKid : env.Kid;
                return true;
            }
            catch (AuthenticationTagMismatchException)
            {
                CryptographicOperations.ZeroMemory(candKek);
                CryptographicOperations.ZeroMemory(candPath);
                error = secretKeyRequired ? "主密码或 Secret Key 不正确，请重试。" : "主密码不正确，请重试。";
                return false;
            }
            catch (Exception ex)
            {
                CryptographicOperations.ZeroMemory(candKek);
                CryptographicOperations.ZeroMemory(candPath);
                error = $"主密码校验失败：{ex.Message}";
                return false;
            }
            finally
            {
                if (skBytes is not null) CryptographicOperations.ZeroMemory(skBytes);
            }
        }

        error = $"不支持的密文封装版本：v{env.V}。";
        return false;
    }

    private static string NormalizeAadPath(string? relPath) =>
        (relPath ?? string.Empty).Replace('\\', '/').Trim('/').ToLowerInvariant();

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
        if (config.EncryptionFormatVersion <= 0)
            config.EncryptionFormatVersion = FormatVersionLegacy;
        if (string.IsNullOrWhiteSpace(config.KdfAlgorithm))
            config.KdfAlgorithm = KdfPbkdf2;
    }

    public static void CachePassphraseKeysV2(
        CloudSyncConfig config,
        byte[] kek,
        byte[] pathKey,
        byte[] salt,
        Argon2Params parameters,
        string keyId,
        string? secretKeyFormatted)
    {
        config.EncryptMcpSecrets = true;
        config.EncryptionFormatVersion = FormatVersionV2;
        config.RequireSecretKey = !string.IsNullOrWhiteSpace(secretKeyFormatted);
        config.KdfAlgorithm = config.RequireSecretKey ? KdfArgon2id2Skd : KdfArgon2id;
        config.Argon2MemoryKiB = parameters.MemoryKiB;
        config.Argon2Iterations = parameters.Iterations;
        config.Argon2Parallelism = parameters.Parallelism;
        config.PassphraseSaltBase64 = Convert.ToBase64String(salt);
        config.ProtectedDerivedKey = Convert.ToBase64String(ProtectLocalBytes(kek));
        config.ProtectedPathKey = pathKey is { Length: KeySizeBytes } ? Convert.ToBase64String(ProtectLocalBytes(pathKey)) : string.Empty;
        config.ProtectedSecretKey = !string.IsNullOrWhiteSpace(secretKeyFormatted) ? ProtectLocalString(secretKeyFormatted) : string.Empty;
        config.KeyId = keyId;
    }

    public static bool TryGetCachedVaultKeys(
        CloudSyncConfig config,
        out byte[] kek,
        out byte[] pathKey,
        out int formatVersion,
        out string? secretKeyFormatted)
    {
        kek = [];
        pathKey = [];
        formatVersion = 0;
        secretKeyFormatted = null;

        if (!TryGetCachedPassphraseKey(config, out kek))
            return false;

        formatVersion = config.EncryptionFormatVersion == FormatVersionV2 ? FormatVersionV2 : FormatVersionLegacy;
        if (formatVersion == FormatVersionV2)
        {
            if (!string.IsNullOrWhiteSpace(config.ProtectedPathKey))
            {
                try
                {
                    var pk = UnprotectLocalBytes(Convert.FromBase64String(config.ProtectedPathKey));
                    if (pk.Length == KeySizeBytes) pathKey = pk;
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(config.ProtectedSecretKey))
            {
                var sk = UnprotectLocalString(config.ProtectedSecretKey);
                if (!string.IsNullOrWhiteSpace(sk)) secretKeyFormatted = sk;
            }
        }
        return true;
    }

    public static void ClearPassphraseKey(CloudSyncConfig config, bool disableEncryption)
    {
        if (disableEncryption) config.EncryptMcpSecrets = false;
        config.ProtectedDerivedKey = string.Empty;
        config.ProtectedPathKey = string.Empty;
        config.ProtectedSecretKey = string.Empty;
        if (disableEncryption)
        {
            config.PassphraseSaltBase64 = string.Empty;
            config.EncryptionFormatVersion = 0;
            config.KdfAlgorithm = string.Empty;
            config.RequireSecretKey = false;
            config.KeyId = string.Empty;
        }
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
        public string? Enc { get; set; }
        public int Iter { get; set; }
        public int M { get; set; }
        public int T { get; set; }
        public int P { get; set; }
        public bool Sk { get; set; }
        public string? Kid { get; set; }
        public string? Salt { get; set; }
        public string Nonce { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string? Ct { get; set; }
    }
}
