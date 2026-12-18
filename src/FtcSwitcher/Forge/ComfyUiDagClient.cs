using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FtcSwitcher.Forge;

internal enum ComfyUiFailureKind
{
    None = 0,
    ClientDisabled = 1,
    InvalidEndpoint = 2,
    RemoteEndpointNotAuthorized = 3,
    InvalidWorkflowJson = 4,
    InvalidPromptId = 5,
    EndpointUnreachable = 6,
    Timeout = 7,
    HttpError = 8,
    NodeValidationError = 9,
    Cancelled = 10
}

internal enum ComfyUiPromptExecutionState
{
    Unknown = 0,
    Queued = 1,
    Running = 2,
    Completed = 3,
    Error = 4,
    Interrupted = 5
}

internal sealed record ComfyUiManualImportFallback(
    bool ManualImportAvailable,
    ComfyUiFailureKind Reason,
    string Message,
    IReadOnlyList<string> SupportedManualExtensions,
    string SuggestedAction)
{
    public static readonly IReadOnlyList<string> DefaultSupportedExtensions =
    [
        ".vrm", ".glb", ".vrma", ".bvh", ".fbx", ".efkefc", ".wav", ".ogg", ".png", ".ktx2"
    ];

    public static ComfyUiManualImportFallback Create(ComfyUiFailureKind reason, string message)
    {
        string hint = reason switch
        {
            ComfyUiFailureKind.ClientDisabled =>
                "ComfyUI 本地工厂当前处于默认关闭状态。可直接手工导入本地素材继续制作，或在设置中显式启用并填写授权地址。",
            ComfyUiFailureKind.RemoteEndpointNotAuthorized =>
                "默认仅允许连接本机回环地址（127.0.0.1 / localhost）。如需连接远端 ComfyUI，请显式设置 allowRemoteEndpoint: true；否则请使用手工导入。",
            ComfyUiFailureKind.EndpointUnreachable or ComfyUiFailureKind.Timeout =>
                "未检测到可用的 ComfyUI 无头服务。工坊已自动降级为手工导入模式，可直接拖入本地模型、动作与音效文件。",
            _ =>
                "ComfyUI 调度未完成，可改用手工导入本地素材并继续在三轨工坊中编排。"
        };

        return new ComfyUiManualImportFallback(
            ManualImportAvailable: true,
            Reason: reason,
            Message: message,
            SupportedManualExtensions: DefaultSupportedExtensions,
            SuggestedAction: hint);
    }
}

/// <summary>
/// Configuration for <see cref="ComfyUiDagClient"/> (06-执行补丁与合并决议 T-15).
/// Disabled by default: never probes ports or initiates network connections unless explicitly enabled
/// with an authorized endpoint.
/// </summary>
internal sealed record ComfyUiClientOptions(
    bool Enabled = false,
    string? EndpointUrl = null,
    bool AllowRemoteEndpoint = false,
    TimeSpan? RequestTimeout = null,
    string? ClientId = null,
    IReadOnlyDictionary<string, string>? ExtraHeaders = null)
{
    public static ComfyUiClientOptions DisabledDefault { get; } = new();

    public TimeSpan EffectiveTimeout =>
        RequestTimeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(15);

    public string EffectiveClientId =>
        string.IsNullOrWhiteSpace(ClientId) ? "ftc-forge-dag" : ClientId.Trim();
}

internal sealed record ComfyUiNodeParameterPatch(
    string? NodeId,
    string? ClassTypeContains,
    IReadOnlyList<string> InputKeyCandidates,
    JsonNode? Value,
    bool Required = true,
    bool FollowInputLinks = true)
{
    public static ComfyUiNodeParameterPatch ByNodeId(string nodeId, string inputKey, string value, bool required = true) =>
        new(nodeId, null, [inputKey], JsonValue.Create(value), required);

    public static ComfyUiNodeParameterPatch ByNodeId(string nodeId, string inputKey, long value, bool required = true) =>
        new(nodeId, null, [inputKey], JsonValue.Create(value), required);

    public static ComfyUiNodeParameterPatch ByNodeId(string nodeId, string inputKey, double value, bool required = true) =>
        new(nodeId, null, [inputKey], JsonValue.Create(value), required);

    public static ComfyUiNodeParameterPatch ByNodeId(string nodeId, string inputKey, bool value, bool required = true) =>
        new(nodeId, null, [inputKey], JsonValue.Create(value), required);

    public static ComfyUiNodeParameterPatch ByClassType(string classTypeContains, IReadOnlyList<string> inputKeys, JsonNode? value, bool required = true, bool followLinks = true) =>
        new(null, classTypeContains, inputKeys, value, required, followLinks);
}

internal sealed record ComfyUiWorkflowPatchResult(
    bool Success,
    string? PatchedWorkflowJson,
    int AppliedPatchCount,
    IReadOnlyList<string> MatchedNodeIds,
    IReadOnlyList<string> AppliedFields,
    IReadOnlyList<string> MissingTargets,
    string? Error);

internal sealed record Trellis2WorkflowParameters(
    string? NodeId = null,
    string? InputImage = null,
    long? Seed = null,
    int? SparseStructureSteps = null,
    double? GuidanceStrength = null,
    int? TextureSize = null,
    double? MeshSimplifyRatio = null,
    string? OutputPrefix = null);

internal sealed record UniRigWorkflowParameters(
    string? NodeId = null,
    string? InputMesh = null,
    string? SkeletonPreset = null,
    bool? IncludeSecondaryBones = null,
    int? MaxBoneInfluences = null,
    long? Seed = null,
    string? OutputFormat = null,
    string? OutputPrefix = null);

internal sealed record HyMotionWorkflowParameters(
    string? NodeId = null,
    string? MotionPrompt = null,
    double? DurationSec = null,
    int? Fps = null,
    long? Seed = null,
    double? GuidanceScale = null,
    string? SkeletonFormat = null,
    string? OutputPrefix = null);

internal sealed record ComfyUiSubmitResult(
    bool Success,
    string? PromptId,
    int? QueueNumber,
    IReadOnlyDictionary<string, string> NodeErrors,
    int? HttpStatusCode,
    ComfyUiFailureKind FailureKind,
    string Message,
    ComfyUiManualImportFallback? Fallback);

internal sealed record ComfyUiQueueItem(
    int QueueNumber,
    string PromptId,
    bool IsRunning);

internal sealed record ComfyUiQueueStatusResult(
    bool Success,
    IReadOnlyList<ComfyUiQueueItem> Running,
    IReadOnlyList<ComfyUiQueueItem> Pending,
    int? HttpStatusCode,
    ComfyUiFailureKind FailureKind,
    string Message,
    ComfyUiManualImportFallback? Fallback)
{
    public bool IsPromptRunning(string promptId) =>
        !string.IsNullOrWhiteSpace(promptId) && Running.Any(r => string.Equals(r.PromptId, promptId, StringComparison.Ordinal));

    public bool IsPromptPending(string promptId) =>
        !string.IsNullOrWhiteSpace(promptId) && Pending.Any(p => string.Equals(p.PromptId, promptId, StringComparison.Ordinal));
}

internal sealed record ComfyUiOutputArtifact(
    string NodeId,
    string Category,
    string FileName,
    string Subfolder,
    string FolderType);

internal sealed record ComfyUiHistoryResult(
    bool Success,
    string PromptId,
    bool FoundInHistory,
    bool Completed,
    string? StatusString,
    ComfyUiPromptExecutionState ExecutionState,
    IReadOnlyList<ComfyUiOutputArtifact> Outputs,
    IReadOnlyList<string> StatusMessages,
    int? HttpStatusCode,
    ComfyUiFailureKind FailureKind,
    string Message,
    ComfyUiManualImportFallback? Fallback);

internal sealed record ComfyUiInterruptResult(
    bool Success,
    bool Interrupted,
    string? TargetPromptId,
    int? HttpStatusCode,
    ComfyUiFailureKind FailureKind,
    string Message,
    ComfyUiManualImportFallback? Fallback);

internal sealed record ComfyUiExecutionPollResult(
    bool Success,
    string PromptId,
    ComfyUiPromptExecutionState ExecutionState,
    ComfyUiHistoryResult? History,
    ComfyUiQueueStatusResult? Queue,
    ComfyUiFailureKind FailureKind,
    string Message,
    ComfyUiManualImportFallback? Fallback);

/// <summary>
/// Pure <see cref="System.Text.Json.Nodes"/> ComfyUI workflow DAG parameter injector,
/// with standard helpers for TRELLIS.2, UniRig, and HY-Motion pipelines (06 T-03/T-04/T-15).
/// </summary>
internal static class ComfyUiWorkflowPatcher
{
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = false };

    public static ComfyUiWorkflowPatchResult InjectParameters(
        string workflowJson,
        IReadOnlyList<ComfyUiNodeParameterPatch> patches)
    {
        if (string.IsNullOrWhiteSpace(workflowJson))
        {
            return new ComfyUiWorkflowPatchResult(false, null, 0, Array.Empty<string>(), Array.Empty<string>(),
                Array.Empty<string>(), "workflow JSON 为空。");
        }
        ArgumentNullException.ThrowIfNull(patches);

        JsonObject root;
        try
        {
            var parsed = JsonNode.Parse(workflowJson);
            if (parsed is not JsonObject obj || obj.Count == 0)
            {
                return new ComfyUiWorkflowPatchResult(false, null, 0, Array.Empty<string>(), Array.Empty<string>(),
                    Array.Empty<string>(), "workflow JSON 根节点必须为非空节点映射对象。");
            }
            root = obj;
        }
        catch (JsonException ex)
        {
            return new ComfyUiWorkflowPatchResult(false, null, 0, Array.Empty<string>(), Array.Empty<string>(),
                Array.Empty<string>(), $"workflow JSON 解析失败：{ex.Message}");
        }

        var matchedNodes = new HashSet<string>(StringComparer.Ordinal);
        var appliedFields = new List<string>();
        var missingTargets = new List<string>();
        int appliedCount = 0;

        foreach (var patch in patches)
        {
            if (patch is null || patch.InputKeyCandidates is null || patch.InputKeyCandidates.Count == 0)
                continue;

            var targetNodeEntries = ResolveTargetNodes(root, patch);
            if (targetNodeEntries.Count == 0)
            {
                if (patch.Required)
                {
                    string desc = !string.IsNullOrWhiteSpace(patch.NodeId)
                        ? $"node:{patch.NodeId}"
                        : $"class_type~{patch.ClassTypeContains}";
                    missingTargets.Add($"{desc}.{patch.InputKeyCandidates[0]}");
                }
                continue;
            }

            foreach (var (nodeId, nodeObj) in targetNodeEntries)
            {
                if (nodeObj["inputs"] is not JsonObject inputsObj)
                {
                    inputsObj = new JsonObject();
                    nodeObj["inputs"] = inputsObj;
                }

                string chosenKey = SelectInputKey(inputsObj, patch.InputKeyCandidates);
                string effectiveNodeId = nodeId;
                JsonObject effectiveInputs = inputsObj;
                string effectiveKey = chosenKey;

                // If the input is a ComfyUI wire link like ["1", 0], follow it to the upstream parameter node
                // so we replace the upstream literal value without breaking the DAG edge.
                if (patch.FollowInputLinks && TryFollowUpstreamLink(root, inputsObj[chosenKey], patch.InputKeyCandidates,
                        out var upNodeId, out var upInputs, out var upKey))
                {
                    effectiveNodeId = upNodeId;
                    effectiveInputs = upInputs;
                    effectiveKey = upKey;
                }

                effectiveInputs[effectiveKey] = patch.Value?.DeepClone();
                matchedNodes.Add(effectiveNodeId);
                appliedFields.Add($"{effectiveNodeId}.inputs.{effectiveKey}");
                appliedCount++;
            }
        }

        if (missingTargets.Count > 0)
        {
            return new ComfyUiWorkflowPatchResult(
                Success: false,
                PatchedWorkflowJson: null,
                AppliedPatchCount: appliedCount,
                MatchedNodeIds: matchedNodes.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                AppliedFields: appliedFields,
                MissingTargets: missingTargets,
                Error: $"未匹配到必需的 workflow 节点：{string.Join("、", missingTargets)}");
        }

        return new ComfyUiWorkflowPatchResult(
            Success: true,
            PatchedWorkflowJson: root.ToJsonString(WriteOpts),
            AppliedPatchCount: appliedCount,
            MatchedNodeIds: matchedNodes.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            AppliedFields: appliedFields,
            MissingTargets: Array.Empty<string>(),
            Error: null);
    }

    public static ComfyUiWorkflowPatchResult InjectTrellis2Parameters(
        string workflowJson,
        Trellis2WorkflowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        string? classFilter = string.IsNullOrWhiteSpace(parameters.NodeId) ? "Trellis" : null;
        var patches = new List<ComfyUiNodeParameterPatch>();

        if (!string.IsNullOrWhiteSpace(parameters.InputImage))
            patches.Add(new(parameters.NodeId, classFilter, ["image", "input_image", "image_path"], JsonValue.Create(parameters.InputImage), Required: true, FollowInputLinks: true));
        if (parameters.Seed is long seed)
            patches.Add(new(parameters.NodeId, classFilter, ["seed", "noise_seed"], JsonValue.Create(seed), Required: true, FollowInputLinks: false));
        if (parameters.SparseStructureSteps is int steps)
            patches.Add(new(parameters.NodeId, classFilter, ["ss_sampling_steps", "sparse_steps", "steps"], JsonValue.Create(steps), Required: true, FollowInputLinks: false));
        if (parameters.GuidanceStrength is double cfg)
            patches.Add(new(parameters.NodeId, classFilter, ["ss_guidance_strength", "guidance_strength", "cfg"], JsonValue.Create(cfg), Required: true, FollowInputLinks: false));
        if (parameters.TextureSize is int texSize)
            patches.Add(new(parameters.NodeId, classFilter, ["texture_size", "texture_resolution"], JsonValue.Create(texSize), Required: true, FollowInputLinks: false));
        if (parameters.MeshSimplifyRatio is double simplify)
            patches.Add(new(parameters.NodeId, classFilter, ["mesh_simplify", "simplify", "simplify_ratio"], JsonValue.Create(simplify), Required: true, FollowInputLinks: false));
        if (!string.IsNullOrWhiteSpace(parameters.OutputPrefix))
            patches.Add(new(parameters.NodeId, classFilter, ["filename_prefix", "output_prefix"], JsonValue.Create(parameters.OutputPrefix), Required: true, FollowInputLinks: false));

        return InjectParameters(workflowJson, patches);
    }

    public static ComfyUiWorkflowPatchResult InjectUniRigParameters(
        string workflowJson,
        UniRigWorkflowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        string? classFilter = string.IsNullOrWhiteSpace(parameters.NodeId) ? "UniRig" : null;
        var patches = new List<ComfyUiNodeParameterPatch>();

        if (!string.IsNullOrWhiteSpace(parameters.InputMesh))
            patches.Add(new(parameters.NodeId, classFilter, ["mesh", "model_path", "input_mesh", "glb_path"], JsonValue.Create(parameters.InputMesh), Required: true, FollowInputLinks: true));
        if (!string.IsNullOrWhiteSpace(parameters.SkeletonPreset))
            patches.Add(new(parameters.NodeId, classFilter, ["skeleton_preset", "skeleton_type", "rig_preset"], JsonValue.Create(parameters.SkeletonPreset), Required: true, FollowInputLinks: false));
        if (parameters.IncludeSecondaryBones is bool secBones)
            patches.Add(new(parameters.NodeId, classFilter, ["include_secondary_bones", "secondary_bones", "hair_skirt_bones"], JsonValue.Create(secBones), Required: true, FollowInputLinks: false));
        if (parameters.MaxBoneInfluences is int maxInf)
            patches.Add(new(parameters.NodeId, classFilter, ["max_influences", "max_bone_influences"], JsonValue.Create(maxInf), Required: true, FollowInputLinks: false));
        if (parameters.Seed is long seed)
            patches.Add(new(parameters.NodeId, classFilter, ["seed"], JsonValue.Create(seed), Required: true, FollowInputLinks: false));
        if (!string.IsNullOrWhiteSpace(parameters.OutputFormat))
            patches.Add(new(parameters.NodeId, classFilter, ["output_format", "format"], JsonValue.Create(parameters.OutputFormat), Required: true, FollowInputLinks: false));
        if (!string.IsNullOrWhiteSpace(parameters.OutputPrefix))
            patches.Add(new(parameters.NodeId, classFilter, ["filename_prefix", "output_prefix"], JsonValue.Create(parameters.OutputPrefix), Required: true, FollowInputLinks: false));

        return InjectParameters(workflowJson, patches);
    }

    public static ComfyUiWorkflowPatchResult InjectHyMotionParameters(
        string workflowJson,
        HyMotionWorkflowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        string? classFilter = string.IsNullOrWhiteSpace(parameters.NodeId) ? "HYMotion" : null;
        var patches = new List<ComfyUiNodeParameterPatch>();

        if (!string.IsNullOrWhiteSpace(parameters.MotionPrompt))
            patches.Add(new(parameters.NodeId, classFilter, ["prompt", "text", "motion_prompt"], JsonValue.Create(parameters.MotionPrompt), Required: true, FollowInputLinks: true));
        if (parameters.DurationSec is double dur)
            patches.Add(new(parameters.NodeId, classFilter, ["duration_sec", "duration", "length_sec"], JsonValue.Create(dur), Required: true, FollowInputLinks: false));
        if (parameters.Fps is int fps)
            patches.Add(new(parameters.NodeId, classFilter, ["fps", "frame_rate"], JsonValue.Create(fps), Required: true, FollowInputLinks: false));
        if (parameters.Seed is long seed)
            patches.Add(new(parameters.NodeId, classFilter, ["seed"], JsonValue.Create(seed), Required: true, FollowInputLinks: false));
        if (parameters.GuidanceScale is double cfg)
            patches.Add(new(parameters.NodeId, classFilter, ["guidance_scale", "cfg"], JsonValue.Create(cfg), Required: true, FollowInputLinks: false));
        if (!string.IsNullOrWhiteSpace(parameters.SkeletonFormat))
            patches.Add(new(parameters.NodeId, classFilter, ["skeleton_format", "target_skeleton", "output_format"], JsonValue.Create(parameters.SkeletonFormat), Required: true, FollowInputLinks: false));
        if (!string.IsNullOrWhiteSpace(parameters.OutputPrefix))
            patches.Add(new(parameters.NodeId, classFilter, ["filename_prefix", "output_prefix"], JsonValue.Create(parameters.OutputPrefix), Required: true, FollowInputLinks: false));

        return InjectParameters(workflowJson, patches);
    }

    private static List<(string NodeId, JsonObject NodeObj)> ResolveTargetNodes(JsonObject root, ComfyUiNodeParameterPatch patch)
    {
        var matches = new List<(string, JsonObject)>();
        if (!string.IsNullOrWhiteSpace(patch.NodeId))
        {
            if (root[patch.NodeId] is JsonObject nodeObj)
                matches.Add((patch.NodeId, nodeObj));
            return matches;
        }

        if (string.IsNullOrWhiteSpace(patch.ClassTypeContains))
            return matches;

        string needle = NormalizeClassMatch(patch.ClassTypeContains);
        foreach (var kv in root)
        {
            if (kv.Value is not JsonObject nodeObj) continue;
            string? classType = nodeObj["class_type"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(classType)) continue;
            if (NormalizeClassMatch(classType).Contains(needle, StringComparison.OrdinalIgnoreCase))
                matches.Add((kv.Key, nodeObj));
        }
        return matches;
    }

    private static string NormalizeClassMatch(string value) =>
        value.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

    private static string SelectInputKey(JsonObject inputs, IReadOnlyList<string> candidates)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            if (inputs.ContainsKey(candidates[i]))
                return candidates[i];
        }
        return candidates[0];
    }

    private static bool TryFollowUpstreamLink(
        JsonObject root,
        JsonNode? currentVal,
        IReadOnlyList<string> candidates,
        out string upstreamNodeId,
        out JsonObject upstreamInputs,
        out string upstreamKey)
    {
        upstreamNodeId = string.Empty;
        upstreamInputs = null!;
        upstreamKey = string.Empty;

        if (currentVal is not JsonArray arr || arr.Count != 2)
            return false;

        string? linkedId = arr[0]?.ToString();
        if (string.IsNullOrWhiteSpace(linkedId) || root[linkedId] is not JsonObject upNode)
            return false;
        if (upNode["inputs"] is not JsonObject upInputs)
            return false;

        for (int i = 0; i < candidates.Count; i++)
        {
            if (upInputs.ContainsKey(candidates[i]))
            {
                upstreamNodeId = linkedId;
                upstreamInputs = upInputs;
                upstreamKey = candidates[i];
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// Zero-NuGet pure <see cref="HttpClient"/> headless ComfyUI DAG engine client (06 T-15).
/// Default disabled with zero background probing; enforces loopback-only endpoints unless
/// <see cref="ComfyUiClientOptions.AllowRemoteEndpoint"/> is explicitly enabled; degrades
/// gracefully to manual import reports when disabled, unauthorized, or unreachable.
/// </summary>
internal sealed class ComfyUiDagClient : IDisposable
{
    private readonly ComfyUiClientOptions _options;
    private readonly HttpMessageHandler? _customHandler;
    private readonly object _sync = new();
    private HttpClient? _httpClient;
    private bool _disposed;
    private int _totalRequestsSent;

    public ComfyUiClientOptions Options => _options;
    public int TotalHttpRequestsSent => Volatile.Read(ref _totalRequestsSent);

    public ComfyUiDagClient(ComfyUiClientOptions? options = null, HttpMessageHandler? customHandler = null)
    {
        _options = options ?? ComfyUiClientOptions.DisabledDefault;
        _customHandler = customHandler;
        // Intentionally zero network initialization or port scanning in constructor.
    }

    public static bool ValidateEndpoint(
        ComfyUiClientOptions options,
        out Uri? normalizedBaseUri,
        out bool isLoopback,
        out ComfyUiFailureKind failureKind,
        out string message)
    {
        ArgumentNullException.ThrowIfNull(options);
        normalizedBaseUri = null;
        isLoopback = false;
        failureKind = ComfyUiFailureKind.None;
        message = string.Empty;

        if (!options.Enabled)
        {
            failureKind = ComfyUiFailureKind.ClientDisabled;
            message = "ComfyUI 无头 DAG 客户端默认关闭，未发起任何网络连接或端口扫描。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.EndpointUrl))
        {
            failureKind = ComfyUiFailureKind.InvalidEndpoint;
            message = "已启用 ComfyUI 客户端，但未提供授权地址 EndpointUrl。";
            return false;
        }

        if (!Uri.TryCreate(options.EndpointUrl.Trim(), UriKind.Absolute, out var uri))
        {
            failureKind = ComfyUiFailureKind.InvalidEndpoint;
            message = $"ComfyUI 地址格式无效：{options.EndpointUrl}";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            failureKind = ComfyUiFailureKind.InvalidEndpoint;
            message = $"ComfyUI 地址仅允许 http 或 https 协议：{uri.Scheme}";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            failureKind = ComfyUiFailureKind.InvalidEndpoint;
            message = "禁止在 ComfyUI 地址 URL 中内嵌凭据信息。";
            return false;
        }

        isLoopback = IsLoopbackHost(uri.Host);
        if (!isLoopback && !options.AllowRemoteEndpoint)
        {
            failureKind = ComfyUiFailureKind.RemoteEndpointNotAuthorized;
            message = $"拒绝连接非回环远端 ComfyUI 地址（{uri.Host}）；远端地址必须显式启用 allowRemoteEndpoint: true。";
            return false;
        }

        string baseText = uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
        normalizedBaseUri = new Uri(baseText + "/", UriKind.Absolute);
        return true;
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        string trimmed = host.Trim().Trim('[', ']');
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }

    public async Task<ComfyUiSubmitResult> SubmitWorkflowAsync(
        string workflowJson,
        string? clientIdOverride = null,
        CancellationToken ct = default)
    {
        if (!ValidateEndpoint(_options, out var baseUri, out var isLoopback, out var failKind, out var errMsg) || baseUri is null)
        {
            return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), null, failKind, errMsg,
                ComfyUiManualImportFallback.Create(failKind, errMsg));
        }

        if (string.IsNullOrWhiteSpace(workflowJson))
        {
            const string emptyErr = "提交失败：workflow JSON 为空。";
            return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), null,
                ComfyUiFailureKind.InvalidWorkflowJson, emptyErr,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.InvalidWorkflowJson, emptyErr));
        }

        JsonNode? workflowNode;
        try
        {
            workflowNode = JsonNode.Parse(workflowJson);
            if (workflowNode is not JsonObject obj || obj.Count == 0)
            {
                const string badObj = "提交失败：workflow JSON 必须为非空对象。";
                return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), null,
                    ComfyUiFailureKind.InvalidWorkflowJson, badObj,
                    ComfyUiManualImportFallback.Create(ComfyUiFailureKind.InvalidWorkflowJson, badObj));
            }
        }
        catch (JsonException ex)
        {
            string parseErr = $"提交失败：workflow JSON 语法错误：{ex.Message}";
            return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), null,
                ComfyUiFailureKind.InvalidWorkflowJson, parseErr,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.InvalidWorkflowJson, parseErr));
        }

        var envelope = new JsonObject
        {
            ["prompt"] = workflowNode,
            ["client_id"] = string.IsNullOrWhiteSpace(clientIdOverride) ? _options.EffectiveClientId : clientIdOverride.Trim()
        };

        var uri = new Uri(baseUri, "prompt");
        using var content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json");
        var http = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, uri) { Content = content }, isLoopback, ct).ConfigureAwait(false);
        if (!http.Success)
        {
            return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), http.StatusCode,
                http.FailureKind, http.Message, ComfyUiManualImportFallback.Create(http.FailureKind, http.Message));
        }

        try
        {
            using var doc = JsonDocument.Parse(http.Body);
            var root = doc.RootElement;
            string? promptId = root.TryGetProperty("prompt_id", out var pidEl) && pidEl.ValueKind == JsonValueKind.String
                ? pidEl.GetString()
                : null;
            int? queueNum = root.TryGetProperty("number", out var numEl) && numEl.ValueKind == JsonValueKind.Number && numEl.TryGetInt32(out var n)
                ? n
                : null;

            var nodeErrors = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("node_errors", out var neEl) && neEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in neEl.EnumerateObject())
                    nodeErrors[prop.Name] = prop.Value.GetRawText();
            }

            if (nodeErrors.Count > 0)
            {
                string neMsg = $"ComfyUI 节点参数校验失败（{nodeErrors.Count} 个节点报错）。";
                return new ComfyUiSubmitResult(false, promptId, queueNum, nodeErrors, http.StatusCode,
                    ComfyUiFailureKind.NodeValidationError, neMsg,
                    ComfyUiManualImportFallback.Create(ComfyUiFailureKind.NodeValidationError, neMsg));
            }

            if (string.IsNullOrWhiteSpace(promptId))
            {
                const string noPid = "ComfyUI /prompt 响应缺少 prompt_id。";
                return new ComfyUiSubmitResult(false, null, queueNum, nodeErrors, http.StatusCode,
                    ComfyUiFailureKind.HttpError, noPid,
                    ComfyUiManualImportFallback.Create(ComfyUiFailureKind.HttpError, noPid));
            }

            return new ComfyUiSubmitResult(true, promptId, queueNum, nodeErrors, http.StatusCode,
                ComfyUiFailureKind.None, $"已提交 ComfyUI 任务 {promptId}。", null);
        }
        catch (JsonException ex)
        {
            string badResp = $"解析 ComfyUI /prompt 响应失败：{ex.Message}";
            return new ComfyUiSubmitResult(false, null, null, new Dictionary<string, string>(), http.StatusCode,
                ComfyUiFailureKind.HttpError, badResp,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.HttpError, badResp));
        }
    }

    public async Task<ComfyUiQueueStatusResult> GetQueueStatusAsync(CancellationToken ct = default)
    {
        if (!ValidateEndpoint(_options, out var baseUri, out var isLoopback, out var failKind, out var errMsg) || baseUri is null)
        {
            return new ComfyUiQueueStatusResult(false, Array.Empty<ComfyUiQueueItem>(), Array.Empty<ComfyUiQueueItem>(),
                null, failKind, errMsg, ComfyUiManualImportFallback.Create(failKind, errMsg));
        }

        var uri = new Uri(baseUri, "queue");
        var http = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, uri), isLoopback, ct).ConfigureAwait(false);
        if (!http.Success)
        {
            return new ComfyUiQueueStatusResult(false, Array.Empty<ComfyUiQueueItem>(), Array.Empty<ComfyUiQueueItem>(),
                http.StatusCode, http.FailureKind, http.Message, ComfyUiManualImportFallback.Create(http.FailureKind, http.Message));
        }

        try
        {
            using var doc = JsonDocument.Parse(http.Body);
            var root = doc.RootElement;
            var running = ParseQueueArray(root, "queue_running", isRunning: true);
            var pending = ParseQueueArray(root, "queue_pending", isRunning: false);
            return new ComfyUiQueueStatusResult(true, running, pending, http.StatusCode,
                ComfyUiFailureKind.None, $"队列状态：运行中 {running.Count}，排队中 {pending.Count}。", null);
        }
        catch (JsonException ex)
        {
            string parseErr = $"解析 ComfyUI /queue 响应失败：{ex.Message}";
            return new ComfyUiQueueStatusResult(false, Array.Empty<ComfyUiQueueItem>(), Array.Empty<ComfyUiQueueItem>(),
                http.StatusCode, ComfyUiFailureKind.HttpError, parseErr,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.HttpError, parseErr));
        }
    }

    public async Task<ComfyUiHistoryResult> GetPromptHistoryAsync(string promptId, CancellationToken ct = default)
    {
        if (!ValidateEndpoint(_options, out var baseUri, out var isLoopback, out var failKind, out var errMsg) || baseUri is null)
        {
            return new ComfyUiHistoryResult(false, promptId ?? string.Empty, false, false, null,
                ComfyUiPromptExecutionState.Unknown, Array.Empty<ComfyUiOutputArtifact>(), Array.Empty<string>(),
                null, failKind, errMsg, ComfyUiManualImportFallback.Create(failKind, errMsg));
        }

        if (!IsSafePromptId(promptId))
        {
            const string badId = "promptId 无效或包含非法路径字符。";
            return new ComfyUiHistoryResult(false, promptId ?? string.Empty, false, false, null,
                ComfyUiPromptExecutionState.Unknown, Array.Empty<ComfyUiOutputArtifact>(), Array.Empty<string>(),
                null, ComfyUiFailureKind.InvalidPromptId, badId,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.InvalidPromptId, badId));
        }

        string cleanId = promptId.Trim();
        var uri = new Uri(baseUri, $"history/{Uri.EscapeDataString(cleanId)}");
        var http = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, uri), isLoopback, ct).ConfigureAwait(false);
        if (!http.Success)
        {
            return new ComfyUiHistoryResult(false, cleanId, false, false, null,
                ComfyUiPromptExecutionState.Unknown, Array.Empty<ComfyUiOutputArtifact>(), Array.Empty<string>(),
                http.StatusCode, http.FailureKind, http.Message, ComfyUiManualImportFallback.Create(http.FailureKind, http.Message));
        }

        try
        {
            using var doc = JsonDocument.Parse(http.Body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(cleanId, out var entry) || entry.ValueKind != JsonValueKind.Object)
            {
                return new ComfyUiHistoryResult(true, cleanId, FoundInHistory: false, Completed: false, StatusString: null,
                    ExecutionState: ComfyUiPromptExecutionState.Unknown, Outputs: Array.Empty<ComfyUiOutputArtifact>(),
                    StatusMessages: Array.Empty<string>(), HttpStatusCode: http.StatusCode, FailureKind: ComfyUiFailureKind.None,
                    Message: "历史记录中尚未生成该任务结果（可能仍在排队或执行中）。", Fallback: null);
            }

            bool completed = false;
            string? statusStr = null;
            var messages = new List<string>();
            if (entry.TryGetProperty("status", out var stEl) && stEl.ValueKind == JsonValueKind.Object)
            {
                if (stEl.TryGetProperty("completed", out var compEl) && compEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    completed = compEl.GetBoolean();
                if (stEl.TryGetProperty("status_str", out var ssEl) && ssEl.ValueKind == JsonValueKind.String)
                    statusStr = ssEl.GetString();
                if (stEl.TryGetProperty("messages", out var msgEl) && msgEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in msgEl.EnumerateArray())
                        messages.Add(m.GetRawText());
                }
            }

            var outputs = ParseOutputs(entry);
            ComfyUiPromptExecutionState execState = ResolveHistoryState(completed, statusStr, messages);

            return new ComfyUiHistoryResult(true, cleanId, FoundInHistory: true, Completed: completed, StatusString: statusStr,
                ExecutionState: execState, Outputs: outputs, StatusMessages: messages, HttpStatusCode: http.StatusCode,
                FailureKind: ComfyUiFailureKind.None, Message: $"已读取任务 {cleanId} 历史状态：{execState}。", Fallback: null);
        }
        catch (JsonException ex)
        {
            string parseErr = $"解析 ComfyUI /history 响应失败：{ex.Message}";
            return new ComfyUiHistoryResult(false, cleanId, false, false, null,
                ComfyUiPromptExecutionState.Unknown, Array.Empty<ComfyUiOutputArtifact>(), Array.Empty<string>(),
                http.StatusCode, ComfyUiFailureKind.HttpError, parseErr,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.HttpError, parseErr));
        }
    }

    public async Task<ComfyUiInterruptResult> InterruptAsync(string? promptId = null, CancellationToken ct = default)
    {
        if (!ValidateEndpoint(_options, out var baseUri, out var isLoopback, out var failKind, out var errMsg) || baseUri is null)
        {
            return new ComfyUiInterruptResult(false, false, promptId, null, failKind, errMsg,
                ComfyUiManualImportFallback.Create(failKind, errMsg));
        }

        if (!string.IsNullOrWhiteSpace(promptId) && !IsSafePromptId(promptId))
        {
            const string badId = "取消任务的 promptId 无效。";
            return new ComfyUiInterruptResult(false, false, promptId, null, ComfyUiFailureKind.InvalidPromptId, badId,
                ComfyUiManualImportFallback.Create(ComfyUiFailureKind.InvalidPromptId, badId));
        }

        var uri = new Uri(baseUri, "interrupt");
        string bodyJson = string.IsNullOrWhiteSpace(promptId)
            ? "{}"
            : JsonSerializer.Serialize(new { prompt_id = promptId.Trim() });

        using var content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
        var http = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, uri) { Content = content }, isLoopback, ct).ConfigureAwait(false);
        if (!http.Success)
        {
            return new ComfyUiInterruptResult(false, false, promptId, http.StatusCode, http.FailureKind, http.Message,
                ComfyUiManualImportFallback.Create(http.FailureKind, http.Message));
        }

        return new ComfyUiInterruptResult(true, Interrupted: true, TargetPromptId: promptId?.Trim(),
            HttpStatusCode: http.StatusCode, FailureKind: ComfyUiFailureKind.None,
            Message: string.IsNullOrWhiteSpace(promptId) ? "已向 ComfyUI 发送全局中断指令。" : $"已向 ComfyUI 发送任务 {promptId.Trim()} 中断指令。",
            Fallback: null);
    }

    public async Task<ComfyUiExecutionPollResult> QueryExecutionStatusAsync(string promptId, CancellationToken ct = default)
    {
        var history = await GetPromptHistoryAsync(promptId, ct).ConfigureAwait(false);
        if (!history.Success)
        {
            return new ComfyUiExecutionPollResult(false, promptId ?? string.Empty, ComfyUiPromptExecutionState.Unknown,
                history, null, history.FailureKind, history.Message, history.Fallback);
        }

        if (history.FoundInHistory && history.ExecutionState is ComfyUiPromptExecutionState.Completed
            or ComfyUiPromptExecutionState.Error or ComfyUiPromptExecutionState.Interrupted)
        {
            return new ComfyUiExecutionPollResult(true, history.PromptId, history.ExecutionState,
                history, null, ComfyUiFailureKind.None, history.Message, null);
        }

        var queue = await GetQueueStatusAsync(ct).ConfigureAwait(false);
        if (!queue.Success)
        {
            return new ComfyUiExecutionPollResult(false, history.PromptId, ComfyUiPromptExecutionState.Unknown,
                history, queue, queue.FailureKind, queue.Message, queue.Fallback);
        }

        ComfyUiPromptExecutionState state = queue.IsPromptRunning(history.PromptId)
            ? ComfyUiPromptExecutionState.Running
            : (queue.IsPromptPending(history.PromptId) ? ComfyUiPromptExecutionState.Queued : ComfyUiPromptExecutionState.Unknown);

        return new ComfyUiExecutionPollResult(true, history.PromptId, state, history, queue,
            ComfyUiFailureKind.None, $"任务 {history.PromptId} 当前状态：{state}。", null);
    }

    private async Task<HttpTransportResult> SendAsync(Func<HttpRequestMessage> buildRequest, bool isLoopback, CancellationToken ct)
    {
        var client = GetOrCreateHttpClient(isLoopback);
        using var req = buildRequest();
        if (_options.ExtraHeaders is not null)
        {
            foreach (var kv in _options.ExtraHeaders)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
        }

        Interlocked.Increment(ref _totalRequestsSent);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.EffectiveTimeout);

        try
        {
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            int statusCode = (int)resp.StatusCode;

            if (!resp.IsSuccessStatusCode)
            {
                string snippet = body.Length > 240 ? body[..240] : body;
                return new HttpTransportResult(false, statusCode, body, ComfyUiFailureKind.HttpError,
                    $"ComfyUI 返回 HTTP {statusCode}：{snippet}");
            }

            return new HttpTransportResult(true, statusCode, body, ComfyUiFailureKind.None, string.Empty);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new HttpTransportResult(false, null, string.Empty, ComfyUiFailureKind.Cancelled, "调用方已取消 ComfyUI 请求。");
        }
        catch (OperationCanceledException)
        {
            return new HttpTransportResult(false, null, string.Empty, ComfyUiFailureKind.Timeout,
                $"连接 ComfyUI 超时（>{_options.EffectiveTimeout.TotalSeconds:F1}s），已降级为手工导入。");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException)
        {
            return new HttpTransportResult(false, null, string.Empty, ComfyUiFailureKind.EndpointUnreachable,
                $"无法连接 ComfyUI 服务（{ex.Message}），已降级为手工导入。");
        }
    }

    private HttpClient GetOrCreateHttpClient(bool isLoopback)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_httpClient is not null) return _httpClient;

            HttpMessageHandler handler = _customHandler ?? new SocketsHttpHandler
            {
                UseProxy = !isLoopback,
                ConnectTimeout = _options.EffectiveTimeout < TimeSpan.FromSeconds(5)
                    ? _options.EffectiveTimeout
                    : TimeSpan.FromSeconds(5),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            _httpClient = new HttpClient(handler, disposeHandler: _customHandler is null)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            return _httpClient;
        }
    }

    private static IReadOnlyList<ComfyUiQueueItem> ParseQueueArray(JsonElement root, string propertyName, bool isRunning)
    {
        if (!root.TryGetProperty(propertyName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<ComfyUiQueueItem>();

        var list = new List<ComfyUiQueueItem>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array) continue;
            int idx = 0;
            int number = 0;
            string? promptId = null;
            foreach (var elem in item.EnumerateArray())
            {
                if (idx == 0 && elem.ValueKind == JsonValueKind.Number && elem.TryGetInt32(out var n))
                    number = n;
                else if (idx == 1 && elem.ValueKind == JsonValueKind.String)
                    promptId = elem.GetString();
                idx++;
                if (idx >= 2) break;
            }
            if (!string.IsNullOrWhiteSpace(promptId))
                list.Add(new ComfyUiQueueItem(number, promptId, isRunning));
        }
        return list;
    }

    private static IReadOnlyList<ComfyUiOutputArtifact> ParseOutputs(JsonElement historyEntry)
    {
        if (!historyEntry.TryGetProperty("outputs", out var outputsEl) || outputsEl.ValueKind != JsonValueKind.Object)
            return Array.Empty<ComfyUiOutputArtifact>();

        var list = new List<ComfyUiOutputArtifact>();
        foreach (var nodeProp in outputsEl.EnumerateObject())
        {
            if (nodeProp.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var catProp in nodeProp.Value.EnumerateObject())
            {
                if (catProp.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var art in catProp.Value.EnumerateArray())
                {
                    if (art.ValueKind != JsonValueKind.Object) continue;
                    string? filename = art.TryGetProperty("filename", out var fnEl) && fnEl.ValueKind == JsonValueKind.String
                        ? fnEl.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(filename)) continue;
                    string subfolder = art.TryGetProperty("subfolder", out var sfEl) && sfEl.ValueKind == JsonValueKind.String
                        ? sfEl.GetString() ?? string.Empty
                        : string.Empty;
                    string folderType = art.TryGetProperty("type", out var tpEl) && tpEl.ValueKind == JsonValueKind.String
                        ? tpEl.GetString() ?? "output"
                        : "output";
                    list.Add(new ComfyUiOutputArtifact(nodeProp.Name, catProp.Name, filename, subfolder, folderType));
                }
            }
        }
        return list;
    }

    private static ComfyUiPromptExecutionState ResolveHistoryState(bool completed, string? statusStr, List<string> messages)
    {
        if (messages.Any(m => m.Contains("execution_interrupted", StringComparison.OrdinalIgnoreCase))
            || string.Equals(statusStr, "interrupted", StringComparison.OrdinalIgnoreCase))
        {
            return ComfyUiPromptExecutionState.Interrupted;
        }
        if (string.Equals(statusStr, "error", StringComparison.OrdinalIgnoreCase))
            return ComfyUiPromptExecutionState.Error;
        if (completed || string.Equals(statusStr, "success", StringComparison.OrdinalIgnoreCase))
            return ComfyUiPromptExecutionState.Completed;
        return ComfyUiPromptExecutionState.Running;
    }

    private static bool IsSafePromptId(string? promptId)
    {
        if (string.IsNullOrWhiteSpace(promptId)) return false;
        string s = promptId.Trim();
        if (s.Length > 128) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '\\' or '?' or '#' or '&' or '%')
                return false;
        }
        return !s.Contains("..", StringComparison.Ordinal);
    }

    public void Dispose()
    {
        HttpClient? toDispose;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = _httpClient;
            _httpClient = null;
        }
        toDispose?.Dispose();
    }

    private readonly record struct HttpTransportResult(
        bool Success,
        int? StatusCode,
        string Body,
        ComfyUiFailureKind FailureKind,
        string Message);
}
