using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FtcSwitcher.True3D;

namespace FtcSwitcher.Voice;

internal enum VoicePipelineTier
{
    TextOnly = 0,
    SerialStreaming = 1,
    FullDuplexLocal = 2
}

/// <summary>
/// Full-duplex dual-stream local models for home RTX 5070 Ti 16GB class GPUs (00 §6, T-06).
/// </summary>
internal enum VoiceDuplexModelKind
{
    None = 0,
    MiniCpmOQuantized = 1,
    PersonaPlex7B = 2
}

/// <summary>
/// Serial streaming / offline TTS engines for office GT 730 / iGPU / no-dGPU machines (00 §6, P-09).
/// </summary>
internal enum VoiceTtsEngineKind
{
    None = 0,
    EdgeTts = 1,
    FishSpeech = 2,
    CosyVoice = 3,
    KokoroOffline = 4
}

internal enum VoiceAsrEngineKind
{
    None = 0,
    LocalWhisper = 1,
    UserConfiguredCloud = 2,
    SystemSpeech = 3
}

internal enum VoiceBillingClass
{
    FreeLocal = 0,
    FreeService = 1,
    PaidCloud = 2
}

internal enum VoiceDuplexEventKind
{
    TranscriptDelta = 0,
    ReplyTextDelta = 1,
    ReplyAudioChunk = 2,
    BargeInAcknowledged = 3,
    Backchannel = 4,
    TurnCompleted = 5,
    Error = 6
}

internal sealed record VoiceAudioChunk(
    ReadOnlyMemory<byte> PcmBytes,
    int SampleRateHz,
    int Channels,
    long TimestampUs,
    bool IsFinal = false);

internal sealed record VoiceAsrResult(
    bool Success,
    string Transcript,
    bool IsFinal,
    double Confidence,
    string? Language = null,
    string? Error = null);

internal sealed record VoiceTtsRequest(
    string Text,
    string? VoiceId = null,
    float Speed = 1.0f,
    string? Language = null);

internal sealed record VoiceTtsChunk(
    ReadOnlyMemory<byte> AudioBytes,
    int SampleRateHz,
    string? SubtitleSegment = null,
    long TimestampUs = 0,
    bool IsFinal = false);

internal sealed record VoiceDuplexTurnEvent(
    VoiceDuplexEventKind Kind,
    ReadOnlyMemory<byte> AudioBytes,
    string? TranscriptDelta = null,
    string? ReplyTextDelta = null,
    long TimestampUs = 0,
    bool IsFinal = false,
    string? Error = null);

internal sealed record VoiceProviderCapabilities(
    string ProviderId,
    string DisplayName,
    bool IsLocal,
    VoiceBillingClass BillingClass,
    bool SupportsStreaming,
    bool SupportsBargeIn,
    int RequiredVramMiB,
    bool IsReady);

/// <summary>
/// Full-duplex simultaneous listen/speak provider contract (e.g. local sidecar MiniCPM-o 8-9B quantized / PersonaPlex 7B).
/// </summary>
internal interface IVoiceDuplexProvider
{
    VoiceDuplexModelKind ModelKind { get; }
    VoiceProviderCapabilities Capabilities { get; }
    Task<bool> CheckHealthAsync(CancellationToken ct = default);
    Task StartSessionAsync(string sessionId, CancellationToken ct = default);
    Task SendAudioChunkAsync(string sessionId, VoiceAudioChunk chunk, CancellationToken ct = default);
    Task InterruptAsync(string sessionId, CancellationToken ct = default);
    IAsyncEnumerable<VoiceDuplexTurnEvent> ReceiveEventsAsync(string sessionId, CancellationToken ct = default);
    Task StopSessionAsync(string sessionId, CancellationToken ct = default);
}

/// <summary>
/// Serial streaming/turn-based ASR provider contract.
/// </summary>
internal interface IAsrProvider
{
    VoiceAsrEngineKind EngineKind { get; }
    VoiceProviderCapabilities Capabilities { get; }
    Task<VoiceAsrResult> TranscribeAsync(
        ReadOnlyMemory<byte> pcmBytes,
        int sampleRateHz,
        string? language = null,
        CancellationToken ct = default);
}

/// <summary>
/// Serial streaming TTS provider contract (e.g. Edge TTS / Fish / CosyVoice / offline Kokoro).
/// </summary>
internal interface ITtsProvider
{
    VoiceTtsEngineKind EngineKind { get; }
    VoiceProviderCapabilities Capabilities { get; }
    IAsyncEnumerable<VoiceTtsChunk> SynthesizeStreamAsync(VoiceTtsRequest request, CancellationToken ct = default);
}

// =========================================================================
// VoiceBackendSelector — Two-machine tiered selection without silent paid cloud
// =========================================================================

internal sealed record VoiceHardwareProfile(
    string GpuDescription,
    ulong DedicatedVramBytes,
    bool IsSoftwareAdapter,
    bool IsNetworkAvailable)
{
    public ulong DedicatedVramMiB => DedicatedVramBytes / (1024UL * 1024UL);

    public static VoiceHardwareProfile FromDxgiAdapter(DxgiAdapterInfo adapter, bool isNetworkAvailable) =>
        new(adapter.Description ?? string.Empty, adapter.DedicatedVideoMemory, adapter.IsSoftware, isNetworkAvailable);
}

internal sealed record VoiceModelCandidate(
    string ModelId,
    string DisplayName,
    bool IsLocal,
    VoiceBillingClass BillingClass,
    bool IsReady,
    bool RequiresNetwork,
    VoiceDuplexModelKind DuplexKind = VoiceDuplexModelKind.None,
    VoiceTtsEngineKind TtsKind = VoiceTtsEngineKind.None,
    VoiceAsrEngineKind AsrKind = VoiceAsrEngineKind.None,
    ulong MinimumVramMiB = 0,
    bool IsUserExplicitlyAuthorized = false);

internal sealed record VoiceModelInventory(
    IReadOnlyList<VoiceModelCandidate>? DuplexModels = null,
    IReadOnlyList<VoiceModelCandidate>? AsrModels = null,
    IReadOnlyList<VoiceModelCandidate>? TtsModels = null,
    bool AllowUserAuthorizedPaidCloud = false,
    bool RequireAsrForSerial = false)
{
    public static VoiceModelInventory Empty { get; } = new();
}

internal sealed record VoiceBackendSelection(
    VoicePipelineTier Tier,
    VoiceModelCandidate? SelectedDuplex,
    VoiceModelCandidate? SelectedAsr,
    VoiceModelCandidate? SelectedTts,
    VoiceInputMode RecommendedInputMode,
    bool UseTextFallback,
    bool UsedPaidCloud,
    string ReasonCode,
    string Reason,
    IReadOnlyList<string> SkippedReasons);

/// <summary>
/// Selects the voice backend tier from GPU VRAM and deployed local/authorized models (00 §6, T-06, P-09):
/// - Dedicated hardware VRAM &gt;= 12 GiB (e.g. RTX 5070 Ti 16GB) + ready local duplex model -&gt; FullDuplexLocal.
/// - Lower VRAM / GT 730 / no dGPU / software -&gt; SerialStreaming (Edge TTS / Fish / CosyVoice / offline Kokoro).
/// - Missing models -&gt; strictly TextOnly fallback; NEVER silently switches to a paid cloud endpoint.
/// </summary>
internal static class VoiceBackendSelector
{
    public const ulong FullDuplexMinVramMiB = 12UL * 1024UL;

    public static VoiceBackendSelection Select(VoiceHardwareProfile? hardware, VoiceModelInventory? inventory)
    {
        var hw = hardware ?? new VoiceHardwareProfile("Unknown", 0, IsSoftwareAdapter: true, IsNetworkAvailable: false);
        var inv = inventory ?? VoiceModelInventory.Empty;
        var skipped = new List<string>();

        // 1. Home-class GPU (>= 12 GiB VRAM, non-software) + ready local full-duplex model
        if (!hw.IsSoftwareAdapter && hw.DedicatedVramMiB >= FullDuplexMinVramMiB && inv.DuplexModels is { Count: > 0 })
        {
            VoiceModelCandidate? bestDuplex = null;
            int bestRank = int.MaxValue;
            foreach (var candidate in inv.DuplexModels)
            {
                if (!candidate.IsLocal || candidate.BillingClass != VoiceBillingClass.FreeLocal)
                {
                    skipped.Add($"{candidate.ModelId}: duplex_requires_local_free_model");
                    continue;
                }
                if (!candidate.IsReady)
                {
                    skipped.Add($"{candidate.ModelId}: model_not_ready");
                    continue;
                }
                ulong reqVram = Math.Max(FullDuplexMinVramMiB, candidate.MinimumVramMiB);
                if (hw.DedicatedVramMiB < reqVram)
                {
                    skipped.Add($"{candidate.ModelId}: insufficient_vram({hw.DedicatedVramMiB}<{reqVram}MiB)");
                    continue;
                }

                int rank = candidate.DuplexKind switch
                {
                    VoiceDuplexModelKind.MiniCpmOQuantized => 0,
                    VoiceDuplexModelKind.PersonaPlex7B => 1,
                    _ => 2
                };
                if (rank < bestRank)
                {
                    bestRank = rank;
                    bestDuplex = candidate;
                }
            }

            if (bestDuplex is not null)
            {
                return new VoiceBackendSelection(
                    Tier: VoicePipelineTier.FullDuplexLocal,
                    SelectedDuplex: bestDuplex,
                    SelectedAsr: null,
                    SelectedTts: null,
                    RecommendedInputMode: VoiceInputMode.PushToTalk,
                    UseTextFallback: false,
                    UsedPaidCloud: false,
                    ReasonCode: "selected_full_duplex_local",
                    Reason: $"检测到 {hw.DedicatedVramMiB} MiB 独立显存且本地全双工模型 {bestDuplex.DisplayName} 已就绪，启用本地全双工双流语音（默认按键说话）。",
                    SkippedReasons: skipped);
            }
        }
        else if (inv.DuplexModels is { Count: > 0 })
        {
            skipped.Add($"duplex_tier: insufficient_gpu_or_vram({hw.DedicatedVramMiB}MiB, software={hw.IsSoftwareAdapter})");
        }

        // 2. Serial streaming (GT 730 / iGPU / no dGPU, or high-VRAM machine whose duplex model is missing)
        var bestTts = PickSerialCandidate(inv.TtsModels, hw, inv.AllowUserAuthorizedPaidCloud, skipped, "tts");
        var bestAsr = PickSerialCandidate(inv.AsrModels, hw, inv.AllowUserAuthorizedPaidCloud, skipped, "asr");

        if (bestTts is not null && (!inv.RequireAsrForSerial || bestAsr is not null))
        {
            bool usedPaid = bestTts.BillingClass == VoiceBillingClass.PaidCloud
                || bestAsr?.BillingClass == VoiceBillingClass.PaidCloud;
            string asrLabel = bestAsr is null ? "文字输入/无 ASR" : bestAsr.DisplayName;
            return new VoiceBackendSelection(
                Tier: VoicePipelineTier.SerialStreaming,
                SelectedDuplex: null,
                SelectedAsr: bestAsr,
                SelectedTts: bestTts,
                RecommendedInputMode: VoiceInputMode.PushToTalk,
                UseTextFallback: false,
                UsedPaidCloud: usedPaid,
                ReasonCode: usedPaid ? "selected_serial_user_authorized_cloud" : "selected_serial_streaming",
                Reason: $"选择串行流式语音（TTS={bestTts.DisplayName}，ASR={asrLabel}）。",
                SkippedReasons: skipped);
        }

        // 3. Strictly fall back to text — NEVER silently route to paid cloud
        return new VoiceBackendSelection(
            Tier: VoicePipelineTier.TextOnly,
            SelectedDuplex: null,
            SelectedAsr: null,
            SelectedTts: null,
            RecommendedInputMode: VoiceInputMode.PushToTalk,
            UseTextFallback: true,
            UsedPaidCloud: false,
            ReasonCode: "fallback_text_models_missing",
            Reason: "未找到可用的本地或免费语音模型，已退回文字入口与字幕输出，绝不静默切换至收费云接口。",
            SkippedReasons: skipped);
    }

    private static VoiceModelCandidate? PickSerialCandidate(
        IReadOnlyList<VoiceModelCandidate>? candidates,
        VoiceHardwareProfile hw,
        bool allowAuthorizedPaidCloud,
        List<string> skipped,
        string role)
    {
        if (candidates is null || candidates.Count == 0)
            return null;

        VoiceModelCandidate? best = null;
        int bestBilling = int.MaxValue;

        foreach (var c in candidates)
        {
            if (!c.IsReady)
            {
                skipped.Add($"{role}:{c.ModelId}: model_not_ready");
                continue;
            }
            if (c.RequiresNetwork && !hw.IsNetworkAvailable)
            {
                skipped.Add($"{role}:{c.ModelId}: network_offline");
                continue;
            }
            if (c.BillingClass == VoiceBillingClass.PaidCloud)
            {
                if (!allowAuthorizedPaidCloud || !c.IsUserExplicitlyAuthorized)
                {
                    skipped.Add($"{role}:{c.ModelId}: paid_cloud_blocked_no_silent_fallback");
                    continue;
                }
            }
            if (c.IsLocal && c.MinimumVramMiB > 0 && (hw.IsSoftwareAdapter || hw.DedicatedVramMiB < c.MinimumVramMiB))
            {
                skipped.Add($"{role}:{c.ModelId}: insufficient_vram({hw.DedicatedVramMiB}<{c.MinimumVramMiB}MiB)");
                continue;
            }

            int billingOrder = c.BillingClass switch
            {
                VoiceBillingClass.FreeLocal => 0,
                VoiceBillingClass.FreeService => 1,
                VoiceBillingClass.PaidCloud => 2,
                _ => 3
            };
            if (billingOrder < bestBilling)
            {
                bestBilling = billingOrder;
                best = c;
            }
        }

        return best;
    }
}

// =========================================================================
// LocalVoiceSidecarClient — 0 NuGet, default-off, 127.0.0.1 loopback only
// =========================================================================

internal enum VoiceSidecarFailureKind
{
    None = 0,
    Disabled = 1,
    InvalidEndpoint = 2,
    NonLoopbackRejected = 3,
    ExecutableMissing = 4,
    ProcessLaunchFailed = 5,
    Unreachable = 6,
    HttpError = 7,
    Cancelled = 8,
    InvalidResponse = 9,
    Disposed = 10
}

/// <summary>
/// Options for <see cref="LocalVoiceSidecarClient"/>.
/// Disabled by default; strictly restricted to IPv4 loopback <c>127.0.0.1</c> with proxy and redirects disabled.
/// </summary>
internal sealed record VoiceSidecarOptions(
    bool Enabled = false,
    string Host = LocalVoiceSidecarClient.LoopbackHost,
    int Port = 0,
    string? ExecutablePath = null,
    IReadOnlyList<string>? Arguments = null,
    string? WorkingDirectory = null,
    TimeSpan? RequestTimeout = null)
{
    public static VoiceSidecarOptions DisabledDefault { get; } = new();

    public TimeSpan EffectiveTimeout =>
        RequestTimeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(5);
}

internal sealed record VoiceSidecarResult<T>(
    bool Success,
    T? Value,
    VoiceSidecarFailureKind FailureKind,
    int? HttpStatusCode,
    string Message,
    bool FallbackToText)
{
    public static VoiceSidecarResult<T> Ok(T value, int statusCode = 200, string message = "OK") =>
        new(true, value, VoiceSidecarFailureKind.None, statusCode, message, FallbackToText: false);

    public static VoiceSidecarResult<T> Fail(VoiceSidecarFailureKind kind, string message, int? statusCode = null) =>
        new(false, default, kind, statusCode, message, FallbackToText: true);
}

internal sealed record VoiceSidecarHealth(
    string Status,
    string? ModelId,
    bool Ready,
    bool SupportsDuplex,
    bool SupportsAudio2Face);

internal sealed record VoiceSidecarProcessStatus(
    bool IsRunning,
    int? ProcessId,
    bool LaunchedDeElevated,
    bool AssignedToJob,
    string Message);

/// <summary>
/// Lightweight 0-NuGet HTTP &amp; process bridge for a local voice/Audio2Face sidecar.
/// - Disabled by default: never probes ports or spawns processes unless explicitly enabled.
/// - Loopback-only: strictly requires <c>http://127.0.0.1:&lt;port&gt;</c> (proxy &amp; redirects disabled).
/// - Process launches always use <see cref="StartupElevationService.TryStartDeElevated"/> (never inheriting
///   Administrator tokens) and bind to <see cref="HiddenChildProcessJob"/> (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>).
/// - Every call supports explicit <see cref="CancellationToken"/> cancellation and degrades cleanly to text.
/// </summary>
internal sealed class LocalVoiceSidecarClient : IDisposable
{
    public const string LoopbackHost = "127.0.0.1";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private readonly VoiceSidecarOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private Process? _child;
    private HiddenChildProcessJob? _job;
    private bool _disposed;

    public LocalVoiceSidecarClient(VoiceSidecarOptions? options = null, HttpClient? httpClient = null)
    {
        _options = options ?? VoiceSidecarOptions.DisabledDefault;
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = _options.EffectiveTimeout
            };
            _http = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _ownsHttp = true;
        }
    }

    public bool IsEnabled => _options.Enabled;

    public static bool TryValidateLoopbackEndpoint(
        string? host,
        int port,
        out Uri? baseUri,
        out VoiceSidecarFailureKind failure,
        out string error)
    {
        baseUri = null;
        if (string.IsNullOrWhiteSpace(host))
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = "侧车地址主机为空，仅允许 127.0.0.1。";
            return false;
        }

        string trimmed = host.Trim();
        if (!string.Equals(trimmed, LoopbackHost, StringComparison.Ordinal))
        {
            failure = VoiceSidecarFailureKind.NonLoopbackRejected;
            error = $"已拒绝非回环侧车地址 '{trimmed}'，仅允许 127.0.0.1。";
            return false;
        }

        if (port < 1 || port > 65535)
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = $"侧车端口无效（{port}），必须位于 1..65535。";
            return false;
        }

        if (!Uri.TryCreate($"http://{LoopbackHost}:{port}/", UriKind.Absolute, out var uri))
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = "无法构造本地侧车 URI。";
            return false;
        }

        baseUri = uri;
        failure = VoiceSidecarFailureKind.None;
        error = string.Empty;
        return true;
    }

    public static bool TryValidateLoopbackUri(
        string? url,
        out Uri? baseUri,
        out VoiceSidecarFailureKind failure,
        out string error)
    {
        baseUri = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = "侧车 URI 格式无效。";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = "本地侧车仅允许 http 协议。";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo) || !string.IsNullOrEmpty(parsed.Query) || !string.IsNullOrEmpty(parsed.Fragment))
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = "本地侧车基址不得包含凭据、查询参数或片段。";
            return false;
        }

        if (!string.Equals(parsed.Host, LoopbackHost, StringComparison.Ordinal) ||
            !IPAddress.TryParse(parsed.Host, out var ip) ||
            !ip.Equals(IPAddress.Loopback))
        {
            failure = VoiceSidecarFailureKind.NonLoopbackRejected;
            error = $"已拒绝非回环侧车地址 '{parsed.Host}'，仅允许 127.0.0.1。";
            return false;
        }

        if (parsed.IsDefaultPort || parsed.Port < 1 || parsed.Port > 65535)
        {
            failure = VoiceSidecarFailureKind.InvalidEndpoint;
            error = "本地侧车必须显式指定 1..65535 端口。";
            return false;
        }

        baseUri = new Uri($"http://{LoopbackHost}:{parsed.Port}/", UriKind.Absolute);
        failure = VoiceSidecarFailureKind.None;
        error = string.Empty;
        return true;
    }

    internal static ProcessStartInfo BuildSidecarStartInfo(VoiceSidecarOptions options)
    {
        string exe = (options.ExecutablePath ?? string.Empty).Trim();
        string workDir = !string.IsNullOrWhiteSpace(options.WorkingDirectory)
            ? options.WorkingDirectory.Trim()
            : (Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (options.Arguments is not null)
        {
            foreach (var arg in options.Arguments)
            {
                if (arg is not null)
                    psi.ArgumentList.Add(arg);
            }
        }

        return psi;
    }

    public bool TryStartProcess(out VoiceSidecarProcessStatus status, out VoiceSidecarFailureKind failure, out string error)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                failure = VoiceSidecarFailureKind.Disposed;
                error = "本地语音侧车客户端已释放。";
                status = new VoiceSidecarProcessStatus(false, null, false, false, error);
                return false;
            }
        }

        if (!_options.Enabled)
        {
            failure = VoiceSidecarFailureKind.Disabled;
            error = "本地语音侧车默认关闭，未启动任何子进程。";
            status = new VoiceSidecarProcessStatus(false, null, false, false, error);
            return false;
        }

        if (!TryValidateLoopbackEndpoint(_options.Host, _options.Port, out _, out failure, out error))
        {
            status = new VoiceSidecarProcessStatus(false, null, false, false, error);
            return false;
        }

        if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
        {
            failure = VoiceSidecarFailureKind.ExecutableMissing;
            error = "未找到配置的本地语音侧车可执行文件，已回退文字模式。";
            status = new VoiceSidecarProcessStatus(false, null, false, false, error);
            return false;
        }

        StopProcess();

        var psi = BuildSidecarStartInfo(_options);
        if (!StartupElevationService.TryStartDeElevated(psi, out var child, out var launchReason) || child is null)
        {
            failure = VoiceSidecarFailureKind.ProcessLaunchFailed;
            error = $"降权启动本地语音侧车失败（{launchReason}）。";
            status = new VoiceSidecarProcessStatus(false, null, false, false, error);
            return false;
        }

        var job = new HiddenChildProcessJob();
        bool assigned = job.TryAssign(child);

        bool disposedDuringStart = false;
        lock (_gate)
        {
            if (_disposed)
            {
                disposedDuringStart = true;
            }
            else
            {
                _child = child;
                _job = job;
            }
        }

        if (disposedDuringStart)
        {
            CleanupProcess(child, job);
            failure = VoiceSidecarFailureKind.Disposed;
            error = "本地语音侧车客户端在启动期间被释放。";
            status = new VoiceSidecarProcessStatus(false, null, false, false, error);
            return false;
        }

        int? pid = null;
        try { pid = child.Id; } catch { }

        failure = VoiceSidecarFailureKind.None;
        error = string.Empty;
        status = new VoiceSidecarProcessStatus(true, pid, LaunchedDeElevated: true, AssignedToJob: assigned, launchReason);
        return true;
    }

    public void StopProcess()
    {
        Process? child;
        HiddenChildProcessJob? job;
        lock (_gate)
        {
            child = _child;
            job = _job;
            _child = null;
            _job = null;
        }
        CleanupProcess(child, job);
    }

    public VoiceSidecarProcessStatus GetProcessStatus()
    {
        lock (_gate)
        {
            if (_child is null)
                return new VoiceSidecarProcessStatus(false, null, false, false, "未运行");
            try
            {
                bool running = !_child.HasExited;
                return new VoiceSidecarProcessStatus(running, _child.Id, true, _job?.IsValid == true, running ? "运行中" : "已退出");
            }
            catch
            {
                return new VoiceSidecarProcessStatus(false, null, false, false, "状态未知");
            }
        }
    }

    public async Task<VoiceSidecarResult<VoiceSidecarHealth>> CheckHealthAsync(CancellationToken ct = default)
    {
        var raw = await SendAsync(HttpMethod.Get, "/health", bodyJson: null, ct).ConfigureAwait(false);
        if (!raw.Success || raw.Value is null)
            return VoiceSidecarResult<VoiceSidecarHealth>.Fail(raw.FailureKind, raw.Message, raw.HttpStatusCode);

        try
        {
            var health = JsonSerializer.Deserialize<VoiceSidecarHealth>(raw.Value, JsonOpts);
            if (health is null)
                return VoiceSidecarResult<VoiceSidecarHealth>.Fail(VoiceSidecarFailureKind.InvalidResponse, "健康检查响应为空。", raw.HttpStatusCode);
            return VoiceSidecarResult<VoiceSidecarHealth>.Ok(health, raw.HttpStatusCode ?? 200);
        }
        catch (Exception ex)
        {
            return VoiceSidecarResult<VoiceSidecarHealth>.Fail(VoiceSidecarFailureKind.InvalidResponse, $"解析健康检查响应失败：{ex.Message}", raw.HttpStatusCode);
        }
    }

    public async Task<VoiceSidecarResult<string>> InterruptAsync(string sessionId, CancellationToken ct = default)
    {
        string payload = JsonSerializer.Serialize(new { sessionId = sessionId ?? string.Empty }, JsonOpts);
        return await SendAsync(HttpMethod.Post, "/v1/voice/interrupt", payload, ct).ConfigureAwait(false);
    }

    public async Task<VoiceSidecarResult<string>> CancelRequestAsync(string requestId, CancellationToken ct = default)
    {
        string payload = JsonSerializer.Serialize(new { requestId = requestId ?? string.Empty }, JsonOpts);
        return await SendAsync(HttpMethod.Post, "/v1/voice/cancel", payload, ct).ConfigureAwait(false);
    }

    public async Task<VoiceSidecarResult<VoiceTtsChunk>> SynthesizeAsync(VoiceTtsRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Text))
            return VoiceSidecarResult<VoiceTtsChunk>.Fail(VoiceSidecarFailureKind.InvalidResponse, "合成文本不能为空。");

        string payload = JsonSerializer.Serialize(new
        {
            text = request.Text,
            voiceId = request.VoiceId,
            speed = Math.Clamp(request.Speed, 0.5f, 2.0f),
            language = request.Language
        }, JsonOpts);

        var raw = await SendAsync(HttpMethod.Post, "/v1/voice/tts", payload, ct).ConfigureAwait(false);
        if (!raw.Success || raw.Value is null)
            return VoiceSidecarResult<VoiceTtsChunk>.Fail(raw.FailureKind, raw.Message, raw.HttpStatusCode);

        try
        {
            using var doc = JsonDocument.Parse(raw.Value);
            var root = doc.RootElement;
            string? b64 = root.TryGetProperty("audioBase64", out var aEl) ? aEl.GetString() : null;
            byte[] bytes = string.IsNullOrEmpty(b64) ? Array.Empty<byte>() : Convert.FromBase64String(b64);
            int sampleRate = root.TryGetProperty("sampleRateHz", out var srEl) && srEl.TryGetInt32(out var sr) ? sr : 24000;
            string? subtitle = root.TryGetProperty("subtitleSegment", out var subEl) ? subEl.GetString() : request.Text;
            long tsUs = root.TryGetProperty("timestampUs", out var tsEl) && tsEl.TryGetInt64(out var ts) ? ts : 0;
            return VoiceSidecarResult<VoiceTtsChunk>.Ok(new VoiceTtsChunk(bytes, sampleRate, subtitle, tsUs, IsFinal: true), raw.HttpStatusCode ?? 200);
        }
        catch (Exception ex)
        {
            return VoiceSidecarResult<VoiceTtsChunk>.Fail(VoiceSidecarFailureKind.InvalidResponse, $"解析 TTS 响应失败：{ex.Message}", raw.HttpStatusCode);
        }
    }

    public Task<VoiceSidecarResult<string>> RequestAudio2FaceJsonAsync(
        string utteranceId,
        int targetFps = 30,
        CancellationToken ct = default)
    {
        string payload = JsonSerializer.Serialize(new
        {
            utteranceId = utteranceId ?? string.Empty,
            targetFps = Math.Clamp(targetFps, 10, 120)
        }, JsonOpts);
        return SendAsync(HttpMethod.Post, "/v1/voice/a2f", payload, ct);
    }

    public async Task<VoiceSidecarResult<string>> SendAsync(
        HttpMethod method,
        string relativePath,
        string? bodyJson = null,
        CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_disposed)
                return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.Disposed, "本地语音侧车客户端已释放。");
        }

        if (!_options.Enabled)
            return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.Disabled, "本地语音侧车默认关闭，未发起网络请求。");

        if (ct.IsCancellationRequested)
            return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.Cancelled, "请求已取消。");

        if (!TryValidateLoopbackEndpoint(_options.Host, _options.Port, out var baseUri, out var failure, out var error) || baseUri is null)
            return VoiceSidecarResult<string>.Fail(failure, error);

        if (string.IsNullOrWhiteSpace(relativePath) || !relativePath.StartsWith('/') || relativePath.StartsWith("//", StringComparison.Ordinal) || relativePath.Contains("..", StringComparison.Ordinal))
            return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.InvalidEndpoint, "无效的侧车相对路径。");

        if (!Uri.TryCreate(baseUri, relativePath, out var targetUri) ||
            !string.Equals(targetUri.Host, LoopbackHost, StringComparison.Ordinal) ||
            targetUri.Port != _options.Port ||
            !string.Equals(targetUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.NonLoopbackRejected, "目标 URI 越出 127.0.0.1 回环边界。");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(_options.EffectiveTimeout);

        try
        {
            using var req = new HttpRequestMessage(method, targetUri);
            if (bodyJson is not null)
                req.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, linkedCts.Token).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return VoiceSidecarResult<string>.Fail(
                    VoiceSidecarFailureKind.HttpError,
                    $"本地侧车返回 HTTP {(int)resp.StatusCode}。",
                    (int)resp.StatusCode);
            }

            return VoiceSidecarResult<string>.Ok(text, (int)resp.StatusCode);
        }
        catch (OperationCanceledException)
        {
            string msg = ct.IsCancellationRequested ? "本地语音侧车请求已显式取消。" : "本地语音侧车请求超时。";
            return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.Cancelled, msg);
        }
        catch (Exception ex)
        {
            return VoiceSidecarResult<string>.Fail(VoiceSidecarFailureKind.Unreachable, $"无法连接本地语音侧车：{ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        StopProcess();
        if (_ownsHttp)
            _http.Dispose();
    }

    private static void CleanupProcess(Process? child, HiddenChildProcessJob? job)
    {
        if (child is not null)
        {
            try
            {
                if (!child.HasExited)
                    child.Kill(entireProcessTree: true);
            }
            catch { }
            try { child.Dispose(); } catch { }
        }
        if (job is not null)
        {
            try { job.Dispose(); } catch { }
        }
    }
}
