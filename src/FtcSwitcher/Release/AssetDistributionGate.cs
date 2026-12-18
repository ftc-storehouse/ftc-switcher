using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Release;

/// <summary>
/// Public package eligibility verdict for a single inventoried asset (00 §6, 06 P-05).
/// Blocking an asset NEVER deletes or modifies the user's local copy.
/// </summary>
internal enum AssetDistributionDecision
{
    BlockedFromPublicPackage = 0,
    AllowedInPublicPackage = 1
}

/// <summary>
/// Specific reasons why an asset is excluded from public package distribution.
/// </summary>
[Flags]
internal enum AssetBlockReason
{
    None = 0,
    PendingReview = 1 << 0,
    LocalOnly = 1 << 1,
    NonCommercialLicense = 1 << 2,
    MissingSourceLink = 1 << 3,
    MissingRedistributionProof = 1 << 4,
    InvalidOrMissingHash = 1 << 5,
    HashMismatch = 1 << 6,
    UnsafeOrAbsolutePath = 1 << 7
}

internal sealed record AssetInventoryEntry(
    int Index,
    string Section,
    string RelativePath,
    long SizeBytes,
    string Sha256,
    string LicenseLabel,
    string DeclaredDecision,
    string? SourceUrl = null);

internal sealed record AssetGateVerdict(
    AssetInventoryEntry Entry,
    AssetDistributionDecision Decision,
    AssetBlockReason BlockReasons,
    bool IsPermissiveLicense,
    bool NeedsSourceLink,
    bool HasValidSha256Format,
    bool HashVerified,
    string? EffectiveSourceUrl,
    string ReasonSummary)
{
    public bool IncludeInPublicPackage => Decision == AssetDistributionDecision.AllowedInPublicPackage;

    /// <summary>Always <c>true</c>: the gate never deletes or alters local user collections.</summary>
    public bool PreserveLocalCopy => true;
}

internal sealed record AssetInventoryGateReport(
    int TotalEntries,
    int AllowedCount,
    int BlockedCount,
    int PendingSourceLinkCount,
    bool DiskHashesVerified,
    IReadOnlyList<AssetGateVerdict> Verdicts)
{
    public IReadOnlyList<AssetGateVerdict> Allowed =>
        Verdicts.Where(static v => v.IncludeInPublicPackage).ToArray();

    public IReadOnlyList<AssetGateVerdict> Blocked =>
        Verdicts.Where(static v => !v.IncludeInPublicPackage).ToArray();
}

internal enum ExportViolationKind
{
    AccountMarker = 0,
    PersonalMemory = 1,
    Credential = 2,
    RawRecording = 3,
    AbsolutePath = 4,
    ForbiddenFile = 5,
    UnsafePath = 6,
    CanaryHit = 7,
    InvalidManifestJson = 8
}

internal sealed record ExportBundleViolation(
    ExportViolationKind Kind,
    string Location,
    string Message);

internal sealed record ExportBundleValidationResult(
    bool IsValid,
    IReadOnlyList<ExportBundleViolation> Violations,
    int InspectedFileCount,
    int InspectedJsonFieldCount);

/// <summary>
/// Read-only asset license &amp; redistribution gate plus export-bundle metadata redaction scanner
/// (00 §6, 06 P-05, 06 §4 #6). Never deletes, moves, or modifies any local asset file.
/// </summary>
internal static class AssetDistributionGate
{
    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex HexSha256Rx = new(
        "^[0-9a-fA-F]{64}$", RegexOptions.None, RxTimeout);

    private static readonly Regex HttpUrlRx = new(
        @"https?://[^\s\)）\]""'<>`]+", RegexOptions.IgnoreCase, RxTimeout);

    private static readonly Regex NonCommercialOrBannedRx = new(
        @"(?i)(?:\bCC[\s-]*BY[\s-]*NC\b|\bBY[\s-]*NC(?:[\s-]*(?:SA|ND))?\b|\bNC[\s-]*ND\b|\bMixamo\b|非商业|非商用|禁止再分发|禁止公开分发|All\s+Rights\s+Reserved|版权所有|\bProprietary\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex PendingReviewRx = new(
        @"(?i)(?:待核来源|待核后决定|待核|待定|待审|待查|待采|未知|未核验|未确认|暂不确认|\bTBD\b|\bUNKNOWN\b|\bPENDING\b|\bUNVERIFIED\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex LocalOnlyRx = new(
        @"(?i)(?:仅本地|不进公开包|禁止进公开包|不随包|\bLOCAL[\s_-]*ONLY\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex NeedsSourceLinkRx = new(
        @"(?i)(?:待附官方来源链接|需补官方来源链接|需补来源链接|待附来源|待补来源|缺来源|缺少来源|无来源链接|\bMISSING[\s_-]*SOURCE\b|\bNEEDS?[\s_-]*SOURCE\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex PermissiveLicenseRx = new(
        @"(?i)(?:\bCC0(?:[\s-]*1\.0)?\b|\bMIT\b|\bApache[\s-]*2\.0\b|\bBSD[\s-]*(?:2|3)[\s-]*Clause\b|\bISC\b|\bUnlicense\b|\bMPL[\s-]*2\.0\b|\bZlib\b|\bCC[\s-]*BY(?:[\s-]*SA)?(?:\s*[34]\.0)?\b(?!\s*-?\s*NC)|公有领域|\bPublic\s+Domain\b|自制原创|原创自制)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ExplicitAllowDecisionRx = new(
        @"(?i)(?:允许随包|允许再分发|允许公开|\bAPPROVED\b|\bALLOW(?:ED)?[\s_-]*(?:REDISTRIBUTION|PUBLIC)\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex ExplicitDenyDecisionRx = new(
        @"(?i)(?:不进公开包|仅本地|禁止|拒绝|暂不确认|待核后决定|\bBLOCKED\b|\bDENY\b|\bREJECTED\b)",
        RegexOptions.None, RxTimeout);

    // ---- Export metadata redaction patterns ----

    private static readonly Regex WindowsDrivePathRx = new(
        @"(?i)(?:(?<![A-Za-z0-9])[A-Za-z]:[/\\]|file:///|\\\\\?\\[A-Za-z]:)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex UncPathRx = new(
        @"(?:^|[\s""'=,(])\\\\[^\\/\s""']+\\[^\\/\s""']+",
        RegexOptions.None, RxTimeout);

    private static readonly Regex RawEscapedWinOrUncRx = new(
        @"(?i)(?:(?<![A-Za-z0-9])[A-Za-z]:\\\\|\\\\\\\\[^\\/\s""']+\\\\[^\\/\s""']+)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex UnixAbsolutePathRx = new(
        @"(?i)(?<![A-Za-z0-9._~-])/(?:home|users|root|volumes|etc|var|opt|private/var)/",
        RegexOptions.None, RxTimeout);

    private static readonly Regex EnvHomePathRx = new(
        @"(?i)(?:%USERPROFILE%|%APPDATA%|%LOCALAPPDATA%|%HOME%|\$HOME/|~[/\\])",
        RegexOptions.None, RxTimeout);

    private static readonly Regex EmailRx = new(
        @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]*[A-Za-z][A-Za-z0-9.-]*\.[A-Za-z]{2,24}\b",
        RegexOptions.None, RxTimeout);

    private static readonly Regex AccountTextMarkerRx = new(
        @"(?i)(?:\bchatgpt_account_id\b|\blogin_owner_id\b|\boauth_provenance\b|\bselectedChatGptAccountKey\b|\baicode-consumers\b|\baccount_id\b|\baccountId\b|\bsubscriber_id\b|\borg-[A-Za-z0-9]{16,}\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex PersonalMemoryTextRx = new(
        @"(?i)(?:FTC-SWITCHER-PERSONAL-MEMORY|\bpersonal[_-]?memory\b|\bpersonalMemory\b|\blong[_-]?term[_-]?memory\b|\blongTermMemory\b|\bworkspace[_-]?memory\b|\bMEMORY\.md\b|\bmemories\.json\b|\bAGENTS\.md\b|\bGEMINI\.md\b|\bCLAUDE\.md\b)",
        RegexOptions.None, RxTimeout);

    private static readonly Regex CredentialValueRx = new(
        @"(?:-----\s*BEGIN\s+[A-Z0-9 ]*PRIVATE KEY\s*-----|\bsk-(?:proj-|live-|test-)?[A-Za-z0-9_-]{16,}\b|\bAIza[0-9A-Za-z_-]{35}\b|\bgh[pousr]_[0-9A-Za-z]{20,}\b|\bya29\.[0-9A-Za-z._-]{16,}\b|\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b|\bBearer\s+[A-Za-z0-9._-]{16,}\b|(?i)\b(?:refresh_token|access_token|id_token|client_secret|openai_api_key|EmbeddedAuth|EmbeddedOAuthClients|oauth-clients)\b)",
        RegexOptions.None, RxTimeout);

    private static readonly HashSet<string> AccountJsonKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "account_id", "accountId", "accountKey", "account_key",
        "email", "user_email", "userEmail", "ownerEmail", "owner_email",
        "login_owner_id", "loginOwnerId", "chatgpt_account_id", "chatgptAccountId",
        "subscriber_id", "subscriberId", "user_id", "userId",
        "selectedAccount", "selectedChatGptAccountKey", "selectedAntigravityAccountKey",
        "username", "userName", "oauth_provenance", "oauthProvenance"
    };

    private static readonly HashSet<string> PersonalMemoryJsonKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "personalMemory", "personal_memory", "personalMemories", "personal_memories",
        "memoryEntries", "memory_entries", "longTermMemory", "long_term_memory",
        "workspaceMemory", "workspace_memory", "privateNotes", "private_notes",
        "conversationTranscript", "conversation_transcript"
    };

    private static readonly HashSet<string> CredentialJsonKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "access_token", "accessToken", "refresh_token", "refreshToken",
        "id_token", "idToken", "api_key", "apiKey", "openai_api_key", "openaiApiKey",
        "client_secret", "clientSecret", "private_key", "privateKey",
        "password", "passwd", "master_password", "masterPassword",
        "secret", "secret_key", "secretKey", "session_token", "sessionToken",
        "bearer_token", "bearerToken", "auth_token", "authToken",
        "pairing_secret", "pairingSecret", "cookie", "cookies",
        "credential", "credentials", "dpapi", "authHeader", "authorization"
    };

    private static readonly HashSet<string> RawRecordingJsonKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "rawRecording", "raw_recording", "rawRecordings", "raw_recordings",
        "screenRecording", "screen_recording", "videoCapture", "video_capture",
        "micRecording", "mic_recording", "audioRecording", "audio_recording",
        "recordingPath", "recording_path", "capturePath", "capture_path"
    };

    private static readonly HashSet<string> RawRecordingExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts",
        ".pcm", ".raw", ".m4a", ".aac"
    };

    private static readonly HashSet<string> AudioExtensionsCheckedForRecordingName = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".flac", ".ogg", ".mp3"
    };

    private static readonly Regex RawRecordingNameRx = new(
        @"(?i)(?:^|[/\\._-])(?:raw[_-]?rec(?:ording)?|recording|recordings|screen[_-]?rec(?:ord(?:ing)?)?|screencast|mic[_-]?(?:cap(?:ture)?|rec(?:ording)?)|raw[_-]?mic|voice[_-]?cap(?:ture)?|raw[_-]?audio|desk[_-]?rec|obs[_-]|capture[_-])",
        RegexOptions.None, RxTimeout);

    private static readonly HashSet<string> ForbiddenFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "auth.json", "embeddedauth.json", "embeddedoauthclients.json", "oauth-clients.json",
        "credentials.json", "token.json", "tokens.json", "secrets.json",
        ".env", ".env.local", ".env.production", "state.vscdb", "config.toml",
        "stage-calibration.json", "local-settings.json", "settings.json",
        "memory.json", "memories.json", "personal-memory.json",
        "memory.md", "agents.md", "gemini.md", "claude.md", "handoff.md"
    };

    private static readonly HashSet<string> ForbiddenCredentialExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".key", ".pem", ".pfx", ".p12", ".kdbx", ".jks", ".sqlite", ".sqlite3", ".vscdb"
    };

    private static readonly HashSet<string> ForbiddenFolderSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "vault", "memory", "memories", "accounts", "credentials", "secrets",
        "recordings", "captures", "logs", "backups", ".codex", ".gemini", ".git"
    };

    public static bool IsValidSha256(string? sha256) =>
        !string.IsNullOrWhiteSpace(sha256) && HexSha256Rx.IsMatch(sha256.Trim());

    /// <summary>
    /// Reads and evaluates an inventory markdown file (e.g. <c>docs/superpowers/plans/aether/reports/asset-license-inventory.md</c>)
    /// strictly in read-only mode.
    /// </summary>
    public static AssetInventoryGateReport EvaluateInventoryFile(
        string inventoryMarkdownPath,
        string? repositoryRoot = null,
        bool verifyHashesOnDisk = false)
    {
        if (string.IsNullOrWhiteSpace(inventoryMarkdownPath))
            throw new ArgumentException("资产许可清单路径不能为空。", nameof(inventoryMarkdownPath));

        string content;
        using (var fs = new FileStream(inventoryMarkdownPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            content = sr.ReadToEnd();
        }

        var entries = ParseInventoryMarkdown(content);
        return EvaluateInventory(entries, repositoryRoot, verifyHashesOnDisk);
    }

    /// <summary>
    /// Parses numbered 6- or 7-column asset rows from <c>asset-license-inventory.md</c>.
    /// Ignores the summary overview table and the 8-column motion appendix table.
    /// </summary>
    public static IReadOnlyList<AssetInventoryEntry> ParseInventoryMarkdown(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return Array.Empty<AssetInventoryEntry>();

        var entries = new List<AssetInventoryEntry>();
        string currentSection = string.Empty;
        bool inAssetTable = false;
        int expectedMinColumns = 6;

        using var reader = new StringReader(markdown);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                inAssetTable = false;
                continue;
            }

            if (line.StartsWith('#'))
            {
                inAssetTable = false;
                if (line.StartsWith("## ", StringComparison.Ordinal))
                    currentSection = line[3..].Trim();
                continue;
            }

            if (!line.StartsWith('|'))
            {
                inAssetTable = false;
                continue;
            }

            var cells = SplitMarkdownRow(line);
            if (cells.Length < expectedMinColumns)
                continue;

            if (IsSeparatorRow(cells))
                continue;

            if (!inAssetTable)
            {
                if (IsAssetTableHeader(cells))
                    inAssetTable = true;
                continue;
            }

            if (!int.TryParse(cells[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index <= 0)
                continue;

            string relPath = UnwrapCodeSpan(cells[1]);
            string bytesText = cells[2].Replace(",", string.Empty, StringComparison.Ordinal).Trim();
            if (!long.TryParse(bytesText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sizeBytes))
                sizeBytes = -1;

            string sha256 = UnwrapCodeSpan(cells[3]);
            string license = cells[4].Trim();
            string decision = cells[5].Trim();
            string? explicitSource = cells.Length >= 7 ? NormalizeOptionalCell(cells[6]) : null;

            entries.Add(new AssetInventoryEntry(
                Index: index,
                Section: currentSection,
                RelativePath: relPath,
                SizeBytes: sizeBytes,
                Sha256: sha256,
                LicenseLabel: license,
                DeclaredDecision: decision,
                SourceUrl: explicitSource));
        }

        return entries;
    }

    public static AssetInventoryGateReport EvaluateInventory(
        IReadOnlyList<AssetInventoryEntry> entries,
        string? repositoryRoot = null,
        bool verifyHashesOnDisk = false)
    {
        ArgumentNullException.ThrowIfNull(entries);

        string? fullRepoRoot = null;
        if (verifyHashesOnDisk)
        {
            if (string.IsNullOrWhiteSpace(repositoryRoot))
                throw new ArgumentException("启用磁盘哈希核验时必须提供 repositoryRoot。", nameof(repositoryRoot));
            fullRepoRoot = Path.GetFullPath(repositoryRoot.Trim());
        }

        var verdicts = new List<AssetGateVerdict>(entries.Count);
        int allowed = 0;
        int blocked = 0;
        int pendingSourceLink = 0;

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            bool? diskVerified = null;
            if (verifyHashesOnDisk && fullRepoRoot is not null && IsSafeRelativeAssetPath(entry.RelativePath) && IsValidSha256(entry.Sha256))
            {
                diskVerified = VerifyFileHashReadOnly(fullRepoRoot, entry.RelativePath, entry.SizeBytes, entry.Sha256);
            }

            var verdict = EvaluateEntry(entry, diskVerified);
            verdicts.Add(verdict);

            if (verdict.IncludeInPublicPackage)
                allowed++;
            else
                blocked++;

            if (verdict.NeedsSourceLink)
                pendingSourceLink++;
        }

        return new AssetInventoryGateReport(
            TotalEntries: entries.Count,
            AllowedCount: allowed,
            BlockedCount: blocked,
            PendingSourceLinkCount: pendingSourceLink,
            DiskHashesVerified: verifyHashesOnDisk,
            Verdicts: verdicts);
    }

    /// <summary>
    /// Evaluates whether a single inventoried asset may enter a public distribution package.
    /// </summary>
    /// <param name="entry">Parsed inventory entry.</param>
    /// <param name="hashVerifiedOnDisk">
    /// <c>true</c> if actual bytes matched <see cref="AssetInventoryEntry.Sha256"/>;
    /// <c>false</c> if missing or mismatched (forces block);
    /// <c>null</c> for offline inventory-only evaluation (requires valid 64-hex SHA-256 format).
    /// </param>
    public static AssetGateVerdict EvaluateEntry(AssetInventoryEntry entry, bool? hashVerifiedOnDisk = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var reasons = AssetBlockReason.None;
        string combined = $"{entry.LicenseLabel} {entry.DeclaredDecision}";

        if (!IsSafeRelativeAssetPath(entry.RelativePath))
            reasons |= AssetBlockReason.UnsafeOrAbsolutePath;

        bool hasValidSha = IsValidSha256(entry.Sha256);
        if (!hasValidSha)
            reasons |= AssetBlockReason.InvalidOrMissingHash;
        else if (hashVerifiedOnDisk == false)
            reasons |= AssetBlockReason.HashMismatch;

        bool isNonCommercial = NonCommercialOrBannedRx.IsMatch(combined);
        if (isNonCommercial)
            reasons |= AssetBlockReason.NonCommercialLicense;

        bool isPending = PendingReviewRx.IsMatch(combined);
        if (isPending)
            reasons |= AssetBlockReason.PendingReview;

        bool isLocalOnly = LocalOnlyRx.IsMatch(combined);
        if (isLocalOnly)
            reasons |= AssetBlockReason.LocalOnly;

        bool isPermissive = !isNonCommercial && PermissiveLicenseRx.IsMatch(entry.LicenseLabel);

        bool explicitAllow = ExplicitAllowDecisionRx.IsMatch(entry.DeclaredDecision)
            && !ExplicitDenyDecisionRx.IsMatch(entry.DeclaredDecision);

        string? effectiveUrl = ExtractSourceUrl(entry.SourceUrl, entry.LicenseLabel, entry.DeclaredDecision);
        bool explicitNeedsSource = NeedsSourceLinkRx.IsMatch(combined)
            || (!string.IsNullOrWhiteSpace(entry.SourceUrl) && NeedsSourceLinkRx.IsMatch(entry.SourceUrl));
        bool needsSourceLink = explicitNeedsSource || string.IsNullOrWhiteSpace(effectiveUrl);

        if (needsSourceLink)
            reasons |= AssetBlockReason.MissingSourceLink;

        if (!isNonCommercial && (!isPermissive || !explicitAllow))
            reasons |= AssetBlockReason.MissingRedistributionProof;

        bool hashVerified = hasValidSha && hashVerifiedOnDisk == true;
        bool canInclude = reasons == AssetBlockReason.None
            && hasValidSha
            && hashVerifiedOnDisk != false
            && isPermissive
            && explicitAllow
            && !string.IsNullOrWhiteSpace(effectiveUrl);

        var decision = canInclude
            ? AssetDistributionDecision.AllowedInPublicPackage
            : AssetDistributionDecision.BlockedFromPublicPackage;

        string summary = BuildVerdictSummary(decision, reasons, isPermissive, entry.LicenseLabel);

        return new AssetGateVerdict(
            Entry: entry,
            Decision: decision,
            BlockReasons: reasons,
            IsPermissiveLicense: isPermissive,
            NeedsSourceLink: needsSourceLink,
            HasValidSha256Format: hasValidSha,
            HashVerified: hashVerified,
            EffectiveSourceUrl: effectiveUrl,
            ReasonSummary: summary);
    }

    /// <summary>
    /// Reverse-checks an export/release bundle manifest JSON and file list, blocking any account marker,
    /// personal memory, credential/secret, raw recording, or local absolute path (Windows drive, UNC,
    /// or Unix <c>/home/</c> / <c>/Users/</c>).
    /// </summary>
    public static ExportBundleValidationResult ValidateExportBundleMetadata(
        string? manifestJson,
        IEnumerable<string>? fileList = null,
        IReadOnlyList<string>? canaryTokens = null)
    {
        var violations = new List<ExportBundleViolation>();
        var dedup = new HashSet<string>(StringComparer.Ordinal);
        int inspectedFields = 0;
        int inspectedFiles = 0;

        void Add(ExportViolationKind kind, string location, string message)
        {
            string key = $"{(int)kind}|{location}|{message}";
            if (dedup.Add(key))
                violations.Add(new ExportBundleViolation(kind, location, message));
        }

        string[] effectiveCanaries = canaryTokens is null
            ? Array.Empty<string>()
            : canaryTokens.Where(static t => !string.IsNullOrWhiteSpace(t)).Select(static t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (!string.IsNullOrWhiteSpace(manifestJson))
        {
            bool parsedOk = false;
            try
            {
                using var doc = JsonDocument.Parse(manifestJson);
                parsedOk = true;
                InspectJsonElement(doc.RootElement, "manifest", effectiveCanaries, ref inspectedFields, Add);
            }
            catch (JsonException ex)
            {
                Add(ExportViolationKind.InvalidManifestJson, "manifest", $"发行清单 JSON 解析失败：{ex.Message}");
            }

            // Always run a raw text pass for canary/escaped paths/secrets (especially when JSON is malformed).
            if (!parsedOk)
            {
                if (RawEscapedWinOrUncRx.IsMatch(manifestJson))
                    Add(ExportViolationKind.AbsolutePath, "manifest", "检测到转义后的 Windows 盘符或 UNC 本机绝对路径。");
                ScanStringValue(manifestJson, "manifest", effectiveCanaries, isKey: false, Add);
            }
            else
            {
                CheckCanaries(manifestJson, "manifest", effectiveCanaries, Add);
            }
        }

        if (fileList is not null)
        {
            foreach (var rawPath in fileList)
            {
                inspectedFiles++;
                InspectFileListEntry(rawPath, effectiveCanaries, Add);
            }
        }

        return new ExportBundleValidationResult(
            IsValid: violations.Count == 0,
            Violations: violations,
            InspectedFileCount: inspectedFiles,
            InspectedJsonFieldCount: inspectedFields);
    }

    private static void InspectJsonElement(
        JsonElement element,
        string path,
        string[] canaries,
        ref int inspectedFields,
        Action<ExportViolationKind, string, string> add)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    string childPath = $"{path}.{prop.Name}";
                    inspectedFields++;
                    InspectJsonPropertyName(prop.Name, childPath, canaries, add);
                    InspectJsonElement(prop.Value, childPath, canaries, ref inspectedFields, add);
                }
                break;

            case JsonValueKind.Array:
                int idx = 0;
                foreach (var item in element.EnumerateArray())
                {
                    InspectJsonElement(item, $"{path}[{idx}]", canaries, ref inspectedFields, add);
                    idx++;
                }
                break;

            case JsonValueKind.String:
                string? val = element.GetString();
                if (!string.IsNullOrEmpty(val))
                    ScanStringValue(val, path, canaries, isKey: false, add);
                break;
        }
    }

    private static void InspectJsonPropertyName(
        string name,
        string path,
        string[] canaries,
        Action<ExportViolationKind, string, string> add)
    {
        if (AccountJsonKeys.Contains(name))
            add(ExportViolationKind.AccountMarker, path, $"清单包含禁止导出的账号字段：{name}");
        if (PersonalMemoryJsonKeys.Contains(name))
            add(ExportViolationKind.PersonalMemory, path, $"清单包含禁止导出的个人记忆字段：{name}");
        if (CredentialJsonKeys.Contains(name))
            add(ExportViolationKind.Credential, path, $"清单包含禁止导出的凭据字段：{name}");
        if (RawRecordingJsonKeys.Contains(name))
            add(ExportViolationKind.RawRecording, path, $"清单包含禁止导出的原始录像/录音字段：{name}");

        CheckCanaries(name, path, canaries, add);
    }

    private static void ScanStringValue(
        string text,
        string location,
        string[] canaries,
        bool isKey,
        Action<ExportViolationKind, string, string> add)
    {
        CheckCanaries(text, location, canaries, add);

        if (PersonalMemoryTextRx.IsMatch(text))
            add(ExportViolationKind.PersonalMemory, location, "检测到个人记忆标记或私有规则文件引用。");

        if (AccountTextMarkerRx.IsMatch(text) || EmailRx.IsMatch(text))
            add(ExportViolationKind.AccountMarker, location, "检测到账号标识或邮箱地址。");

        if (CredentialValueRx.IsMatch(text))
            add(ExportViolationKind.Credential, location, "检测到疑似凭据、私钥或令牌。");

        if (ContainsAbsoluteLocalPath(text))
            add(ExportViolationKind.AbsolutePath, location, "检测到本机绝对路径（Windows 盘符 / UNC / Unix 路径）。");

        if (!isKey && LooksLikeRawRecordingReference(text))
            add(ExportViolationKind.RawRecording, location, "检测到原始录像或未清洗原始录音引用。");

        // Reuse the repository's central secret/leak scanner for consistent coverage.
        var sharedLeaks = SkillPackageValidator.ScanTextForLeaks(text, location, canaryTokens: null);
        for (int i = 0; i < sharedLeaks.Count; i++)
        {
            var leak = sharedLeaks[i];
            if (leak.Message.Contains("绝对路径", StringComparison.Ordinal))
            {
                if (ContainsAbsoluteLocalPath(text))
                    add(ExportViolationKind.AbsolutePath, location, leak.Message);
            }
            else if (leak.Message.Contains("个人记忆", StringComparison.Ordinal))
            {
                if (PersonalMemoryTextRx.IsMatch(text))
                    add(ExportViolationKind.PersonalMemory, location, leak.Message);
                else
                    add(ExportViolationKind.Credential, location, leak.Message);
            }
            else
            {
                add(ExportViolationKind.Credential, location, leak.Message);
            }
        }
    }

    private static void InspectFileListEntry(
        string? rawPath,
        string[] canaries,
        Action<ExportViolationKind, string, string> add)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            add(ExportViolationKind.UnsafePath, "fileList", "文件列表包含空路径。");
            return;
        }

        string trimmed = rawPath.Trim();
        string loc = $"file:{trimmed}";

        CheckCanaries(trimmed, loc, canaries, add);

        if (trimmed.StartsWith('/') || trimmed.StartsWith('\\') || Path.IsPathRooted(trimmed) || ContainsAbsoluteLocalPath(trimmed))
        {
            add(ExportViolationKind.AbsolutePath, loc, $"文件条目包含本机绝对路径：{trimmed}");
        }

        string normalized = trimmed.Replace('\\', '/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg == "..")
                add(ExportViolationKind.UnsafePath, loc, $"文件条目包含越界目录遍历：{trimmed}");

            bool isLast = i == segments.Length - 1;
            if (!isLast && ForbiddenFolderSegments.Contains(seg))
            {
                if (seg.Equals("memory", StringComparison.OrdinalIgnoreCase) || seg.Equals("memories", StringComparison.OrdinalIgnoreCase))
                    add(ExportViolationKind.PersonalMemory, loc, $"文件条目位于禁止导出的个人记忆目录：{seg}");
                else if (seg.Equals("recordings", StringComparison.OrdinalIgnoreCase) || seg.Equals("captures", StringComparison.OrdinalIgnoreCase))
                    add(ExportViolationKind.RawRecording, loc, $"文件条目位于禁止导出的录像/采集目录：{seg}");
                else if (seg.Equals("accounts", StringComparison.OrdinalIgnoreCase))
                    add(ExportViolationKind.AccountMarker, loc, $"文件条目位于禁止导出的账号目录：{seg}");
                else
                    add(ExportViolationKind.ForbiddenFile, loc, $"文件条目位于禁止导出的私有目录：{seg}");
            }
        }

        string fileName = segments.Length > 0 ? segments[^1] : trimmed;
        if (ForbiddenFileNames.Contains(fileName))
        {
            if (fileName.Contains("memory", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("AGENTS.md", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("GEMINI.md", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("CLAUDE.md", StringComparison.OrdinalIgnoreCase))
            {
                add(ExportViolationKind.PersonalMemory, loc, $"禁止导出个人记忆或私有规则文件：{fileName}");
            }
            else if (fileName.Contains("auth", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("token", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("credential", StringComparison.OrdinalIgnoreCase)
                || fileName.Contains("secret", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase))
            {
                add(ExportViolationKind.Credential, loc, $"禁止导出凭据/密钥文件：{fileName}");
            }
            else
            {
                add(ExportViolationKind.ForbiddenFile, loc, $"禁止导出本机私有/校准文件：{fileName}");
            }
        }

        string ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext))
        {
            if (ForbiddenCredentialExtensions.Contains(ext))
                add(ExportViolationKind.Credential, loc, $"禁止导出密钥/凭据数据库扩展名：{ext}");

            if (RawRecordingExtensions.Contains(ext)
                || (AudioExtensionsCheckedForRecordingName.Contains(ext) && RawRecordingNameRx.IsMatch(normalized)))
            {
                add(ExportViolationKind.RawRecording, loc, $"禁止导出原始录像或原始录音文件：{trimmed}");
            }
        }

        if (EmailRx.IsMatch(normalized))
            add(ExportViolationKind.AccountMarker, loc, $"文件名包含邮箱/账号标识：{trimmed}");
    }

    private static void CheckCanaries(
        string text,
        string location,
        string[] canaries,
        Action<ExportViolationKind, string, string> add)
    {
        for (int i = 0; i < canaries.Length; i++)
        {
            if (text.Contains(canaries[i], StringComparison.OrdinalIgnoreCase))
                add(ExportViolationKind.CanaryHit, location, $"命中未脱敏反查金丝雀标记（长度 {canaries[i].Length}）。");
        }
    }

    private static bool ContainsAbsoluteLocalPath(string text)
    {
        if (WindowsDrivePathRx.IsMatch(text) || UncPathRx.IsMatch(text) || EnvHomePathRx.IsMatch(text))
            return true;

        if (!UnixAbsolutePathRx.IsMatch(text))
            return false;

        // Avoid false positives when /home/ or /users/ appears inside an https:// license/docs URL.
        string withoutHttpUrls = HttpUrlRx.Replace(text, " ");
        return UnixAbsolutePathRx.IsMatch(withoutHttpUrls);
    }

    private static bool LooksLikeRawRecordingReference(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 512)
            return false;

        // Only inspect path-like tokens (single token without whitespace, or explicit recording filename pattern).
        if (!trimmed.Contains(' ', StringComparison.Ordinal) && !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(trimmed);
            if (!string.IsNullOrEmpty(ext))
            {
                if (RawRecordingExtensions.Contains(ext))
                    return true;
                if (AudioExtensionsCheckedForRecordingName.Contains(ext) && RawRecordingNameRx.IsMatch(trimmed))
                    return true;
            }
        }

        return false;
    }

    private static bool IsSafeRelativeAssetPath(string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            return false;

        string s = relPath.Trim();
        if (s.StartsWith('/') || s.StartsWith('\\') || Path.IsPathRooted(s))
            return false;
        if (s.Contains(':', StringComparison.Ordinal))
            return false;

        string normalized = s.Replace('\\', '/');
        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] is "." or "..")
                return false;
        }
        return true;
    }

    private static bool VerifyFileHashReadOnly(string fullRepoRoot, string relativePath, long expectedBytes, string expectedSha256)
    {
        try
        {
            string combined = Path.GetFullPath(Path.Combine(fullRepoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            string rootWithSep = fullRepoRoot.EndsWith(Path.DirectorySeparatorChar)
                ? fullRepoRoot
                : fullRepoRoot + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!File.Exists(combined))
                return false;

            using var fs = new FileStream(combined, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (expectedBytes >= 0 && fs.Length != expectedBytes)
                return false;

            byte[] hash = SHA256.HashData(fs);
            string hex = Convert.ToHexString(hash).ToLowerInvariant();
            return string.Equals(hex, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ExtractSourceUrl(string? explicitSource, string licenseLabel, string declaredDecision)
    {
        string?[] candidates = [explicitSource, licenseLabel, declaredDecision];
        for (int i = 0; i < candidates.Length; i++)
        {
            string? text = candidates[i];
            if (string.IsNullOrWhiteSpace(text))
                continue;
            var match = HttpUrlRx.Match(text);
            if (match.Success)
            {
                string url = match.Value.TrimEnd(')', '）', ']', ',', '，', '.', '。', ';', '；', '`');
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    return uri.AbsoluteUri;
                }
            }
        }
        return null;
    }

    private static string BuildVerdictSummary(
        AssetDistributionDecision decision,
        AssetBlockReason reasons,
        bool isPermissive,
        string licenseLabel)
    {
        if (decision == AssetDistributionDecision.AllowedInPublicPackage)
            return $"允许进入公开包（许可：{licenseLabel}，已具备来源链接与哈希）";

        if (isPermissive && reasons == AssetBlockReason.MissingSourceLink)
            return $"许可为 {licenseLabel}，但待附官方来源链接，暂不纳入公开包（保留本地副本）";

        var tags = new List<string>(6);
        if (reasons.HasFlag(AssetBlockReason.NonCommercialLicense)) tags.Add("非商用/禁再分发许可（如 CC BY-NC / Mixamo）");
        if (reasons.HasFlag(AssetBlockReason.PendingReview)) tags.Add("许可待核/待核来源");
        if (reasons.HasFlag(AssetBlockReason.LocalOnly)) tags.Add("仅本地使用");
        if (reasons.HasFlag(AssetBlockReason.MissingSourceLink)) tags.Add("缺少来源链接");
        if (reasons.HasFlag(AssetBlockReason.MissingRedistributionProof)) tags.Add("缺少明确再分发证明");
        if (reasons.HasFlag(AssetBlockReason.InvalidOrMissingHash)) tags.Add("缺少有效 SHA-256");
        if (reasons.HasFlag(AssetBlockReason.HashMismatch)) tags.Add("磁盘文件缺失或 SHA-256 不一致");
        if (reasons.HasFlag(AssetBlockReason.UnsafeOrAbsolutePath)) tags.Add("非法或绝对路径");

        return $"禁止进入公开包（{string.Join("；", tags)}；不删除本地副本）";
    }

    private static string[] SplitMarkdownRow(string trimmedLine)
    {
        string inner = trimmedLine;
        if (inner.StartsWith('|')) inner = inner[1..];
        if (inner.EndsWith('|') && !inner.EndsWith("\\|", StringComparison.Ordinal)) inner = inner[..^1];
        var parts = inner.Split('|');
        for (int i = 0; i < parts.Length; i++)
            parts[i] = parts[i].Trim();
        return parts;
    }

    private static bool IsSeparatorRow(string[] cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            string c = cells[i].Replace(":", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).Trim();
            if (c.Length > 0)
                return false;
        }
        return true;
    }

    private static bool IsAssetTableHeader(string[] cells)
    {
        if (cells.Length is < 6 or > 7)
            return false;
        return cells[0] == "#"
            && cells[1].Contains("相对路径", StringComparison.Ordinal)
            && cells[3].Contains("SHA-256", StringComparison.OrdinalIgnoreCase);
    }

    private static string UnwrapCodeSpan(string cell)
    {
        string s = cell.Trim();
        if (s.Length >= 2 && s[0] == '`' && s[^1] == '`')
            return s[1..^1].Trim();
        return s;
    }

    private static string? NormalizeOptionalCell(string cell)
    {
        string s = UnwrapCodeSpan(cell);
        if (s.Length == 0 || s is "—" or "-" or "N/A")
            return null;
        return s;
    }
}
