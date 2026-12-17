using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

internal sealed class PairedMobileDevice
{
    public string DeviceId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string TokenHashHex { get; set; } = string.Empty;
    public DateTime PairedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public string LastIp { get; set; } = string.Empty;
}

/// <summary>
/// Zero-dependency native C# HTTP/1.1 + SSE mobile remote control server with one-time QR pairing,
/// Cloudflare Tunnel (Quick &amp; Named) integration, LAN/Tailscale fallback, and full Phase 1 + Phase 2 Orca APIs.
/// </summary>
internal sealed class MobileRemoteServer : IDisposable
{
    public const int DefaultPort = 8790;
    private const string CookieName = "ftc_remote_session";
    private const string EmbeddedHtmlResource = "FtcSwitcher.Assets.MobileRemoteApp.html";
    private static readonly Regex CloudflareRx = new(@"https://[a-z0-9\-]+\.trycloudflare\.com", RegexOptions.IgnoreCase);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Lazy<byte[]> MobileAppHtmlBytes = new(LoadEmbeddedMobileHtml);
    private static readonly byte[] ManifestBytes = Encoding.UTF8.GetBytes("""
        {"name":"FTC Switcher 手机控制台","short_name":"FTC Remote","start_url":"/","display":"standalone","background_color":"#0b101b","theme_color":"#0b101b","icons":[{"src":"/icon.svg","sizes":"any","type":"image/svg+xml"}]}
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
          <polygon points="82,46 64,64 64,53" fill="#f59e0b"/>
          <polygon points="82,46 75,64 64,64" fill="#fb923c"/>
          <polygon points="46,82 64,64 53,64" fill="#0f172a"/>
          <polygon points="46,82 64,75 64,64" fill="#334155"/>
          <polygon points="52,52 64,64 64,53" fill="#f8fafc"/>
          <polygon points="52,52 53,64 64,64" fill="#cbd5e1"/>
          <polygon points="76,76 64,64 75,64" fill="#f8fafc"/>
          <polygon points="76,76 64,75 64,64" fill="#cbd5e1"/>
        </svg>
        """);

    private readonly SwitcherSettings _settings;
    private readonly MobileAgentSessionManager _agents;
    private readonly string? _codexHomeOverride;
    private readonly string? _antigravityHomeOverride;
    private readonly string? _appDataOverride;
    private readonly Func<Task>? _onDesktopStateMutated;

    private readonly object _sync = new();
    private readonly Dictionary<string, PairedMobileDevice> _devicesByHash = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SseClient> _sseClients = new();
    private readonly ConcurrentDictionary<string, (int Failures, DateTime WindowStartUtc)> _pairRateLimits = new();

    // Multi-layer low-latency caches (eliminates disk/PATH scans on hot /api/state calls)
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
        LoadPairedDevices();
        RotatePairingCode();
        _agents.StreamEventEmitted += OnAgentStreamEvent;
        _agents.TurnCompleted += OnAgentTurnCompleted;
    }

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int Port => _port;
    public bool AllowLan => _allowLan;
    public bool IsTunnelRunning => _tunnelProcess is { HasExited: false };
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

    public string GetBestBaseUrl()
    {
        if (!string.IsNullOrWhiteSpace(PublicTunnelUrl)) return PublicTunnelUrl.TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(_settings.MobileRemotePublicBaseUrl) && IsTunnelRunning)
            return _settings.MobileRemotePublicBaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(LanUrl)) return LanUrl;
        return LocalUrl;
    }

    public string GetPairingUrl()
    {
        var baseUrl = GetBestBaseUrl();
        if (string.IsNullOrWhiteSpace(baseUrl)) return string.Empty;
        return $"{baseUrl}/?pair={PairingCode}";
    }

    public IReadOnlyList<PairedMobileDevice> ListPairedDevices()
    {
        lock (_sync)
            return _devicesByHash.Values.OrderByDescending(d => d.LastSeenUtc).Select(d => new PairedMobileDevice
            {
                DeviceId = d.DeviceId, Label = d.Label, TokenHashHex = d.TokenHashHex,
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
            var match = _devicesByHash.FirstOrDefault(kv => kv.Value.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(match.Key))
            {
                _devicesByHash.Remove(match.Key);
                SavePairedDevicesLocked();
                removed = true;
            }
        }
        if (removed)
        {
            CloseSseClientsForDevice(deviceId);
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
            count = _devicesByHash.Count;
            _devicesByHash.Clear();
            SavePairedDevicesLocked();
        }
        foreach (var kv in _sseClients) kv.Value.Dispose();
        _sseClients.Clear();
        if (count > 0)
        {
            Emit($"[Auth] 已注销全部 {count} 台已配对设备。");
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        return count;
    }

    public (bool Success, string Message) Start(int? preferredPort = null, bool? allowLan = null)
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
                PrewarmCachesAsync();
                Emit($"[Mobile] 远程控制服务已启动：{LocalUrl}" + (LanUrl is not null ? $" | 局域网：{LanUrl}" : "（仅本机回环）"));
                StatusChanged?.Invoke(this, EventArgs.Empty);
                return (true, $"手机远程服务已启动（端口 {_port}）。");
            }
            catch { }
        }
        return (false, "无法绑定本地端口启动手机远程服务。");
    }

    public (bool Success, string Message) StartCloudflareTunnel(string? namedTunnelTokenOverride = null, string? publicBaseUrlOverride = null)
    {
        if (!IsRunning && Start() is { Success: false } sr) return sr;
        if (IsTunnelRunning)
            return (true, string.IsNullOrWhiteSpace(PublicTunnelUrl) ? "Cloudflare 隧道正在连接中…" : $"Cloudflare 隧道已就绪：{PublicTunnelUrl}");

        var cf = GeminiRelayService.ResolveCloudflaredExecutable();
        if (string.IsNullOrWhiteSpace(cf))
            return (false, "未检测到 cloudflared.exe。请点击「安装 cloudflared」或运行 winget install Cloudflare.cloudflared。");

        var token = (namedTunnelTokenOverride ?? _settings.MobileRemoteTunnelToken ?? string.Empty).Trim();
        var customUrl = (publicBaseUrlOverride ?? _settings.MobileRemotePublicBaseUrl ?? string.Empty).Trim().TrimEnd('/');

        try
        {
            PublicTunnelUrl = null;
            var args = string.IsNullOrWhiteSpace(token)
                ? $"tunnel --url http://127.0.0.1:{_port} --no-autoupdate"
                : $"tunnel --no-autoupdate run --token \"{token.Replace("\"", "\\\"")}\"";

            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = cf,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) return (false, "启动 cloudflared 进程失败。");
            _tunnelProcess = proc;
            _ = MonitorTunnelAsync(proc.StandardOutput);
            _ = MonitorTunnelAsync(proc.StandardError);

            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(customUrl))
            {
                PublicTunnelUrl = customUrl;
                Emit($"[Tunnel] 已使用固定 Named Tunnel 启动：{PublicTunnelUrl}");
                PublicTunnelReady?.Invoke(this, PublicTunnelUrl);
            }
            else
            {
                Emit($"[Tunnel] 正在为 http://127.0.0.1:{_port} 创建 Cloudflare HTTPS 临时隧道…");
            }

            StatusChanged?.Invoke(this, EventArgs.Empty);
            return (true, string.IsNullOrWhiteSpace(token)
                ? "正在创建 Cloudflare 临时隧道，数秒后自动更新二维码与 HTTPS 链接…"
                : "正在启动 Cloudflare 固定命名隧道…");
        }
        catch (Exception ex) { return (false, $"启动 Cloudflare 隧道失败：{ex.Message}"); }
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
        foreach (var kv in _sseClients) kv.Value.Dispose();
        _sseClients.Clear();
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose(); _cts = null; _listener = null; _port = 0;
        Emit("[Mobile] 手机远程服务已停止。");
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyStateChanged()
    {
        InvalidateStateCache();
        BroadcastSse("state_changed", new { timestampUtc = DateTime.UtcNow.ToString("O") });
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

    // ==================== Tunnel & SSE Broadcast ====================

    private async Task MonitorTunnelAsync(StreamReader sr)
    {
        try
        {
            string? line;
            while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                if (CloudflareRx.Match(line) is { Success: true } m && string.IsNullOrWhiteSpace(PublicTunnelUrl))
                {
                    PublicTunnelUrl = m.Value;
                    Emit($"[Tunnel] 公网 HTTPS 地址已就绪：{PublicTunnelUrl}");
                    PublicTunnelReady?.Invoke(this, PublicTunnelUrl);
                    StatusChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        catch { }
    }

    private void OnAgentStreamEvent(object? sender, MobileAgentStreamEvent ev)
    {
        if (!IsRunning) return;
        if (ev.EventType == "agent_log" && ev.LogEntry is not null)
        {
            BroadcastSse("agent_log", new
            {
                sessionId = ev.SessionId,
                coalesced = ev.CoalescedUpdate,
                log = new { seq = ev.LogEntry.Seq, kind = ev.LogEntry.Kind, text = ev.LogEntry.Text, timestampUtc = ev.LogEntry.TimestampUtc.ToString("O") }
            });
        }
        else
        {
            InvalidateStateCache();
            BroadcastSse(ev.EventType, new { sessionId = ev.SessionId, session = ev.SessionSnapshot });
        }
    }

    private void OnAgentTurnCompleted(object? sender, (MobileAgentSessionRecord Session, bool Succeeded, string Summary) args)
    {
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
        foreach (var kv in _sseClients)
            kv.Value.TryEnqueue(frame);
    }

    private void CloseSseClientsForDevice(string deviceId)
    {
        foreach (var kv in _sseClients)
            if (kv.Value.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase) && _sseClients.TryRemove(kv.Key, out var c))
                c.Dispose();
    }

    // ==================== HTTP Server Loop & Routing ====================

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

                // HTTP/1.1 Keep-Alive loop: reuses single warm TCP connection across rapid mobile taps & Cloudflare Tunnel requests
                for (var reqCount = 0; reqCount < 100 && !ct.IsCancellationRequested; reqCount++)
                {
                    var req = await ReadHttpRequestAsync(stream, remoteIp, ct).ConfigureAwait(false);
                    if (req is null) return;
                    var keepAlive = !req.GetHeader("Connection").Equals("close", StringComparison.OrdinalIgnoreCase);

                    if (req.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseAsync(stream, 204, "No Content", "application/json", Array.Empty<byte>(), ct, keepAlive: keepAlive).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    // Public static assets & health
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
                            await WriteJsonAsync(stream, 200, new { ok = true, version = "3.2.0", server = "ftc-switcher-mobile" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                            if (!keepAlive) return;
                            continue;
                        }
                    }

                    // Pairing endpoint (unauthenticated, rate-limited)
                    if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) && req.Path.Equals("/api/pair", StringComparison.OrdinalIgnoreCase))
                    {
                        await HandlePairAsync(stream, req, ct, keepAlive).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    // Authenticate all other /api/* requests
                    var device = AuthenticateRequest(req);
                    if (device is null)
                    {
                        await WriteJsonAsync(stream, 401, new { success = false, error = "unauthorized", message = "未配对或授权已失效，请重新扫码。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    // SSE endpoint holds TCP connection open until closed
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

    private async Task HandlePairAsync(NetworkStream stream, RawHttpRequest req, CancellationToken ct, bool keepAlive)
    {
        var ip = req.ClientIp;
        var now = DateTime.UtcNow;
        if (_pairRateLimits.TryGetValue(ip, out var rl) && now - rl.WindowStartUtc < TimeSpan.FromMinutes(5) && rl.Failures >= 10)
        {
            await WriteJsonAsync(stream, 429, new { success = false, message = "配对失败次数过多，请 5 分钟后再试或刷新桌面端配对码。" }, ct, keepAlive: keepAlive).ConfigureAwait(false);
            return;
        }

        string code = "", label = "";
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.Body) ? "{}" : req.Body);
            code = (JsonRead.Str(doc.RootElement, "code", "pair", "pin") ?? string.Empty).Trim();
            label = (JsonRead.Str(doc.RootElement, "deviceName", "label") ?? string.Empty).Trim();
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

        _pairRateLimits.TryRemove(ip, out _);
        var rawToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var hashHex = ComputeSha256Hex(rawToken);
        var dev = new PairedMobileDevice
        {
            DeviceId = Guid.NewGuid().ToString("N")[..8],
            Label = string.IsNullOrWhiteSpace(label) ? SummarizeUserAgent(req.GetHeader("User-Agent")) : label[..Math.Min(40, label.Length)],
            TokenHashHex = hashHex,
            PairedUtc = now,
            LastSeenUtc = now,
            LastIp = ip
        };

        lock (_sync)
        {
            _devicesByHash[hashHex] = dev;
            SavePairedDevicesLocked();
        }
        RotatePairingCode();
        InvalidateStateCache();
        Emit($"[Auth] 新手机已配对：{dev.Label} ({dev.DeviceId}, IP={ip})");
        DevicesChanged?.Invoke(this, EventArgs.Empty);

        var isHttps = req.GetHeader("X-Forwarded-Proto").Equals("https", StringComparison.OrdinalIgnoreCase)
            || req.GetHeader("CF-Visitor").Contains("https", StringComparison.OrdinalIgnoreCase);
        var cookie = $"{CookieName}={rawToken}; Path=/; HttpOnly; SameSite=Lax; Max-Age=2592000" + (isHttps ? "; Secure" : "");
        await WriteJsonAsync(stream, 200, new { success = true, token = rawToken, deviceId = dev.DeviceId, label = dev.Label }, ct, extraHeaders: $"Set-Cookie: {cookie}\r\n", keepAlive: keepAlive).ConfigureAwait(false);
    }

    private PairedMobileDevice? AuthenticateRequest(RawHttpRequest req)
    {
        string? rawToken = null;
        var auth = req.GetHeader("Authorization");
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            rawToken = auth[7..].Trim();
        if (string.IsNullOrWhiteSpace(rawToken))
            rawToken = req.GetCookie(CookieName);
        if (string.IsNullOrWhiteSpace(rawToken) && req.Path.Equals("/api/events", StringComparison.OrdinalIgnoreCase))
            req.Query.TryGetValue("token", out rawToken);
        if (string.IsNullOrWhiteSpace(rawToken)) return null;

        var hash = ComputeSha256Hex(rawToken.Trim());
        lock (_sync)
        {
            if (!_devicesByHash.TryGetValue(hash, out var dev)) return null;
            if ((DateTime.UtcNow - dev.LastSeenUtc).TotalSeconds > 30)
            {
                dev.LastSeenUtc = DateTime.UtcNow;
                dev.LastIp = req.ClientIp;
                SavePairedDevicesLocked();
            }
            return dev;
        }
    }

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

    private static readonly byte[] CrLfBytes = "\r\n"u8.ToArray();
    private static readonly string SseProxyFlushPadding = ":" + new string(' ', 2048) + "\n\n";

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

    private async Task DispatchAuthenticatedApiAsync(NetworkStream stream, RawHttpRequest req, PairedMobileDevice device, CancellationToken ct, bool keepAlive)
    {
        var path = req.Path;
        var method = req.Method.ToUpperInvariant();

        if (method == "GET" && path.Equals("/api/auth/me", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 200, new { ok = true, deviceId = device.DeviceId, label = device.Label, publicUrl = PublicTunnelUrl, lanUrl = LanUrl }, ct, keepAlive: keepAlive).ConfigureAwait(false);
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

        if (method == "POST" && path.Equals("/api/codex/switch", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var modeStr = JsonRead.Str(doc.RootElement, "mode") ?? "chatgpt";
            var providerId = JsonRead.Str(doc.RootElement, "providerId");
            var accountKey = JsonRead.Str(doc.RootElement, "accountKey");
            var restart = JsonRead.Bool(doc.RootElement, "restartDesktop") ?? _settings.AutoRestartDesktop;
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
            await WriteJsonAsync(stream, sw.Success ? 200 : 400, new { success = sw.Success, message = sw.Message }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && (path.Equals("/api/ag/switch", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/ag/switch-next", StringComparison.OrdinalIgnoreCase)))
        {
            using var doc = ParseBody(req.Body);
            var iso = !string.IsNullOrWhiteSpace(_antigravityHomeOverride);
            string? targetKey = JsonRead.Str(doc.RootElement, "accountKey");
            if (path.EndsWith("switch-next", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(targetKey))
            {
                var st = await AntigravitySwitchCoordinator.QueryStatusAsync(_settings, _antigravityHomeOverride, _appDataOverride, probeQuotaLive: false, checkRealProcesses: !iso, cancellationToken: ct).ConfigureAwait(false);
                targetKey = st.GetBestStandbyAccount()?.AccountKey;
                if (string.IsNullOrWhiteSpace(targetKey))
                {
                    await WriteJsonAsync(stream, 400, new { success = false, message = "未找到可用的备用反重力账号。" }, ct).ConfigureAwait(false);
                    return;
                }
            }
            var hot = JsonRead.Bool(doc.RootElement, "hotSwitch") ?? _settings.PreferHotSwitchAntigravity;
            var restart = JsonRead.Bool(doc.RootElement, "restartDesktop") ?? _settings.AutoRestartAntigravity;
            var sw = await AntigravitySwitchCoordinator.ExecuteSwitchAsync(targetKey, preferHotSwitch: hot, restartRunningDesktop: restart && !iso,
                launchDesktopIfClosed: false, settings: _settings, antigravityHomeOverride: _antigravityHomeOverride, appDataOverride: _appDataOverride,
                refreshTokenBeforeSwitch: !iso, syncRealSystemProcesses: !iso, cancellationToken: ct).ConfigureAwait(false);
            Emit($"[Switch] 手机端切换反重力账号 ({targetKey}) -> {sw.Success}");
            NotifyStateChanged();
            if (_onDesktopStateMutated is not null) _ = _onDesktopStateMutated();
            await WriteJsonAsync(stream, sw.Success ? 200 : 400, new { success = sw.Success, message = sw.Message, activeEmail = sw.UpdatedStatus.ActiveAccount?.Email }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/multi/launch", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var id = JsonRead.Str(doc.RootElement, "instanceId") ?? "";
            var r = await MultiInstanceManager.LaunchInstanceAsync(id, _settings, _codexHomeOverride, _appDataOverride).ConfigureAwait(false);
            NotifyStateChanged();
            await WriteJsonAsync(stream, r.Success ? 200 : 400, new { success = r.Success, message = r.Message, pid = r.LaunchedPid }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/multi/stop", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var id = JsonRead.Str(doc.RootElement, "instanceId") ?? "";
            var r = MultiInstanceManager.StopInstance(id, _appDataOverride);
            NotifyStateChanged();
            await WriteJsonAsync(stream, r.Success ? 200 : 400, new { success = r.Success, message = r.Message }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/relay/pack", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var ws = JsonRead.Str(doc.RootElement, "workspace") ?? "";
            var pr = JsonRead.Str(doc.RootElement, "prompt");
            if (string.IsNullOrWhiteSpace(ws) || !Directory.Exists(ws))
            {
                await WriteJsonAsync(stream, 400, new { success = false, message = "项目目录不存在。" }, ct).ConfigureAwait(false);
                return;
            }
            var pkt = GeminiRelayService.BuildAndWriteHandoffPacket(ws, GeminiRelayService.DiscoverRecentAntigravitySessions(1).FirstOrDefault(), pr, writeFile: true);
            await WriteJsonAsync(stream, 200, new { success = true, handoffPath = pkt.HandoffFilePath, estimatedTokens = pkt.EstimatedTokens, redactedSecretCount = pkt.RedactedSecretCount }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/notify/test", StringComparison.OrdinalIgnoreCase))
        {
            var r = await SendNotificationAsync("📱 FTC Switcher 手机通知测试", $"连接正常！来自已配对设备 **{device.Label}**。", MobileNotifyLevel.Info, null, ct).ConfigureAwait(false);
            await WriteJsonAsync(stream, r.Success ? 200 : 400, new { success = r.Success, message = r.Message, channel = MobileNotificationService.FormatChannelLabel(r.Channel) }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/cloud/sync", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var dirStr = (JsonRead.Str(doc.RootElement, "direction") ?? "auto").Trim().ToLowerInvariant();
            var dir = dirStr switch
            {
                "push" => CloudSyncDirection.Push,
                "pull" => CloudSyncDirection.Pull,
                _ => CloudSyncDirection.Auto
            };
            var res = await CloudSyncEngine.SyncAsync(dir, trigger: "mobile", onProgress: null, ct: ct, appDataOverride: _appDataOverride).ConfigureAwait(false);
            Emit($"[Cloud] 手机端云同步 ({dirStr}) -> {res.Success}: {res.Message}");
            NotifyStateChanged();
            if (_onDesktopStateMutated is not null) _ = _onDesktopStateMutated();
            await WriteJsonAsync(stream, res.Success ? 200 : 400, new
            {
                success = res.Success,
                message = res.Message,
                uploaded = res.UploadedCount,
                downloaded = res.DownloadedCount,
                merged = res.MergedCount,
                needsPassphraseUnlock = res.NeedsPassphraseUnlock
            }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "GET" && path.Equals("/api/workspaces", StringComparison.OrdinalIgnoreCase))
        {
            if (req.Query.TryGetValue("browse", out var browsePath))
            {
                await WriteJsonAsync(stream, 200, BrowseDirectory(browsePath), ct).ConfigureAwait(false);
                return;
            }
            await WriteJsonAsync(stream, 200, new { recent = MobileAgentSessionManager.DiscoverRecentWorkspaces(_settings) }, ct).ConfigureAwait(false);
            return;
        }

        // Phase 2: Orca-style Managed Agent APIs
        if (method == "GET" && path.Equals("/api/agents/sessions", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 200, new { sessions = _agents.ListSessionSummaries(), clis = MobileAgentSessionManager.DetectInstalledAgents() }, ct).ConfigureAwait(false);
            return;
        }

        if (method == "POST" && path.Equals("/api/agents/sessions", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseBody(req.Body);
            var provRaw = JsonRead.Str(doc.RootElement, "provider") ?? "codex";
            if (!MobileAgentSessionManager.TryParseProvider(provRaw, out var provider))
            {
                await WriteJsonAsync(stream, 400, new { success = false, message = $"不支持的 Agent 引擎：{provRaw}" }, ct).ConfigureAwait(false);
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
                await WriteJsonAsync(stream, 400, new { success = false, message = msg }, ct).ConfigureAwait(false);
                return;
            }

            RememberRecentWorkspace(sess.WorkspacePath);
            Emit($"[Agent] 手机端新建会话：{sess.Title} ({sess.SessionId})");
            if (!string.IsNullOrWhiteSpace(initialPrompt))
            {
                var (sOk, sMsg) = _agents.SendTurn(sess.SessionId, initialPrompt);
                if (!sOk) msg = $"{msg} 但首轮启动失败：{sMsg}";
            }
            await WriteJsonAsync(stream, 200, new { success = true, message = msg, session = _agents.GetSessionDetail(sess.SessionId) }, ct).ConfigureAwait(false);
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
                    await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg }, ct).ConfigureAwait(false);
                    return;
                }
                if (segs.Length == 2)
                {
                    var action = segs[1].ToLowerInvariant();
                    if (action == "send" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        var prompt = JsonRead.Str(doc.RootElement, "prompt") ?? "";
                        var (ok, msg) = _agents.SendTurn(sid, prompt);
                        await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct).ConfigureAwait(false);
                        return;
                    }
                    if (action == "stop" && method == "POST")
                    {
                        var (ok, msg) = _agents.StopSession(sid);
                        await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg }, ct).ConfigureAwait(false);
                        return;
                    }
                    if (action == "diff" && method == "GET")
                    {
                        var diff = _agents.GetGitDiff(sid);
                        await WriteJsonAsync(stream, 200, diff, ct).ConfigureAwait(false);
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
                        await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg, session = ok ? _agents.GetSessionDetail(sid) : null }, ct).ConfigureAwait(false);
                        return;
                    }
                    if (action == "commit" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        var commitMsg = JsonRead.Str(doc.RootElement, "message") ?? "";
                        var (ok, msg) = _agents.CommitSessionChanges(sid, commitMsg);
                        NotifyStateChanged();
                        await WriteJsonAsync(stream, ok ? 200 : 400, new { success = ok, message = msg }, ct).ConfigureAwait(false);
                        return;
                    }
                    if (action == "delete" && method == "POST")
                    {
                        using var doc = ParseBody(req.Body);
                        var rmWt = JsonRead.Bool(doc.RootElement, "removeWorktree") ?? true;
                        var (ok, msg) = _agents.DeleteSession(sid, rmWt);
                        NotifyStateChanged();
                        await WriteJsonAsync(stream, ok ? 200 : 404, new { success = ok, message = msg }, ct).ConfigureAwait(false);
                        return;
                    }
                }
            }
        }

        await WriteJsonAsync(stream, 404, new { success = false, error = "not_found" }, ct).ConfigureAwait(false);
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

        // Non-blocking TokenUsage cache (60s TTL): never stall /api/state on disk scans!
        var now = Environment.TickCount64;
        if (forceRefresh || now - Volatile.Read(ref _cachedUsageTicks) >= 60_000)
            TriggerBackgroundUsageRefresh();
        (TokenUsageSummaryReport? agU, TokenUsageSummaryReport? cxU) usageSnap;
        lock (_sync) usageSnap = _cachedUsage;
        var (agU, cxU) = usageSnap;

        // Cached recent workspaces & desktop sessions (20s TTL)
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
        return new
        {
            timestampUtc = DateTime.UtcNow.ToString("O"),
            remoteInfo = new
            {
                version = "3.2.0",
                port = _port,
                publicUrl = PublicTunnelUrl,
                lanUrl = LanUrl,
                pairedDeviceCount = ListPairedDevices().Count,
                notifyConfigured = !string.IsNullOrWhiteSpace(_settings.MobileNotifyWebhookUrl),
                notifyChannel = MobileNotificationService.FormatChannelLabel(notifyChan)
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
                        a.AccountKey,
                        a.Email,
                        tier = a.SubscriptionTier,
                        a.IsSelected,
                        a.IsForbidden,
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
        public string Path { get; init; } = "/";
        public Dictionary<string, string> Query { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string Body { get; init; } = string.Empty;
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
        var buf = new byte[8192];
        int hdrEnd = -1;
        while (hdrEnd < 0)
        {
            var r = await s.ReadAsync(buf, ct).ConfigureAwait(false);
            if (r <= 0) return null;
            ms.Write(buf, 0, r);
            if (ms.Length > 4 * 1024 * 1024) return null;
            var d = ms.GetBuffer();
            for (var i = 0; i <= (int)ms.Length - 4; i++)
                if (d[i] == 13 && d[i + 1] == 10 && d[i + 2] == 13 && d[i + 3] == 10) { hdrEnd = i; break; }
        }

        var lines = Encoding.ASCII.GetString(ms.GetBuffer(), 0, hdrEnd).Split("\r\n");
        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;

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

        if (contentLen > 4 * 1024 * 1024) return null;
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
        var rawTarget = parts[1];
        var qIdx = rawTarget.IndexOf('?');
        var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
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
            Path = path,
            Query = query,
            Headers = headers,
            Body = bLen > 0 ? Encoding.UTF8.GetString(ms.GetBuffer(), bodyStart, bLen) : string.Empty,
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
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Referrer-Policy: no-referrer\r\n");
        if (noCache) sb.Append("Cache-Control: no-store\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
        sb.Append(keepAlive ? "Connection: keep-alive\r\nKeep-Alive: timeout=30, max=100\r\n\r\n" : "Connection: close\r\n\r\n");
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
                foreach (var d in list)
                    if (!string.IsNullOrWhiteSpace(d.TokenHashHex)) _devicesByHash[d.TokenHashHex] = d;
        }
        catch { }
    }

    private void SavePairedDevicesLocked()
    {
        try { AtomicIo.WriteText(GetDevicesPath(), JsonSerializer.Serialize(_devicesByHash.Values.ToList(), JsonRead.Indented)); }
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

    public static string? DetectLanIpv4()
    {
        try
        {
            string? fallback = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var name = (ni.Name + " " + ni.Description).ToLowerInvariant();
                if (name.Contains("virtual") || name.Contains("vethernet") || name.Contains("hyper-v") || name.Contains("vmware") || name.Contains("wsl")) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address)) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    if (ip.StartsWith("192.168.", StringComparison.Ordinal) || ip.StartsWith("10.", StringComparison.Ordinal)) return ip;
                    fallback ??= ip;
                }
            }
            return fallback;
        }
        catch { return null; }
    }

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
        if (string.IsNullOrWhiteSpace(ua)) return "移动设备";
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase)) return "Android 手机";
        return "远程浏览器";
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
            if (signaled)
            {
                try { _signal.Release(); } catch { }
            }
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
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _queue.Clear();
            }
            try { _cts.Cancel(); } catch { }
            try { _signal.Dispose(); } catch { }
            _cts.Dispose();
        }
    }
}
