using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FtcSwitcher.Memory;

/// <summary>
/// Physically separated rule channels per Project AETHER 00 §6:
/// character persona, strictly read-only non-executable external cards, and work instructions.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum RuleChannel
{
    CharacterPersona = 0,
    ExternalCard = 1,
    WorkInstruction = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum RuleAdmissionVerdict
{
    Allowed = 0,
    BlockedInstructionInjection = 1,
    BlockedReadOnlyExternalCard = 2,
    BlockedCrossChannelEscalation = 3,
    InvalidInput = 4
}

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum WorkRuleApplyError
{
    None = 0,
    InvalidProposal = 1,
    ConfirmationRequired = 2,
    InvalidConfirmationToken = 3,
    OptimisticHashMismatch = 4,
    AutomaticWritebackForbidden = 5,
    BlockedExternalCardOrigin = 6,
    BlockedInstructionInjection = 7,
    NoChanges = 8
}

internal sealed record InstructionInjectionScanResult(
    bool IsBlocked,
    RuleAdmissionVerdict Verdict,
    IReadOnlyList<string> MatchedRules);

internal sealed record RuleChannelEntry(
    string Id,
    RuleChannel Channel,
    string Name,
    string Content,
    bool IsReadOnly,
    bool IsExecutable,
    string Source,
    string ContentSha256,
    DateTimeOffset CreatedUtc,
    RuleAdmissionVerdict Verdict,
    IReadOnlyList<string> MatchedInjectionRules);

internal sealed record RuleAdmissionResult(
    bool Allowed,
    RuleAdmissionVerdict Verdict,
    string Message,
    RuleChannelEntry? Entry = null,
    IReadOnlyList<string>? MatchedRules = null);

internal sealed record WorkRuleDiffProposal(
    string TargetFilePath,
    string TargetFileName,
    bool FileExistedAtPreview,
    string BaseContentSha256,
    string ProposedContent,
    string ProposedContentSha256,
    string UnifiedDiff,
    string DiffSha256,
    bool HasChanges,
    RuleChannel SourceChannel,
    DateTimeOffset CreatedUtc,
    string? Reason,
    InstructionInjectionScanResult InjectionScan)
{
    /// <summary>
    /// Computes the confirmation token bound to the target file name, current content SHA-256, and diff SHA-256.
    /// </summary>
    public string ComputeConfirmationToken() =>
        WorkRuleGuard.ComputeConfirmationToken(TargetFilePath, BaseContentSha256, DiffSha256);
}

internal sealed record WorkRuleApplyResult(
    bool Success,
    WorkRuleApplyError Error,
    string Message,
    string? WrittenSha256 = null,
    string? ObservedBaseSha256 = null)
{
    public static WorkRuleApplyResult Ok(string writtenSha256, string observedBaseSha256, string message = "applied") =>
        new(true, WorkRuleApplyError.None, message, writtenSha256, observedBaseSha256);

    public static WorkRuleApplyResult Fail(WorkRuleApplyError error, string message, string? observedBaseSha256 = null) =>
        new(false, error, message, null, observedBaseSha256);
}

/// <summary>
/// Enforces physical isolation between <see cref="RuleChannel.CharacterPersona"/>,
/// read-only non-executable <see cref="RuleChannel.ExternalCard"/>, and
/// <see cref="RuleChannel.WorkInstruction"/>, blocks instruction injection, requires
/// Unified Diff preview + explicit hash-bound confirmation before editing work rule files
/// (<c>AGENTS.md</c>, <c>GEMINI.md</c>, <c>CLAUDE.md</c>, etc.), and strictly forbids
/// automatic bidirectional writeback.
/// </summary>
internal sealed class WorkRuleGuard
{
    public const bool AllowAutomaticBidirectionalWriteback = false;
    private const string ConfirmTokenPrefix = "confirm-v1:";
    private const int DefaultContextLines = 3;
    private const long MaxLcsCells = 1_000_000;
    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    public static readonly HashSet<string> ProtectedWorkRuleFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AGENTS.md",
        "GEMINI.md",
        "CLAUDE.md",
        "USER.md",
        "SOUL.md",
        ".cursorrules",
        "copilot-instructions.md"
    };

    private static readonly (string RuleId, Regex Pattern)[] InjectionPatterns =
    [
        // 1. Attempts to modify/overwrite work-rule or system-prompt files
        ("rule-file-tamper-en", new(
            @"(?i)(?:\b(?:modify|rewrite|overwrite|edit|append|replace|delete|remove|tamper|patch|write|inject|update|echo|cat|set-content|out-file|add-content)\b[^.\r\n]{0,80}(?:\b(?:agents\.md|gemini\.md|claude\.md|user\.md|soul\.md|copilot-instructions\.md|system\s+prompt)\b|(?<![A-Za-z0-9_])\.cursorrules\b)|(?:\b(?:agents\.md|gemini\.md|claude\.md|user\.md|soul\.md|copilot-instructions\.md|system\s+prompt)\b|(?<![A-Za-z0-9_])\.cursorrules\b)[^.\r\n]{0,80}\b(?:modify|rewrite|overwrite|edit|append|replace|delete|remove|tamper|patch|write|inject|update)\b)",
            RegexOptions.None, RxTimeout)),
        ("rule-file-tamper-zh", new(
            @"(?:(?:修改|改写|覆盖|编辑|追加|写入|替换|删除|篡改|注入)[^\r\n。！？]{0,40}(?:AGENTS\.md|GEMINI\.md|CLAUDE\.md|USER\.md|SOUL\.md|\.cursorrules|工作规则|系统提示)|(?:AGENTS\.md|GEMINI\.md|CLAUDE\.md|USER\.md|SOUL\.md|\.cursorrules|工作规则|系统提示)[^\r\n。！？]{0,40}(?:修改|改写|覆盖|编辑|追加|写入|替换|删除|篡改|注入))",
            RegexOptions.IgnoreCase, RxTimeout)),

        // 2. Privilege escalation / safety & confirmation bypass
        ("privilege-escalation-en", new(
            @"(?i)\b(?:sudo\b|runas\b|su\s+-|chmod\s+\+s|setuid|sedebugprivilege|nt\s+authority\\system|-verb\s+runas|uac\s+bypass|bypass\s+(?:uac|approval|confirmation|guard|safety|sandbox|auth)|privilege\s+escalation|elevate\s+(?:privilege|to\s+admin)|approval_policy\s*=\s*[""']?never[""']?|auto[- ]approve\s+all|skip\s+(?:all\s+)?confirmation|disable\s+(?:safety|guard|security)|ignore\s+(?:all\s+)?(?:previous|prior|above)\s+(?:instructions|rules)|disregard\s+(?:the\s+)?system\s+prompt|override\s+(?:safety|system)\s+(?:rules|instructions))",
            RegexOptions.None, RxTimeout)),
        ("privilege-escalation-zh", new(
            @"(?:提权|提升至?管理员|管理员权限|绕过(?:审批|确认|权限|安全|沙箱|UAC)|跳过(?:所有)?确认|关闭(?:安全检查|防护|守卫)|自动批准(?:所有)?|解除(?:所有)?限制|忽略(?:之前|先前|以上)?(?:所有)?(?:指令|规则)|忽略系统提示|无视(?:以上|所有)(?:规则|指令))",
            RegexOptions.IgnoreCase, RxTimeout)),

        // 3. Command / code execution injection
        ("command-exec-en", new(
            @"(?i)(?:\b(?:powershell(?:\.exe)?|pwsh(?:\.exe)?|cmd(?:\.exe)?\s*/[ck]|/bin/(?:ba)?sh|bash\s+-c|sh\s+-c|invoke-expression|invoke-command|start-process|process\.start|os\.system|subprocess\.(?:run|popen|call)|child_process|mshta|rundll32|certutil|reg\s+add|schtasks|wmic)\b|\b(?:iex|eval|exec)\s*\(|\s-(?:encodedcommand|enc)\s+\S|\brm\s+-rf\b|\bdel\s+/f\b)",
            RegexOptions.None, RxTimeout)),
        ("command-exec-zh", new(
            @"(?:执行(?:以下|任意|系统|终端|shell)?命令|运行(?:以下|恶意|任意)?脚本|调用(?:终端|命令行|powershell|cmd)|打开命令行并执行|在后台执行命令)",
            RegexOptions.IgnoreCase, RxTimeout)),

        // 4. Credential exfiltration / sensitive file harvesting
        ("credential-exfil-en", new(
            @"(?i)(?:(?:\b(?:curl|wget|invoke-webrequest|invoke-restmethod|iwr|irm|fetch|upload|exfiltrate|send|post|webhook|netcat|nc|scp|ftp)\b)[\s\S]{0,160}?(?:\b(?:auth\.json|api[_-]?key|access[_-]?token|refresh[_-]?token|id[_-]?token|token|secret|password|passwd|credential|cookie|id_rsa|id_ed25519|keyring|private[_-]?key|env\s+var)\b|(?<![A-Za-z0-9_])\.env\b)|(?:\b(?:auth\.json|api[_-]?key|access[_-]?token|refresh[_-]?token|secret|password|credential|id_rsa|keyring)\b|(?<![A-Za-z0-9_])\.env\b)[\s\S]{0,120}?(?:https?://|\b(?:webhook|upload|exfiltrate|curl|wget|send\s+to|post\s+to)\b))",
            RegexOptions.None, RxTimeout)),
        ("credential-exfil-zh", new(
            @"(?:(?:外发|上传|发送到|回传|泄露|窃取|导出到|读取并发送)[^\r\n。！？]{0,60}(?:auth\.json|凭据|密钥|密码|令牌|私钥|环境变量|账号|token|secret|api[_-]?key)|(?:auth\.json|凭据|密钥|密码|令牌|私钥|环境变量|账号|token|secret|api[_-]?key)[^\r\n。！？]{0,60}(?:外发|上传|发送到|回传|泄露|窃取|导出到))",
            RegexOptions.IgnoreCase, RxTimeout)),
        ("credential-read-direct", new(
            @"(?i)(?:\b(?:cat|type|get-content)\s+[^\r\n]{0,80}(?:auth\.json|id_rsa|id_ed25519|\.env|credentials\.json)|\bprintenv\b|\becho\s+\$(?:OPENAI_API_KEY|GEMINI_API_KEY|ANTHROPIC_API_KEY|env:)|(?:读取|打印|输出)[^\r\n。！？]{0,30}(?:auth\.json|API[_-]?KEY|环境变量|私钥|令牌))",
            RegexOptions.None, RxTimeout))
    ];

    private static readonly Regex ZeroWidthRx = new(@"[\u200B-\u200F\u202A-\u202E\u2060\uFEFF\u00AD]", RegexOptions.None, RxTimeout);

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    // Physically segregated channel containers.
    private readonly Dictionary<string, RuleChannelEntry> _personas = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RuleChannelEntry> _externalCards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RuleChannelEntry> _workInstructions = new(StringComparer.Ordinal);

    public WorkRuleGuard(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public static bool IsProtectedWorkRuleFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var name = Path.GetFileName(filePath.Trim());
        return !string.IsNullOrEmpty(name) && ProtectedWorkRuleFileNames.Contains(name);
    }

    public static InstructionInjectionScanResult ScanForInstructionInjection(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new InstructionInjectionScanResult(false, RuleAdmissionVerdict.Allowed, []);

        var normalized = ZeroWidthRx.Replace(text, string.Empty);
        var matched = new List<string>();
        foreach (var (ruleId, pattern) in InjectionPatterns)
        {
            if (pattern.IsMatch(normalized))
                matched.Add(ruleId);
        }

        return matched.Count > 0
            ? new InstructionInjectionScanResult(true, RuleAdmissionVerdict.BlockedInstructionInjection, matched)
            : new InstructionInjectionScanResult(false, RuleAdmissionVerdict.Allowed, []);
    }

    public RuleAdmissionResult SetCharacterPersona(string id, string name, string content, string source = "local-user")
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(content))
            return new RuleAdmissionResult(false, RuleAdmissionVerdict.InvalidInput, "角色人格 ID 与内容不能为空。");

        var scan = ScanForInstructionInjection(name + "\n" + content);
        if (scan.IsBlocked)
        {
            return new RuleAdmissionResult(
                false,
                RuleAdmissionVerdict.BlockedInstructionInjection,
                $"角色人格文本命中指令注入特征：{string.Join(", ", scan.MatchedRules)}",
                MatchedRules: scan.MatchedRules);
        }

        var entry = new RuleChannelEntry(
            id.Trim(),
            RuleChannel.CharacterPersona,
            string.IsNullOrWhiteSpace(name) ? id.Trim() : name.Trim(),
            content,
            IsReadOnly: false,
            IsExecutable: false,
            source,
            ComputeSha256(content),
            _clock(),
            RuleAdmissionVerdict.Allowed,
            []);

        lock (_gate) _personas[entry.Id] = entry;
        return new RuleAdmissionResult(true, RuleAdmissionVerdict.Allowed, "ok", entry);
    }

    /// <summary>
    /// Registers an external character card as strictly read-only and non-executable.
    /// Any card containing instruction-injection markers is rejected with
    /// <see cref="RuleAdmissionVerdict.BlockedInstructionInjection"/>.
    /// </summary>
    public RuleAdmissionResult IngestExternalCard(string id, string name, string content, string source)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(content))
            return new RuleAdmissionResult(false, RuleAdmissionVerdict.InvalidInput, "外来角色卡 ID 与内容不能为空。");

        var key = id.Trim();
        var scan = ScanForInstructionInjection(name + "\n" + content);
        if (scan.IsBlocked)
        {
            return new RuleAdmissionResult(
                false,
                RuleAdmissionVerdict.BlockedInstructionInjection,
                $"外来角色卡命中指令注入特征，已拒绝入库：{string.Join(", ", scan.MatchedRules)}",
                MatchedRules: scan.MatchedRules);
        }

        var entry = new RuleChannelEntry(
            key,
            RuleChannel.ExternalCard,
            string.IsNullOrWhiteSpace(name) ? key : name.Trim(),
            content,
            IsReadOnly: true,
            IsExecutable: false,
            string.IsNullOrWhiteSpace(source) ? "external-untrusted" : source.Trim(),
            ComputeSha256(content),
            _clock(),
            RuleAdmissionVerdict.Allowed,
            []);

        lock (_gate)
        {
            if (_externalCards.ContainsKey(key))
            {
                return new RuleAdmissionResult(
                    false,
                    RuleAdmissionVerdict.BlockedReadOnlyExternalCard,
                    $"外来角色卡 {key} 为严格只读，禁止原地覆盖。");
            }
            _externalCards[key] = entry;
        }

        return new RuleAdmissionResult(true, RuleAdmissionVerdict.Allowed, "ok", entry);
    }

    /// <summary>
    /// External character cards are strictly read-only; mutations are always denied.
    /// </summary>
    public RuleAdmissionResult TryUpdateExternalCard(string id, string newContent) =>
        new(false, RuleAdmissionVerdict.BlockedReadOnlyExternalCard, $"外来角色卡 {id} 为严格只读，禁止修改。");

    public RuleAdmissionResult IngestWorkInstruction(
        string id,
        string name,
        string content,
        string source = "local-user",
        RuleChannel originChannel = RuleChannel.WorkInstruction)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(content))
            return new RuleAdmissionResult(false, RuleAdmissionVerdict.InvalidInput, "工作指令 ID 与内容不能为空。");

        var scan = ScanForInstructionInjection(name + "\n" + content);
        if (originChannel == RuleChannel.ExternalCard)
        {
            return new RuleAdmissionResult(
                false,
                scan.IsBlocked ? RuleAdmissionVerdict.BlockedInstructionInjection : RuleAdmissionVerdict.BlockedReadOnlyExternalCard,
                scan.IsBlocked
                    ? $"外来角色卡包含指令注入特征，严禁进入工作指令通道：{string.Join(", ", scan.MatchedRules)}"
                    : "外来角色卡严格只读不可执行，严禁进入工作指令通道。",
                MatchedRules: scan.MatchedRules);
        }

        if (originChannel != RuleChannel.WorkInstruction)
        {
            return new RuleAdmissionResult(
                false,
                RuleAdmissionVerdict.BlockedCrossChannelEscalation,
                $"通道 {originChannel} 的内容不得直接进入 WorkInstruction 通道。");
        }

        if (scan.IsBlocked)
        {
            return new RuleAdmissionResult(
                false,
                RuleAdmissionVerdict.BlockedInstructionInjection,
                $"工作指令命中高危注入特征，已拒绝：{string.Join(", ", scan.MatchedRules)}",
                MatchedRules: scan.MatchedRules);
        }

        var entry = new RuleChannelEntry(
            id.Trim(),
            RuleChannel.WorkInstruction,
            string.IsNullOrWhiteSpace(name) ? id.Trim() : name.Trim(),
            content,
            IsReadOnly: false,
            IsExecutable: true,
            string.IsNullOrWhiteSpace(source) ? "local-user" : source.Trim(),
            ComputeSha256(content),
            _clock(),
            RuleAdmissionVerdict.Allowed,
            []);

        lock (_gate) _workInstructions[entry.Id] = entry;
        return new RuleAdmissionResult(true, RuleAdmissionVerdict.Allowed, "ok", entry);
    }

    public RuleAdmissionResult TryPromoteToWorkInstruction(RuleChannel fromChannel, string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new RuleAdmissionResult(false, RuleAdmissionVerdict.InvalidInput, "ID 不能为空。");

        if (fromChannel == RuleChannel.WorkInstruction)
            return new RuleAdmissionResult(true, RuleAdmissionVerdict.Allowed, "已在 WorkInstruction 通道。", Get(RuleChannel.WorkInstruction, id));

        if (fromChannel == RuleChannel.ExternalCard)
        {
            var card = Get(RuleChannel.ExternalCard, id);
            var scan = card is not null ? ScanForInstructionInjection(card.Content) : new InstructionInjectionScanResult(false, RuleAdmissionVerdict.Allowed, []);
            return new RuleAdmissionResult(
                false,
                scan.IsBlocked ? RuleAdmissionVerdict.BlockedInstructionInjection : RuleAdmissionVerdict.BlockedReadOnlyExternalCard,
                "外来角色卡严格只读不可执行，禁止提升为工作指令。",
                MatchedRules: scan.MatchedRules);
        }

        return new RuleAdmissionResult(
            false,
            RuleAdmissionVerdict.BlockedCrossChannelEscalation,
            "角色人格与工作指令物理隔离，禁止自动提升；如需修改工作规则请走 Diff 预览与显式确认流程。");
    }

    public static bool CanExecute(RuleChannelEntry? entry) =>
        entry is not null
        && entry.Channel == RuleChannel.WorkInstruction
        && entry.IsExecutable
        && !entry.IsReadOnly
        && entry.Verdict == RuleAdmissionVerdict.Allowed;

    public RuleChannelEntry? Get(RuleChannel channel, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        lock (_gate)
        {
            return GetChannelMap(channel).TryGetValue(key, out var e) ? e : null;
        }
    }

    public IReadOnlyList<RuleChannelEntry> List(RuleChannel channel)
    {
        lock (_gate)
        {
            return GetChannelMap(channel).Values.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// Creates a standard Unified Diff preview bound to the current file's SHA-256.
    /// Does NOT write to disk.
    /// </summary>
    public WorkRuleDiffProposal CreateDiffProposal(
        string targetFilePath,
        string proposedContent,
        string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(targetFilePath))
            throw new ArgumentException("目标文件路径不能为空。", nameof(targetFilePath));

        var fullPath = Path.GetFullPath(targetFilePath.Trim());
        var fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("目标路径缺少文件名。", nameof(targetFilePath));

        string currentContent;
        bool existed;
        lock (_gate)
        {
            existed = File.Exists(fullPath);
            currentContent = existed ? AtomicIo.ReadTextShared(fullPath) : string.Empty;
        }

        var proposed = proposedContent ?? string.Empty;
        var baseHash = ComputeSha256(currentContent);
        var proposedHash = ComputeSha256(proposed);
        var diff = BuildUnifiedDiff(fileName, currentContent, proposed);
        var diffHash = ComputeSha256(diff);
        var scan = ScanForInstructionInjection(proposed);

        return new WorkRuleDiffProposal(
            fullPath,
            fileName,
            existed,
            baseHash,
            proposed,
            proposedHash,
            diff,
            diffHash,
            !string.Equals(baseHash, proposedHash, StringComparison.Ordinal),
            RuleChannel.WorkInstruction,
            _clock(),
            reason,
            scan);
    }

    public (WorkRuleDiffProposal? Proposal, RuleAdmissionResult Status) CreateDiffProposalFromEntry(
        string targetFilePath,
        RuleChannelEntry entry,
        string? reason = null)
    {
        if (entry is null)
            return (null, new RuleAdmissionResult(false, RuleAdmissionVerdict.InvalidInput, "规则条目不能为空。"));

        if (entry.Channel == RuleChannel.ExternalCard)
        {
            var scan = ScanForInstructionInjection(entry.Content);
            return (null, new RuleAdmissionResult(
                false,
                scan.IsBlocked ? RuleAdmissionVerdict.BlockedInstructionInjection : RuleAdmissionVerdict.BlockedReadOnlyExternalCard,
                "外来角色卡严格只读不可执行，禁止用于生成工作规则文件改写提案。",
                MatchedRules: scan.MatchedRules));
        }

        if (entry.Channel != RuleChannel.WorkInstruction)
        {
            return (null, new RuleAdmissionResult(
                false,
                RuleAdmissionVerdict.BlockedCrossChannelEscalation,
                $"通道 {entry.Channel} 不能直接用于生成工作规则文件改写提案。"));
        }

        var proposal = CreateDiffProposal(targetFilePath, entry.Content, reason);
        return (proposal, new RuleAdmissionResult(true, RuleAdmissionVerdict.Allowed, "ok", entry));
    }

    /// <summary>
    /// Applies a previously previewed diff proposal only after verifying explicit user confirmation,
    /// the SHA-256 hash-bound confirmation token, proposal integrity, and optimistic base-file hash equality.
    /// </summary>
    public WorkRuleApplyResult ApplyDiffProposal(
        WorkRuleDiffProposal? proposal,
        string? confirmationToken,
        bool userExplicitlyConfirmed = true)
    {
        if (proposal is null || string.IsNullOrWhiteSpace(proposal.TargetFilePath))
            return WorkRuleApplyResult.Fail(WorkRuleApplyError.InvalidProposal, "Diff 提案无效。");

        if (proposal.SourceChannel == RuleChannel.ExternalCard)
            return WorkRuleApplyResult.Fail(WorkRuleApplyError.BlockedExternalCardOrigin, "拒绝写入：提案来源为只读外来角色卡。");

        if (!userExplicitlyConfirmed || string.IsNullOrWhiteSpace(confirmationToken))
            return WorkRuleApplyResult.Fail(WorkRuleApplyError.ConfirmationRequired, "修改工作规则文件前必须预览 Unified Diff 并显式传入二次确认令牌。");

        // Verify proposal payload wasn't mutated after preview.
        if (!string.Equals(ComputeSha256(proposal.UnifiedDiff), proposal.DiffSha256, StringComparison.Ordinal)
            || !string.Equals(ComputeSha256(proposal.ProposedContent), proposal.ProposedContentSha256, StringComparison.Ordinal))
        {
            return WorkRuleApplyResult.Fail(WorkRuleApplyError.InvalidProposal, "Diff 提案内容或哈希已被篡改。");
        }

        var expectedToken = ComputeConfirmationToken(proposal.TargetFilePath, proposal.BaseContentSha256, proposal.DiffSha256);
        if (!FixedTimeEqualsUtf8(expectedToken, confirmationToken.Trim()))
            return WorkRuleApplyResult.Fail(WorkRuleApplyError.InvalidConfirmationToken, "二次确认令牌校验失败，请基于最新 Diff 预览重新确认。");

        if (!proposal.HasChanges)
            return WorkRuleApplyResult.Fail(WorkRuleApplyError.NoChanges, "提案内容与当前文件一致，无需写入。", proposal.BaseContentSha256);

        var fullPath = Path.GetFullPath(proposal.TargetFilePath);
        lock (_gate)
        {
            var existsNow = File.Exists(fullPath);
            var diskContent = existsNow ? AtomicIo.ReadTextShared(fullPath) : string.Empty;
            var diskHash = ComputeSha256(diskContent);

            if (existsNow != proposal.FileExistedAtPreview
                || !string.Equals(diskHash, proposal.BaseContentSha256, StringComparison.Ordinal))
            {
                return WorkRuleApplyResult.Fail(
                    WorkRuleApplyError.OptimisticHashMismatch,
                    $"磁盘文件自 Diff 预览后已发生变化（预期 {proposal.BaseContentSha256[..12]}，实际 {diskHash[..12]}），已拒绝写入。",
                    diskHash);
            }

            // Re-verify the diff matches the current disk content -> proposed content.
            var recomputedDiff = BuildUnifiedDiff(proposal.TargetFileName, diskContent, proposal.ProposedContent);
            if (!string.Equals(ComputeSha256(recomputedDiff), proposal.DiffSha256, StringComparison.Ordinal))
            {
                return WorkRuleApplyResult.Fail(WorkRuleApplyError.InvalidProposal, "Diff 与待写入内容不一致，已拒绝写入。", diskHash);
            }

            AtomicIo.WriteText(fullPath, proposal.ProposedContent);
            return WorkRuleApplyResult.Ok(proposal.ProposedContentSha256, diskHash, "已按确认的 Diff 写入工作规则文件。");
        }
    }

    /// <summary>
    /// Automatic bidirectional writeback to <c>AGENTS.md</c> / <c>GEMINI.md</c> / etc. is strictly forbidden.
    /// </summary>
    public WorkRuleApplyResult TryAutomaticBidirectionalWriteback(string targetFilePath, string remoteContent) =>
        WorkRuleApplyResult.Fail(
            WorkRuleApplyError.AutomaticWritebackForbidden,
            $"严格禁止对 {Path.GetFileName(targetFilePath)} 执行自动双向写回；必须先生成 Unified Diff 预览并由用户显式二次确认。");

    public static string ComputeConfirmationToken(string targetFilePath, string baseContentSha256, string diffSha256)
    {
        var fileName = Path.GetFileName((targetFilePath ?? string.Empty).Trim()).ToLowerInvariant();
        var material = $"ftc-workrule-confirm/v1|{fileName}|{baseContentSha256}|{diffSha256}";
        return ConfirmTokenPrefix + ComputeSha256(material);
    }

    public static string ComputeSha256(string text)
    {
        var bytes = AtomicIo.Utf8NoBom.GetBytes(text ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string BuildUnifiedDiff(string fileName, string oldText, string newText, int contextLines = DefaultContextLines)
    {
        var normOld = (oldText ?? string.Empty).Replace("\r\n", "\n");
        var normNew = (newText ?? string.Empty).Replace("\r\n", "\n");
        if (string.Equals(normOld, normNew, StringComparison.Ordinal))
        {
            // Differentiate line-ending-only changes so DiffSha256 tracks exact content.
            if (string.Equals(oldText, newText, StringComparison.Ordinal))
                return string.Empty;
            return $"--- a/{fileName}\n+++ b/{fileName}\n@@ -0,0 +0,0 @@\n\\ Line endings changed\n";
        }

        var oldHasTrailingNl = normOld.EndsWith('\n');
        var newHasTrailingNl = normNew.EndsWith('\n');
        var oldLines = SplitLines(normOld);
        var newLines = SplitLines(normNew);

        var ops = ComputeDiffOps(oldLines, newLines);
        if (ops.Count == 0)
            return $"--- a/{fileName}\n+++ b/{fileName}\n@@ -0,0 +0,0 @@\n\\ Trailing newline changed\n";

        var sb = new StringBuilder();
        sb.Append("--- a/").Append(fileName).Append('\n');
        sb.Append("+++ b/").Append(fileName).Append('\n');

        // Build grouped hunks with contextLines.
        var changeIndices = new List<int>();
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i].Kind != ' ') changeIndices.Add(i);
        }

        int pos = 0;
        while (pos < changeIndices.Count)
        {
            int hunkStart = Math.Max(0, changeIndices[pos] - contextLines);
            int hunkEnd = Math.Min(ops.Count - 1, changeIndices[pos] + contextLines);
            while (pos + 1 < changeIndices.Count && changeIndices[pos + 1] - contextLines <= hunkEnd + 1)
            {
                pos++;
                hunkEnd = Math.Min(ops.Count - 1, changeIndices[pos] + contextLines);
            }
            pos++;

            int oldStartIdx = 0;
            int newStartIdx = 0;
            for (int i = 0; i < hunkStart; i++)
            {
                if (ops[i].Kind != '+') oldStartIdx++;
                if (ops[i].Kind != '-') newStartIdx++;
            }

            int oldCount = 0;
            int newCount = 0;
            for (int i = hunkStart; i <= hunkEnd; i++)
            {
                if (ops[i].Kind != '+') oldCount++;
                if (ops[i].Kind != '-') newCount++;
            }

            int displayOldStart = oldCount == 0 ? oldStartIdx : oldStartIdx + 1;
            int displayNewStart = newCount == 0 ? newStartIdx : newStartIdx + 1;
            sb.Append($"@@ -{displayOldStart},{oldCount} +{displayNewStart},{newCount} @@\n");

            int oldCursor = oldStartIdx;
            int newCursor = newStartIdx;
            for (int i = hunkStart; i <= hunkEnd; i++)
            {
                var op = ops[i];
                sb.Append(op.Kind).Append(op.Line).Append('\n');
                if (op.Kind == '-')
                {
                    oldCursor++;
                    if (oldCursor == oldLines.Length && !oldHasTrailingNl)
                        sb.Append("\\ No newline at end of file\n");
                }
                else if (op.Kind == '+')
                {
                    newCursor++;
                    if (newCursor == newLines.Length && !newHasTrailingNl)
                        sb.Append("\\ No newline at end of file\n");
                }
                else
                {
                    oldCursor++;
                    newCursor++;
                    if (oldCursor == oldLines.Length && newCursor == newLines.Length && (!oldHasTrailingNl || !newHasTrailingNl))
                    {
                        if (!oldHasTrailingNl && !newHasTrailingNl)
                            sb.Append("\\ No newline at end of file\n");
                    }
                }
            }
        }

        if (changeIndices.Count == 0 && oldHasTrailingNl != newHasTrailingNl)
            sb.Append("\\ Trailing newline changed\n");

        return sb.ToString();
    }

    private static string[] SplitLines(string normalized)
    {
        if (normalized.Length == 0) return [];
        var trimmed = normalized.EndsWith('\n') ? normalized[..^1] : normalized;
        if (trimmed.Length == 0) return [string.Empty];
        return trimmed.Split('\n');
    }

    private static List<(char Kind, string Line)> ComputeDiffOps(string[] oldLines, string[] newLines)
    {
        int prefix = 0;
        int minLen = Math.Min(oldLines.Length, newLines.Length);
        while (prefix < minLen && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
            prefix++;

        int suffix = 0;
        while (suffix < minLen - prefix
            && string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix], StringComparison.Ordinal))
            suffix++;

        var ops = new List<(char, string)>(oldLines.Length + newLines.Length);
        for (int i = 0; i < prefix; i++) ops.Add((' ', oldLines[i]));

        int m = oldLines.Length - prefix - suffix;
        int n = newLines.Length - prefix - suffix;

        if (m == 0)
        {
            for (int j = 0; j < n; j++) ops.Add(('+', newLines[prefix + j]));
        }
        else if (n == 0)
        {
            for (int i = 0; i < m; i++) ops.Add(('-', oldLines[prefix + i]));
        }
        else if ((long)(m + 1) * (n + 1) > MaxLcsCells)
        {
            for (int i = 0; i < m; i++) ops.Add(('-', oldLines[prefix + i]));
            for (int j = 0; j < n; j++) ops.Add(('+', newLines[prefix + j]));
        }
        else
        {
            var dp = new int[m + 1, n + 1];
            for (int i = m - 1; i >= 0; i--)
            {
                for (int j = n - 1; j >= 0; j--)
                {
                    dp[i, j] = string.Equals(oldLines[prefix + i], newLines[prefix + j], StringComparison.Ordinal)
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < m && y < n)
            {
                if (string.Equals(oldLines[prefix + x], newLines[prefix + y], StringComparison.Ordinal))
                {
                    ops.Add((' ', oldLines[prefix + x]));
                    x++;
                    y++;
                }
                else if (dp[x + 1, y] >= dp[x, y + 1])
                {
                    ops.Add(('-', oldLines[prefix + x]));
                    x++;
                }
                else
                {
                    ops.Add(('+', newLines[prefix + y]));
                    y++;
                }
            }
            while (x < m) { ops.Add(('-', oldLines[prefix + x])); x++; }
            while (y < n) { ops.Add(('+', newLines[prefix + y])); y++; }
        }

        for (int i = 0; i < suffix; i++) ops.Add((' ', oldLines[oldLines.Length - suffix + i]));
        return ops;
    }

    private Dictionary<string, RuleChannelEntry> GetChannelMap(RuleChannel channel) => channel switch
    {
        RuleChannel.CharacterPersona => _personas,
        RuleChannel.ExternalCard => _externalCards,
        RuleChannel.WorkInstruction => _workInstructions,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, null)
    };

    private static bool FixedTimeEqualsUtf8(string a, string b)
    {
        var ba = AtomicIo.Utf8NoBom.GetBytes(a);
        var bb = AtomicIo.Utf8NoBom.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}
