using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency native C# local Streamable-HTTP MCP server (127.0.0.1:&lt;port&gt;/mcp)
/// strictly enforcing mounted workspace root containment on every file and command operation.
/// </summary>
internal sealed class GeminiWebMcpServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex CloudflareRx = new(@"https://[a-z0-9\-]+\.trycloudflare\.com", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly Dictionary<string, string> _workspaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Process? _tunnelProcess;
    private int _port;
    private bool _disposed;

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int Port => _port;
    public string LocalEndpointUrl => _port > 0 ? $"http://127.0.0.1:{_port}/mcp" : string.Empty;
    public string? PublicTunnelUrl { get; private set; }
    public bool IsTunnelRunning => _tunnelProcess is { HasExited: false };

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<string>? PublicTunnelReady;

    public void SetMountedWorkspaces(IEnumerable<string> directories)
    {
        lock (_sync)
        {
            _workspaces.Clear();
            foreach (var raw in directories)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    var full = Path.GetFullPath(raw.Trim()).TrimEnd('\\', '/');
                    if (!Directory.Exists(full)) continue;
                    var baseName = Path.GetFileName(full) is { Length: > 0 } n ? n : "workspace";
                    var alias = baseName; int idx = 2;
                    while (_workspaces.ContainsKey(alias)) alias = $"{baseName}-{idx++}";
                    _workspaces[alias] = full;
                }
                catch { }
            }
        }
    }

    public IReadOnlyDictionary<string, string> GetMountedWorkspaces() { lock (_sync) return new Dictionary<string, string>(_workspaces, StringComparer.OrdinalIgnoreCase); }

    public (bool Success, string Message) Start(int preferredPort = 8787)
    {
        if (IsRunning) return (true, $"本地 MCP 服务已在运行：{LocalEndpointUrl}");
        foreach (var p in preferredPort == 0 ? [0] : new[] { preferredPort, preferredPort + 1, preferredPort + 2, 0 })
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, p); l.Start();
                _listener = l; _port = ((IPEndPoint)l.LocalEndpoint).Port; _cts = new CancellationTokenSource();
                _ = AcceptLoopAsync(_cts.Token);
                Emit($"[MCP] 服务已启动：{LocalEndpointUrl}（挂载目录：{_workspaces.Count} 个）");
                return (true, $"本地 MCP 服务已启动：{LocalEndpointUrl}");
            }
            catch { }
        }
        return (false, "无法绑定本地监听端口启动 MCP 服务。");
    }

    public (bool Success, string Message) StartCloudflareTunnel()
    {
        if (!IsRunning && Start(8787) is { Success: false } sr) return sr;
        if (IsTunnelRunning) return (true, string.IsNullOrWhiteSpace(PublicTunnelUrl) ? "Cloudflare 隧道正在连接中…" : $"Cloudflare 隧道已就绪：{PublicTunnelUrl}/mcp");
        var cf = GeminiRelayService.ResolveCloudflaredExecutable();
        if (string.IsNullOrWhiteSpace(cf)) return (false, "未检测到 cloudflared.exe。请先安装 Cloudflare Tunnel（winget install Cloudflare.cloudflared）或使用本地地址连接 MCP。");
        try
        {
            PublicTunnelUrl = null;
            var proc = Process.Start(new ProcessStartInfo { FileName = cf, Arguments = $"tunnel --url http://127.0.0.1:{_port} --no-autoupdate", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
            if (proc is null) return (false, "启动 cloudflared 进程失败。");
            _tunnelProcess = proc; _ = MonitorTunnelAsync(proc.StandardOutput); _ = MonitorTunnelAsync(proc.StandardError);
            Emit($"[Tunnel] 正在为 http://127.0.0.1:{_port} 创建 Cloudflare HTTPS 临时隧道…");
            return (true, "正在创建 Cloudflare 临时隧道，数秒后自动显示 HTTPS MCP 地址…");
        }
        catch (Exception ex) { return (false, $"启动 Cloudflare 隧道失败：{ex.Message}"); }
    }

    public void StopTunnel()
    {
        try { if (_tunnelProcess is { HasExited: false }) _tunnelProcess.Kill(true); } catch { }
        finally { _tunnelProcess?.Dispose(); _tunnelProcess = null; PublicTunnelUrl = null; }
    }

    public void Stop()
    {
        StopTunnel();
        try { _cts?.Cancel(); } catch { } try { _listener?.Stop(); } catch { }
        _cts?.Dispose(); _cts = null; _listener = null; _port = 0;
        Emit("[MCP] 服务已停止。");
    }

    private async Task MonitorTunnelAsync(StreamReader sr)
    {
        try
        {
            string? line;
            while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) is not null)
                if (CloudflareRx.Match(line) is { Success: true } m && string.IsNullOrWhiteSpace(PublicTunnelUrl))
                { PublicTunnelUrl = m.Value; var u = $"{PublicTunnelUrl}/mcp"; Emit($"[Tunnel] 公网 HTTPS MCP 地址已就绪：{u}"); PublicTunnelReady?.Invoke(this, u); }
        }
        catch { }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try { _ = HandleClientAsync(await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false), ct); } catch { break; }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 10000; client.SendTimeout = 15000;
                using var s = client.GetStream();
                var req = await ReadHttpAsync(s, ct).ConfigureAwait(false);
                if (req is null) return;
                if (req.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase)) { await WriteHttpAsync(s, 204, "No Content", "application/json", "", ct).ConfigureAwait(false); return; }
                if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) && (req.Path == "/" || req.Path.Equals("/health", StringComparison.OrdinalIgnoreCase)))
                {
                    await WriteHttpAsync(s, 200, "OK", "application/json; charset=utf-8", JsonSerializer.Serialize(new { ok = true, server = "ftc-switcher-gemini-mcp", endpoint = LocalEndpointUrl, workspaces = GetMountedWorkspaces().Keys.ToArray() }, JsonOpts), ct).ConfigureAwait(false);
                    return;
                }
                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) && (req.Path.Equals("/mcp", StringComparison.OrdinalIgnoreCase) || req.Path == "/"))
                {
                    var res = HandleMcpJsonRpc(req.Body);
                    await WriteHttpAsync(s, res is null ? 202 : 200, res is null ? "Accepted" : "OK", res is null ? "application/json" : "application/json; charset=utf-8", res ?? "", ct).ConfigureAwait(false);
                    return;
                }
                await WriteHttpAsync(s, 404, "Not Found", "application/json", "{\"error\":\"not_found\"}", ct).ConfigureAwait(false);
            }
            catch { }
        }
    }

    internal string? HandleMcpJsonRpc(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return RpcErr(null, -32600, "Invalid JSON-RPC request object");
            object? id = r.TryGetProperty("id", out var ie) && ie.ValueKind != JsonValueKind.Null ? ie.ValueKind switch { JsonValueKind.Number => ie.TryGetInt64(out var l) ? l : ie.GetDouble(), JsonValueKind.String => ie.GetString(), _ => null } : null;
            var m = JsonRead.Str(r, "method") ?? "";
            if (m.StartsWith("notifications/", StringComparison.OrdinalIgnoreCase)) return null;
            if (m.Equals("initialize", StringComparison.OrdinalIgnoreCase)) return RpcOk(id, new { protocolVersion = "2024-11-05", capabilities = new { tools = new { listChanged = false } }, serverInfo = new { name = "ftc-switcher-gemini-mcp", version = "1.0.0" } });
            if (m.Equals("ping", StringComparison.OrdinalIgnoreCase)) return RpcOk(id, new { });
            if (m.Equals("tools/list", StringComparison.OrdinalIgnoreCase)) return RpcOk(id, new { tools = BuildToolManifest() });
            if (m.Equals("tools/call", StringComparison.OrdinalIgnoreCase))
            {
                if (!r.TryGetProperty("params", out var pe) || pe.ValueKind != JsonValueKind.Object) return RpcErr(id, -32602, "Missing params");
                var name = JsonRead.Str(pe, "name") ?? "";
                var args = pe.TryGetProperty("arguments", out var ae) && ae.ValueKind == JsonValueKind.Object ? ae : default;
                var (ok, text) = ExecTool(name, args);
                Emit($"[MCP] tool={name} ok={ok}");
                return RpcOk(id, new { content = new[] { new { type = "text", text } }, isError = !ok });
            }
            return RpcErr(id, -32601, $"Unknown method: {m}");
        }
        catch (Exception ex) { return RpcErr(null, -32700, $"JSON parse error: {ex.Message}"); }
    }

    private (bool, string) ExecTool(string name, JsonElement a)
    {
        try
        {
            return name switch
            {
                "list_workspaces" => GetMountedWorkspaces() is { Count: > 0 } map ? (true, string.Join(Environment.NewLine, map.Select(kv => $"- {kv.Key}: {kv.Value}"))) : (true, "当前未挂载任何本地工作目录。请在 FTC Switcher Gemini 接力台添加目录。"),
                "list_files" => ToolListFiles(a), "read_file" => ToolReadFile(a), "search_text" => ToolSearchText(a),
                "create_directory" => ResolvePath(a, out var d, out var e) ? (Directory.CreateDirectory(d) is not null, $"已创建目录：{d}") : (false, e),
                "write_file" => ToolWriteFile(a), "replace_in_file" => ToolReplace(a), "run_command" => ToolRunCmd(a),
                _ => (false, $"未知工具：{name}")
            };
        }
        catch (Exception ex) { return (false, $"工具执行失败：{ex.Message}"); }
    }

    private (bool, string) ToolListFiles(JsonElement a)
    {
        if (!ResolvePath(a, out var p, out var err)) return (false, err);
        if (!Directory.Exists(p)) return (false, $"目录不存在：{p}");
        int max = Math.Clamp((int)(JsonRead.Long(a, "max_entries") ?? 200), 1, 500);
        var list = new List<string>();
        foreach (var d in Directory.EnumerateDirectories(p).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            if (Path.GetFileName(d) is var n && n is not (".git" or "node_modules" or "bin" or "obj")) { list.Add($"[dir]  {n}/"); if (list.Count >= max) break; }
        if (list.Count < max)
            foreach (var f in Directory.EnumerateFiles(p).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) { var fi = new FileInfo(f); list.Add($"[file] {fi.Name} ({fi.Length} bytes)"); if (list.Count >= max) break; }
        return (true, list.Count == 0 ? "(空目录)" : string.Join(Environment.NewLine, list));
    }

    private (bool, string) ToolReadFile(JsonElement a)
    {
        if (!ResolvePath(a, out var p, out var err)) return (false, err);
        if (!File.Exists(p)) return (false, $"文件不存在：{p}");
        var lines = File.ReadAllLines(p, Encoding.UTF8);
        int s = Math.Max(1, (int)(JsonRead.Long(a, "start_line") ?? 1));
        int e = Math.Clamp((int)(JsonRead.Long(a, "end_line") ?? Math.Min(lines.Length, s + 249)), s, Math.Max(s, lines.Length));
        var sb = new StringBuilder().AppendLine($"# {Path.GetFileName(p)} (L{s}-L{e} / {lines.Length})");
        for (var i = s; i <= e && i <= lines.Length; i++) sb.Append(i).Append(": ").AppendLine(lines[i - 1]);
        return (true, sb.ToString());
    }

    private (bool, string) ToolSearchText(JsonElement a)
    {
        var q = JsonRead.Str(a, "query"); if (string.IsNullOrWhiteSpace(q)) return (false, "缺少 query 参数。");
        if (!ResolvePath(a, out var dir, out var err)) return (false, err);
        if (!Directory.Exists(dir)) return (false, $"目录不存在：{dir}");
        var hits = new List<string>();
        SearchDir(dir, dir, q, hits, 60);
        return (true, hits.Count == 0 ? $"未找到匹配项：{q}" : string.Join(Environment.NewLine, hits));
    }

    private static void SearchDir(string root, string dir, string q, List<string> hits, int max)
    {
        if (hits.Count >= max) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (hits.Count >= max) return;
                var fi = new FileInfo(f);
                if (fi.Length > 512 * 1024 || fi.Extension.ToLowerInvariant() is ".exe" or ".dll" or ".png" or ".jpg" or ".zip" or ".pdb" or ".pdf" or ".ico") continue;
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/'); int ln = 0;
                foreach (var l in File.ReadLines(f, Encoding.UTF8))
                {
                    ln++;
                    if (l.Contains(q, StringComparison.OrdinalIgnoreCase))
                    { var tr = l.Trim(); hits.Add($"{rel}:{ln}: {(tr.Length > 160 ? tr[..160] + "…" : tr)}"); if (hits.Count >= max) return; }
                }
            }
            foreach (var s in Directory.EnumerateDirectories(dir))
                if (Path.GetFileName(s) is not (".git" or "node_modules" or "bin" or "obj" or "artifacts")) SearchDir(root, s, q, hits, max);
        }
        catch { }
    }

    private (bool, string) ToolWriteFile(JsonElement a)
    {
        if (!ResolvePath(a, out var p, out var err)) return (false, err);
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("content", out var ce) || ce.ValueKind != JsonValueKind.String) return (false, "缺少 content 参数。");
        var c = ce.GetString()!; AtomicIo.WriteText(p, c);
        return (true, $"已写入文件：{p} ({Encoding.UTF8.GetByteCount(c)} bytes)");
    }

    private (bool, string) ToolReplace(JsonElement a)
    {
        if (!ResolvePath(a, out var p, out var err)) return (false, err);
        if (!File.Exists(p)) return (false, $"文件不存在：{p}");
        var oldT = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("old_text", out var oe) && oe.ValueKind == JsonValueKind.String ? oe.GetString() : null;
        var newT = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("new_text", out var ne) && ne.ValueKind == JsonValueKind.String ? ne.GetString() ?? "" : "";
        if (string.IsNullOrEmpty(oldT)) return (false, "缺少 old_text 参数。");
        var orig = File.ReadAllText(p, Encoding.UTF8);
        if (!orig.Contains(oldT, StringComparison.Ordinal)) return (false, "未在文件中找到完全匹配的 old_text。");
        AtomicIo.WriteText(p, orig.Replace(oldT, newT, StringComparison.Ordinal));
        return (true, $"已替换文件内容：{p}");
    }

    private (bool, string) ToolRunCmd(JsonElement a)
    {
        var cmd = JsonRead.Str(a, "command"); if (string.IsNullOrWhiteSpace(cmd)) return (false, "缺少 command 参数。");
        if (!ResolvePath(a, out var wd, out var err)) return (false, err);
        if (!Directory.Exists(wd)) return (false, $"工作目录不存在：{wd}");
        using var proc = Process.Start(new ProcessStartInfo { FileName = "powershell.exe", Arguments = $"-NoProfile -NonInteractive -Command \"{cmd.Replace("\"", "\\\"")}\"", WorkingDirectory = wd, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true });
        if (proc is null) return (false, "无法启动命令进程。");
        var so = proc.StandardOutput.ReadToEnd(); var se = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(30000)) { try { proc.Kill(true); } catch { } return (false, "命令执行超时（>30s）已终止。"); }
        var comb = string.IsNullOrWhiteSpace(se) ? so : $"{so}\r\n[stderr]\r\n{se}";
        return (proc.ExitCode == 0, $"exit={proc.ExitCode}\r\n{(comb.Length > 8000 ? comb[..8000] + "\r\n...(输出已截断)" : comb)}");
    }

    private bool ResolvePath(JsonElement a, out string full, out string err)
    {
        full = err = "";
        var map = GetMountedWorkspaces();
        if (map.Count == 0) { err = "未挂载任何允许访问的工作目录。"; return false; }
        var alias = JsonRead.Str(a, "workspace"); var rel = JsonRead.Str(a, "path") ?? "";
        string rootDir;
        if (!string.IsNullOrWhiteSpace(alias)) { if (!map.TryGetValue(alias.Trim(), out rootDir!)) { err = $"未知的工作目录别名：{alias}（可用：{string.Join(", ", map.Keys)}）"; return false; } }
        else rootDir = map.Values.First();

        var normRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
        var cand = string.IsNullOrWhiteSpace(rel) ? normRoot : Path.GetFullPath(Path.Combine(normRoot, rel));
        if (!cand.Equals(normRoot, StringComparison.OrdinalIgnoreCase) && !cand.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        { err = $"安全拒绝：路径超出已挂载工作目录边界（{rel}）。"; return false; }
        full = cand; return true;
    }

    private static object[] BuildToolManifest() =>
    [
        new { name = "list_workspaces", description = "List locally mounted workspace directories accessible for Antigravity -> Gemini relay.", inputSchema = new { type = "object", properties = new { } } },
        new { name = "list_files", description = "List subdirectories and files in a mounted workspace path.", inputSchema = new { type = "object", properties = new { workspace = new { type = "string" }, path = new { type = "string" }, max_entries = new { type = "integer" } } } },
        new { name = "read_file", description = "Read UTF-8 text file content with optional 1-based start_line and end_line.", inputSchema = new { type = "object", required = new[] { "path" }, properties = new { workspace = new { type = "string" }, path = new { type = "string" }, start_line = new { type = "integer" }, end_line = new { type = "integer" } } } },
        new { name = "search_text", description = "Case-insensitive text search across files in a mounted workspace.", inputSchema = new { type = "object", required = new[] { "query" }, properties = new { workspace = new { type = "string" }, path = new { type = "string" }, query = new { type = "string" } } } },
        new { name = "create_directory", description = "Create a directory inside a mounted workspace.", inputSchema = new { type = "object", required = new[] { "path" }, properties = new { workspace = new { type = "string" }, path = new { type = "string" } } } },
        new { name = "write_file", description = "Create or overwrite a UTF-8 text file inside a mounted workspace.", inputSchema = new { type = "object", required = new[] { "path", "content" }, properties = new { workspace = new { type = "string" }, path = new { type = "string" }, content = new { type = "string" } } } },
        new { name = "replace_in_file", description = "Replace exact old_text with new_text in an existing file.", inputSchema = new { type = "object", required = new[] { "path", "old_text", "new_text" }, properties = new { workspace = new { type = "string" }, path = new { type = "string" }, old_text = new { type = "string" }, new_text = new { type = "string" } } } },
        new { name = "run_command", description = "Execute a PowerShell command inside the mounted workspace directory (30s timeout).", annotations = new { destructiveHint = true }, inputSchema = new { type = "object", required = new[] { "command" }, properties = new { workspace = new { type = "string" }, path = new { type = "string" }, command = new { type = "string" } } } }
    ];

    private static string RpcOk(object? id, object result) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, JsonOpts);
    private static string RpcErr(object? id, int code, string message) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }, JsonOpts);
    private sealed record RawReq(string Method, string Path, string Body);

    private static async Task<RawReq?> ReadHttpAsync(NetworkStream s, CancellationToken ct)
    {
        using var ms = new MemoryStream(); var buf = new byte[8192]; int hdrEnd = -1;
        while (hdrEnd < 0)
        {
            var r = await s.ReadAsync(buf, ct).ConfigureAwait(false);
            if (r <= 0) return null;
            ms.Write(buf, 0, r); if (ms.Length > 2 * 1024 * 1024) return null;
            var d = ms.GetBuffer();
            for (var i = 0; i <= (int)ms.Length - 4; i++) if (d[i] == 13 && d[i + 1] == 10 && d[i + 2] == 13 && d[i + 3] == 10) { hdrEnd = i; break; }
        }
        var lines = Encoding.ASCII.GetString(ms.GetBuffer(), 0, hdrEnd).Split("\r\n");
        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        int contentLen = 0;
        for (var i = 1; i < lines.Length; i++)
            if (lines[i].IndexOf(':') is > 0 and var c && lines[i][..c].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(lines[i][(c + 1)..].Trim(), out contentLen);
        int bodyStart = hdrEnd + 4, rem = Math.Max(0, contentLen - ((int)ms.Length - bodyStart));
        while (rem > 0) { var r = await s.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, rem)), ct).ConfigureAwait(false); if (r <= 0) break; ms.Write(buf, 0, r); rem -= r; }
        var bLen = Math.Max(0, Math.Min(contentLen, (int)ms.Length - bodyStart));
        var rawPath = parts[1]; var q = rawPath.IndexOf('?');
        return new(parts[0], q >= 0 ? rawPath[..q] : rawPath, bLen > 0 ? Encoding.UTF8.GetString(ms.GetBuffer(), bodyStart, bLen) : "");
    }

    private static async Task WriteHttpAsync(NetworkStream s, int code, string reason, string ctType, string body, CancellationToken ct)
    {
        var bb = Encoding.UTF8.GetBytes(body);
        var hdr = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: {ctType}\r\nContent-Length: {bb.Length}\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type, Authorization, Mcp-Session-Id\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(hdr, ct).ConfigureAwait(false);
        if (bb.Length > 0) await s.WriteAsync(bb, ct).ConfigureAwait(false);
    }

    private void Emit(string msg) => LogEmitted?.Invoke(this, msg);
    public void Dispose() { if (!_disposed) { _disposed = true; Stop(); } }
}
