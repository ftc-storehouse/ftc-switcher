using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FtcSwitcher.Remote;

namespace FtcSwitcher;

internal sealed class PairedMobileDevice
{
    public string DeviceId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string TokenHashHex { get; set; } = string.Empty;
    public string PublicKeyBase64 { get; set; } = string.Empty;
    public string KeyFingerprint { get; set; } = string.Empty;
    public DateTime PairedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public string LastIp { get; set; } = string.Empty;
}

internal sealed class PendingMobileApproval
{
    public string ApprovalId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Source { get; set; } = "agent"; // "pty" | "agent" | "companion"
    public string? SessionId { get; set; }
    public string? PtyId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public bool Resolved { get; set; }
    public string? Resolution { get; set; }
}

/// <summary>
/// Next-gen zero-dependency PC Remote Control Gateway (v3.4):
/// - Lifelong Ed25519 device public-key pairing + mutual challenge-response authentication (scan once, reconnect forever)
/// - 4-Tier auto-failover routing: (1) LAN UDP discovery 1-3ms, (2) Tailscale/ZeroTier virtual mesh,
///   (3) WebRTC ICE/STUN UDP P2P + domestic TURN relay, (4) Fixed Cloudflare Named Tunnel 443 WSS (trycloudflare abolished)
/// - Full-duplex RFC 6455 WebSocket (/ws) for control/ConPTY/approvals/clipboard + on-demand DXGI/MF H.264 60fps binary stream
/// - Strictly &lt; 10 MB idle RAM: ConPTY and DXGI/MediaFoundation screen streamer are lazily initialized on demand and immediately disposed when idle.
/// </summary>
internal sealed class MobileRemoteServer : IDisposable
{
    public const int DefaultPort = 8790;
    public const string ProtocolVersion = "3.4.0";
    private const string CookieName = "ftc_remote_session";
    private const string WsMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const string EmbeddedHtmlResource = "FtcSwitcher.Assets.MobileRemoteApp.html";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Lazy<byte[]> MobileAppHtmlBytes = new(LoadEmbeddedMobileHtml);
    private static readonly byte[] ManifestBytes = Encoding.UTF8.GetBytes("""
        {"name":"FTC Switcher 应急控制台","short_name":"FTC Remote","start_url":"/","display":"standalone","background_color":"#0b101b","theme_color":"#0b101b","icons":[{"src":"/icon.svg","sizes":"any","type":"image/svg+xml"}]}
        """);
    private static readonly byte[] IconSvgBytes = Encoding.UTF8.GetBytes("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">
          <defs>
            <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1"><stop offset="0%" stop-color="#ffffff"/><stop offset="100%" stop-color="#edf9f6"/></linearGradient>
            <linearGradient id="warm" x1="0" y1="1" x2="1" y2="0"><stop offset="0%" stop-color="#ea580c"/><stop offset="55%" stop-color="#f59e0b"/><stop offset="100%" stop-color="#facc15"/></linearGradient>
            <linearGradient id="cool" x1="1" y1="0" x2="0" y2="1"><stop offset="0%" stop-color="#0ea5e9"/><stop offset="55%" stop-color="#06b6d4"/><stop offset="100%" stop-color="#10b981"/></linearGradient>
          </defs>
          <rect x="6" y="6" width="116" height="116" rx="30" fill="url(#bg)" stroke="#dbe7f0" stroke-width="4"/>
          <path d="M36 80 A34 34 0 0 1 74 32" fill="none" stroke="url(#warm)" stroke-width="11" stroke-linecap="round"/>
          <path d="M92 48 A34 34 0 0 1 54 96" fill="none" stroke="url(#cool)" stroke-width="11" stroke-linecap="round"/>
          <polygon points="82,46 64,64 64,53" fill="#f59e0b"/><polygon points="82,46 75,64 64,64" fill="#fb923c"/>
          <polygon points="46,82 64,64 53,64" fill="#0f172a"/><polygon points="46,82 64,75 64,64" fill="#334155"/>
          <polygon points="52,52 64,64 64,53" fill="#f8fafc"/><polygon points="52,52 53,64 64,64" fill="#cbd5e1"/>
          <polygon points="76,76 64,64 75,64" fill="#f8fafc"/><polygon points="76,76 64,75 64,64" fill="#cbd5e1"/>
        </svg>
        """);

    private readonly SwitcherSettings _settings;
    private readonly MobileAgentSessionManager _agents;
    private readonly string? _codexHomeOverride;
    private readonly string? _antigravityHomeOverride;
    private readonly string? _appDataOverride;
    private readonly Func<Task>? _onDesktopStateMutated;
    private readonly MobileHostIdentity _hostIdentity;

    private readonly object _sync = new();
    private readonly Dictionary<string, PairedMobileDevice> _devicesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PairedMobileDevice> _devicesByHash = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SseClient> _sseClients = new();
    private readonly ConcurrentDictionary<string, WsClientSession> _wsClients = new();
    private readonly ConcurrentDictionary<string, PendingMobileApproval> _approvals = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (int Failures, DateTime WindowStartUtc)> _pairRateLimits = new();
    private readonly ConcurrentDictionary<string, long> _usedAuthNonces = new();

    // Lazy sub-engines: 0 RAM / 0 VRAM / 0 CPU when unused!
    private MobileNetworkDiscoveryService? _discovery;
    private MobileIceP2pEngine? _p2pEngine;
    private MobileConPtyService? _conPty;
    private StreamHostClientBridge? _screenStream;
    private RemoteAuthScopeRegistry? _authScopes;
    private PrivacyDisplaySessionController? _privacyDisplay;
    private IrohSidecarBridge? _irohSidecar;

    // Multi-layer low-latency caches
    private byte[]? _cachedStateBytes;
    private long _cachedStateTicks;
    private (TokenUsageSummaryReport? Ag, TokenUsageSummaryReport? Cx) _cachedUsage;
    private long _cachedUsageTicks;
    private int _usageRefreshing;
    private IReadOnlyList<object>? _cachedAgDeskSessions;
    private IReadOnlyList<string>? _cachedWorkspaces;
    private long _cachedMetaTicks;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Process? _tunnelProcess;
    private int _port;
    private bool _allowLan;
    private string _pairingCode = string.Empty;
    private string _pairingPin = string.Empty;
    private DateTime _pairingExpiresUtc = DateTime.MinValue;
    private bool _disposed;

    public MobileRemoteServer(
        SwitcherSettings settings,
        MobileAgentSessionManager agents,
        string? codexHomeOverride = null,
        string? antigravityHomeOverride = null,
        string? appDataOverride = null,
        Func<Task>? onDesktopStateMutated = null)
    {
        _settings = settings;
        _agents = agents;
        _codexHomeOverride = codexHomeOverride;
        _antigravityHomeOverride = antigravityHomeOverride;
        _appDataOverride = appDataOverride;
        _onDesktopStateMutated = onDesktopStateMutated;
        _hostIdentity = MobileHostIdentity.LoadOrCreate(appDataOverride);
        LoadPairedDevices();
        RotatePairingCode();
        _agents.StreamEventEmitted += OnAgentStreamEvent;
        _agents.TurnCompleted += OnAgentTurnCompleted;
    }

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int Port => _port;
    public bool AllowLan => _allowLan;
    public bool IsTunnelRunning => _tunnelProcess is { HasExited: false };
    public bool IsDiscoveryRunning => _discovery?.IsRunning == true;
    public bool IsSignalingConnected => _p2pEngine?.IsSignalingConnected == true;
    public bool IsScreenStreaming => _screenStream?.IsStreaming == true;
    public int ConnectedWebSocketCount => _wsClients.Count;
    public int ActivePtyCount => _conPty?.ActiveCount ?? 0;
    public MobileHostIdentity HostIdentity => _hostIdentity;

    public string? PublicTunnelUrl { get; private set; }
    public string LocalUrl => _port > 0 ? $"http://127.0.0.1:{_port}" : string.Empty;
    public string? LanUrl => _port > 0 && _allowLan && DetectLanIpv4() is { } ip ? $"http://{ip}:{_port}" : null;

    public string PairingCode { get { lock (_sync) { EnsureFreshPairingLocked(); return _pairingCode; } } }
    public string PairingPin { get { lock (_sync) { EnsureFreshPairingLocked(); return _pairingPin; } } }
    public DateTime PairingExpiresUtc { get { lock (_sync) { EnsureFreshPairingLocked(); return _pairingExpiresUtc; } } }

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<string>? PublicTunnelReady;
    public event EventHandler? DevicesChanged;
    public event EventHandler? StatusChanged;

    public MobileRouteTopology GetRouteTopology()
    {
        var lanIp = _allowLan ? DetectLanIpv4() : null;
        var lanUrl = _port > 0 && lanIp is not null ? $"http://{lanIp}:{_port}" : null;
        var vpns = _port > 0 && _allowLan ? MobileNetworkDiscoveryService.DetectVirtualMeshEndpoints(_port) : [];
        var namedUrl = !string.IsNullOrWhiteSpace(PublicTunnelUrl)
            ? PublicTunnelUrl.TrimEnd('/')
            : (!string.IsNullOrWhiteSpace(_settings.MobileRemotePublicBaseUrl) ? _settings.MobileRemotePublicBaseUrl.Trim().TrimEnd('/') : null);
        var stuns = (_settings.MobileRemoteStunServers ?? string.Empty)
            .Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new MobileRouteTopology(
            HostId: _hostIdentity.HostId,
            HostName: _hostIdentity.HostName,
            HostPublicKey: _hostIdentity.PublicKeyBase64,
            HostFingerprint: _hostIdentity.Fingerprint,
            Port: _port,
            LanIp: lanIp,
            LanUrl: lanUrl,
            VpnEndpoints: vpns,
            SignalingUrl: string.IsNullOrWhiteSpace(_settings.MobileRemoteSignalingUrl) ? null : _settings.MobileRemoteSignalingUrl.Trim(),
            StunServers: stuns.Length > 0 ? stuns : MobileIceP2pEngine.DefaultDomesticStunServers,
            TurnUrl: string.IsNullOrWhiteSpace(_settings.MobileRemoteTurnUrl) ? null : _settings.MobileRemoteTurnUrl.Trim(),
            TurnUsername: string.IsNullOrWhiteSpace(_settings.MobileRemoteTurnUsername) ? null : _settings.MobileRemoteTurnUsername.Trim(),
            TurnConfigured: !string.IsNullOrWhiteSpace(_settings.MobileRemoteTurnUrl) && !string.IsNullOrWhiteSpace(_settings.MobileRemoteTurnUsername),
            NamedTunnelUrl: namedUrl,
            NamedTunnelActive: IsTunnelRunning && !string.IsNullOrWhiteSpace(namedUrl),
            DiscoveryUdpPort: _discovery?.BoundPort is > 0 ? _discovery.BoundPort : (_settings.MobileRemoteDiscoveryPort > 0 ? _settings.MobileRemoteDiscoveryPort : MobileNetworkDiscoveryService.DefaultDiscoveryPort));
    }

    public string GetBestBaseUrl()
    {
        var topo = GetRouteTopology();
        if (!string.IsNullOrWhiteSpace(topo.LanUrl)) return topo.LanUrl;
        if (topo.VpnEndpoints.Count > 0) return topo.VpnEndpoints[0].BaseUrl;
        if (!string.IsNullOrWhiteSpace(topo.NamedTunnelUrl)) return topo.NamedTunnelUrl;
        return LocalUrl;
    }

    /// <summary>
    /// Returns the lifelong multi-route QR URI (`ftcremote://pair?v=2&amp;...`) carrying Ed25519 host identity + all 4 tiers.
    /// </summary>
    public string GetPairingUrl()
    {
        if (!IsRunning) return string.Empty;
        return MobileNetworkDiscoveryService.BuildMultiRoutePairingUri(GetRouteTopology(), PairingCode);
    }

    public string GetEmergencyWebUrl()
    {
        var baseUrl = GetBestBaseUrl();
        return string.IsNullOrWhiteSpace(baseUrl) ? string.Empty : $"{baseUrl}/?pair={PairingCode}";
    }

    public IReadOnlyList<PairedMobileDevice> ListPairedDevices()
    {
        lock (_sync)
            return _devicesById.Values.OrderByDescending(d => d.LastSeenUtc).Select(d => new PairedMobileDevice
            {
                DeviceId = d.DeviceId, Label = d.Label, TokenHashHex = d.TokenHashHex,
                PublicKeyBase64 = d.PublicKeyBase64, KeyFingerprint = d.KeyFingerprint,
                PairedUtc = d.PairedUtc, LastSeenUtc = d.LastSeenUtc, LastIp = d.LastIp
            }).ToList();
    }

    public void RotatePairingCode()
    {
        lock (_sync)
        {
            _pairingCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            _pairingPin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            _pairingExpiresUtc = DateTime.UtcNow.AddMinutes(10);
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EnsureFreshPairingLocked()
    {
        if (string.IsNullOrWhiteSpace(_pairingCode) || DateTime.UtcNow >= _pairingExpiresUtc)
        {
            _pairingCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            _pairingPin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            _pairingExpiresUtc = DateTime.UtcNow.AddMinutes(10);
        }
    }

    public bool RevokeDevice(string deviceId)
    {
        bool removed = false;
        lock (_sync)
        {
            if (_devicesById.Remove(deviceId, out var dev))
            {
                if (!string.IsNullOrWhiteSpace(dev.TokenHashHex)) _devicesByHash.Remove(dev.TokenHashHex);
                SavePairedDevicesLocked();
                removed = true;
            }
        }
        if (removed)
        {
            CloseClientsForDevice(deviceId);
            Emit($"[Auth] 已撤销设备授权：{deviceId}");
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        return removed;
    }

    public int RevokeAllDevices()
    {
        int count;
        lock (_sync)
        {
            count = _devicesById.Count;
            _devicesById.Clear();
            _devicesByHash.Clear();
            SavePairedDevicesLocked();
        }
        foreach (var kv in _sseClients) kv.Value.Dispose();
        _sseClients.Clear();
        foreach (var kv in _wsClients) kv.Value.Dispose();
        _wsClients.Clear();
        StopScreenStreamIfIdle();
        if (count > 0)
        {
            Emit($"[Auth] 已注销全部 {count} 台已配对设备。");
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        return count;
    }

    public (bool Success, string Message) Start(int? preferredPort = null, bool? allowLan = null, bool? enableDiscovery = null)
    {
        if (IsRunning) return (true, $"手机远程服务已在运行：{GetBestBaseUrl()}");
        var targetPort = preferredPort ?? (_settings.MobileRemotePort > 0 ? _settings.MobileRemotePort : DefaultPort);
        _allowLan = allowLan ?? _settings.MobileRemoteAllowLan;
        var bindAddr = _allowLan ? IPAddress.Any : IPAddress.Loopback;

        foreach (var p in targetPort == 0 ? [0] : new[] { targetPort, targetPort + 1, targetPort + 2, 0 })
        {
            try
            {
                var l = new TcpListener(bindAddr, p);
                l.Start();
                _listener = l;
                _port = ((IPEndPoint)l.LocalEndpoint).Port;
                _cts = new CancellationTokenSource();
                _ = AcceptLoopAsync(_cts.Token);

                // Tier 1: LAN UDP/Multicast discovery (only when LAN enabled and not explicitly disabled)
                if (enableDiscovery ?? _allowLan)
                {
                    _discovery?.Dispose();
                    _discovery = new MobileNetworkDiscoveryService(_hostIdentity, GetRouteTopology, Emit);
                    _discovery.Start(_settings.MobileRemoteDiscoveryPort > 0 ? _settings.MobileRemoteDiscoveryPort : MobileNetworkDiscoveryService.DefaultDiscoveryPort);
                }

                // Tier 3: Outbound Signaling + ICE/STUN/TURN P2P engine (only connects if SignalingUrl is configured)
                RefreshP2pSignalingEngine();

                PrewarmCachesAsync();
                var topo = GetRouteTopology();
                var vpnHint = topo.VpnEndpoints.Count > 0 ? $" | VPN：{string.Join(", ", topo.VpnEndpoints.Select(v => v.BaseUrl))}" : "";
                Emit($"[Mobile] v{ProtocolVersion} 远控底座已启动：{LocalUrl}" + (topo.LanUrl is not null ? $" | 局域网：{topo.LanUrl}" : "（仅本机回环）") + vpnHint);
                StatusChanged?.Invoke(this, EventArgs.Empty);
                return (true, $"手机远程服务已启动（端口 {_port}，Ed25519 指纹 {_hostIdentity.Fingerprint}）。");
            }
            catch { }
        }
        return (false, "无法绑定本地端口启动手机远程服务。");
    }

    public void RefreshP2pSignalingEngine()
    {
        if (!IsRunning) return;
        _p2pEngine?.Dispose();
        _p2pEngine = null;
        if (!string.IsNullOrWhiteSpace(_settings.MobileRemoteSignalingUrl))
        {
            _p2pEngine = new MobileIceP2pEngine(_hostIdentity, _settings, LookupDevicePublicKeyBytes, HandleP2pControlMessageAsync, Emit);
            _p2pEngine.StartIfConfigured();
        }
    }

    /// <summary>
    /// Tier 4 ultimate fallback: Cloudflare Named Tunnel (fixed domain over 443 WSS).
    /// Temporary random trycloudflare.com tunnels are permanently deprecated and removed.
    /// </summary>
    public (bool Success, string Message) StartCloudflareTunnel(string? namedTunnelTokenOverride = null, string? publicBaseUrlOverride = null)
    {
        if (!IsRunning && Start() is { Success: false } sr) return sr;
        if (IsTunnelRunning)
            return (true, $"Cloudflare 固定隧道已运行：{PublicTunnelUrl}");

        var token = (namedTunnelTokenOverride ?? _settings.MobileRemoteTunnelToken ?? string.Empty).Trim();
        var customUrl = (publicBaseUrlOverride ?? _settings.MobileRemotePublicBaseUrl ?? string.Empty).Trim().TrimEnd('/');

        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(customUrl))
        {
            return (false, "已彻底废弃临时 trycloudflare.com 随机地址。如需启用第 4 级 443 WSS 固定域名兜底，请填写 Cloudflare Named Tunnel Token 与固定域名；日常外网推荐使用 Tailscale 或第 3 级 P2P/TURN。");
        }
        if (customUrl.Contains("trycloudflare.com", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "不再支持 trycloudflare.com 临时域名，请填写您的固定自定义域名。");
        }

        var cf = GeminiRelayService.ResolveCloudflaredExecutable();
        if (string.IsNullOrWhiteSpace(cf))
            return (false, "未检测到 cloudflared.exe。请点击「安装 cloudflared」或运行 winget install Cloudflare.cloudflared。");

        try
        {
            PublicTunnelUrl = customUrl;
            var args = $"tunnel --no-autoupdate run --token \"{token.Replace("\"", "\\\"")}\"";
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = cf,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) { PublicTunnelUrl = null; return (false, "启动 cloudflared 进程失败。"); }
            _tunnelProcess = proc;
            _ = DrainTunnelLogsAsync(proc.StandardOutput);
            _ = DrainTunnelLogsAsync(proc.StandardError);

            Emit($"[Route-T4] 已启动 Cloudflare Named Tunnel (443 WSS 保底)：{PublicTunnelUrl}");
            PublicTunnelReady?.Invoke(this, PublicTunnelUrl);
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return (true, $"已启动固定域名 443 WSS 隧道：{PublicTunnelUrl}");
        }
        catch (Exception ex)
        {
            PublicTunnelUrl = null;
            return (false, $"启动固定隧道失败：{ex.Message}");
        }
    }

    public void StopTunnel()
    {
        try { if (_tunnelProcess is { HasExited: false }) _tunnelProcess.Kill(true); } catch { }
        finally { _tunnelProcess?.Dispose(); _tunnelProcess = null; PublicTunnelUrl = null; }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        StopTunnel();
        _discovery?.Dispose(); _discovery = null;
        _p2pEngine?.Dispose(); _p2pEngine = null;
        _screenStream?.Dispose(); _screenStream = null;
        _conPty?.Dispose(); _conPty = null;

        PrivacyDisplaySessionController? privacyToDispose;
        IrohSidecarBridge? irohToDispose;
        lock (_sync)
        {
            privacyToDispose = _privacyDisplay;
            _privacyDisplay = null;
            irohToDispose = _irohSidecar;
            _irohSidecar = null;
            _authScopes = null;
        }
        if (privacyToDispose is not null)
        {
            try { privacyToDispose.Dispose(); } catch { }
        }
        if (irohToDispose is not null)
        {
            try { irohToDispose.Dispose(); } catch { }
        }

        foreach (var kv in _sseClients) kv.Value.Dispose();
        _sseClients.Clear();
        foreach (var kv in _wsClients) kv.Value.Dispose();
        _wsClients.Clear();
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose(); _cts = null; _listener = null; _port = 0;
        Emit("[Mobile] 手机远程服务已停止，所有子引擎已释放。");
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    // ==================== Real-time State, Approval & Companion Broadcasts ====================

    public void NotifyStateChanged()
    {
        InvalidateStateCache();
        var payload = new { timestampUtc = DateTime.UtcNow.ToString("O") };
        BroadcastSse("state_changed", payload);
        BroadcastWsJson("state_changed", payload);
    }

    public PendingMobileApproval PublishApprovalRequest(string title, string summary, string source = "agent", string? sessionId = null, string? ptyId = null)
    {
        var item = new PendingMobileApproval
        {
            ApprovalId = "apr-" + Guid.NewGuid().ToString("N")[..8],
            Title = title,
            Summary = summary,
            Source = source,
            SessionId = sessionId,
            PtyId = ptyId,
            CreatedUtc = DateTime.UtcNow
        };
        _approvals[item.ApprovalId] = item;
        // Trim stale resolved approvals
        if (_approvals.Count > 40)
            foreach (var old in _approvals.Values.OrderBy(a => a.CreatedUtc).Take(15).ToList())
                _approvals.TryRemove(old.ApprovalId, out _);

        BroadcastWsJson("approval_request", item);
        BroadcastSse("approval_request", item);
        return item;
    }

    /// <summary>
    /// Returns unresolved external approval requests (strictly excluding <c>source == "companion"</c>
    /// so companion alert broadcasts can never self-trigger an <c>AwaitingApproval</c> feedback loop).
    /// </summary>
    public IReadOnlyList<PendingMobileApproval> GetPendingExternalApprovals()
    {
        return _approvals.Values
            .Where(a => !a.Resolved && !string.Equals(a.Source, "companion", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.CreatedUtc)
            .ToList();
    }

    public void PublishCompanionAlert(CompanionLiveState state, string text)
    {
        if (!IsRunning) return;
        if (state == CompanionLiveState.AwaitingApproval)
        {
            PublishApprovalRequest("⚡ 电脑 AI 等待你的确认", text, source: "companion");
            return;
        }
        BroadcastWsJson("companion_event", new { state = state.ToString(), text, timestampUtc = DateTime.UtcNow.ToString("O") });
    }

    public async Task<(bool Success, string Message)> RespondApprovalAsync(string approvalId, string action, CancellationToken ct = default)
    {
        _approvals.TryGetValue(approvalId, out var apr);
        var act = (action ?? "approve").Trim().ToLowerInvariant();
        string msg;
        bool ok = true;

        if (act is "switch" or "switch_account" or "switch_next")
        {
            var iso = !string.IsNullOrWhiteSpace(_antigravityHomeOverride);
            var st = await AntigravitySwitchCoordinator.QueryStatusAsync(_settings, _antigravityHomeOverride, _appDataOverride, probeQuotaLive: false, checkRealProcesses: !iso, cancellationToken: ct).ConfigureAwait(false);
            var nextKey = st.GetBestStandbyAccount()?.AccountKey;
            if (string.IsNullOrWhiteSpace(nextKey))
            {
                ok = false; msg = "未找到可用的备用反重力账号。";
            }
            else
            {
                var sw = await AntigravitySwitchCoordinator.ExecuteSwitchAsync(nextKey, _settings.PreferHotSwitchAntigravity, _settings.AutoRestartAntigravity && !iso, false, _settings, _antigravityHomeOverride, _appDataOverride, refreshTokenBeforeSwitch: !iso, syncRealSystemProcesses: !iso, cancellationToken: ct).ConfigureAwait(false);
                ok = sw.Success;
                msg = sw.Message;
                NotifyStateChanged();
                if (_onDesktopStateMutated is not null) _ = _onDesktopStateMutated();
            }
        }
        else if (act is "approve" or "allow" or "yes")
        {
            if (apr?.PtyId is { Length: > 0 } ptyId && _conPty is not null)
            {
                ok = _conPty.WriteInput(ptyId, "y\r");
                msg = ok ? "已向 ConPTY 终端发送「y + 回车」允许执行。" : "目标 ConPTY 终端已关闭。";
            }
            else if (apr?.SessionId is { Length: > 0 } sid)
            {
                var (sOk, sMsg) = _agents.SendTurn(sid, "已批准，请继续执行。");
                ok = sOk; msg = sMsg;
            }
            else
            {
                // Desktop companion approval: send Enter key if screen stream active or report ack
                _screenStream?.InjectKey(0x0D);
                msg = "已批准确认。";
            }
        }
        else // deny / reject
        {
            if (apr?.PtyId is { Length: > 0 } ptyId && _conPty is not null)
            {
                ok = _conPty.WriteInput(ptyId, "n\r");
                msg = ok ? "已向 ConPTY 终端发送「n + 回车」拒绝执行。" : "目标 ConPTY 终端已关闭。";
            }
            else if (apr?.SessionId is { Length: > 0 } sid)
            {
                var (sOk, sMsg) = _agents.StopSession(sid);
                ok = sOk; msg = sMsg;
            }
            else
            {
                _screenStream?.InjectKey(0x1B);
                msg = "已拒绝并发送取消信号。";
            }
        }

        if (apr is not null)
        {
            apr.Resolved = true;
            apr.Resolution = act;
        }
        BroadcastWsJson("approval_resolved", new { approvalId, action = act, success = ok, message = msg });
        Emit($"[Approval] 手机端响应审批 ({approvalId} -> {act}): {msg}");
        return (ok, msg);
    }

    private void InvalidateStateCache() => Volatile.Write(ref _cachedStateTicks, 0);

    private void PrewarmCachesAsync()
    {
        _ = Task.Run(() =>
        {
            try { MobileAgentSessionManager.DetectInstalledAgents(forceRefresh: false, _codexHomeOverride, _appDataOverride); } catch { }
            TriggerBackgroundUsageRefresh();
        });
    }

    private void TriggerBackgroundUsageRefresh()
    {
        if (Interlocked.CompareExchange(ref _usageRefreshing, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                var agU = TokenUsageService.QueryUsage(TokenUsageSourceFilter.Antigravity, TokenUsageRangePreset.Days30, codexHomeOverride: _codexHomeOverride, appDataOverride: _appDataOverride);
                var cxU = TokenUsageService.QueryUsage(TokenUsageSourceFilter.Codex, TokenUsageRangePreset.Days30, codexHomeOverride: _codexHomeOverride, appDataOverride: _appDataOverride);
                lock (_sync) _cachedUsage = (agU, cxU);
                Volatile.Write(ref _cachedUsageTicks, Environment.TickCount64);
                InvalidateStateCache();
            }
            catch { }
            finally { Interlocked.Exchange(ref _usageRefreshing, 0); }
        });
    }

    public async Task<MobileNotifyResult> SendNotificationAsync(string title, string body, MobileNotifyLevel level, string? deepLinkQuery = null, CancellationToken ct = default)
    {
        var baseUrl = GetBestBaseUrl();
        var actionUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : (string.IsNullOrWhiteSpace(deepLinkQuery) ? baseUrl : $"{baseUrl}/?{deepLinkQuery.TrimStart('?')}");
        var res = await MobileNotificationService.SendAsync(_settings.MobileNotifyWebhookUrl, _settings.MobileNotifyWebhookSecret, title, body, level, actionUrl, ct).ConfigureAwait(false);
        Emit($"[Notify] {res.Message}");
        return res;
    }

    // ==================== Lazy ConPTY & On-Demand Hardware Screen Stream ====================

    private MobileConPtyService GetOrCreateConPty()
    {
        lock (_sync)
        {
            if (_conPty is not null) return _conPty;
            _conPty = new MobileConPtyService();
            _conPty.OutputReceived += (_, ev) =>
            {
                BroadcastWsJson("pty_output", new { ptyId = ev.PtyId, data = ev.Data, seq = ev.Seq, timestampUtc = ev.TimestampUtc.ToString("O") });
            };
            _conPty.SessionExited += (_, ev) =>
            {
                BroadcastWsJson("pty_exit", new { ptyId = ev.PtyId, exitCode = ev.ExitCode, timestampUtc = ev.TimestampUtc.ToString("O") });
            };
            _conPty.ApprovalPromptDetected += (_, ev) =>
            {
                PublishApprovalRequest("⚡ 终端等待交互确认", ev.Snippet, source: "pty", ptyId: ev.PtyId);
            };
            return _conPty;
        }
    }

    private RemoteAuthScopeRegistry GetOrCreateAuthScopeRegistry()
    {
        lock (_sync)
        {
            _authScopes ??= RemoteAuthScopeRegistry.LoadOrCreate(_appDataOverride);
            return _authScopes;
        }
    }

    private PrivacyDisplaySessionController GetOrCreatePrivacyDisplayController()
    {
        lock (_sync)
        {
            if (_privacyDisplay is null)
            {
                var ledgerPath = WindowMigrationLedger.GetDefaultLedgerPath(_appDataOverride);
                var ledger = WindowMigrationLedger.LoadOrCreate(ledgerPath);
                var driver = new ReadOnlyProbeVirtualDisplayDriver(allowDxgiEnumeration: false);
                _privacyDisplay = new PrivacyDisplaySessionController(driver, windowHost: null, ledger: ledger);
            }
            return _privacyDisplay;
        }
    }

    internal void AttachPrivacyDisplayController(PrivacyDisplaySessionController? controller)
    {
        PrivacyDisplaySessionController? previous;
        lock (_sync)
        {
            previous = _privacyDisplay;
            _privacyDisplay = controller;
        }
        if (previous is not null && !ReferenceEquals(previous, controller))
        {
            try { previous.Dispose(); } catch { }
        }
    }

    private static object BuildPrivacyBannerDto(PrivacyScreenBannerState? banner)
    {
        if (banner is null)
        {
            return new
            {
                isVisible = false,
                canDismiss = false,
                systemNoticeRequired = false,
                sessionId = string.Empty,
                clientLabel = string.Empty,
                connectionStatus = "Disconnected",
                physicalDisplaysBlanked = false,
                migratedWindowCount = 0,
                virtualDisplayId = (string?)null,
                driverName = string.Empty,
                emergencyRestoreHotkeyHint = PrivacyDisplaySessionController.DefaultEmergencyRestoreHotkeyHint,
                disconnectCommandId = PrivacyDisplaySessionController.DisconnectCommandId,
                emergencyRestoreCommandId = PrivacyDisplaySessionController.EmergencyRestoreCommandId,
                statusMessage = "未连接虚拟副屏",
                updatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            };
        }

        return new
        {
            isVisible = banner.IsVisible,
            canDismiss = banner.CanDismiss,
            systemNoticeRequired = banner.SystemNoticeRequired,
            sessionId = banner.SessionId,
            clientLabel = banner.ClientLabel,
            connectionStatus = banner.ConnectionStatus,
            physicalDisplaysBlanked = banner.PhysicalDisplaysBlanked,
            migratedWindowCount = banner.MigratedWindowCount,
            virtualDisplayId = banner.VirtualDisplayId,
            driverName = banner.DriverName,
            emergencyRestoreHotkeyHint = banner.EmergencyRestoreHotkeyHint,
            disconnectCommandId = banner.DisconnectCommandId,
            emergencyRestoreCommandId = banner.EmergencyRestoreCommandId,
            statusMessage = banner.StatusMessage,
            updatedAtUtc = banner.UpdatedAtUtc.ToString("O")
        };
    }

    private static bool TryParseScopeCapabilities(JsonElement data, RemoteAuthScope scope, out RemoteCapabilityFlags capabilities, out string error)
    {
        capabilities = RemoteCapabilityFlags.None;
        error = string.Empty;

        if (!data.TryGetProperty("capabilities", out var capEl) || capEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            capabilities = RemoteAuthScopeRegistry.GetAllowedCapabilitiesMask(scope);
            return true;
        }

        if (capEl.ValueKind == JsonValueKind.Number)
        {
            if (!capEl.TryGetUInt64(out var bits))
            {
                error = "capabilities 数值格式无效。";
                return false;
            }
            capabilities = (RemoteCapabilityFlags)bits;
            return true;
        }

        if (capEl.ValueKind == JsonValueKind.String)
        {
            var raw = (capEl.GetString() ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw) || !Enum.TryParse<RemoteCapabilityFlags>(raw, ignoreCase: true, out var parsed))
            {
                error = $"无法识别的能力位：{raw}";
                return false;
            }
            capabilities = parsed;
            return true;
        }

        if (capEl.ValueKind == JsonValueKind.Array)
        {
            var combined = RemoteCapabilityFlags.None;
            foreach (var item in capEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    error = "capabilities 数组元素必须为能力位名称字符串。";
                    return false;
                }
                var name = (item.GetString() ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(name) || !Enum.TryParse<RemoteCapabilityFlags>(name, ignoreCase: true, out var bit))
                {
                    error = $"无法识别的能力位：{name}";
                    return false;
                }
                combined |= bit;
            }
            capabilities = combined;
            return true;
        }

        error = "capabilities 参数格式无效。";
        return false;
    }

    private (bool Success, string Message, ScreenStreamStats Stats) StartScreenStreamForViewer(ScreenStreamOptions opts)
    {
        StreamHostClientBridge streamSvc;
        lock (_sync)
        {
            if (_screenStream is null)
            {
                _screenStream = new StreamHostClientBridge();
                _screenStream.FrameEncoded += OnVideoFrameEncoded;
                _screenStream.StatsUpdated += stats => BroadcastWsJson("stream_stats", stats);
                _screenStream.LogEmitted += Emit;
            }
            streamSvc = _screenStream;
        }
        var (ok, msg) = streamSvc.Start(opts);
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return (ok, msg, streamSvc.GetStats());
    }

    private void StopScreenStreamIfIdle()
    {
        var anyWsViewer = _wsClients.Values.Any(c => c.VideoSubscribed);
        if (anyWsViewer) return;

        StreamHostClientBridge? toDispose = null;
        lock (_sync)
        {
            if (_screenStream is not null)
            {
                toDispose = _screenStream;
                _screenStream = null;
            }
        }
        if (toDispose is not null)
        {
            toDispose.Dispose();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnVideoFrameEncoded(byte[] packet)
    {
        foreach (var kv in _wsClients)
            if (kv.Value.VideoSubscribed)
                kv.Value.TryEnqueueVideo(packet);
        if (_p2pEngine is { ActivePeerCount: > 0 })
            _ = _p2pEngine.BroadcastVideoFrameToPeersAsync(packet, _cts?.Token ?? CancellationToken.None);
    }

    // ==================== Tunnel Drain, Agent Events & Broadcasts ====================

    private static async Task DrainTunnelLogsAsync(StreamReader sr)
    {
        try { while (await sr.ReadLineAsync().ConfigureAwait(false) is not null) { } } catch { }
    }

    private void OnAgentStreamEvent(object? sender, MobileAgentStreamEvent ev)
    {
        if (!IsRunning) return;
        if (ev.EventType == "agent_log" && ev.LogEntry is not null)
        {
            var payload = new
            {
                sessionId = ev.SessionId,
                coalesced = ev.CoalescedUpdate,
                log = new { seq = ev.LogEntry.Seq, kind = ev.LogEntry.Kind, text = ev.LogEntry.Text, timestampUtc = ev.LogEntry.TimestampUtc.ToString("O") }
            };
            BroadcastSse("agent_log", payload);
            BroadcastWsJson("agent_log", payload);
        }
        else
        {
            InvalidateStateCache();
            var payload = new { sessionId = ev.SessionId, session = ev.SessionSnapshot };
            BroadcastSse(ev.EventType, payload);
            BroadcastWsJson(ev.EventType, payload);
        }
    }

    private void OnAgentTurnCompleted(object? sender, (MobileAgentSessionRecord Session, bool Succeeded, string Summary) args)
    {
        BroadcastWsJson("agent_completed_alert", new
        {
            sessionId = args.Session.SessionId,
            title = args.Session.Title,
            succeeded = args.Succeeded,
            summary = args.Summary,
            provider = MobileAgentSessionManager.ProviderDisplayName(args.Session.Provider)
        });

        if (!_settings.MobileNotifyOnAgentFinish || string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl)) return;
        var title = args.Succeeded ? $"✅ {args.Session.Title} 已完成" : $"❌ {args.Session.Title} 执行异常";
        var body = $"**引擎**：{MobileAgentSessionManager.ProviderDisplayName(args.Session.Provider)}\n" +
                   $"**目录**：`{args.Session.EffectiveWorkingDir}`\n" +
                   $"**轮次**：第 {args.Session.TurnCount} 轮\n" +
                   $"**摘要**：{args.Summary}";
        _ = SendNotificationAsync(title, body, args.Succeeded ? MobileNotifyLevel.Success : MobileNotifyLevel.Error, $"session={Uri.EscapeDataString(args.Session.SessionId)}");
    }

    private void BroadcastSse(string eventName, object payload)
    {
        if (_sseClients.IsEmpty) return;
        var frame = $"event: {eventName}\ndata: {JsonSerializer.Serialize(payload, JsonOpts)}\n\n";
        foreach (var kv in _sseClients) kv.Value.TryEnqueue(frame);
    }

    private void BroadcastWsJson(string type, object data)
    {
        var envelope = JsonSerializer.Serialize(new { type, data, serverTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, JsonOpts);
        if (!_wsClients.IsEmpty)
        {
            foreach (var kv in _wsClients)
                if (kv.Value.IsAuthenticated) kv.Value.TryEnqueueText(envelope);
        }
        if (_p2pEngine is { ActivePeerCount: > 0 })
            _ = _p2pEngine.BroadcastControlJsonToPeersAsync(envelope, _cts?.Token ?? CancellationToken.None);
    }

    private void CloseClientsForDevice(string deviceId)
    {
        foreach (var kv in _sseClients)
            if (kv.Value.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase) && _sseClients.TryRemove(kv.Key, out var c))
                c.Dispose();
        foreach (var kv in _wsClients)
            if (kv.Value.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase) && _wsClients.TryRemove(kv.Key, out var w))
                w.Dispose();
        StopScreenStreamIfIdle();
    }

    // ==================== HTTP + RFC 6455 WebSocket Server Loop ====================

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try { _ = HandleClientAsync(await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false), ct); }
            catch { break; }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 30000;
                client.SendTimeout = 20000;
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
                using var stream = client.GetStream();

                for (var reqCount = 0; reqCount < 120 && !ct.IsCancellationRequested; reqCount++)
                {
                    var req = await ReadHttpRequestAsync(stream, remoteIp, ct).ConfigureAwait(false);
                    if (req is null) return;

                    // Full-duplex RFC 6455 WebSocket upgrade on /ws
                    if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase)
                        && req.Path.Equals("/ws", StringComparison.OrdinalIgnoreCase)
                        && req.GetHeader("Upgrade").Equals("websocket", StringComparison.OrdinalIgnoreCase))
                    {
                        client.SendTimeout = 0;
                        client.ReceiveTimeout = 0;
                        await HandleWebSocketUpgradeAsync(stream, req, ct).ConfigureAwait(false);
                        return;
                    }

                    var keepAlive = !req.GetHeader("Connection").Equals("close", StringComparison.OrdinalIgnoreCase);

                    if (req.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseAsync(stream, 204, "No Content", "application/json", Array.Empty<byte>(), ct, keepAlive: keepAlive).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    // Public static emergency page & health
                    if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                    {
                        if (req.Path == "/" || req.Path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", MobileAppHtmlBytes.Value, ct, noCache: true, keepAlive: keepAlive).ConfigureAwait(false);
                            if (!keepAlive) return;
                            continue;
                        }
                        if (req.Path.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponseAsync(stream, 200, "OK", "application/manifest+json; charset=utf-8", ManifestBytes, ct, keepAlive: keepAlive).ConfigureAwait(false);
                            if (!keepAlive) return;
                            continue;
                        }
                        if (req.Path.Equals("/icon.svg", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponseAsync(stream, 200, "OK", "image/svg+xml", IconSvgBytes, ct, keepAlive: keepAlive).ConfigureAwait(false);
                            if (!keepAlive) return;
                            continue;
                        }
                        if (req.Path.Equals("/api/health", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteJsonAsync(stream, 200, new
                            {
                                ok = true,
                                version = ProtocolVersion,
                                server = "ftc-switcher-mobile",
                                hostId = _hostIdentity.HostId,
                                hostName = _hostIdentity.HostName,
                                fingerprint = _hostIdentity.Fingerprint,
                                wsPath = "/ws",
                                serverTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                            }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                            if (!keepAlive) return;
                            continue;
                        }
                    }

                    if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) && req.Path.Equals("/api/pair", StringComparison.OrdinalIgnoreCase))
                    {
                        await HandlePairAsync(stream, req, ct, keepAlive).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    var device = AuthenticateRequest(req);
                    if (device is null)
                    {
                        await WriteJsonAsync(stream, 401, new { success = false, error = "unauthorized", message = "未配对或 Ed25519 授权无效，请重新扫码。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    // Legacy SSE compatibility endpoint
                    if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) && req.Path.Equals("/api/events", StringComparison.OrdinalIgnoreCase))
                    {
                        client.SendTimeout = 0;
                        client.ReceiveTimeout = 0;
                        await HandleSseAsync(stream, device, ct).ConfigureAwait(false);
                        return;
                    }

                    await DispatchAuthenticatedApiAsync(stream, req, device, ct, keepAlive).ConfigureAwait(false);
                    if (!keepAlive) return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (ex is not IOException) Emit($"[HTTP] {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // ==================== Full-Duplex WebSocket (/ws) + Mutual Ed25519 Auth ====================

    private async Task HandleWebSocketUpgradeAsync(NetworkStream stream, RawHttpRequest req, CancellationToken ct)
    {
        var secKey = req.GetHeader("Sec-WebSocket-Key");
        if (string.IsNullOrWhiteSpace(secKey))
        {
            await WriteJsonAsync(stream, 400, new { error = "missing_ws_key" }, ct, keepAlive: false).ConfigureAwait(false);
            return;
        }
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(secKey.Trim() + WsMagicGuid)));
        var handshake = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n");
        await stream.WriteAsync(handshake, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        using var ws = new MobileRawWebSocket(stream, isClient: false);
        var preAuth = AuthenticateRequest(req);
        var connId = Guid.NewGuid().ToString("N")[..10];
        var wsSession = new WsClientSession(connId, ws, preAuth?.DeviceId ?? "");
        _wsClients[connId] = wsSession;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, wsSession.Token);
        var sendLoop = wsSession.RunSendLoopAsync(linkedCts.Token);

        try
        {
            string? challengeNonce = null;
            long challengeTs = 0;
            if (preAuth is not null)
            {
                wsSession.IsAuthenticated = true;
                wsSession.DeviceId = preAuth.DeviceId;
                await SendWsAuthOkAsync(wsSession, preAuth, "").ConfigureAwait(false);
            }
            else
            {
                challengeNonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                challengeTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                wsSession.TryEnqueueText(JsonSerializer.Serialize(new
                {
                    type = "auth_challenge",
                    data = new
                    {
                        hostId = _hostIdentity.HostId,
                        hostName = _hostIdentity.HostName,
                        hostPubKey = _hostIdentity.PublicKeyBase64,
                        nonce = challengeNonce,
                        ts = challengeTs
                    }
                }, JsonOpts));
            }

            while (ws.IsOpen && !linkedCts.IsCancellationRequested)
            {
                var msg = await ws.ReceiveMessageAsync(linkedCts.Token, 16 * 1024 * 1024).ConfigureAwait(false);
                if (msg is null) break;
                if (msg.Value.Opcode != RawWsOpcode.Text) continue;

                var text = Encoding.UTF8.GetString(msg.Value.Payload);
                if (!wsSession.IsAuthenticated)
                {
                    var authed = TryCompleteWsEd25519Auth(text, challengeNonce ?? "", challengeTs, req.ClientIp);
                    if (authed is null)
                    {
                        wsSession.TryEnqueueText(JsonSerializer.Serialize(new { type = "auth_error", data = new { message = "Ed25519 公钥签名校验失败。" } }, JsonOpts));
                        await Task.Delay(120, linkedCts.Token).ConfigureAwait(false);
                        try { await ws.CloseAsync(linkedCts.Token).ConfigureAwait(false); } catch { }
                        break;
                    }
                    wsSession.DeviceId = authed.DeviceId;
                    wsSession.IsAuthenticated = true;
                    await SendWsAuthOkAsync(wsSession, authed, challengeNonce ?? "").ConfigureAwait(false);
                    Emit($"[WS] 设备通过 Ed25519 双向鉴权已连接：{authed.Label} ({authed.DeviceId})");
                    continue;
                }

                await HandleRealtimeControlMessageAsync(
                    wsSession.DeviceId,
                    text,
                    replyJson => { wsSession.TryEnqueueText(replyJson); return Task.CompletedTask; },
                    subscribed =>
                    {
                        wsSession.VideoSubscribed = subscribed;
                        if (!subscribed) StopScreenStreamIfIdle();
                    },
                    linkedCts.Token).ConfigureAwait(false);
            }
        }
        catch { }
        finally
        {
            _wsClients.TryRemove(connId, out _);
            wsSession.Cancel();
            try { await sendLoop.ConfigureAwait(false); } catch { }
            wsSession.Dispose();
            StopScreenStreamIfIdle();
        }
    }

    private Task SendWsAuthOkAsync(WsClientSession wsSession, PairedMobileDevice dev, string nonce)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hostSig = _hostIdentity.SignUtf8Base64Url(MobileEd25519.BuildAuthPayload("host_ok", _hostIdentity.HostId, dev.DeviceId, nonce, ts));
        wsSession.TryEnqueueText(JsonSerializer.Serialize(new
        {
            type = "auth_ok",
            data = new
            {
                version = ProtocolVersion,
                deviceId = dev.DeviceId,
                label = dev.Label,
                hostId = _hostIdentity.HostId,
                hostName = _hostIdentity.HostName,
                hostPubKey = _hostIdentity.PublicKeyBase64,
                ts,
                hostSig,
                topology = GetRouteTopology(),
                pendingApprovals = _approvals.Values.Where(a => !a.Resolved).OrderByDescending(a => a.CreatedUtc).Take(8).ToList()
            }
        }, JsonOpts));
        return Task.CompletedTask;
    }

    private PairedMobileDevice? TryCompleteWsEd25519Auth(string json, string expectedNonce, long challengeTs, string clientIp)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if ((JsonRead.Str(root, "type") ?? "") != "auth_response") return null;
            var data = root.TryGetProperty("data", out var d) ? d : root;

            var devId = (JsonRead.Str(data, "deviceId") ?? "").Trim();
            var sigB64 = (JsonRead.Str(data, "sig") ?? "").Trim();
            var ts = data.TryGetProperty("ts", out var tsEl) && tsEl.TryGetInt64(out var tv) ? tv : challengeTs;

            // 1. Preferred: Ed25519 challenge-response (single-use 128-bit expectedNonce guarantees replay safety even across clock drift)
            if (!string.IsNullOrEmpty(devId) && !string.IsNullOrEmpty(sigB64))
            {
                var clockOk = ts == challengeTs || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) <= 600;
                PairedMobileDevice? dev;
                lock (_sync) _devicesById.TryGetValue(devId, out dev);
                if (dev is not null && !string.IsNullOrWhiteSpace(dev.PublicKeyBase64))
                {
                    if (!clockOk)
                    {
                        Emit($"[WS Auth] 拒绝 {dev.Label} ({dev.DeviceId})：时间戳偏差过大 (ts={ts}, server={DateTimeOffset.UtcNow.ToUnixTimeSeconds()})");
                        return null;
                    }
                    if (MobileEd25519.TryDecodeBase64Key(dev.PublicKeyBase64, 32, out var pubKey)
                        && MobileEd25519.TryDecodeBase64Key(sigB64, 64, out var sigBytes))
                    {
                        var payload = MobileEd25519.BuildAuthPayload("client_ws", _hostIdentity.HostId, dev.DeviceId, expectedNonce, ts);
                        if (MobileEd25519.Verify(pubKey, Encoding.UTF8.GetBytes(payload), sigBytes))
                        {
                            lock (_sync) TouchDeviceLocked(dev, clientIp);
                            return dev;
                        }
                    }
                    Emit($"[WS Auth] 拒绝 {dev.Label} ({dev.DeviceId})：Ed25519 签名不匹配");
                    return null;
                }
            }

            // 2. Legacy Bearer fallback (e.g. devices paired on v3.3.x before upgrading PC to v3.4 without a stored PublicKeyBase64)
            var bearer = JsonRead.Str(data, "token");
            if (!string.IsNullOrWhiteSpace(bearer))
            {
                var h = ComputeSha256Hex(bearer.Trim());
                lock (_sync)
                {
                    if (_devicesByHash.TryGetValue(h, out var legacyDev))
                    {
                        TouchDeviceLocked(legacyDev, clientIp);
                        return legacyDev;
                    }
                }
            }

            return null;
        }
        catch { return null; }
    }

    private Task HandleP2pControlMessageAsync(string deviceId, string json, Func<string, Task> sendText, Func<byte[], Task> sendBinary)
        => HandleRealtimeControlMessageAsync(deviceId, json, sendText,
            subscribed =>
            {
                _p2pEngine?.SetPeerVideoSubscribed(deviceId, subscribed);
                if (!subscribed) StopScreenStreamIfIdle();
            },
            _cts?.Token ?? CancellationToken.None);

    private async Task HandleRealtimeControlMessageAsync(
        string deviceId,
        string rawJson,
        Func<string, Task> sendReply,
        Action<bool> setVideoSubscribed,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            var type = (JsonRead.Str(root, "type") ?? "").Trim().ToLowerInvariant();
            var reqId = JsonRead.Str(root, "reqId");
            var data = root.TryGetProperty("data", out var dEl) ? dEl : root;

            Task Reply(string replyType, object payload) =>
                sendReply(JsonSerializer.Serialize(new { type = replyType, reqId, data = payload, serverTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, JsonOpts));

            switch (type)
            {
                case "ping":
                    var cTs = data.TryGetProperty("clientTs", out var ctEl) && ctEl.TryGetInt64(out var cv) ? cv : 0;
                    await Reply("pong", new { clientTs = cTs, serverTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }).ConfigureAwait(false);
                    break;

                case "get_state":
                    var force = JsonRead.Bool(data, "force") ?? false;
                    var stateObj = await BuildFullStateAsync(force, ct).ConfigureAwait(false);
                    await Reply("state_snapshot", stateObj).ConfigureAwait(false);
                    break;

                case "switch_ag_next":
                case "switch_ag":
                    var (agOk, agMsg, agEmail) = await ExecuteAntigravitySwitchAsync(type == "switch_ag_next" ? null : JsonRead.Str(data, "accountKey"), JsonRead.Bool(data, "hotSwitch"), JsonRead.Bool(data, "restartDesktop"), ct).ConfigureAwait(false);
                    await Reply("action_result", new { action = type, success = agOk, message = agMsg, activeEmail = agEmail }).ConfigureAwait(false);
                    break;

                case "switch_codex":
                    var (cxOk, cxMsg) = await ExecuteCodexSwitchAsync(JsonRead.Str(data, "mode") ?? "chatgpt", JsonRead.Str(data, "providerId"), JsonRead.Str(data, "accountKey"), JsonRead.Bool(data, "restartDesktop"), ct).ConfigureAwait(false);
                    await Reply("action_result", new { action = type, success = cxOk, message = cxMsg }).ConfigureAwait(false);
                    break;

                case "approval_respond":
                    var aprId = JsonRead.Str(data, "approvalId") ?? "";
                    var aprAct = JsonRead.Str(data, "action") ?? "approve";
                    var (apOk, apMsg) = await RespondApprovalAsync(aprId, aprAct, ct).ConfigureAwait(false);
                    await Reply("action_result", new { action = type, approvalId = aprId, success = apOk, message = apMsg }).ConfigureAwait(false);
                    break;

                // ---- ConPTY Interactive Terminal ----
                case "pty_list":
                    await Reply("pty_list", new { sessions = _conPty?.ListSessions() ?? [] }).ConfigureAwait(false);
                    break;

                case "pty_open":
                    var pty = GetOrCreateConPty();
                    var cols = data.TryGetProperty("cols", out var cEl) && cEl.TryGetInt32(out var colVal) ? colVal : 100;
                    var rows = data.TryGetProperty("rows", out var rEl) && rEl.TryGetInt32(out var rowVal) ? rowVal : 30;
                    var (pOk, pMsg, pSum, pScroll) = pty.OpenSession(JsonRead.Str(data, "workingDir"), JsonRead.Str(data, "shell"), cols, rows, JsonRead.Str(data, "title"));
                    await Reply("pty_opened", new { success = pOk, message = pMsg, session = pSum, scrollback = pScroll }).ConfigureAwait(false);
                    break;

                case "pty_attach":
                    var attachId = JsonRead.Str(data, "ptyId") ?? "";
                    await Reply("pty_scrollback", new { ptyId = attachId, data = _conPty?.GetScrollback(attachId) ?? "" }).ConfigureAwait(false);
                    break;

                case "pty_snapshot":
                {
                    var snapPtyId = (JsonRead.Str(data, "ptyId") ?? "").Trim();
                    if (_conPty is not null && _conPty.TryCaptureAnsiSnapshot(snapPtyId, out var ansiFrame, out var stateEpoch, out var snapCols, out var snapRows))
                    {
                        await Reply("pty_snapshot", new
                        {
                            success = true,
                            ptyId = snapPtyId,
                            ansiFrame,
                            stateEpoch,
                            cols = snapCols,
                            rows = snapRows
                        }).ConfigureAwait(false);
                    }
                    else
                    {
                        await Reply("pty_snapshot", new
                        {
                            success = false,
                            ptyId = snapPtyId,
                            ansiFrame = string.Empty,
                            stateEpoch = 0L,
                            cols = 0,
                            rows = 0,
                            message = "未找到目标 ConPTY 终端会话。"
                        }).ConfigureAwait(false);
                    }
                    break;
                }

                case "pty_input":
                    var inId = JsonRead.Str(data, "ptyId") ?? "";
                    var inText = JsonRead.Str(data, "data") ?? "";
                    _conPty?.WriteInput(inId, inText);
                    break;

                case "pty_resize":
                    var rzId = JsonRead.Str(data, "ptyId") ?? "";
                    var rzCols = data.TryGetProperty("cols", out var rc) && rc.TryGetInt32(out var rcv) ? rcv : 100;
                    var rzRows = data.TryGetProperty("rows", out var rr) && rr.TryGetInt32(out var rrv) ? rrv : 30;
                    _conPty?.Resize(rzId, rzCols, rzRows);
                    break;

                case "pty_close":
                    var clId = JsonRead.Str(data, "ptyId") ?? "";
                    var closed = _conPty?.CloseSession(clId) == true;
                    await Reply("pty_closed", new { ptyId = clId, success = closed }).ConfigureAwait(false);
                    break;

                // ---- On-Demand Hardware Screen Streaming (0 idle RAM/VRAM) ----
                case "stream_list_windows":
                    await Reply("stream_windows", new { windows = MobileScreenStreamService.EnumerateStreamableWindows() }).ConfigureAwait(false);
                    break;

                case "stream_start":
                    var sMode = JsonRead.Str(data, "mode") ?? "desktop";
                    var sHwnd = data.TryGetProperty("hwnd", out var hEl) && hEl.TryGetInt64(out var hv) ? hv : 0L;
                    var sFps = data.TryGetProperty("fps", out var fEl) && fEl.TryGetInt32(out var fv) ? fv : 60;
                    var sMaxW = data.TryGetProperty("maxWidth", out var wEl) && wEl.TryGetInt32(out var wv) ? wv : 1280;
                    var sBps = data.TryGetProperty("bitrateKbps", out var bEl) && bEl.TryGetInt32(out var bv) ? bv : 2500;
                    setVideoSubscribed(true);
                    var (sOk, sMsg, sStats) = StartScreenStreamForViewer(new ScreenStreamOptions(sMode, sHwnd, sFps, sMaxW, sBps));
                    if (!sOk) setVideoSubscribed(false);
                    await Reply("stream_started", new { success = sOk, message = sMsg, stats = sStats }).ConfigureAwait(false);
                    break;

                case "stream_stop":
                    setVideoSubscribed(false);
                    StopScreenStreamIfIdle();
                    await Reply("stream_stopped", new { success = true }).ConfigureAwait(false);
                    break;

                case "stream_keyframe":
                    _screenStream?.RequestKeyFrame();
                    break;

                case "input_mouse":
                    var mAct = JsonRead.Str(data, "action") ?? "move";
                    var mx = data.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out var xv) ? xv : 0.5;
                    var my = data.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out var yv) ? yv : 0.5;
                    var mBtn = JsonRead.Str(data, "button") ?? "left";
                    var mWhl = data.TryGetProperty("wheelDelta", out var wdEl) && wdEl.TryGetInt32(out var wdv) ? wdv : 0;
                    _screenStream?.InjectMouse(mAct, mx, my, mBtn, mWhl);
                    break;

                case "input_key":
                    var vk = data.TryGetProperty("vk", out var vkEl) && vkEl.TryGetInt32(out var vkv) ? (ushort)vkv : (ushort)0;
                    if (vk != 0)
                        _screenStream?.InjectKey(vk, JsonRead.Bool(data, "ctrl") == true, JsonRead.Bool(data, "alt") == true, JsonRead.Bool(data, "shift") == true, JsonRead.Bool(data, "win") == true);
                    break;

                case "input_text":
                    var itxt = JsonRead.Str(data, "text") ?? "";
                    if (!string.IsNullOrEmpty(itxt))
                    {
                        if (_screenStream is not null) _screenStream.InjectUnicodeText(itxt);
                        else
                        {
                            // Allow injecting voice/text even when not streaming if explicitly requested
                            using var temp = new MobileScreenStreamService();
                            temp.InjectUnicodeText(itxt);
                        }
                    }
                    break;

                // ---- Cross-Device Clipboard & Image Transfer ----
                case "clipboard_pull":
                    var (cpOk, cpText, cpMsg) = MobileClipboardTransferService.ReadDesktopClipboardText();
                    await Reply("clipboard_data", new { success = cpOk, text = cpText, message = cpMsg }).ConfigureAwait(false);
                    break;

                case "clipboard_push":
                    var pushText = JsonRead.Str(data, "text") ?? "";
                    var (cwOk, cwMsg) = MobileClipboardTransferService.WriteDesktopClipboardText(pushText);
                    await Reply("action_result", new { action = type, success = cwOk, message = cwMsg }).ConfigureAwait(false);
                    break;

                case "upload_image":
                    var b64 = JsonRead.Str(data, "base64") ?? "";
                    var imgBytes = string.IsNullOrWhiteSpace(b64) ? Array.Empty<byte>() : Convert.FromBase64String(b64);
                    var imgRes = MobileClipboardTransferService.ReceiveImageFromMobile(imgBytes, JsonRead.Str(data, "fileName"), JsonRead.Str(data, "target") ?? "both", JsonRead.Str(data, "workspace"));
                    await Reply("image_transfer_result", imgRes).ConfigureAwait(false);
                    break;

                // ---- SR-2 / SR-3 Scoped Ed25519 Auth, Virtual Privacy Display & Iroh Transport ----
                case "auth_scopes_list":
                {
                    var reg = GetOrCreateAuthScopeRegistry();
                    var scopes = new List<object>(3);
                    foreach (RemoteAuthScope sc in Enum.GetValues<RemoteAuthScope>())
                    {
                        var wire = RemoteAuthScopeRegistry.ToScopeWireName(sc);
                        var pub = reg.GetScopePublicKey(sc);
                        var allowed = RemoteAuthScopeRegistry.GetAllowedCapabilitiesMask(sc);
                        scopes.Add(new
                        {
                            scope = wire,
                            issuerKeyId = reg.GetScopeIssuerKeyId(sc),
                            publicKeyBase64 = MobileEd25519.ToBase64Url(pub),
                            allowedCapabilities = (ulong)allowed,
                            allowedCapabilitiesText = allowed.ToString(),
                            minValidRevocationEpoch = reg.GetScopeMinValidEpoch(sc),
                            revokedTokenCount = reg.GetRevokedTokens(sc).Count
                        });
                    }
                    await Reply("auth_scopes_list", new
                    {
                        success = true,
                        revocationEpoch = reg.RevocationEpoch,
                        rollbackDetectedOnLoad = reg.RollbackDetectedOnLoad,
                        scopes,
                        revokedTokens = reg.GetRevokedTokens()
                    }).ConfigureAwait(false);
                    break;
                }

                case "auth_scope_issue":
                {
                    var scopeWire = (JsonRead.Str(data, "scope") ?? string.Empty).Trim();
                    if (!RemoteAuthScopeRegistry.TryParseScopeWireName(scopeWire, out var targetScope))
                    {
                        await Reply("auth_scope_issued", new { success = false, error = "invalid_scope", message = $"不支持的授权作用域：{scopeWire}（仅支持 remote_control / p2p_sync / pet_visitor）。" }).ConfigureAwait(false);
                        break;
                    }

                    byte[]? subjectPub;
                    var subjectPubRaw = (JsonRead.Str(data, "subjectPublicKey", "subjectPubKey", "publicKey") ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(subjectPubRaw))
                    {
                        if (!MobileEd25519.TryDecodeBase64Key(subjectPubRaw, 32, out subjectPub))
                        {
                            await Reply("auth_scope_issued", new { success = false, error = "invalid_subject_public_key", message = "主体 Ed25519 公钥格式无效（需 32 字节 Base64/Base64Url）。" }).ConfigureAwait(false);
                            break;
                        }
                    }
                    else
                    {
                        subjectPub = LookupDevicePublicKeyBytes(deviceId);
                        if (subjectPub is null)
                        {
                            await Reply("auth_scope_issued", new { success = false, error = "missing_subject_public_key", message = "当前设备未绑定 Ed25519 公钥，请显式传入 subjectPublicKey。" }).ConfigureAwait(false);
                            break;
                        }
                    }

                    if (!TryParseScopeCapabilities(data, targetScope, out var caps, out var capErr))
                    {
                        await Reply("auth_scope_issued", new { success = false, error = "invalid_capabilities", message = capErr }).ConfigureAwait(false);
                        break;
                    }

                    if (!RemoteAuthScopeRegistry.AreCapabilitiesAllowedForScope(targetScope, caps))
                    {
                        await Reply("auth_scope_issued", new
                        {
                            success = false,
                            error = "capability_out_of_scope",
                            message = $"越权签发拦截：作用域 {scopeWire} 严禁授予能力位 [{caps}]（仅允许 [{RemoteAuthScopeRegistry.GetAllowedCapabilitiesMask(targetScope)}]）。"
                        }).ConfigureAwait(false);
                        break;
                    }

                    long ttlSeconds = 3600;
                    if (data.TryGetProperty("ttlSeconds", out var ttlEl) || data.TryGetProperty("lifetimeSeconds", out ttlEl))
                    {
                        if (!ttlEl.TryGetInt64(out var parsedTtl) || parsedTtl <= 0)
                        {
                            await Reply("auth_scope_issued", new { success = false, error = "invalid_ttl", message = "令牌有效期 (ttlSeconds) 必须大于 0。" }).ConfigureAwait(false);
                            break;
                        }
                        ttlSeconds = Math.Clamp(parsedTtl, 1, 30L * 86400);
                    }

                    var subjectLabel = JsonRead.Str(data, "subjectLabel", "label");
                    var reg = GetOrCreateAuthScopeRegistry();
                    var token = reg.IssueToken(targetScope, subjectPub, caps, TimeSpan.FromSeconds(ttlSeconds), subjectLabel);
                    Emit($"[AuthScope] 已签发隔离作用域令牌：scope={token.Scope}, tokenId={token.TokenId}, issuer={token.IssuerKeyId}");
                    await Reply("auth_scope_issued", new
                    {
                        success = true,
                        scope = token.Scope,
                        revocationEpoch = reg.RevocationEpoch,
                        token,
                        message = $"已签发 {token.Scope} 作用域隔离令牌 ({token.TokenId})。"
                    }).ConfigureAwait(false);
                    break;
                }

                case "auth_scope_revoke":
                {
                    var scopeWire = (JsonRead.Str(data, "scope") ?? string.Empty).Trim();
                    if (!RemoteAuthScopeRegistry.TryParseScopeWireName(scopeWire, out var targetScope))
                    {
                        await Reply("auth_scope_revoked", new { success = false, error = "invalid_scope", message = $"不支持的授权作用域：{scopeWire}。" }).ConfigureAwait(false);
                        break;
                    }

                    var tokenId = (JsonRead.Str(data, "tokenId") ?? string.Empty).Trim();
                    var subjectPubRaw = (JsonRead.Str(data, "subjectPublicKey", "subjectPubKey", "publicKey") ?? string.Empty).Trim();
                    var revokeAll = JsonRead.Bool(data, "revokeAll") == true;
                    var reason = JsonRead.Str(data, "reason");
                    var reg = GetOrCreateAuthScopeRegistry();

                    long newEpoch;
                    string revokeSummary;
                    if (revokeAll)
                    {
                        newEpoch = reg.RevokeAllTokensInScope(targetScope, reason);
                        revokeSummary = $"已撤销作用域 {scopeWire} 全部历史令牌（RevocationEpoch={newEpoch}）。";
                    }
                    else if (!string.IsNullOrEmpty(tokenId))
                    {
                        newEpoch = reg.RevokeToken(targetScope, tokenId, reason);
                        revokeSummary = $"已不可逆撤销令牌 {tokenId}（RevocationEpoch={newEpoch}）。";
                    }
                    else if (!string.IsNullOrEmpty(subjectPubRaw))
                    {
                        if (!MobileEd25519.TryDecodeBase64Key(subjectPubRaw, 32, out var subjPub))
                        {
                            await Reply("auth_scope_revoked", new { success = false, error = "invalid_subject_public_key", message = "主体 Ed25519 公钥格式无效。" }).ConfigureAwait(false);
                            break;
                        }
                        newEpoch = reg.RevokeSubject(targetScope, subjPub, reason);
                        revokeSummary = $"已不可逆撤销主体在作用域 {scopeWire} 的授权（RevocationEpoch={newEpoch}）。";
                    }
                    else
                    {
                        await Reply("auth_scope_revoked", new { success = false, error = "missing_target", message = "请提供要撤销的 tokenId、subjectPublicKey 或设置 revokeAll=true。" }).ConfigureAwait(false);
                        break;
                    }

                    Emit($"[AuthScope] {revokeSummary}");
                    await Reply("auth_scope_revoked", new
                    {
                        success = true,
                        scope = RemoteAuthScopeRegistry.ToScopeWireName(targetScope),
                        tokenId = string.IsNullOrEmpty(tokenId) ? null : tokenId,
                        revokeAll,
                        revocationEpoch = newEpoch,
                        minValidRevocationEpoch = reg.GetScopeMinValidEpoch(targetScope),
                        message = revokeSummary
                    }).ConfigureAwait(false);
                    break;
                }

                case "vdisplay_status":
                {
                    var probe = VirtualDisplayDriverProbe.ProbeReadOnly(allowDxgiEnumeration: false);
                    PrivacyDisplaySessionController? ctrl;
                    lock (_sync) ctrl = _privacyDisplay;
                    var sessionState = ctrl?.State ?? PrivacyDisplaySessionState.Inactive;
                    await Reply("vdisplay_status", new
                    {
                        success = true,
                        driver = new
                        {
                            status = probe.Status.ToString(),
                            kind = probe.Kind.ToString(),
                            driverName = probe.DriverName,
                            adapterDescription = probe.AdapterDescription,
                            detectedCount = probe.DetectedDrivers.Count,
                            detectedDrivers = probe.DetectedDrivers.Select(d => new
                            {
                                kind = d.Kind.ToString(),
                                displayName = d.DisplayName,
                                adapterDescription = d.AdapterDescription,
                                adapterIndex = d.AdapterIndex,
                                priority = d.Priority
                            }).ToList(),
                            requiresManualInstall = probe.RequiresManualInstall,
                            installGuidance = probe.InstallGuidance,
                            message = probe.Message
                        },
                        session = new
                        {
                            state = sessionState.ToString(),
                            isActive = ctrl?.IsActive == true,
                            sessionId = ctrl?.ActiveSessionId,
                            virtualDisplayId = ctrl?.ActiveVirtualDisplayId,
                            physicalDisplaysBlanked = ctrl?.PhysicalDisplaysBlanked == true,
                            migratedWindowCount = ctrl?.Ledger.Count ?? 0
                        },
                        banner = BuildPrivacyBannerDto(ctrl?.CurrentBannerState)
                    }).ConfigureAwait(false);
                    break;
                }

                case "vdisplay_emergency_restore":
                {
                    var ctrl = GetOrCreatePrivacyDisplayController();
                    var report = ctrl.TriggerEmergencyRestore();
                    Emit($"[VDisplay] 触发紧急恢复：{report.Message}");
                    await Reply("vdisplay_emergency_restore", new
                    {
                        success = report.IsFullyClean,
                        reason = report.Reason.ToString(),
                        sessionId = report.SessionId,
                        virtualDisplayId = report.VirtualDisplayId,
                        physicalDisplaysWereBlanked = report.PhysicalDisplaysWereBlanked,
                        physicalDisplaysRestored = report.PhysicalDisplaysRestored,
                        totalWindowsInLedger = report.TotalWindowsInLedger,
                        restoredWindowCount = report.RestoredWindowCount,
                        failedWindowCount = report.FailedWindowCount,
                        virtualDisplayDestroyed = report.VirtualDisplayDestroyed,
                        isFullyClean = report.IsFullyClean,
                        errors = report.Errors,
                        message = report.Message,
                        banner = BuildPrivacyBannerDto(ctrl.CurrentBannerState)
                    }).ConfigureAwait(false);
                    break;
                }

                case "stream_transport_status":
                {
                    var nodeId = IrohNodeIdCodec.FromHostIdentity(_hostIdentity);
                    var shortNodeId = IrohNodeIdCodec.ToShortId(nodeId);
                    var nodeFingerprint = IrohNodeIdCodec.ComputeFingerprint(nodeId);
                    IrohSidecarBridge? iroh;
                    lock (_sync) iroh = _irohSidecar;

                    var irohStatus = iroh?.GetStatus();
                    var resolvedBin = irohStatus?.BinaryPath ?? IrohSidecarBridge.ResolveSidecarBinaryPath(new IrohSidecarOptions(AppDataOverride: _appDataOverride));
                    var mode = irohStatus?.Mode ?? TransportFallbackMode.WebSocketFallback;
                    var sidecarState = irohStatus?.State ?? IrohSidecarState.FallbackWebSocket;
                    var isFallback = mode == TransportFallbackMode.WebSocketFallback;
                    var reason = irohStatus?.LastMessage
                        ?? (string.IsNullOrWhiteSpace(resolvedBin)
                            ? $"本机未部署可选 Iroh 侧车（{IrohSidecarBridge.DefaultBinaryName}），已自动回退至 WebSocket 通道。"
                            : "检测到可选 Iroh 侧车二进制（按需启动），当前运行在 WebSocket 回退模式。");

                    await Reply("stream_transport_status", new
                    {
                        success = true,
                        nodeId,
                        shortNodeId,
                        nodeFingerprint,
                        hostFingerprint = _hostIdentity.Fingerprint,
                        transportMode = mode.ToString(),
                        sidecarState = sidecarState.ToString(),
                        isWebSocketFallback = isFallback,
                        sidecarDeployed = !string.IsNullOrWhiteSpace(resolvedBin),
                        sidecarPid = irohStatus?.ProcessId,
                        isDeElevated = irohStatus?.IsDeElevated ?? false,
                        isJobAssigned = irohStatus?.IsJobAssigned ?? false,
                        isStreaming = IsScreenStreaming,
                        wsPath = "/ws",
                        message = reason
                    }).ConfigureAwait(false);
                    break;
                }
            }
        }
        catch { }
    }

    // ==================== Pairing & Ed25519 + Legacy Bearer Auth ====================

    private async Task HandlePairAsync(NetworkStream stream, RawHttpRequest req, CancellationToken ct, bool keepAlive)
    {
        var ip = req.ClientIp;
        var now = DateTime.UtcNow;
        if (_pairRateLimits.TryGetValue(ip, out var rl) && now - rl.WindowStartUtc < TimeSpan.FromMinutes(5) && rl.Failures >= 10)
        {
            await WriteJsonAsync(stream, 429, new { success = false, message = "配对失败次数过多，请 5 分钟后再试或刷新桌面端配对码。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        string code = "", label = "", pubKeyB64 = "";
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.Body) ? "{}" : req.Body);
            code = (JsonRead.Str(doc.RootElement, "code", "pair", "pin") ?? string.Empty).Trim();
            label = (JsonRead.Str(doc.RootElement, "deviceName", "label") ?? string.Empty).Trim();
            pubKeyB64 = (JsonRead.Str(doc.RootElement, "publicKey", "pubKey") ?? string.Empty).Trim();
        }
        catch { }

        bool matched;
        lock (_sync)
        {
            EnsureFreshPairingLocked();
            matched = FixedEquals(code, _pairingCode) || FixedEquals(code, _pairingPin);
        }

        if (!matched)
        {
            _pairRateLimits.AddOrUpdate(ip, (1, now), (_, prev) => now - prev.WindowStartUtc >= TimeSpan.FromMinutes(5) ? (1, now) : (prev.Failures + 1, prev.WindowStartUtc));
            await WriteJsonAsync(stream, 403, new { success = false, message = "配对码无效或已过期，请核对桌面端最新二维码或 6 位 PIN。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        string normalizedPub = "";
        string keyFp = "";
        if (!string.IsNullOrWhiteSpace(pubKeyB64))
        {
            if (!MobileEd25519.TryDecodeBase64Key(pubKeyB64, 32, out var pubBytes))
            {
                await WriteJsonAsync(stream, 400, new { success = false, message = "设备 Ed25519 公钥格式无效（需 32 字节 Base64/Base64Url）。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                return;
            }
            normalizedPub = MobileEd25519.ToBase64Url(pubBytes);
            keyFp = MobileEd25519.ComputeFingerprint(pubBytes);
        }

        _pairRateLimits.TryRemove(ip, out _);
        var rawToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var hashHex = ComputeSha256Hex(rawToken);
        var dev = new PairedMobileDevice
        {
            DeviceId = Guid.NewGuid().ToString("N")[..8],
            Label = string.IsNullOrWhiteSpace(label) ? SummarizeUserAgent(req.GetHeader("User-Agent")) : label[..Math.Min(40, label.Length)],
            TokenHashHex = hashHex,
            PublicKeyBase64 = normalizedPub,
            KeyFingerprint = keyFp,
            PairedUtc = now,
            LastSeenUtc = now,
            LastIp = ip
        };

        lock (_sync)
        {
            // Deduplicate re-pairing from the same phone public key (prevents stale duplicate device entries)
            if (!string.IsNullOrEmpty(normalizedPub))
            {
                foreach (var old in _devicesById.Values.Where(x => string.Equals(x.PublicKeyBase64, normalizedPub, StringComparison.Ordinal)).ToList())
                {
                    _devicesById.Remove(old.DeviceId);
                    if (!string.IsNullOrWhiteSpace(old.TokenHashHex)) _devicesByHash.Remove(old.TokenHashHex);
                }
            }
            _devicesById[dev.DeviceId] = dev;
            _devicesByHash[hashHex] = dev;
            SavePairedDevicesLocked();
        }
        RotatePairingCode();
        InvalidateStateCache();
        Emit($"[Auth] 新手机已配对：{dev.Label} ({dev.DeviceId}{(keyFp.Length > 0 ? $", Ed25519:{keyFp}" : "")}, IP={ip})");
        DevicesChanged?.Invoke(this, EventArgs.Empty);

        var isHttps = req.GetHeader("X-Forwarded-Proto").Equals("https", StringComparison.OrdinalIgnoreCase)
            || req.GetHeader("CF-Visitor").Contains("https", StringComparison.OrdinalIgnoreCase);
        var cookie = $"{CookieName}={rawToken}; Path=/; HttpOnly; SameSite=Lax; Max-Age=2592000" + (isHttps ? "; Secure" : "");
        await WriteJsonAsync(stream, 200, new
        {
            success = true,
            token = rawToken,
            deviceId = dev.DeviceId,
            label = dev.Label,
            ed25519Enabled = !string.IsNullOrEmpty(normalizedPub),
            hostId = _hostIdentity.HostId,
            hostName = _hostIdentity.HostName,
            hostPubKey = _hostIdentity.PublicKeyBase64,
            hostFingerprint = _hostIdentity.Fingerprint,
            serverTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            topology = GetRouteTopology()
        }, ct, extraHeaders: $"Set-Cookie: {cookie}\r\n", keepAlive: keepAlive).ConfigureAwait(false);
    }

    private PairedMobileDevice? AuthenticateRequest(RawHttpRequest req)
    {
        // 1. Preferred: Stateless Ed25519 signed request headers (works forever across Wi-Fi / 5G / Tailscale / WSS!)
        var devIdHdr = req.GetHeader("X-FTC-DeviceId");
        var sigHdr = req.GetHeader("X-FTC-Signature");
        var tsHdr = req.GetHeader("X-FTC-Timestamp");
        var nonceHdr = req.GetHeader("X-FTC-Nonce");
        if (!string.IsNullOrWhiteSpace(devIdHdr) && !string.IsNullOrWhiteSpace(sigHdr)
            && long.TryParse(tsHdr, out var tsVal) && !string.IsNullOrWhiteSpace(nonceHdr))
        {
            PairedMobileDevice? dev;
            lock (_sync) _devicesById.TryGetValue(devIdHdr.Trim(), out dev);

            // If this device has a registered Ed25519 public key, enforce strict Ed25519 verification;
            // if it is a legacy pre-v3.4 device with empty PublicKeyBase64, fall through to Bearer token compatibility below.
            if (dev is not null && !string.IsNullOrWhiteSpace(dev.PublicKeyBase64))
            {
                var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (Math.Abs(nowSec - tsVal) <= 300)
                {
                    var replayKey = $"{devIdHdr}:{nonceHdr}";
                    if (_usedAuthNonces.TryAdd(replayKey, nowSec))
                    {
                        PruneOldNonces(nowSec);
                        if (MobileEd25519.TryDecodeBase64Key(dev.PublicKeyBase64, 32, out var pubKey)
                            && MobileEd25519.TryDecodeBase64Key(sigHdr, 64, out var sigBytes))
                        {
                            var payload = MobileEd25519.BuildHttpAuthPayload(req.Method, req.RawTarget, dev.DeviceId, nonceHdr.Trim(), tsVal);
                            if (MobileEd25519.Verify(pubKey, Encoding.UTF8.GetBytes(payload), sigBytes))
                            {
                                lock (_sync) TouchDeviceLocked(dev, req.ClientIp);
                                return dev;
                            }
                        }
                    }
                }
                else
                {
                    Emit($"[Auth] HTTP Ed25519 时间戳偏差过大 ({dev.DeviceId}: client={tsVal}, server={nowSec})");
                }
                return null;
            }
            if (dev is null) return null;
        }

        // 2. Fallback: Bearer token / Cookie (for emergency HTML page & legacy compatibility)
        string? rawToken = null;
        var auth = req.GetHeader("Authorization");
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            rawToken = auth[7..].Trim();
        if (string.IsNullOrWhiteSpace(rawToken))
            rawToken = req.GetCookie(CookieName);
        if (string.IsNullOrWhiteSpace(rawToken) && (req.Path.Equals("/api/events", StringComparison.OrdinalIgnoreCase) || req.Path.Equals("/ws", StringComparison.OrdinalIgnoreCase)))
            req.Query.TryGetValue("token", out rawToken);
        if (string.IsNullOrWhiteSpace(rawToken)) return null;

        var hash = ComputeSha256Hex(rawToken.Trim());
        lock (_sync)
        {
            if (!_devicesByHash.TryGetValue(hash, out var dev)) return null;
            TouchDeviceLocked(dev, req.ClientIp);
            return dev;
        }
    }

    private void TouchDeviceLocked(PairedMobileDevice dev, string ip)
    {
        if ((DateTime.UtcNow - dev.LastSeenUtc).TotalSeconds > 30 || dev.LastIp != ip)
        {
            dev.LastSeenUtc = DateTime.UtcNow;
            dev.LastIp = ip;
            SavePairedDevicesLocked();
        }
    }

    private void PruneOldNonces(long nowSec)
    {
        if (_usedAuthNonces.Count < 512) return;
        foreach (var kv in _usedAuthNonces)
            if (nowSec - kv.Value > 180) _usedAuthNonces.TryRemove(kv.Key, out _);
    }

    private byte[]? LookupDevicePublicKeyBytes(string deviceId)
    {
        lock (_sync)
        {
            if (_devicesById.TryGetValue(deviceId, out var d) && MobileEd25519.TryDecodeBase64Key(d.PublicKeyBase64, 32, out var pub))
                return pub;
        }
        return null;
    }

    // ==================== Legacy SSE Handler ====================

    private static readonly byte[] CrLfBytes = "\r\n"u8.ToArray();
    private static readonly string SseProxyFlushPadding = ":" + new string(' ', 2048) + "\n\n";

    private static async Task WriteChunkedSseFrameAsync(NetworkStream stream, string text, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        if (payload.Length == 0) return;
        var lenPrefix = Encoding.ASCII.GetBytes($"{payload.Length:X}\r\n");
        await stream.WriteAsync(lenPrefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.WriteAsync(CrLfBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task HandleSseAsync(NetworkStream stream, PairedMobileDevice device, CancellationToken ct)
    {
        var hdr = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/event-stream; charset=utf-8\r\n" +
            "Cache-Control: no-cache, no-transform\r\n" +
            "Transfer-Encoding: chunked\r\n" +
            "Connection: keep-alive\r\n" +
            "X-Accel-Buffering: no\r\n\r\n");
        await stream.WriteAsync(hdr, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var id = Guid.NewGuid().ToString("N");
        var client = new SseClient(device.DeviceId);
        _sseClients[id] = client;
        try
        {
            await WriteChunkedSseFrameAsync(stream, SseProxyFlushPadding + $"event: hello\ndata: {JsonSerializer.Serialize(new { ok = true, deviceId = device.DeviceId }, JsonOpts)}\n\n", ct).ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, client.Token);
            while (!linked.IsCancellationRequested)
            {
                using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                pingCts.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    var frame = await client.ReadAsync(pingCts.Token).ConfigureAwait(false);
                    await WriteChunkedSseFrameAsync(stream, frame, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!linked.IsCancellationRequested)
                {
                    await WriteChunkedSseFrameAsync(stream, ": keepalive\n\n", linked.Token).ConfigureAwait(false);
                }
            }
        }
        catch { }
        finally
        {
            _sseClients.TryRemove(id, out _);
            client.Dispose();
        }
    }

    // ==================== Authenticated HTTP API Dispatch ====================

    private async Task DispatchAuthenticatedApiAsync(NetworkStream stream, RawHttpRequest req, PairedMobileDevice device, CancellationToken ct, bool keepAlive)
    {
        var path = req.Path;
        var method = req.Method.ToUpperInvariant();

        if (method == "GET" && path.Equals("/api/auth/me", StringComparison.OrdinalIgnoreCase))
        {
            var topo = GetRouteTopology();
            await WriteJsonAsync(stream, 200, new
            {
                ok = true,
                deviceId = device.DeviceId,
                label = device.Label,
                ed25519 = !string.IsNullOrEmpty(device.PublicKeyBase64),
                publicUrl = topo.NamedTunnelUrl,
                lanUrl = topo.LanUrl,
                topology = topo
            }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/routes", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 200, GetRouteTopology(), ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase))
        {
            RevokeDevice(device.DeviceId);
            await WriteJsonAsync(stream, 200, new { success = true, message = "已注销当前设备。" }, ct, extraHeaders: $"Set-Cookie: {CookieName}=; Path=/; HttpOnly; Max-Age=0\r\n", keepAlive: false).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/state", StringComparison.OrdinalIgnoreCase))
        {
            var force = req.Query.ContainsKey("force");
            var stateBytes = await GetOrBuildStateJsonBytesAsync(force, ct).ConfigureAwait(false);
            await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", stateBytes, ct, noCache: true, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        // ---- Screen Stream Windows, Clipboard, Image Transfer, Approvals & ConPTY HTTP APIs ----

        if (method == "GET" && path.Equals("/api/stream/windows", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 200, new
            {
                windows = MobileScreenStreamService.EnumerateStreamableWindows(),
                stats = _screenStream?.GetStats()
            }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/clipboard", StringComparison.OrdinalIgnoreCase))
        {
            var (ok, text, msg) = MobileClipboardTransferService.ReadDesktopClipboardText();
            await WriteJsonAsync(stream, ok ? 200 : 500, new { success = ok, text, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/clipboard", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var text = JsonRead.Str(doc.RootElement, "text") ?? "";
            var (ok, msg) = MobileClipboardTransferService.WriteDesktopClipboardText(text);
            await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/transfer/image", StringComparison.OrdinalIgnoreCase))
        {
            MobileImageTransferResult result;
            var ctHdr = req.GetHeader("Content-Type");
            if (ctHdr.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            {
                using var doc = ParseBody(req.Body);
                var b64 = JsonRead.Str(doc.RootElement, "base64") ?? "";
                var fileName = JsonRead.Str(doc.RootElement, "fileName");
                var target = JsonRead.Str(doc.RootElement, "target") ?? "both";
                var ws = JsonRead.Str(doc.RootElement, "workspace");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(b64); } catch { bytes = Array.Empty<byte>(); }
                result = MobileClipboardTransferService.ReceiveImageFromMobile(bytes, fileName, target, ws);
            }
            else
            {
                req.Query.TryGetValue("fileName", out var fn);
                req.Query.TryGetValue("target", out var target);
                req.Query.TryGetValue("workspace", out var ws);
                result = MobileClipboardTransferService.ReceiveImageFromMobile(req.RawBodyBytes, fn, target ?? "both", ws);
            }
            Emit($"[Transfer] 手机传图 -> {result.Success}: {result.Message}");
            await WriteJsonAsync(stream, result.Success ? 200 : 400, result, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/approvals", StringComparison.OrdinalIgnoreCase))
        {
            var pending = _approvals.Values.Where(a => !a.Resolved).OrderByDescending(a => a.CreatedUtc).Take(16).ToList();
            await WriteJsonAsync(stream, 200, new { approvals = pending }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        const string aprPrefix = "/api/approvals/";
        if (method == "POST" && path.StartsWith(aprPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var segs = path[aprPrefix.Length..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 2 && segs[1].Equals("respond", StringComparison.OrdinalIgnoreCase))
            {
                using var doc = ParseBody(req.Body);
                var act = JsonRead.Str(doc.RootElement, "action") ?? "approve";
                var (ok, msg) = await RespondApprovalAsync(Uri.UnescapeDataString(segs[0]), act, ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                return;
            }
        }

        if (method == "GET" && path.Equals("/api/pty/sessions", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 200, new { sessions = _conPty?.ListSessions() ?? [] }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/pty/open", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var cols = doc.RootElement.TryGetProperty("cols", out var cEl) && cEl.TryGetInt32(out var cv) ? cv : 100;
            var rows = doc.RootElement.TryGetProperty("rows", out var rEl) && rEl.TryGetInt32(out var rv) ? rv : 30;
            var (ok, msg, sum, scroll) = GetOrCreateConPty().OpenSession(JsonRead.Str(doc.RootElement, "workingDir"), JsonRead.Str(doc.RootElement, "shell"), cols, rows, JsonRead.Str(doc.RootElement, "title"));
            await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg, session = sum, scrollback = scroll }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        const string ptyPrefix = "/api/pty/";
        if (path.StartsWith(ptyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var segs = path[ptyPrefix.Length..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length >= 1)
            {
                var ptyId = Uri.UnescapeDataString(segs[0]);
                if (segs.Length == 1 && method == "DELETE")
                {
                    var ok = _conPty?.CloseSession(ptyId) == true;
                    await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                    return;
                }
                if (segs.Length == 2 && segs[1].Equals("input", StringComparison.OrdinalIgnoreCase) && method == "POST")
                {
                    using var doc = ParseBody(req.Body);
                    var ok = _conPty?.WriteInput(ptyId, JsonRead.Str(doc.RootElement, "data") ?? "") == true;
                    await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                    return;
                }
                if (segs.Length == 2 && segs[1].Equals("resize", StringComparison.OrdinalIgnoreCase) && method == "POST")
                {
                    using var doc = ParseBody(req.Body);
                    var c = doc.RootElement.TryGetProperty("cols", out var ce) && ce.TryGetInt32(out var cv) ? cv : 100;
                    var r = doc.RootElement.TryGetProperty("rows", out var re) && re.TryGetInt32(out var rv) ? rv : 30;
                    var ok = _conPty?.Resize(ptyId, c, r) == true;
                    await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                    return;
                }
            }
        }

        // ---- Existing Switch, Multi-Instance, Relay, Notify, CloudSync & Agents APIs ----

        if (method == "POST" && path.Equals("/api/codex/switch", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var (ok, msg) = await ExecuteCodexSwitchAsync(JsonRead.Str(doc.RootElement, "mode") ?? "chatgpt", JsonRead.Str(doc.RootElement, "providerId"), JsonRead.Str(doc.RootElement, "accountKey"), JsonRead.Bool(doc.RootElement, "restartDesktop"), ct).ConfigureAwait(false);
            await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && (path.Equals("/api/ag/switch", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/ag/switch-next", StringComparison.OrdinalIgnoreCase)))
        {
            using var doc = ParseBody(req.Body);
            var targetKey = path.EndsWith("switch-next", StringComparison.OrdinalIgnoreCase) ? null : JsonRead.Str(doc.RootElement, "accountKey");
            var (ok, msg, activeEmail) = await ExecuteAntigravitySwitchAsync(targetKey, JsonRead.Bool(doc.RootElement, "hotSwitch"), JsonRead.Bool(doc.RootElement, "restartDesktop"), ct).ConfigureAwait(false);
            await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg, activeEmail }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/multi/launch", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var id = JsonRead.Str(doc.RootElement, "instanceId") ?? "";
            var r = await MultiInstanceManager.LaunchInstanceAsync(id, _settings, _codexHomeOverride, _appDataOverride).ConfigureAwait(false);
            NotifyStateChanged();
            await WriteJsonAsync(stream, r.Success ? 200 : 400, new { success = r.Success, message = r.Message, pid = r.LaunchedPid }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/multi/stop", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var id = JsonRead.Str(doc.RootElement, "instanceId") ?? "";
            var r = MultiInstanceManager.StopInstance(id, _appDataOverride);
            NotifyStateChanged();
            await WriteJsonAsync(stream, r.Success ? 200 : 400, new { success = r.Success, message = r.Message }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/relay/pack", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var ws = JsonRead.Str(doc.RootElement, "workspace") ?? "";
            var pr = JsonRead.Str(doc.RootElement, "prompt");
            if (string.IsNullOrWhiteSpace(ws) || !Directory.Exists(ws))
            {
                await WriteJsonAsync(stream, 400, new { success = false, message = "项目目录不存在。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                return;
            }
            var pkt = GeminiRelayService.BuildAndWriteHandoffPacket(ws, GeminiRelayService.DiscoverRecentAntigravitySessions(1).FirstOrDefault(), pr, writeFile: true);
            await WriteJsonAsync(stream, 200, new { success = true, handoffPath = pkt.HandoffFilePath, estimatedTokens = pkt.EstimatedTokens, redactedSecretCount = pkt.RedactedSecretCount }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/notify/test", StringComparison.OrdinalIgnoreCase))
        {
            var r = await SendNotificationAsync("📱 FTC Switcher 手机通知测试", $"连接正常！来自已配对设备 **{device.Label}**。", MobileNotifyLevel.Info, null, ct).ConfigureAwait(false);
            await WriteJsonAsync(stream, r.Success ? 200 : 400, new { success = r.Success, message = r.Message, channel = MobileNotificationService.FormatChannelLabel(r.Channel) }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/cloud/sync", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var dirStr = (JsonRead.Str(doc.RootElement, "direction") ?? "auto").Trim().ToLowerInvariant();
            var dir = dirStr switch { "push" => CloudSyncDirection.Push, "pull" => CloudSyncDirection.Pull, _ => CloudSyncDirection.Auto };
            var res = await CloudSyncEngine.SyncAsync(dir, trigger: "mobile", onProgress: null, ct: ct, appDataOverride: _appDataOverride).ConfigureAwait(false);
            Emit($"[Cloud] 手机端云同步 ({dirStr}) -> {res.Success}: {res.Message}");
            NotifyStateChanged();
            if (_onDesktopStateMutated is not null) _ = _onDesktopStateMutated();
            await WriteJsonAsync(stream, res.Success ? 200 : 400, new
            {
                success = res.Success, message = res.Message,
                uploaded = res.UploadedCount, downloaded = res.DownloadedCount, merged = res.MergedCount,
                needsPassphraseUnlock = res.NeedsPassphraseUnlock
            }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/workspaces", StringComparison.OrdinalIgnoreCase))
        {
            if (req.Query.TryGetValue("browse", out var browsePath))
            {
                await WriteJsonAsync(stream, 200, BrowseDirectory(browsePath), ct, keepAlive: keepAlive).ConfigureAwait(false);
                return;
            }
            await WriteJsonAsync(stream, 200, new { recent = MobileAgentSessionManager.DiscoverRecentWorkspaces(_settings) }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/agents/sessions", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 200, new { sessions = _agents.ListSessionSummaries(), clis = MobileAgentSessionManager.DetectInstalledAgents() }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/agents/sessions", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var provRaw = JsonRead.Str(doc.RootElement, "provider") ?? "codex";
            if (!MobileAgentSessionManager.TryParseProvider(provRaw, out var provider))
            {
                await WriteJsonAsync(stream, 400, new { success = false, message = $"不支持的 Agent 引擎：{provRaw}" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                return;
            }
            var ws = JsonRead.Str(doc.RootElement, "workspace") ?? "";
            var title = JsonRead.Str(doc.RootElement, "title");
            var useWt = JsonRead.Bool(doc.RootElement, "useWorktree") ?? false;
            var turbo = JsonRead.Bool(doc.RootElement, "turboMode") ?? true;
            var perm = MobileAgentSessionManager.ParsePermissionMode(JsonRead.Str(doc.RootElement, "permissionMode"));
            var model = JsonRead.Str(doc.RootElement, "model");
            var initialPrompt = JsonRead.Str(doc.RootElement, "initialPrompt");

            var (ok, msg, sess) = _agents.CreateSession(provider, ws, title, useWt, perm, model, turbo);
            if (!ok || sess is null)
            {
                await WriteJsonAsync(stream, 400, new { success = false, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                return;
            }

            RememberRecentWorkspace(sess.WorkspacePath);
            Emit($"[Agent] 手机端新建会话：{sess.Title} ({sess.SessionId})");
            if (!string.IsNullOrWhiteSpace(initialPrompt))
            {
                var (sOk, sMsg) = _agents.SendTurn(sess.SessionId, initialPrompt);
                if (!sOk) msg = $"{msg} 但首轮启动失败：{sMsg}";
            }
            await WriteJsonAsync(stream, 200, new { success = true, message = msg, session = _agents.GetSessionDetail(sess.SessionId) }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        const string sessPrefix = "/api/agents/sessions/";
        if (path.StartsWith(sessPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var rest = path[sessPrefix.Length..].Trim('/');
            var segs = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length >= 1)
            {
                var sid = Uri.UnescapeDataString(segs[0]);
                if (segs.Length == 1 && method == "GET")
                {
                    long afterSeq = req.Query.TryGetValue("afterSeq", out var aRaw) && long.TryParse(aRaw, out var aVal) ? aVal : 0;
                    var detail = _agents.GetSessionDetail(sid, afterSeq);
                    if (detail is null) { await WriteJsonAsync(stream, 404, new { success = false, message = "会话不存在。" }, ct, keepAlive: keepAlive).ConfigureAwait(false); return; }
                    await WriteJsonAsync(stream, 200, detail, ct, keepAlive: keepAlive).ConfigureAwait(false);
                    return;
                }
                if (segs.Length == 1 && method == "DELETE")
                {
                    var (ok, msg) = _agents.DeleteSession(sid, removeWorktree: true);
                    NotifyStateChanged();
                    await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                    return;
                }
                if (segs.Length == 2)
                {
                    var action = segs[1].ToLowerInvariant();
                    if (action == "send" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        var (ok, msg) = _agents.SendTurn(sid, JsonRead.Str(doc.RootElement, "prompt") ?? "");
                        await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        return;
                    }
                    if (action == "stop" && method == "POST")
                    {
                        var (ok, msg) = _agents.StopSession(sid);
                        await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        return;
                    }
                    if (action == "diff" && method == "GET")
                    {
                        await WriteJsonAsync(stream, 200, _agents.GetGitDiff(sid), ct, keepAlive: keepAlive).ConfigureAwait(false);
                        return;
                    }
                    if (action == "config" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        MobileAgentPermissionMode? perm = JsonRead.Str(doc.RootElement, "permissionMode") is { } ps ? MobileAgentSessionManager.ParsePermissionMode(ps) : null;
                        string? model = doc.RootElement.TryGetProperty("model", out var me) && me.ValueKind == JsonValueKind.String ? me.GetString() : null;
                        bool? turbo = JsonRead.Bool(doc.RootElement, "turboMode");
                        var (ok, msg, _) = _agents.UpdateSessionOptions(sid, perm, model, turbo);
                        NotifyStateChanged();
                        await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg, session = ok ? _agents.GetSessionDetail(sid) : null }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        return;
                    }
                    if (action == "commit" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        var (ok, msg) = _agents.CommitSessionChanges(sid, JsonRead.Str(doc.RootElement, "message") ?? "");
                        NotifyStateChanged();
                        await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        return;
                    }
                    if (action == "delete" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        var (ok, msg) = _agents.DeleteSession(sid, JsonRead.Bool(doc.RootElement, "removeWorktree") ?? true);
                        NotifyStateChanged();
                        await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        return;
                    }
                }
            }
        }

        await WriteJsonAsync(stream, 404, new { success = false, error = "not_found" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
    }

    private async Task<(bool Success, string Message)> ExecuteCodexSwitchAsync(string modeStr, string? providerId, string? accountKey, bool? restartDesktop, CancellationToken ct)
    {
        var restart = restartDesktop ?? _settings.AutoRestartDesktop;
        var targetMode = modeStr.Equals("gateway", StringComparison.OrdinalIgnoreCase) ? CodexModeKind.CustomGateway : CodexModeKind.ChatGptAccount;
        var iso = !string.IsNullOrWhiteSpace(_codexHomeOverride);
        if (targetMode == CodexModeKind.ChatGptAccount && !string.IsNullOrWhiteSpace(accountKey))
            CodexAuthVault.TrySelectSavedAccount(accountKey, CodexConfigService.ResolveCodexHome(_codexHomeOverride), _settings, _appDataOverride, out _);

        var sw = await SwitchCoordinator.ExecuteSwitchAsync(targetMode, providerId, restartRunningDesktop: restart && !iso, launchDesktopIfClosed: false,
            _settings, _codexHomeOverride, _appDataOverride, validateWithCli: false, probeNetworkAfter: false, syncRealSystemProcesses: !iso).ConfigureAwait(false);
        if (sw.Success) { _settings.LastAccountOrModeSwitchUtc = DateTime.UtcNow; _settings.TrySave(_appDataOverride); }
        Emit($"[Switch] 手机端切换 Codex ({modeStr}) -> {sw.Success}");
        NotifyStateChanged();
        if (_onDesktopStateMutated is not null) _ = _onDesktopStateMutated();
        return (sw.Success, sw.Message);
    }

    private async Task<(bool Success, string Message, string? ActiveEmail)> ExecuteAntigravitySwitchAsync(string? targetKey, bool? hotSwitch, bool? restartDesktop, CancellationToken ct)
    {
        var iso = !string.IsNullOrWhiteSpace(_antigravityHomeOverride);
        if (string.IsNullOrWhiteSpace(targetKey))
        {
            var st = await AntigravitySwitchCoordinator.QueryStatusAsync(_settings, _antigravityHomeOverride, _appDataOverride, probeQuotaLive: false, checkRealProcesses: !iso, cancellationToken: ct).ConfigureAwait(false);
            targetKey = st.GetBestStandbyAccount()?.AccountKey;
            if (string.IsNullOrWhiteSpace(targetKey))
                return (false, "未找到可用的备用反重力账号。", null);
        }
        var sw = await AntigravitySwitchCoordinator.ExecuteSwitchAsync(targetKey, preferHotSwitch: hotSwitch ?? _settings.PreferHotSwitchAntigravity,
            restartRunningDesktop: (restartDesktop ?? _settings.AutoRestartAntigravity) && !iso, launchDesktopIfClosed: false, settings: _settings,
            antigravityHomeOverride: _antigravityHomeOverride, appDataOverride: _appDataOverride, refreshTokenBeforeSwitch: !iso, syncRealSystemProcesses: !iso, cancellationToken: ct).ConfigureAwait(false);
        Emit($"[Switch] 手机端切换反重力账号 ({targetKey}) -> {sw.Success}");
        NotifyStateChanged();
        if (_onDesktopStateMutated is not null) _ = _onDesktopStateMutated();
        return (sw.Success, sw.Message, sw.UpdatedStatus.ActiveAccount?.Email);
    }

    private async Task<byte[]> GetOrBuildStateJsonBytesAsync(bool forceRefresh, CancellationToken ct)
    {
        var now = Environment.TickCount64;
        if (!forceRefresh && _cachedStateBytes is { } hit && now - Volatile.Read(ref _cachedStateTicks) < 2500)
            return hit;

        var payload = await BuildFullStateAsync(forceRefresh, ct).ConfigureAwait(false);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        _cachedStateBytes = bytes;
        Volatile.Write(ref _cachedStateTicks, Environment.TickCount64);
        return bytes;
    }

    private async Task<object> BuildFullStateAsync(bool forceRefresh, CancellationToken ct)
    {
        var isoAg = !string.IsNullOrWhiteSpace(_antigravityHomeOverride);

        var cxTask = SwitchCoordinator.QueryStatusAsync(_settings, _codexHomeOverride, _appDataOverride, probeNetwork: false, probeQuotaLive: false, cancellationToken: ct);
        var agTask = AntigravitySwitchCoordinator.QueryStatusAsync(_settings, _antigravityHomeOverride, _appDataOverride, probeQuotaLive: false, checkRealProcesses: !isoAg, cancellationToken: ct);
        var instTask = Task.Run(() => MultiInstanceManager.ListRuntimeViews(_appDataOverride), ct);

        var now = Environment.TickCount64;
        if (forceRefresh || now - Volatile.Read(ref _cachedUsageTicks) >= 60_000)
            TriggerBackgroundUsageRefresh();
        (TokenUsageSummaryReport? agU, TokenUsageSummaryReport? cxU) usageSnap;
        lock (_sync) usageSnap = _cachedUsage;
        var (agU, cxU) = usageSnap;

        IReadOnlyList<object> agDeskSessions;
        IReadOnlyList<string> recentWs;
        if (!forceRefresh && _cachedAgDeskSessions is not null && _cachedWorkspaces is not null && now - Volatile.Read(ref _cachedMetaTicks) < 20_000)
        {
            agDeskSessions = _cachedAgDeskSessions;
            recentWs = _cachedWorkspaces;
        }
        else
        {
            agDeskSessions = isoAg ? [] : GeminiRelayService.DiscoverRecentAntigravitySessions(6)
                .Select(s => (object)new { s.ConversationId, s.Title, workspace = s.InferredWorkspace, updatedLocal = s.LastUpdatedUtc.ToLocalTime().ToString("MM-dd HH:mm") })
                .ToList();
            recentWs = MobileAgentSessionManager.DiscoverRecentWorkspaces(_settings);
            _cachedAgDeskSessions = agDeskSessions;
            _cachedWorkspaces = recentWs;
            Volatile.Write(ref _cachedMetaTicks, now);
        }

        await Task.WhenAll(cxTask, agTask, instTask).ConfigureAwait(false);
        var cx = cxTask.Result;
        var ag = agTask.Result;
        var inst = instTask.Result;

        var notifyChan = MobileNotificationService.DetectChannel(_settings.MobileNotifyWebhookUrl);
        var cloudAcc = GoogleCloudAuthService.LoadAccount(_appDataOverride);
        var cloudCfg = CloudSyncConfig.Load(_appDataOverride);
        var topo = GetRouteTopology();
        return new
        {
            timestampUtc = DateTime.UtcNow.ToString("O"),
            remoteInfo = new
            {
                version = ProtocolVersion,
                hostId = topo.HostId,
                hostName = topo.HostName,
                hostFingerprint = topo.HostFingerprint,
                port = _port,
                publicUrl = topo.NamedTunnelUrl,
                lanUrl = topo.LanUrl,
                vpnUrls = topo.VpnEndpoints.Select(v => new { v.Kind, v.IpAddress, v.BaseUrl, v.InterfaceName }).ToList(),
                signalingUrl = topo.SignalingUrl,
                signalingConnected = IsSignalingConnected,
                turnConfigured = topo.TurnConfigured,
                wsClients = ConnectedWebSocketCount,
                activePtys = ActivePtyCount,
                isStreaming = IsScreenStreaming,
                pairedDeviceCount = ListPairedDevices().Count,
                notifyConfigured = !string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl),
                notifyChannel = MobileNotificationService.FormatChannelLabel(notifyChan)
            },
            companion = new
            {
                characterName = _settings.CustomAvatar?.Name ?? _settings.OrbMascot.ToString(),
                portraitId = _settings.CustomAvatar?.PortraitId ?? ""
            },
            cloudSync = new
            {
                signedIn = cloudAcc is not null,
                email = cloudAcc?.Email,
                syncAccounts = cloudCfg.SyncAccounts,
                isRunning = CloudSyncEngine.IsSyncRunning,
                lastSyncUtc = _settings.CloudSyncLastUtc?.ToString("O"),
                lastSummary = _settings.CloudSyncLastSummary
            },
            antigravity = new
            {
                isDesktopRunning = ag.IsDesktopRunning,
                isHealthy = ag.IsHealthy,
                activeAccount = ag.ActiveAccount is null ? null : new { ag.ActiveAccount.AccountKey, ag.ActiveAccount.Email, tier = ag.ActiveAccount.SubscriptionTier },
                activeQuota = ag.ActiveQuota is null ? null : new
                {
                    fiveHourRemainingPercent = ag.ActiveQuota.EffectiveNonClaudeFiveHourRemainingPercent ?? ag.ActiveQuota.EffectiveFiveHourRemainingPercent,
                    weeklyRemainingPercent = ag.ActiveQuota.EffectiveNonClaudeWeeklyRemainingPercent ?? ag.ActiveQuota.EffectiveWeeklyRemainingPercent,
                    geminiWeeklyRemainingPercent = ag.ActiveQuota.GetGeminiWeeklyBucket() is { } gw ? AntigravityQuotaSnapshot.GetEffectiveBucketPercent(gw) : ag.ActiveQuota.EffectiveNonClaudeWeeklyRemainingPercent,
                    claudeWeeklyRemainingPercent = ag.ActiveQuota.GetClaudeWeeklyBucket() is { } cw ? AntigravityQuotaSnapshot.GetEffectiveBucketPercent(cw) : (double?)null,
                    isExhausted = ag.ActiveQuota.IsQuotaExhausted
                },
                savedAccounts = ag.SavedAccounts.Select(a =>
                {
                    var q = a.CachedQuota ?? AntigravityQuotaService.GetCachedQuota(a.AccountKey);
                    return new
                    {
                        a.AccountKey, a.Email, tier = a.SubscriptionTier, a.IsSelected, a.IsForbidden,
                        fiveHourRemainingPercent = q?.EffectiveNonClaudeFiveHourRemainingPercent ?? q?.EffectiveFiveHourRemainingPercent,
                        geminiWeeklyRemainingPercent = q?.GetGeminiWeeklyBucket() is { } sgw ? AntigravityQuotaSnapshot.GetEffectiveBucketPercent(sgw) : q?.EffectiveNonClaudeWeeklyRemainingPercent,
                        claudeWeeklyRemainingPercent = q?.GetClaudeWeeklyBucket() is { } scw ? AntigravityQuotaSnapshot.GetEffectiveBucketPercent(scw) : (double?)null
                    };
                }).ToList()
            },
            codex = new
            {
                activeMode = cx.Config.ActiveMode == CodexModeKind.CustomGateway ? "gateway" : "chatgpt",
                activeProviderId = cx.Config.ActiveProviderId,
                activeModel = cx.Config.ActiveModel,
                isDesktopRunning = cx.IsDesktopRunning,
                isHealthy = cx.IsCurrentModeHealthy,
                account = new { cx.Account.IsLoggedIn, cx.Account.Email, cx.Account.StatusText, cx.Account.SelectedAccountKey },
                activeQuota = (cx.ActiveQuota ?? CodexQuotaService.GetCachedQuota(cx.Account.SelectedAccountKey)) is { } cq
                    ? new { fiveHourRemainingPercent = cq.EffectiveFiveHourRemainingPercent, weeklyRemainingPercent = cq.EffectiveWeeklyRemainingPercent, isExhausted = cq.IsQuotaExhausted }
                    : null,
                savedAccounts = (cx.Account.SavedAccounts ?? []).Select(a =>
                {
                    var q = CodexQuotaService.GetCachedQuota(a.AccountKey);
                    return new { a.AccountKey, a.DisplayLabel, a.Email, a.IsSelected, fiveHourRemainingPercent = q?.EffectiveFiveHourRemainingPercent, weeklyRemainingPercent = q?.EffectiveWeeklyRemainingPercent };
                }).ToList(),
                gateways = cx.Gateways.Select(g => new { g.ProviderId, g.DisplayName, g.BaseUrl, g.StatusText }).ToList()
            },
            tokenUsage = new
            {
                antigravity = agU is null ? null : new { totalFormatted = TokenUsageService.FormatCompactTokens(agU.Totals.TotalTokens, 1), turns = agU.TotalTurns, cacheHitRatePercent = agU.Totals.CacheHitRatePercent },
                codex = cxU is null ? null : new { totalFormatted = TokenUsageService.FormatCompactTokens(cxU.Totals.TotalTokens, 1), turns = cxU.TotalTurns, cacheHitRatePercent = cxU.Totals.CacheHitRatePercent }
            },
            multiInstances = inst.Select(v => new { v.Profile.InstanceId, appKind = v.Profile.AppKind.ToString(), v.Profile.Name, v.BindingSummary, v.IsRunning, v.RunningPid }).ToList(),
            agentClis = MobileAgentSessionManager.DetectInstalledAgents(forceRefresh, _codexHomeOverride, _appDataOverride).Select(c => new { c.Id, c.Label, c.ShortLabel, c.Installed, c.AccentColor }).ToList(),
            agentSessions = _agents.ListSessionSummaries(),
            ptySessions = _conPty?.ListSessions() ?? [],
            pendingApprovals = _approvals.Values.Where(a => !a.Resolved).OrderByDescending(a => a.CreatedUtc).Take(8).ToList(),
            antigravityDesktopSessions = agDeskSessions,
            recentWorkspaces = recentWs
        };
    }

    private static object BrowseDirectory(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            var drives = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new { name = d.Name, path = d.RootDirectory.FullName }).ToList();
            return new { currentPath = "", parentPath = (string?)null, directories = drives };
        }
        try
        {
            var full = Path.GetFullPath(rawPath.Trim());
            if (!Directory.Exists(full)) full = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var parent = Directory.GetParent(full)?.FullName;
            var dirs = Directory.EnumerateDirectories(full)
                .Where(d => Path.GetFileName(d) is var n && !n.StartsWith('.') && n is not ("node_modules" or "bin" or "obj"))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .Take(60)
                .Select(d => new { name = Path.GetFileName(d), path = d })
                .ToList();
            return new { currentPath = full, parentPath = parent, directories = dirs };
        }
        catch { return new { currentPath = rawPath, parentPath = (string?)null, directories = Array.Empty<object>() }; }
    }

    private void RememberRecentWorkspace(string workspace)
    {
        try
        {
            _settings.MobileRecentWorkspaces ??= [];
            _settings.MobileRecentWorkspaces.RemoveAll(x => x.Equals(workspace, StringComparison.OrdinalIgnoreCase));
            _settings.MobileRecentWorkspaces.Insert(0, workspace);
            if (_settings.MobileRecentWorkspaces.Count > 12) _settings.MobileRecentWorkspaces.RemoveRange(12, _settings.MobileRecentWorkspaces.Count - 12);
            _settings.TrySave(_appDataOverride);
        }
        catch { }
    }

    // ==================== HTTP Low-Level Helpers ====================

    private sealed class RawHttpRequest
    {
        public string Method { get; init; } = "GET";
        public string RawTarget { get; init; } = "/";
        public string Path { get; init; } = "/";
        public Dictionary<string, string> Query { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string Body { get; init; } = string.Empty;
        public byte[] RawBodyBytes { get; init; } = Array.Empty<byte>();
        public string ClientIp { get; init; } = string.Empty;

        public string GetHeader(string name) => Headers.TryGetValue(name, out var v) ? v : string.Empty;

        public string? GetCookie(string name)
        {
            var raw = GetHeader("Cookie");
            if (string.IsNullOrWhiteSpace(raw)) return null;
            foreach (var part in raw.Split(';'))
            {
                var eq = part.IndexOf('=');
                if (eq > 0 && part[..eq].Trim().Equals(name, StringComparison.Ordinal))
                    return part[(eq + 1)..].Trim();
            }
            return null;
        }
    }

    private static async Task<RawHttpRequest?> ReadHttpRequestAsync(NetworkStream s, string remoteIp, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int hdrEnd = -1;
        while (hdrEnd < 0)
        {
            var r = await s.ReadAsync(buf, ct).ConfigureAwait(false);
            if (r <= 0) return null;
            ms.Write(buf, 0, r);
            if (ms.Length > 256 * 1024 && hdrEnd < 0) return null;
            var d = ms.GetBuffer();
            for (var i = 0; i <= (int)ms.Length - 4; i++)
                if (d[i] == 13 && d[i + 1] == 10 && d[i + 2] == 13 && d[i + 3] == 10) { hdrEnd = i; break; }
        }

        var lines = Encoding.ASCII.GetString(ms.GetBuffer(), 0, hdrEnd).Split("\r\n");
        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;

        var rawTarget = parts[1];
        var qIdx = rawTarget.IndexOf('?');
        var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int contentLen = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            var c = lines[i].IndexOf(':');
            if (c <= 0) continue;
            var k = lines[i][..c].Trim();
            var v = lines[i][(c + 1)..].Trim();
            headers[k] = v;
            if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out contentLen);
        }

        int maxBody = path.Equals("/api/transfer/image", StringComparison.OrdinalIgnoreCase) ? 22 * 1024 * 1024 : 4 * 1024 * 1024;
        if (contentLen > maxBody) return null;
        int bodyStart = hdrEnd + 4;
        int rem = Math.Max(0, contentLen - ((int)ms.Length - bodyStart));
        while (rem > 0)
        {
            var r = await s.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, rem)), ct).ConfigureAwait(false);
            if (r <= 0) break;
            ms.Write(buf, 0, r);
            rem -= r;
        }

        var bLen = Math.Max(0, Math.Min(contentLen, (int)ms.Length - bodyStart));
        var rawBodyBytes = bLen > 0 ? ms.GetBuffer().AsSpan(bodyStart, bLen).ToArray() : Array.Empty<byte>();
        var isBinaryImage = path.Equals("/api/transfer/image", StringComparison.OrdinalIgnoreCase)
            && !(headers.TryGetValue("Content-Type", out var ctVal) && ctVal.StartsWith("application/json", StringComparison.OrdinalIgnoreCase));

        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (qIdx >= 0 && qIdx + 1 < rawTarget.Length)
        {
            foreach (var kv in rawTarget[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = kv.IndexOf('=');
                if (eq > 0) query[Uri.UnescapeDataString(kv[..eq])] = Uri.UnescapeDataString(kv[(eq + 1)..].Replace('+', ' '));
                else query[Uri.UnescapeDataString(kv)] = "";
            }
        }

        var clientIp = headers.TryGetValue("CF-Connecting-IP", out var cfIp) && !string.IsNullOrWhiteSpace(cfIp) ? cfIp : remoteIp;
        return new RawHttpRequest
        {
            Method = parts[0],
            RawTarget = rawTarget,
            Path = path,
            Query = query,
            Headers = headers,
            Body = bLen > 0 && !isBinaryImage ? Encoding.UTF8.GetString(rawBodyBytes) : string.Empty,
            RawBodyBytes = rawBodyBytes,
            ClientIp = clientIp
        };
    }

    private static Task WriteJsonAsync(NetworkStream s, int code, object payload, CancellationToken ct, string? extraHeaders = null, bool keepAlive = true)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        var reason = code switch { 200 => "OK", 204 => "No Content", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 429 => "Too Many Requests", _ => "Error" };
        return WriteResponseAsync(s, code, reason, "application/json; charset=utf-8", bytes, ct, noCache: true, extraHeaders: extraHeaders, keepAlive: keepAlive);
    }

    private static async Task WriteResponseAsync(NetworkStream s, int code, string reason, string contentType, byte[] body, CancellationToken ct, bool noCache = false, string? extraHeaders = null, bool keepAlive = true)
    {
        var sb = new StringBuilder()
            .Append($"HTTP/1.1 {code} {reason}\r\n")
            .Append($"Content-Type: {contentType}\r\n")
            .Append($"Content-Length: {body.Length}\r\n")
            .Append($"X-FTC-Server-Time: {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Referrer-Policy: no-referrer\r\n");
        if (noCache) sb.Append("Cache-Control: no-store\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
        sb.Append(keepAlive ? "Connection: keep-alive\r\nKeep-Alive: timeout=30, max=120\r\n\r\n" : "Connection: close\r\n\r\n");
        var hdr = Encoding.ASCII.GetBytes(sb.ToString());
        await s.WriteAsync(hdr, ct).ConfigureAwait(false);
        if (body.Length > 0) await s.WriteAsync(body, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    private static JsonDocument ParseBody(string body)
    {
        try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body); }
        catch { return JsonDocument.Parse("{}"); }
    }

    // ==================== Device Storage & Utilities ====================

    private string GetDevicesPath() => Path.Combine(SwitcherSettings.GetAppDataRoot(_appDataOverride), "mobile-devices.json");

    private void LoadPairedDevices()
    {
        try
        {
            var path = GetDevicesPath();
            if (!File.Exists(path)) return;
            var list = JsonSerializer.Deserialize<List<PairedMobileDevice>>(AtomicIo.ReadTextShared(path), JsonRead.Indented);
            if (list is null) return;
            lock (_sync)
            {
                foreach (var d in list)
                {
                    if (!string.IsNullOrWhiteSpace(d.DeviceId)) _devicesById[d.DeviceId] = d;
                    if (!string.IsNullOrWhiteSpace(d.TokenHashHex)) _devicesByHash[d.TokenHashHex] = d;
                }
            }
        }
        catch { }
    }

    private void SavePairedDevicesLocked()
    {
        try { AtomicIo.WriteText(GetDevicesPath(), JsonSerializer.Serialize(_devicesById.Values.ToList(), JsonRead.Indented)); }
        catch { }
    }

    private static byte[] LoadEmbeddedMobileHtml()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedHtmlResource);
        if (stream is null) return Encoding.UTF8.GetBytes("<html><body><h3>MobileRemoteApp.html resource missing</h3></body></html>");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static string? DetectLanIpv4() => MobileNetworkDiscoveryService.DetectPhysicalLanIpv4();

    private static string ComputeSha256Hex(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

    private static bool FixedEquals(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string SummarizeUserAgent(string ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return "Android 旗舰端";
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase)) return "Android 旗舰端";
        return "应急浏览器";
    }

    private void Emit(string msg) => LogEmitted?.Invoke(this, msg);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _agents.StreamEventEmitted -= OnAgentStreamEvent;
        _agents.TurnCompleted -= OnAgentTurnCompleted;
        Stop();
    }

    // ==================== WebSocket & SSE Client Session Queues ====================

    private sealed class WsClientSession : IDisposable
    {
        private readonly MobileRawWebSocket _ws;
        private readonly object _gate = new();
        private readonly Queue<byte[]> _textQueue = new();
        private readonly Queue<byte[]> _videoQueue = new(); // bounded depth 3 (drop oldest non-keyframe for 0 latency bloat)
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private bool _disposed;

        public WsClientSession(string id, MobileRawWebSocket ws, string deviceId) { Id = id; _ws = ws; DeviceId = deviceId; }
        public string Id { get; }
        public string DeviceId { get; set; }
        public bool IsAuthenticated { get; set; }
        public volatile bool VideoSubscribed;
        public CancellationToken Token => _cts.Token;

        public void TryEnqueueText(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            bool wake = false;
            lock (_gate)
            {
                if (_disposed) return;
                while (_textQueue.Count >= 256) _textQueue.Dequeue();
                _textQueue.Enqueue(bytes);
                wake = true;
            }
            if (wake) try { _signal.Release(); } catch { }
        }

        public void TryEnqueueVideo(byte[] framePacket)
        {
            bool wake = false;
            lock (_gate)
            {
                if (_disposed) return;
                while (_videoQueue.Count >= 3)
                {
                    var dropped = _videoQueue.Dequeue();
                    if (dropped.Length > 4 && (dropped[4] & MobileScreenStreamService.FlagKeyFrame) != 0 && _videoQueue.Count == 0)
                        break;
                }
                _videoQueue.Enqueue(framePacket);
                wake = true;
            }
            if (wake) try { _signal.Release(); } catch { }
        }

        public async Task RunSendLoopAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && _ws.IsOpen)
                {
                    byte[]? item = null;
                    RawWsOpcode opcode = RawWsOpcode.Text;
                    lock (_gate)
                    {
                        if (_textQueue.Count > 0) { item = _textQueue.Dequeue(); opcode = RawWsOpcode.Text; }
                        else if (_videoQueue.Count > 0) { item = _videoQueue.Dequeue(); opcode = RawWsOpcode.Binary; }
                    }
                    if (item is null)
                    {
                        await _signal.WaitAsync(ct).ConfigureAwait(false);
                        continue;
                    }
                    await _ws.SendFrameAsync(opcode, item, ct).ConfigureAwait(false);
                }
            }
            catch { }
        }

        public void Cancel()
        {
            lock (_gate)
            {
                if (_disposed) return;
                VideoSubscribed = false;
                _textQueue.Clear();
                _videoQueue.Clear();
            }
            try { _cts.Cancel(); } catch { }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                VideoSubscribed = false;
                _textQueue.Clear();
                _videoQueue.Clear();
            }
            try { _cts.Cancel(); } catch { }
            try { _signal.Release(); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class SseClient : IDisposable
    {
        private const int MaxQueueSize = 256;
        private readonly object _gate = new();
        private readonly Queue<string> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private bool _disposed;

        public SseClient(string deviceId) => DeviceId = deviceId;
        public string DeviceId { get; }
        public CancellationToken Token => _cts.Token;

        public void TryEnqueue(string frame)
        {
            bool signaled = false;
            lock (_gate)
            {
                if (_disposed) return;
                while (_queue.Count >= MaxQueueSize) _queue.Dequeue();
                _queue.Enqueue(frame);
                signaled = true;
            }
            if (signaled) try { _signal.Release(); } catch { }
        }

        public async Task<string> ReadAsync(CancellationToken ct)
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_queue.Count > 0) return _queue.Dequeue();
                    if (_disposed) throw new OperationCanceledException();
                }
                await _signal.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            lock (_gate) { if (_disposed) return; _disposed = true; _queue.Clear(); }
            try { _cts.Cancel(); } catch { }
            try { _signal.Dispose(); } catch { }
            _cts.Dispose();
        }
    }
}
