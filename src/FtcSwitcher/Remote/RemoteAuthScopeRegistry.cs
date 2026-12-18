using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.Remote;

internal enum RemoteAuthScope
{
    RemoteControl = 1,
    P2pSync = 2,
    PetVisitor = 3
}

[Flags]
internal enum RemoteCapabilityFlags : ulong
{
    None = 0,

    // RemoteControl domain (bits 0..7): owner remote control only
    RemoteScreenStream = 1UL << 0,
    RemoteInputInject = 1UL << 1,
    RemoteTerminal = 1UL << 2,
    RemoteAgentControl = 1UL << 3,
    RemoteGitOperate = 1UL << 4,
    RemoteControlAll = RemoteScreenStream | RemoteInputInject | RemoteTerminal | RemoteAgentControl | RemoteGitOperate,

    // P2pSync domain (bits 8..15): owner peer-to-peer block & CRDT sync only
    SyncBlocksRead = 1UL << 8,
    SyncBlocksWrite = 1UL << 9,
    SyncCrdtMemory = 1UL << 10,
    SyncEncryptedCredentials = 1UL << 11,
    P2pSyncAll = SyncBlocksRead | SyncBlocksWrite | SyncCrdtMemory | SyncEncryptedCredentials,

    // PetVisitor domain (bits 16..23): strictly approved pet presence/visit state only
    PetVisitorPresenceRead = 1UL << 16,
    PetVisitorEmoteSend = 1UL << 17,
    PetVisitorLookRead = 1UL << 18,
    PetVisitorAll = PetVisitorPresenceRead | PetVisitorEmoteSend | PetVisitorLookRead
}

internal enum RemoteTokenRejectReason
{
    None = 0,
    MalformedToken = 1,
    ScopeMismatch = 2,
    CapabilityDenied = 3,
    CapabilityOutOfScope = 4,
    SubjectPublicKeyMismatch = 5,
    IssuerKeyMismatch = 6,
    InvalidSignature = 7,
    InvalidSubjectSignature = 8,
    NotYetValid = 9,
    Expired = 10,
    TokenRevoked = 11,
    SubjectRevoked = 12,
    RevocationEpochStale = 13
}

internal sealed record RemoteScopedToken(
    int Version,
    string TokenId,
    string Scope,
    string IssuerKeyId,
    string SubjectPublicKeyBase64,
    string SubjectLabel,
    ulong Capabilities,
    long IssuedAtUnixSec,
    long ExpiresAtUnixSec,
    long IssuedRevocationEpoch,
    string SignatureBase64)
{
    public RemoteCapabilityFlags CapabilityFlags => (RemoteCapabilityFlags)Capabilities;

    public string ToJson() => JsonSerializer.Serialize(this, JsonRead.Compact);

    public static RemoteScopedToken? FromJson(string json)
        => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RemoteScopedToken>(json, JsonRead.Compact);
}

internal sealed record RemoteTokenVerifyResult(
    bool IsValid,
    RemoteTokenRejectReason RejectReason,
    string Message);

internal sealed record RemoteRevokedTokenEntry(
    string TokenId,
    string Scope,
    long RevokedAtEpoch,
    long RevokedAtUnixSec,
    string Reason);

internal sealed record RemoteRevokedSubjectEntry(
    string SubjectPublicKeyBase64,
    string Scope,
    long RevokedAtEpoch,
    long RevokedAtUnixSec,
    string Reason);

internal sealed record RemoteBackupRestoreReport(
    bool RollbackPrevented,
    long BackupEpoch,
    long EffectiveEpoch,
    int PreservedRevocationCount,
    string Message);

/// <summary>
/// Strictly enforces 08 §6 Redline 4: physically isolated Ed25519 authorization scopes
/// (<c>remote_control</c>, <c>p2p_sync</c>, <c>pet_visitor</c>), each with its own dedicated Ed25519
/// issuer keypair, domain-separated token signing, fine-grained <see cref="RemoteCapabilityFlags"/>,
/// and a persistent monotonic <c>RevocationEpoch</c> anti-resurrection revocation ledger.
/// </summary>
internal sealed class RemoteAuthScopeRegistry
{
    public const int TokenFormatVersion = 1;
    public const string ScopeWireRemoteControl = "remote_control";
    public const string ScopeWireP2pSync = "p2p_sync";
    public const string ScopeWirePetVisitor = "pet_visitor";
    public const string RegistryFileName = "remote-auth-scopes.json";
    public const string AnchorFileName = "remote-auth-revocation-anchor.json";

    private static readonly TimeSpan AllowedClockSkew = TimeSpan.FromSeconds(30);

    private sealed class ScopeIssuerRecord
    {
        public string Scope { get; set; } = string.Empty;
        public string IssuerKeyId { get; set; } = string.Empty;
        public string PublicKeyBase64 { get; set; } = string.Empty;
        public string ProtectedPrivateSeedBase64 { get; set; } = string.Empty;
        public long MinValidRevocationEpoch { get; set; } = 1;
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }

    private sealed class PersistedRegistryState
    {
        public int SchemaVersion { get; set; } = 1;
        public long RevocationEpoch { get; set; } = 1;
        public Dictionary<string, ScopeIssuerRecord> Scopes { get; set; } = new(StringComparer.Ordinal);
        public List<RemoteRevokedTokenEntry> RevokedTokens { get; set; } = new();
        public List<RemoteRevokedSubjectEntry> RevokedSubjects { get; set; } = new();
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    }

    private sealed class PersistedRevocationAnchor
    {
        public int SchemaVersion { get; set; } = 1;
        public long RevocationEpoch { get; set; } = 1;
        public Dictionary<string, long> ScopeMinValidEpochs { get; set; } = new(StringComparer.Ordinal);
        public List<RemoteRevokedTokenEntry> RevokedTokens { get; set; } = new();
        public List<RemoteRevokedSubjectEntry> RevokedSubjects { get; set; } = new();
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    }

    private readonly object _gate = new();
    private readonly string _registryPath;
    private readonly string _anchorPath;
    private readonly Dictionary<RemoteAuthScope, (byte[] Seed, byte[] PublicKey, string KeyId)> _cachedKeys = new();

    private PersistedRegistryState _state;

    public bool RollbackDetectedOnLoad { get; private set; }

    public long RevocationEpoch
    {
        get { lock (_gate) return _state.RevocationEpoch; }
    }

    public string RegistryPath => _registryPath;
    public string AnchorPath => _anchorPath;

    private RemoteAuthScopeRegistry(string registryPath, string anchorPath, PersistedRegistryState state, bool rollbackDetected)
    {
        _registryPath = registryPath;
        _anchorPath = anchorPath;
        _state = state;
        RollbackDetectedOnLoad = rollbackDetected;
        WarmKeyCacheLocked();
    }

    public static string ToScopeWireName(RemoteAuthScope scope) => scope switch
    {
        RemoteAuthScope.RemoteControl => ScopeWireRemoteControl,
        RemoteAuthScope.P2pSync => ScopeWireP2pSync,
        RemoteAuthScope.PetVisitor => ScopeWirePetVisitor,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown remote auth scope.")
    };

    public static bool TryParseScopeWireName(string? wireName, out RemoteAuthScope scope)
    {
        switch (wireName?.Trim())
        {
            case ScopeWireRemoteControl:
                scope = RemoteAuthScope.RemoteControl;
                return true;
            case ScopeWireP2pSync:
                scope = RemoteAuthScope.P2pSync;
                return true;
            case ScopeWirePetVisitor:
                scope = RemoteAuthScope.PetVisitor;
                return true;
            default:
                scope = default;
                return false;
        }
    }

    public static RemoteCapabilityFlags GetAllowedCapabilitiesMask(RemoteAuthScope scope) => scope switch
    {
        RemoteAuthScope.RemoteControl => RemoteCapabilityFlags.RemoteControlAll,
        RemoteAuthScope.P2pSync => RemoteCapabilityFlags.P2pSyncAll,
        RemoteAuthScope.PetVisitor => RemoteCapabilityFlags.PetVisitorAll,
        _ => RemoteCapabilityFlags.None
    };

    public static bool AreCapabilitiesAllowedForScope(RemoteAuthScope scope, RemoteCapabilityFlags capabilities)
    {
        if (capabilities == RemoteCapabilityFlags.None) return false;
        var allowed = GetAllowedCapabilitiesMask(scope);
        return (capabilities & ~allowed) == RemoteCapabilityFlags.None;
    }

    public static RemoteAuthScopeRegistry LoadOrCreate(string? appDataOverride = null, string? revocationAnchorDirOverride = null)
    {
        string root = SwitcherSettings.GetAppDataRoot(appDataOverride);
        string registryPath = Path.Combine(root, RegistryFileName);
        string anchorDir = !string.IsNullOrWhiteSpace(revocationAnchorDirOverride)
            ? revocationAnchorDirOverride
            : Path.Combine(root, "local-revocation-anchor");
        string anchorPath = Path.Combine(anchorDir, AnchorFileName);

        var primary = TryLoadPrimary(registryPath);
        var anchor = TryLoadAnchor(anchorPath);

        bool createdFresh = primary is null;
        primary ??= CreateInitialState();

        EnsureAllThreeIsolatedScopesPresent(primary);

        bool rollbackDetected = false;
        bool needSavePrimary = createdFresh;
        bool needSaveAnchor = anchor is null;

        if (anchor is not null)
        {
            if (ReconcileWithAnchor(primary, anchor, out bool rolledBack, out bool anchorUpdated))
            {
                needSavePrimary = true;
                if (rolledBack) rollbackDetected = true;
            }
            if (anchorUpdated)
                needSaveAnchor = true;
        }
        else
        {
            anchor = BuildAnchorFromPrimary(primary);
            needSaveAnchor = true;
        }

        var registry = new RemoteAuthScopeRegistry(registryPath, anchorPath, primary, rollbackDetected);
        if (needSavePrimary || needSaveAnchor)
            registry.PersistLocked();
        return registry;
    }

    public byte[] GetScopePublicKey(RemoteAuthScope scope)
    {
        lock (_gate)
        {
            var copy = new byte[32];
            Buffer.BlockCopy(_cachedKeys[scope].PublicKey, 0, copy, 0, 32);
            return copy;
        }
    }

    public string GetScopeIssuerKeyId(RemoteAuthScope scope)
    {
        lock (_gate)
            return _cachedKeys[scope].KeyId;
    }

    public long GetScopeMinValidEpoch(RemoteAuthScope scope)
    {
        lock (_gate)
            return _state.Scopes[ToScopeWireName(scope)].MinValidRevocationEpoch;
    }

    public IReadOnlyList<RemoteRevokedTokenEntry> GetRevokedTokens(RemoteAuthScope? scopeFilter = null)
    {
        lock (_gate)
        {
            if (!scopeFilter.HasValue)
                return _state.RevokedTokens.ToList();
            string wire = ToScopeWireName(scopeFilter.Value);
            return _state.RevokedTokens.Where(r => string.Equals(r.Scope, wire, StringComparison.Ordinal)).ToList();
        }
    }

    /// <summary>
    /// Issues a domain-separated Ed25519 signed token strictly inside <paramref name="scope"/>.
    /// Refuses to mint any capability outside the scope's hard ceiling (e.g. PetVisitor can never receive
    /// remote control, terminal, sync, or credential bits).
    /// </summary>
    public RemoteScopedToken IssueToken(
        RemoteAuthScope scope,
        ReadOnlySpan<byte> subjectPublicKey,
        RemoteCapabilityFlags capabilities,
        TimeSpan lifetime,
        string? subjectLabel = null,
        DateTimeOffset? nowUtc = null)
    {
        if (subjectPublicKey.Length != 32)
            throw new ArgumentException("Subject Ed25519 public key must be 32 bytes.", nameof(subjectPublicKey));
        if (lifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Token lifetime must be positive.");
        if (!AreCapabilitiesAllowedForScope(scope, capabilities))
            throw new InvalidOperationException(
                $"越权签发拦截：作用域 {ToScopeWireName(scope)} 严禁授予能力位 [{capabilities}]（仅允许 [{GetAllowedCapabilitiesMask(scope)}]）。");

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        long issuedAt = now.ToUnixTimeSeconds();
        long expiresAt = now.Add(lifetime).ToUnixTimeSeconds();
        string subjectPubB64 = MobileEd25519.ToBase64Url(subjectPublicKey);
        string scopeWire = ToScopeWireName(scope);

        lock (_gate)
        {
            var (seed, _, keyId) = _cachedKeys[scope];
            long epoch = _state.RevocationEpoch;
            string tokenId = $"tok-{scopeWire}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant()}";

            string payload = BuildCanonicalTokenPayload(
                scopeWire,
                tokenId,
                keyId,
                subjectPubB64,
                (ulong)capabilities,
                issuedAt,
                expiresAt,
                epoch);
            byte[] sig = MobileEd25519.Sign(seed, Encoding.UTF8.GetBytes(payload));

            return new RemoteScopedToken(
                Version: TokenFormatVersion,
                TokenId: tokenId,
                Scope: scopeWire,
                IssuerKeyId: keyId,
                SubjectPublicKeyBase64: subjectPubB64,
                SubjectLabel: string.IsNullOrWhiteSpace(subjectLabel) ? scopeWire : subjectLabel.Trim(),
                Capabilities: (ulong)capabilities,
                IssuedAtUnixSec: issuedAt,
                ExpiresAtUnixSec: expiresAt,
                IssuedRevocationEpoch: epoch,
                SignatureBase64: MobileEd25519.ToBase64Url(sig));
        }
    }

    public RemoteTokenVerifyResult VerifyToken(
        RemoteScopedToken? token,
        RemoteAuthScope requiredScope,
        RemoteCapabilityFlags requiredCapability,
        ReadOnlySpan<byte> expectedSubjectPublicKey = default,
        DateTimeOffset? nowUtc = null)
    {
        if (token is null
            || token.Version != TokenFormatVersion
            || string.IsNullOrWhiteSpace(token.TokenId)
            || string.IsNullOrWhiteSpace(token.Scope)
            || string.IsNullOrWhiteSpace(token.IssuerKeyId)
            || string.IsNullOrWhiteSpace(token.SubjectPublicKeyBase64)
            || string.IsNullOrWhiteSpace(token.SignatureBase64))
        {
            return new(false, RemoteTokenRejectReason.MalformedToken, "令牌格式无效或缺失必要字段。");
        }

        if (!TryParseScopeWireName(token.Scope, out var tokenScope))
            return new(false, RemoteTokenRejectReason.MalformedToken, $"未知授权作用域：{token.Scope}。");

        if (tokenScope != requiredScope)
            return new(false, RemoteTokenRejectReason.ScopeMismatch,
                $"跨作用域越权拦截：令牌作用域为 {token.Scope}，禁止访问 {ToScopeWireName(requiredScope)}。");

        if (!AreCapabilitiesAllowedForScope(requiredScope, requiredCapability))
            return new(false, RemoteTokenRejectReason.CapabilityOutOfScope,
                $"作用域 {ToScopeWireName(requiredScope)} 不存在能力位 [{requiredCapability}]。");

        var tokenCaps = token.CapabilityFlags;
        if (!AreCapabilitiesAllowedForScope(tokenScope, tokenCaps))
            return new(false, RemoteTokenRejectReason.CapabilityOutOfScope,
                $"令牌携带超出作用域 {token.Scope} 允许范围的能力位 [{tokenCaps}]。");

        if ((tokenCaps & requiredCapability) != requiredCapability)
            return new(false, RemoteTokenRejectReason.CapabilityDenied,
                $"令牌缺少所需权限位 [{requiredCapability}]（当前仅有 [{tokenCaps}]）。");

        if (!MobileEd25519.TryDecodeBase64Key(token.SubjectPublicKeyBase64, 32, out var subjectPub))
            return new(false, RemoteTokenRejectReason.MalformedToken, "令牌绑定的主体 Ed25519 公钥无效。");

        if (!expectedSubjectPublicKey.IsEmpty && !subjectPub.AsSpan().SequenceEqual(expectedSubjectPublicKey))
            return new(false, RemoteTokenRejectReason.SubjectPublicKeyMismatch, "请求方公钥与令牌绑定的主体公钥不匹配。");

        if (!MobileEd25519.TryDecodeBase64Key(token.SignatureBase64, 64, out var sigBytes))
            return new(false, RemoteTokenRejectReason.InvalidSignature, "令牌 Ed25519 签名长度或编码无效。");

        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (token.IssuedAtUnixSec > now + (long)AllowedClockSkew.TotalSeconds)
            return new(false, RemoteTokenRejectReason.NotYetValid, "令牌签发时间晚于当前时钟窗口。");
        if (now >= token.ExpiresAtUnixSec)
            return new(false, RemoteTokenRejectReason.Expired, "令牌已过期。");

        lock (_gate)
        {
            var (_, issuerPub, issuerKeyId) = _cachedKeys[requiredScope];
            if (!string.Equals(token.IssuerKeyId, issuerKeyId, StringComparison.Ordinal))
                return new(false, RemoteTokenRejectReason.IssuerKeyMismatch, "令牌签发者密钥指纹与目标作用域隔离密钥不匹配。");

            string payload = BuildCanonicalTokenPayload(
                token.Scope,
                token.TokenId,
                token.IssuerKeyId,
                token.SubjectPublicKeyBase64,
                token.Capabilities,
                token.IssuedAtUnixSec,
                token.ExpiresAtUnixSec,
                token.IssuedRevocationEpoch);

            if (!MobileEd25519.Verify(issuerPub, Encoding.UTF8.GetBytes(payload), sigBytes))
                return new(false, RemoteTokenRejectReason.InvalidSignature, "令牌 Ed25519 签名校验失败。");

            string scopeWire = ToScopeWireName(requiredScope);
            var scopeRec = _state.Scopes[scopeWire];
            if (token.IssuedRevocationEpoch < scopeRec.MinValidRevocationEpoch)
            {
                return new(false, RemoteTokenRejectReason.RevocationEpochStale,
                    $"令牌签发撤销世代 ({token.IssuedRevocationEpoch}) 低于作用域最低有效世代 ({scopeRec.MinValidRevocationEpoch})，已作废。");
            }

            if (_state.RevokedTokens.Any(r =>
                string.Equals(r.TokenId, token.TokenId, StringComparison.Ordinal)
                && string.Equals(r.Scope, scopeWire, StringComparison.Ordinal)))
            {
                return new(false, RemoteTokenRejectReason.TokenRevoked, $"令牌 {token.TokenId} 已被撤销。");
            }

            if (_state.RevokedSubjects.Any(r =>
                string.Equals(r.SubjectPublicKeyBase64, token.SubjectPublicKeyBase64, StringComparison.Ordinal)
                && string.Equals(r.Scope, scopeWire, StringComparison.Ordinal)))
            {
                return new(false, RemoteTokenRejectReason.SubjectRevoked, "该主体公钥在当前作用域的授权已被撤销。");
            }

            return new(true, RemoteTokenRejectReason.None, "作用域与 Ed25519 签名校验通过。");
        }
    }

    public RemoteTokenVerifyResult VerifySignedRequest(
        RemoteScopedToken? token,
        RemoteAuthScope requiredScope,
        RemoteCapabilityFlags requiredCapability,
        string actionPayload,
        ReadOnlySpan<byte> subjectSignature,
        DateTimeOffset? nowUtc = null)
    {
        var baseResult = VerifyToken(token, requiredScope, requiredCapability, default, nowUtc);
        if (!baseResult.IsValid) return baseResult;

        if (!MobileEd25519.TryDecodeBase64Key(token!.SubjectPublicKeyBase64, 32, out var subjectPub))
            return new(false, RemoteTokenRejectReason.MalformedToken, "令牌主体公钥解码失败。");

        if (!MobileEd25519.Verify(subjectPub, Encoding.UTF8.GetBytes(actionPayload), subjectSignature))
            return new(false, RemoteTokenRejectReason.InvalidSubjectSignature, "请求主体 Ed25519 持有证明签名无效。");

        return new(true, RemoteTokenRejectReason.None, "作用域令牌与主体 Ed25519 签名均校验通过。");
    }

    public long RevokeToken(RemoteAuthScope scope, string tokenId, string? reason = null, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(tokenId))
            throw new ArgumentException("TokenId cannot be empty.", nameof(tokenId));

        string scopeWire = ToScopeWireName(scope);
        string trimmedId = tokenId.Trim();
        long now = (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();

        lock (_gate)
        {
            _state.RevocationEpoch++;
            long epoch = _state.RevocationEpoch;

            if (!_state.RevokedTokens.Any(r =>
                string.Equals(r.TokenId, trimmedId, StringComparison.Ordinal)
                && string.Equals(r.Scope, scopeWire, StringComparison.Ordinal)))
            {
                _state.RevokedTokens.Add(new RemoteRevokedTokenEntry(
                    TokenId: trimmedId,
                    Scope: scopeWire,
                    RevokedAtEpoch: epoch,
                    RevokedAtUnixSec: now,
                    Reason: string.IsNullOrWhiteSpace(reason) ? "manual_revoke" : reason.Trim()));
            }

            _state.UpdatedUtc = DateTime.UtcNow;
            PersistLocked();
            return epoch;
        }
    }

    public long RevokeSubject(RemoteAuthScope scope, ReadOnlySpan<byte> subjectPublicKey, string? reason = null, DateTimeOffset? nowUtc = null)
    {
        if (subjectPublicKey.Length != 32)
            throw new ArgumentException("Subject Ed25519 public key must be 32 bytes.", nameof(subjectPublicKey));

        string scopeWire = ToScopeWireName(scope);
        string pubB64 = MobileEd25519.ToBase64Url(subjectPublicKey);
        long now = (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();

        lock (_gate)
        {
            _state.RevocationEpoch++;
            long epoch = _state.RevocationEpoch;

            if (!_state.RevokedSubjects.Any(r =>
                string.Equals(r.SubjectPublicKeyBase64, pubB64, StringComparison.Ordinal)
                && string.Equals(r.Scope, scopeWire, StringComparison.Ordinal)))
            {
                _state.RevokedSubjects.Add(new RemoteRevokedSubjectEntry(
                    SubjectPublicKeyBase64: pubB64,
                    Scope: scopeWire,
                    RevokedAtEpoch: epoch,
                    RevokedAtUnixSec: now,
                    Reason: string.IsNullOrWhiteSpace(reason) ? "subject_revoked" : reason.Trim()));
            }

            _state.UpdatedUtc = DateTime.UtcNow;
            PersistLocked();
            return epoch;
        }
    }

    /// <summary>
    /// Monotonically advances <c>RevocationEpoch</c> and raises the scope's <c>MinValidRevocationEpoch</c>,
    /// invalidating every token previously minted in that scope in O(1).
    /// </summary>
    public long RevokeAllTokensInScope(RemoteAuthScope scope, string? reason = null)
    {
        string scopeWire = ToScopeWireName(scope);
        lock (_gate)
        {
            _state.RevocationEpoch++;
            long epoch = _state.RevocationEpoch;
            _state.Scopes[scopeWire].MinValidRevocationEpoch = Math.Max(_state.Scopes[scopeWire].MinValidRevocationEpoch, epoch);
            _state.UpdatedUtc = DateTime.UtcNow;
            PersistLocked();
            return epoch;
        }
    }

    /// <summary>
    /// Restores configuration JSON from an older backup while strictly enforcing monotonic
    /// <c>RevocationEpoch</c> and append-only revocation union so revoked tokens can NEVER be resurrected.
    /// </summary>
    public RemoteBackupRestoreReport RestoreFromConfigBackup(string backupJson)
    {
        if (string.IsNullOrWhiteSpace(backupJson))
            throw new ArgumentException("Backup JSON cannot be empty.", nameof(backupJson));

        var backup = JsonSerializer.Deserialize<PersistedRegistryState>(backupJson, JsonRead.Indented)
            ?? throw new InvalidOperationException("无法解析备份的授权作用域配置。");
        EnsureAllThreeIsolatedScopesPresent(backup);

        lock (_gate)
        {
            long backupEpoch = backup.RevocationEpoch;
            var currentAnchor = BuildAnchorFromPrimary(_state);
            var diskAnchor = TryLoadAnchor(_anchorPath);
            if (diskAnchor is not null)
                MergeAnchorIntoAnchor(currentAnchor, diskAnchor);

            bool rollbackPrevented = ReconcileWithAnchor(backup, currentAnchor, out bool epochRolledBack, out _);
            rollbackPrevented = rollbackPrevented || epochRolledBack;

            _state = backup;
            _state.UpdatedUtc = DateTime.UtcNow;
            WarmKeyCacheLocked();
            PersistLocked();

            int totalRevocations = _state.RevokedTokens.Count + _state.RevokedSubjects.Count;
            string msg = rollbackPrevented
                ? $"检测到旧版配置备份回滚（backupEpoch={backupEpoch} < effectiveEpoch={_state.RevocationEpoch}），已强制保留全部 {totalRevocations} 条撤销记录与单调世代号。"
                : $"已恢复配置备份（effectiveEpoch={_state.RevocationEpoch}）。";

            return new RemoteBackupRestoreReport(
                RollbackPrevented: rollbackPrevented,
                BackupEpoch: backupEpoch,
                EffectiveEpoch: _state.RevocationEpoch,
                PreservedRevocationCount: totalRevocations,
                Message: msg);
        }
    }

    public string ExportConfigSnapshotJson()
    {
        lock (_gate)
            return JsonSerializer.Serialize(_state, JsonRead.Indented);
    }

    private static string BuildCanonicalTokenPayload(
        string scopeWire,
        string tokenId,
        string issuerKeyId,
        string subjectPubB64,
        ulong capabilities,
        long issuedAtUnixSec,
        long expiresAtUnixSec,
        long issuedRevocationEpoch)
        => $"ftc-auth-scope-v1|{scopeWire}|{tokenId}|{issuerKeyId}|{subjectPubB64}|{capabilities:x16}|{issuedAtUnixSec}|{expiresAtUnixSec}|{issuedRevocationEpoch}";

    private void WarmKeyCacheLocked()
    {
        _cachedKeys.Clear();
        var seenPubKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (RemoteAuthScope scope in Enum.GetValues<RemoteAuthScope>())
        {
            string wire = ToScopeWireName(scope);
            var rec = _state.Scopes[wire];
            if (!MobileEd25519.TryDecodeBase64Key(rec.PublicKeyBase64, 32, out var pub)
                || !TryUnprotectSeed(rec.ProtectedPrivateSeedBase64, out var seed))
            {
                throw new InvalidOperationException($"作用域 {wire} 的隔离 Ed25519 密钥已损坏。");
            }

            if (!seenPubKeys.Add(rec.PublicKeyBase64))
                throw new InvalidOperationException($"安全红线违规：作用域 {wire} 与其他作用域共用了相同的 Ed25519 密钥！");

            _cachedKeys[scope] = (seed, pub, rec.IssuerKeyId);
        }
    }

    private void PersistLocked()
    {
        AtomicIo.WriteText(_registryPath, JsonSerializer.Serialize(_state, JsonRead.Indented));
        var anchor = BuildAnchorFromPrimary(_state);
        var existingDiskAnchor = TryLoadAnchor(_anchorPath);
        if (existingDiskAnchor is not null)
            MergeAnchorIntoAnchor(anchor, existingDiskAnchor);
        AtomicIo.WriteText(_anchorPath, JsonSerializer.Serialize(anchor, JsonRead.Indented));
    }

    private static PersistedRegistryState CreateInitialState()
    {
        var state = new PersistedRegistryState
        {
            SchemaVersion = 1,
            RevocationEpoch = 1,
            UpdatedUtc = DateTime.UtcNow
        };
        EnsureAllThreeIsolatedScopesPresent(state);
        return state;
    }

    private static void EnsureAllThreeIsolatedScopesPresent(PersistedRegistryState state)
    {
        state.Scopes ??= new Dictionary<string, ScopeIssuerRecord>(StringComparer.Ordinal);
        state.RevokedTokens ??= new List<RemoteRevokedTokenEntry>();
        state.RevokedSubjects ??= new List<RemoteRevokedSubjectEntry>();
        if (state.RevocationEpoch < 1) state.RevocationEpoch = 1;

        var usedPubs = new HashSet<string>(StringComparer.Ordinal);
        foreach (RemoteAuthScope scope in Enum.GetValues<RemoteAuthScope>())
        {
            string wire = ToScopeWireName(scope);
            byte[] existingPub = Array.Empty<byte>();
            bool validExisting = state.Scopes.TryGetValue(wire, out var existing)
                && existing is not null
                && MobileEd25519.TryDecodeBase64Key(existing.PublicKeyBase64, 32, out existingPub)
                && TryUnprotectSeed(existing.ProtectedPrivateSeedBase64, out _)
                && usedPubs.Add(existing.PublicKeyBase64);

            if (validExisting && existing is not null)
            {
                if (string.IsNullOrWhiteSpace(existing.IssuerKeyId))
                    existing.IssuerKeyId = $"{wire}-{MobileEd25519.ComputeFingerprint(existingPub)}";
                if (existing.MinValidRevocationEpoch < 1)
                    existing.MinValidRevocationEpoch = 1;
                continue;
            }

            // Mint a brand-new, physically isolated Ed25519 keypair for this scope
            var (seed, pub) = MobileEd25519.GenerateKeyPair();
            string pubB64 = MobileEd25519.ToBase64Url(pub);
            usedPubs.Add(pubB64);
            state.Scopes[wire] = new ScopeIssuerRecord
            {
                Scope = wire,
                IssuerKeyId = $"{wire}-{MobileEd25519.ComputeFingerprint(pub)}",
                PublicKeyBase64 = pubB64,
                ProtectedPrivateSeedBase64 = ProtectSeed(seed),
                MinValidRevocationEpoch = 1,
                CreatedUtc = DateTime.UtcNow
            };
        }
    }

    private static bool ReconcileWithAnchor(
        PersistedRegistryState primary,
        PersistedRevocationAnchor anchor,
        out bool rollbackDetected,
        out bool anchorUpdated)
    {
        bool primaryModified = false;
        rollbackDetected = false;
        anchorUpdated = false;

        if (primary.RevocationEpoch < anchor.RevocationEpoch)
        {
            primary.RevocationEpoch = anchor.RevocationEpoch;
            primaryModified = true;
            rollbackDetected = true;
        }
        else if (primary.RevocationEpoch > anchor.RevocationEpoch)
        {
            anchor.RevocationEpoch = primary.RevocationEpoch;
            anchorUpdated = true;
        }

        foreach (RemoteAuthScope scope in Enum.GetValues<RemoteAuthScope>())
        {
            string wire = ToScopeWireName(scope);
            var scopeRec = primary.Scopes[wire];
            long anchorMin = anchor.ScopeMinValidEpochs.TryGetValue(wire, out var v) ? v : 1;
            if (scopeRec.MinValidRevocationEpoch < anchorMin)
            {
                scopeRec.MinValidRevocationEpoch = anchorMin;
                primaryModified = true;
                rollbackDetected = true;
            }
            else if (scopeRec.MinValidRevocationEpoch > anchorMin)
            {
                anchor.ScopeMinValidEpochs[wire] = scopeRec.MinValidRevocationEpoch;
                anchorUpdated = true;
            }
        }

        foreach (var anchorRev in anchor.RevokedTokens)
        {
            bool exists = primary.RevokedTokens.Any(r =>
                string.Equals(r.TokenId, anchorRev.TokenId, StringComparison.Ordinal)
                && string.Equals(r.Scope, anchorRev.Scope, StringComparison.Ordinal));
            if (!exists)
            {
                primary.RevokedTokens.Add(anchorRev);
                primaryModified = true;
                rollbackDetected = true;
            }
        }

        foreach (var primaryRev in primary.RevokedTokens)
        {
            bool exists = anchor.RevokedTokens.Any(r =>
                string.Equals(r.TokenId, primaryRev.TokenId, StringComparison.Ordinal)
                && string.Equals(r.Scope, primaryRev.Scope, StringComparison.Ordinal));
            if (!exists)
            {
                anchor.RevokedTokens.Add(primaryRev);
                anchorUpdated = true;
            }
        }

        foreach (var anchorSub in anchor.RevokedSubjects)
        {
            bool exists = primary.RevokedSubjects.Any(r =>
                string.Equals(r.SubjectPublicKeyBase64, anchorSub.SubjectPublicKeyBase64, StringComparison.Ordinal)
                && string.Equals(r.Scope, anchorSub.Scope, StringComparison.Ordinal));
            if (!exists)
            {
                primary.RevokedSubjects.Add(anchorSub);
                primaryModified = true;
                rollbackDetected = true;
            }
        }

        foreach (var primarySub in primary.RevokedSubjects)
        {
            bool exists = anchor.RevokedSubjects.Any(r =>
                string.Equals(r.SubjectPublicKeyBase64, primarySub.SubjectPublicKeyBase64, StringComparison.Ordinal)
                && string.Equals(r.Scope, primarySub.Scope, StringComparison.Ordinal));
            if (!exists)
            {
                anchor.RevokedSubjects.Add(primarySub);
                anchorUpdated = true;
            }
        }

        return primaryModified;
    }

    private static PersistedRevocationAnchor BuildAnchorFromPrimary(PersistedRegistryState primary)
    {
        var anchor = new PersistedRevocationAnchor
        {
            SchemaVersion = 1,
            RevocationEpoch = primary.RevocationEpoch,
            UpdatedUtc = DateTime.UtcNow
        };
        foreach (var kv in primary.Scopes)
            anchor.ScopeMinValidEpochs[kv.Key] = kv.Value.MinValidRevocationEpoch;
        anchor.RevokedTokens.AddRange(primary.RevokedTokens);
        anchor.RevokedSubjects.AddRange(primary.RevokedSubjects);
        return anchor;
    }

    private static void MergeAnchorIntoAnchor(PersistedRevocationAnchor target, PersistedRevocationAnchor source)
    {
        target.RevocationEpoch = Math.Max(target.RevocationEpoch, source.RevocationEpoch);
        foreach (var kv in source.ScopeMinValidEpochs)
        {
            long cur = target.ScopeMinValidEpochs.TryGetValue(kv.Key, out var v) ? v : 1;
            target.ScopeMinValidEpochs[kv.Key] = Math.Max(cur, kv.Value);
        }
        foreach (var rt in source.RevokedTokens)
        {
            if (!target.RevokedTokens.Any(x =>
                string.Equals(x.TokenId, rt.TokenId, StringComparison.Ordinal)
                && string.Equals(x.Scope, rt.Scope, StringComparison.Ordinal)))
            {
                target.RevokedTokens.Add(rt);
            }
        }
        foreach (var rs in source.RevokedSubjects)
        {
            if (!target.RevokedSubjects.Any(x =>
                string.Equals(x.SubjectPublicKeyBase64, rs.SubjectPublicKeyBase64, StringComparison.Ordinal)
                && string.Equals(x.Scope, rs.Scope, StringComparison.Ordinal)))
            {
                target.RevokedSubjects.Add(rs);
            }
        }
    }

    private static PersistedRegistryState? TryLoadPrimary(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<PersistedRegistryState>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
        }
        catch
        {
            return null;
        }
    }

    private static PersistedRevocationAnchor? TryLoadAnchor(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var loaded = JsonSerializer.Deserialize<PersistedRevocationAnchor>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
            if (loaded is not null)
            {
                loaded.ScopeMinValidEpochs ??= new Dictionary<string, long>(StringComparer.Ordinal);
                loaded.RevokedTokens ??= new List<RemoteRevokedTokenEntry>();
                loaded.RevokedSubjects ??= new List<RemoteRevokedSubjectEntry>();
            }
            return loaded;
        }
        catch
        {
            return null;
        }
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
