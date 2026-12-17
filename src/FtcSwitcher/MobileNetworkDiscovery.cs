using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record VirtualVpnEndpoint(string Kind, string InterfaceName, string IpAddress, string BaseUrl);

internal sealed record MobileRouteTopology(
    string HostId,
    string HostName,
    string HostPublicKey,
    string HostFingerprint,
    int Port,
    string? LanIp,
    string? LanUrl,
    IReadOnlyList<VirtualVpnEndpoint> VpnEndpoints,
    string? SignalingUrl,
    IReadOnlyList<string> StunServers,
    string? TurnUrl,
    string? TurnUsername,
    bool TurnConfigured,
    string? NamedTunnelUrl,
    bool NamedTunnelActive,
    int DiscoveryUdpPort);

/// <summary>
/// Tier 1 (LAN UDP broadcast / multicast mDNS-like discovery, 1-3ms) and Tier 2 (Tailscale / ZeroTier virtual LAN)
/// auto-detection and signed discovery responder. Zero idle CPU/RAM when stopped; single tiny UDP socket when active.
/// </summary>
internal sealed class MobileNetworkDiscoveryService : IDisposable
{
    public const int DefaultDiscoveryPort = 38790;
    public const string DiscoveryMulticastGroup = "239.255.87.90";
    public const string ProbePrefix = "FTC_DISCOVER_V2";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly MobileHostIdentity _identity;
    private readonly Func<MobileRouteTopology> _topologyProvider;
    private readonly Action<string>? _log;

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private int _boundPort;
    private bool _disposed;

    public MobileNetworkDiscoveryService(MobileHostIdentity identity, Func<MobileRouteTopology> topologyProvider, Action<string>? log = null)
    {
        _identity = identity;
        _topologyProvider = topologyProvider;
        _log = log;
    }

    public bool IsRunning => _udp is not null && _cts is { IsCancellationRequested: false };
    public int BoundPort => _boundPort;

    public bool Start(int udpPort = DefaultDiscoveryPort)
    {
        if (IsRunning) return true;
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));
            try { udp.JoinMulticastGroup(IPAddress.Parse(DiscoveryMulticastGroup)); } catch { }

            _udp = udp;
            _boundPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            _cts = new CancellationTokenSource();
            _ = ListenLoopAsync(udp, _cts.Token);
            _log?.Invoke($"[Route-T1] 局域网自动发现已启动 (UDP :{_boundPort} + Multicast {DiscoveryMulticastGroup})");
            return true;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[Route-T1] 局域网发现绑定失败：{ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Close(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _udp = null;
        _boundPort = 0;
    }

    private async Task ListenLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(res.Buffer).Trim();
                if (!text.StartsWith(ProbePrefix, StringComparison.Ordinal)) continue;

                // Format: FTC_DISCOVER_V2|<targetHostIdOrStar>|<nonce>
                var parts = text.Split('|');
                var targetHost = parts.Length > 1 ? parts[1].Trim() : "*";
                var nonce = parts.Length > 2 ? parts[2].Trim() : "";
                if (targetHost != "*" && !string.IsNullOrEmpty(targetHost)
                    && !targetHost.Equals(_identity.HostId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var topo = _topologyProvider();
                var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var sigPayload = $"ftc-discover-v2|{topo.HostId}|{topo.Port}|{topo.LanIp ?? ""}|{nonce}|{ts}";
                var sig = _identity.SignUtf8Base64Url(sigPayload);

                var replyObj = new
                {
                    type = "ftc_discover_reply_v2",
                    hostId = topo.HostId,
                    hostName = topo.HostName,
                    hostPubKey = topo.HostPublicKey,
                    fingerprint = topo.HostFingerprint,
                    port = topo.Port,
                    lanIp = topo.LanIp,
                    lanUrl = topo.LanUrl,
                    vpnUrls = topo.VpnEndpoints.Select(v => new { kind = v.Kind, ip = v.IpAddress, url = v.BaseUrl, iface = v.InterfaceName }).ToList(),
                    signalingUrl = topo.SignalingUrl,
                    namedTunnelUrl = topo.NamedTunnelUrl,
                    nonce,
                    ts,
                    sig
                };
                var replyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(replyObj, JsonOpts));
                await udp.SendAsync(replyBytes, replyBytes.Length, res.RemoteEndPoint).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    /// <summary>
    /// Detects local Tailscale (100.64.0.0/10 or "tailscale" iface) and ZeroTier virtual mesh NICs (Tier 2).
    /// </summary>
    public static IReadOnlyList<VirtualVpnEndpoint> DetectVirtualMeshEndpoints(int port)
    {
        var results = new List<VirtualVpnEndpoint>();
        if (port <= 0) return results;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var label = (ni.Name + " " + ni.Description).ToLowerInvariant();
                var isTailscaleIface = label.Contains("tailscale");
                var isZeroTierIface = label.Contains("zerotier") || label.StartsWith("zt", StringComparison.Ordinal);

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address)) continue;
                    var bytes = ua.Address.GetAddressBytes();
                    var ip = ua.Address.ToString();
                    var isCgnatTailscale = bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;

                    if (isTailscaleIface || isCgnatTailscale)
                    {
                        if (!results.Any(r => r.IpAddress == ip))
                            results.Add(new VirtualVpnEndpoint("tailscale", ni.Name, ip, $"http://{ip}:{port}"));
                    }
                    else if (isZeroTierIface)
                    {
                        if (!results.Any(r => r.IpAddress == ip))
                            results.Add(new VirtualVpnEndpoint("zerotier", ni.Name, ip, $"http://{ip}:{port}"));
                    }
                }
            }
        }
        catch { }
        return results;
    }

    /// <summary>
    /// Detects physical LAN IPv4 (Tier 1), skipping virtual hypervisors and Tailscale/ZeroTier mesh adapters.
    /// </summary>
    public static string? DetectPhysicalLanIpv4()
    {
        try
        {
            string? fallback = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var name = (ni.Name + " " + ni.Description).ToLowerInvariant();
                if (name.Contains("virtual") || name.Contains("vethernet") || name.Contains("hyper-v")
                    || name.Contains("vmware") || name.Contains("wsl") || name.Contains("tailscale") || name.Contains("zerotier"))
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address)) continue;
                    var bytes = ua.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("192.168.", StringComparison.Ordinal) || ip.StartsWith("10.", StringComparison.Ordinal)) return ip;
                    fallback ??= ip;
                }
            }
            return fallback;
        }
        catch { return null; }
    }

    /// <summary>
    /// Builds compact lifelong multi-route bootstrap QR URI for the flagship Android client:
    /// ftcremote://pair?v=2&amp;hostId=...&amp;pub=...&amp;pair=...&amp;lan=...&amp;vpn=...&amp;signal=...&amp;public=...
    /// </summary>
    public static string BuildMultiRoutePairingUri(MobileRouteTopology topo, string pairingCode)
    {
        const int maxQrBytes = 250; // Safe margin below QR Version 10-L capacity (271 bytes)
        var core = new List<string>(8)
        {
            "v=2",
            $"hostId={Uri.EscapeDataString(topo.HostId)}",
            $"pub={Uri.EscapeDataString(topo.HostPublicKey)}",
            $"pair={Uri.EscapeDataString(pairingCode)}"
        };
        if (topo.DiscoveryUdpPort > 0 && topo.DiscoveryUdpPort != DefaultDiscoveryPort)
            core.Add($"udp={topo.DiscoveryUdpPort}");
        if (!string.IsNullOrWhiteSpace(topo.LanUrl)) core.Add($"lan={Uri.EscapeDataString(topo.LanUrl)}");
        if (!string.IsNullOrWhiteSpace(topo.NamedTunnelUrl)) core.Add($"public={Uri.EscapeDataString(topo.NamedTunnelUrl)}");
        if (!string.IsNullOrWhiteSpace(topo.SignalingUrl)) core.Add($"signal={Uri.EscapeDataString(topo.SignalingUrl)}");

        // Append optional metadata only while keeping QR compact & easily scannable; full RouteTopology is always returned in /api/pair response.
        void TryAppend(string param)
        {
            var candidate = "ftcremote://pair?" + string.Join("&", core) + "&" + param;
            if (Encoding.UTF8.GetByteCount(candidate) <= maxQrBytes)
                core.Add(param);
        }

        if (topo.VpnEndpoints.Count > 0)
            TryAppend($"vpn={Uri.EscapeDataString(string.Join(",", topo.VpnEndpoints.Select(v => v.BaseUrl)))}");
        if (!string.IsNullOrWhiteSpace(topo.TurnUrl))
            TryAppend($"turn={Uri.EscapeDataString(topo.TurnUrl)}");
        if (!string.IsNullOrWhiteSpace(topo.HostName))
            TryAppend($"hostName={Uri.EscapeDataString(topo.HostName)}");

        return "ftcremote://pair?" + string.Join("&", core);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
