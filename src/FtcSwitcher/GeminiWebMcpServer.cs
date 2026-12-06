using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency native C# local Streamable-HTTP MCP server (127.0.0.1:&lt;port&gt;/mcp)
/// enabling Gemini Web (via Cloudflare Quick Tunnel) or any HTTP MCP client to safely read/edit
/// explicitly mounted workspace directories when Antigravity quota is exhausted.
/// Strictly enforces workspace root containment on every file and command operation.
/// </summary>
internal sealed class GeminiWebMcpServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex TryCloudflareRegex = new(
        @"https://[a-z0-9\-]+\.trycloudflare\.com",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
                    var baseName = Path.GetFileName(full);
                    if (string.IsNullOrWhiteSpace(baseName)) baseName = "workspace";
                    var alias = baseName;
                    var idx = 2;
                    while (_workspaces.ContainsKey(alias))
                    {
                        alias = $"{baseName}-{idx++}";
                    }

                    _workspaces[alias] = full;
                }
                catch
                {
                }
            }
        }
    }

    public IReadOnlyDictionary<string, string> GetMountedWorkspaces()
    {
        lock (_sync)
        {
            return new Dictionary<string, string>(_workspaces, StringComparer.OrdinalIgnoreCase);
        }
    }

    public (bool Success, string Message) Start(int preferredPort = 8787)
    {
        if (IsRunning)
        {
            return (true, $"本地 MCP 服务已在运行：{LocalEndpointUrl}");
        }

        var portsToTry = preferredPort == 0
            ? new[] { 0 }
            : new[] { preferredPort, preferredPort + 1, preferredPort + 2, 0 };

        foreach (var candidatePort in portsToTry)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, candidatePort);
                listener.Start();
                _listener = listener;
                _port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _cts = new CancellationTokenSource();
                _ = AcceptLoopAsync(_cts.Token);
                EmitLog($"[MCP] 服务已启动：{LocalEndpointUrl}（挂载目录：{_workspaces.Count} 个）");
                return (true, $"本地 MCP 服务已启动：{LocalEndpointUrl}");
            }
            catch
            {
                // Try next port
            }
        }

        return (false, "无法绑定本地监听端口启动 MCP 服务。");
    }

    public (bool Success, string Message) StartCloudflareTunnel()
    {
        if (!IsRunning)
        {
            var startRes = Start(8787);
            if (!startRes.Success)
            {
                return startRes;
            }
        }

        if (IsTunnelRunning)
        {
            return (true, string.IsNullOrWhiteSpace(PublicTunnelUrl)
                ? "Cloudflare 隧道正在连接中…"
                : $"Cloudflare 隧道已就绪：{PublicTunnelUrl}/mcp");
        }

        var cloudflared = GeminiRelayService.ResolveCloudflaredExecutable();
        if (string.IsNullOrWhiteSpace(cloudflared))
        {
            return (false, "未检测到 cloudflared.exe。请先安装 Cloudflare Tunnel（winget install Cloudflare.cloudflared）或使用本地地址连接 MCP。");
        }

        try
        {
            PublicTunnelUrl = null;
            var psi = new ProcessStartInfo
            {
                FileName = cloudflared,
                Arguments = $"tunnel --url http://127.0.0.1:{_port} --no-autoupdate",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, "启动 cloudflared 进程失败。");
            }

            _tunnelProcess = proc;
            _ = MonitorTunnelStreamAsync(proc.StandardOutput);
            _ = MonitorTunnelStreamAsync(proc.StandardError);
            EmitLog($"[Tunnel] 正在为 http://127.0.0.1:{_port} 创建 Cloudflare HTTPS 临时隧道…");
            return (true, "正在创建 Cloudflare 临时隧道，数秒后自动显示 HTTPS MCP 地址…");
        }
        catch (Exception ex)
        {
            return (false, $"启动 Cloudflare 隧道失败：{ex.Message}");
        }
    }

    public void StopTunnel()
    {
        try
        {
            if (_tunnelProcess is { HasExited: false })
            {
                _tunnelProcess.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
        finally
        {
            _tunnelProcess?.Dispose();
            _tunnelProcess = null;
            PublicTunnelUrl = null;
        }
    }

    public void Stop()
    {
        StopTunnel();
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
        _port = 0;
        EmitLog("[MCP] 服务已停止。");
    }

    private async Task MonitorTunnelStreamAsync(StreamReader reader)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                var match = TryCloudflareRegex.Match(line);
                if (match.Success && string.IsNullOrWhiteSpace(PublicTunnelUrl))
                {
                    PublicTunnelUrl = match.Value;
                    var mcpUrl = $"{PublicTunnelUrl}/mcp";
                    EmitLog($"[Tunnel] 公网 HTTPS MCP 地址已就绪：{mcpUrl}");
                    PublicTunnelReady?.Invoke(this, mcpUrl);
                }
            }
        }
        catch
        {
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 15000;
                using var stream = client.GetStream();
                var request = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
                if (request is null) return;

                if (request.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteHttpResponseAsync(stream, 204, "No Content", "application/json", string.Empty, ct).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase)
                    && (request.Path == "/" || request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase)))
                {
                    var healthJson = JsonSerializer.Serialize(new
                    {
                        ok = true,
                        server = "ftc-switcher-gemini-mcp",
                        endpoint = LocalEndpointUrl,
                        workspaces = GetMountedWorkspaces().Keys.ToArray()
                    }, JsonOpts);
                    await WriteHttpResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", healthJson, ct).ConfigureAwait(false);
                    return;
                }

                if (request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                    && (request.Path.Equals("/mcp", StringComparison.OrdinalIgnoreCase) || request.Path == "/"))
                {
                    var responseJson = HandleMcpJsonRpc(request.Body);
                    if (responseJson is null)
                    {
                        await WriteHttpResponseAsync(stream, 202, "Accepted", "application/json", string.Empty, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteHttpResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", responseJson, ct).ConfigureAwait(false);
                    }

                    return;
                }

                await WriteHttpResponseAsync(stream, 404, "Not Found", "application/json", "{\"error\":\"not_found\"}", ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Processes a single JSON-RPC 2.0 MCP request payload and returns the serialized response JSON
    /// (or null for JSON-RPC notifications with no id). Exposed internally for deterministic unit testing.
    /// </summary>
    internal string? HandleMcpJsonRpc(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return BuildRpcError(null, -32600, "Invalid JSON-RPC request object");
            }

            var hasId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null;
            object? idValue = hasId ? CloneJsonPrimitive(idEl) : null;
            var method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString() ?? string.Empty
                : string.Empty;

            if (method.StartsWith("notifications/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (method.Equals("initialize", StringComparison.OrdinalIgnoreCase))
            {
                return BuildRpcResult(idValue, new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "ftc-switcher-gemini-mcp", version = "1.0.0" }
                });
            }

            if (method.Equals("ping", StringComparison.OrdinalIgnoreCase))
            {
                return BuildRpcResult(idValue, new { });
            }

            if (method.Equals("tools/list", StringComparison.OrdinalIgnoreCase))
            {
                return BuildRpcResult(idValue, new { tools = BuildToolManifest() });
            }

            if (method.Equals("tools/call", StringComparison.OrdinalIgnoreCase))
            {
                if (!root.TryGetProperty("params", out var paramsEl) || paramsEl.ValueKind != JsonValueKind.Object)
                {
                    return BuildRpcError(idValue, -32602, "Missing params");
                }

                var toolName = paramsEl.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                    ? nEl.GetString() ?? string.Empty
                    : string.Empty;
                var argsEl = paramsEl.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.Object
                    ? aEl
                    : default;

                var (ok, text) = ExecuteTool(toolName, argsEl);
                EmitLog($"[MCP] tool={toolName} ok={ok}");
                return BuildRpcResult(idValue, new
                {
                    content = new[] { new { type = "text", text } },
                    isError = !ok
                });
            }

            return BuildRpcError(idValue, -32601, $"Unknown method: {method}");
        }
        catch (Exception ex)
        {
            return BuildRpcError(null, -32700, $"JSON parse error: {ex.Message}");
        }
    }

    private (bool Ok, string Text) ExecuteTool(string toolName, JsonElement args)
    {
        try
        {
            return toolName switch
            {
                "list_workspaces" => ToolListWorkspaces(),
                "list_files" => ToolListFiles(args),
                "read_file" => ToolReadFile(args),
                "search_text" => ToolSearchText(args),
                "create_directory" => ToolCreateDirectory(args),
                "write_file" => ToolWriteFile(args),
                "replace_in_file" => ToolReplaceInFile(args),
                "run_command" => ToolRunCommand(args),
                _ => (false, $"未知工具：{toolName}")
            };
        }
        catch (Exception ex)
        {
            return (false, $"工具执行失败：{ex.Message}");
        }
    }

    private (bool, string) ToolListWorkspaces()
    {
        var map = GetMountedWorkspaces();
        if (map.Count == 0)
        {
            return (true, "当前未挂载任何本地工作目录。请在 FTC Switcher Gemini 接力台添加目录。");
        }

        var lines = map.Select(kv => $"- {kv.Key}: {kv.Value}");
        return (true, string.Join(Environment.NewLine, lines));
    }

    private (bool, string) ToolListFiles(JsonElement args)
    {
        if (!TryResolveSafePath(args, out var fullPath, out var err)) return (false, err);
        if (!Directory.Exists(fullPath)) return (false, $"目录不存在：{fullPath}");

        var maxEntries = Math.Clamp(ReadInt(args, "max_entries", 200), 1, 500);
        var entries = new List<string>();
        foreach (var d in Directory.EnumerateDirectories(fullPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(d);
            if (name is ".git" or "node_modules" or "bin" or "obj") continue;
            entries.Add($"[dir]  {name}/");
            if (entries.Count >= maxEntries) break;
        }

        if (entries.Count < maxEntries)
        {
            foreach (var f in Directory.EnumerateFiles(fullPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(f);
                entries.Add($"[file] {info.Name} ({info.Length} bytes)");
                if (entries.Count >= maxEntries) break;
            }
        }

        return (true, entries.Count == 0 ? "(空目录)" : string.Join(Environment.NewLine, entries));
    }

    private (bool, string) ToolReadFile(JsonElement args)
    {
        if (!TryResolveSafePath(args, out var fullPath, out var err)) return (false, err);
        if (!File.Exists(fullPath)) return (false, $"文件不存在：{fullPath}");

        var lines = File.ReadAllLines(fullPath, Encoding.UTF8);
        var startLine = Math.Max(1, ReadInt(args, "start_line", 1));
        var endLine = ReadInt(args, "end_line", Math.Min(lines.Length, startLine + 249));
        endLine = Math.Clamp(endLine, startLine, Math.Max(startLine, lines.Length));

        var sb = new StringBuilder();
        sb.AppendLine($"# {Path.GetFileName(fullPath)} (L{startLine}-L{endLine} / {lines.Length})");
        for (var i = startLine; i <= endLine && i <= lines.Length; i++)
        {
            sb.Append(i).Append(": ").AppendLine(lines[i - 1]);
        }

        return (true, sb.ToString());
    }

    private (bool, string) ToolSearchText(JsonElement args)
    {
        var query = ReadStr(args, "query");
        if (string.IsNullOrWhiteSpace(query)) return (false, "缺少 query 参数。");
        if (!TryResolveSafePath(args, out var rootDir, out var err)) return (false, err);
        if (!Directory.Exists(rootDir)) return (false, $"目录不存在：{rootDir}");

        var matches = new List<string>();
        const int maxMatches = 60;
        SearchDirectoryRecursive(rootDir, rootDir, query, matches, maxMatches);
        return (true, matches.Count == 0 ? $"未找到匹配项：{query}" : string.Join(Environment.NewLine, matches));
    }

    private static void SearchDirectoryRecursive(string root, string dir, string query, List<string> matches, int maxMatches)
    {
        if (matches.Count >= maxMatches) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (matches.Count >= maxMatches) return;
                var info = new FileInfo(file);
                if (info.Length > 512 * 1024) continue;
                var ext = info.Extension.ToLowerInvariant();
                if (ext is ".exe" or ".dll" or ".png" or ".jpg" or ".zip" or ".pdb" or ".pdf" or ".ico") continue;

                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                var lineNo = 0;
                foreach (var line in File.ReadLines(file, Encoding.UTF8))
                {
                    lineNo++;
                    if (line.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Length > 160) trimmed = trimmed[..160] + "…";
                        matches.Add($"{rel}:{lineNo}: {trimmed}");
                        if (matches.Count >= maxMatches) return;
                    }
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name is ".git" or "node_modules" or "bin" or "obj" or "artifacts") continue;
                SearchDirectoryRecursive(root, sub, query, matches, maxMatches);
            }
        }
        catch
        {
        }
    }

    private (bool, string) ToolCreateDirectory(JsonElement args)
    {
        if (!TryResolveSafePath(args, out var fullPath, out var err)) return (false, err);
        Directory.CreateDirectory(fullPath);
        return (true, $"已创建目录：{fullPath}");
    }

    private (bool, string) ToolWriteFile(JsonElement args)
    {
        if (!TryResolveSafePath(args, out var fullPath, out var err)) return (false, err);
        var content = ReadStr(args, "content");
        if (content is null) return (false, "缺少 content 参数。");

        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (true, $"已写入文件：{fullPath} ({Encoding.UTF8.GetByteCount(content)} bytes)");
    }

    private (bool, string) ToolReplaceInFile(JsonElement args)
    {
        if (!TryResolveSafePath(args, out var fullPath, out var err)) return (false, err);
        if (!File.Exists(fullPath)) return (false, $"文件不存在：{fullPath}");

        var oldText = ReadStr(args, "old_text");
        var newText = ReadStr(args, "new_text") ?? string.Empty;
        if (string.IsNullOrEmpty(oldText)) return (false, "缺少 old_text 参数。");

        var original = File.ReadAllText(fullPath, Encoding.UTF8);
        if (!original.Contains(oldText, StringComparison.Ordinal))
        {
            return (false, "未在文件中找到完全匹配的 old_text。");
        }

        var updated = original.Replace(oldText, newText, StringComparison.Ordinal);
        File.WriteAllText(fullPath, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (true, $"已替换文件内容：{fullPath}");
    }

    private (bool, string) ToolRunCommand(JsonElement args)
    {
        var command = ReadStr(args, "command");
        if (string.IsNullOrWhiteSpace(command)) return (false, "缺少 command 参数。");
        if (!TryResolveSafePath(args, out var workDir, out var err)) return (false, err);
        if (!Directory.Exists(workDir)) return (false, $"工作目录不存在：{workDir}");

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -Command \"{command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return (false, "无法启动命令进程。");

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(30000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (false, "命令执行超时（>30s）已终止。");
        }

        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\r\n[stderr]\r\n{stderr}";
        if (combined.Length > 8000) combined = combined[..8000] + "\r\n...(输出已截断)";
        return (proc.ExitCode == 0, $"exit={proc.ExitCode}\r\n{combined}");
    }

    private bool TryResolveSafePath(JsonElement args, out string resolvedFullPath, out string error)
    {
        resolvedFullPath = string.Empty;
        error = string.Empty;

        var map = GetMountedWorkspaces();
        if (map.Count == 0)
        {
            error = "未挂载任何允许访问的工作目录。";
            return false;
        }

        var wsAlias = ReadStr(args, "workspace");
        var relPath = ReadStr(args, "path") ?? string.Empty;

        string rootDir;
        if (!string.IsNullOrWhiteSpace(wsAlias))
        {
            if (!map.TryGetValue(wsAlias.Trim(), out var found))
            {
                error = $"未知的工作目录别名：{wsAlias}（可用：{string.Join(", ", map.Keys)}）";
                return false;
            }

            rootDir = found;
        }
        else
        {
            rootDir = map.Values.First();
        }

        var normalizedRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
        var candidate = string.IsNullOrWhiteSpace(relPath)
            ? normalizedRoot
            : Path.GetFullPath(Path.Combine(normalizedRoot, relPath));

        var rootWithSep = normalizedRoot + Path.DirectorySeparatorChar;
        if (!candidate.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            && !candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            error = $"安全拒绝：路径超出已挂载工作目录边界（{relPath}）。";
            return false;
        }

        resolvedFullPath = candidate;
        return true;
    }

    private static object[] BuildToolManifest() =>
    [
        new
        {
            name = "list_workspaces",
            description = "List locally mounted workspace directories accessible for Antigravity -> Gemini relay.",
            inputSchema = new { type = "object", properties = new { } }
        },
        new
        {
            name = "list_files",
            description = "List subdirectories and files in a mounted workspace path.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    workspace = new { type = "string", description = "Optional workspace alias from list_workspaces." },
                    path = new { type = "string", description = "Relative path inside workspace (empty for root)." },
                    max_entries = new { type = "integer" }
                }
            }
        },
        new
        {
            name = "read_file",
            description = "Read UTF-8 text file content with optional 1-based start_line and end_line.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "path" },
                properties = new
                {
                    workspace = new { type = "string" },
                    path = new { type = "string" },
                    start_line = new { type = "integer" },
                    end_line = new { type = "integer" }
                }
            }
        },
        new
        {
            name = "search_text",
            description = "Case-insensitive text search across files in a mounted workspace.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "query" },
                properties = new
                {
                    workspace = new { type = "string" },
                    path = new { type = "string" },
                    query = new { type = "string" }
                }
            }
        },
        new
        {
            name = "create_directory",
            description = "Create a directory inside a mounted workspace.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "path" },
                properties = new
                {
                    workspace = new { type = "string" },
                    path = new { type = "string" }
                }
            }
        },
        new
        {
            name = "write_file",
            description = "Create or overwrite a UTF-8 text file inside a mounted workspace.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "path", "content" },
                properties = new
                {
                    workspace = new { type = "string" },
                    path = new { type = "string" },
                    content = new { type = "string" }
                }
            }
        },
        new
        {
            name = "replace_in_file",
            description = "Replace exact old_text with new_text in an existing file.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "path", "old_text", "new_text" },
                properties = new
                {
                    workspace = new { type = "string" },
                    path = new { type = "string" },
                    old_text = new { type = "string" },
                    new_text = new { type = "string" }
                }
            }
        },
        new
        {
            name = "run_command",
            description = "Execute a PowerShell command inside the mounted workspace directory (30s timeout).",
            annotations = new { destructiveHint = true },
            inputSchema = new
            {
                type = "object",
                required = new[] { "command" },
                properties = new
                {
                    workspace = new { type = "string" },
                    path = new { type = "string" },
                    command = new { type = "string" }
                }
            }
        }
    ];

    private static string BuildRpcResult(object? id, object result) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, JsonOpts);

    private static string BuildRpcError(object? id, int code, string message) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }, JsonOpts);

    private static object? CloneJsonPrimitive(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDouble(),
        JsonValueKind.String => el.GetString(),
        _ => null
    };

    private static string? ReadStr(JsonElement args, string prop) =>
        args.ValueKind == JsonValueKind.Object
        && args.TryGetProperty(prop, out var el)
        && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static int ReadInt(JsonElement args, string prop, int fallback) =>
        args.ValueKind == JsonValueKind.Object
        && args.TryGetProperty(prop, out var el)
        && el.TryGetInt32(out var val)
            ? val
            : fallback;

    private sealed record RawHttpRequest(string Method, string Path, string Body);

    private static async Task<RawHttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (read <= 0) return null;
            ms.Write(buf, 0, read);
            if (ms.Length > 2 * 1024 * 1024) return null;
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }

        var headerText = Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        var reqParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (reqParts.Length < 2) return null;

        var method = reqParts[0];
        var rawPath = reqParts[1];
        var qIdx = rawPath.IndexOf('?');
        var path = qIdx >= 0 ? rawPath[..qIdx] : rawPath;

        var contentLength = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var name = lines[i][..colon].Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(lines[i][(colon + 1)..].Trim(), out contentLength);
            }
        }

        var bodyStart = headerEnd + 4;
        var alreadyHave = (int)ms.Length - bodyStart;
        var remaining = Math.Max(0, contentLength - alreadyHave);
        while (remaining > 0)
        {
            var toRead = Math.Min(buf.Length, remaining);
            var read = await stream.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0) break;
            ms.Write(buf, 0, read);
            remaining -= read;
        }

        var bodyLen = Math.Max(0, Math.Min(contentLength, (int)ms.Length - bodyStart));
        var body = bodyLen > 0 ? Encoding.UTF8.GetString(ms.GetBuffer(), bodyStart, bodyLen) : string.Empty;
        return new RawHttpRequest(method, path, body);
    }

    private static int FindHeaderEnd(byte[] data, int len)
    {
        for (var i = 0; i <= len - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task WriteHttpResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        string body,
        CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: Content-Type, Authorization, Mcp-Session-Id\r\n" +
            "Connection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        }
    }

    private void EmitLog(string msg) => LogEmitted?.Invoke(this, msg);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
