using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace FtcSwitcher;

internal sealed record WebDavItem(
    string Href,
    string Name,
    bool IsDirectory,
    long Size,
    string? ETag,
    DateTime? LastModifiedUtc);

/// <summary>
/// Zero-dependency WebDAV storage provider (compatible with Jianguoyun / AList / NAS)
/// implementing <see cref="ICloudStorageProvider"/> with <c>MKCOL</c>, <c>PROPFIND</c>,
/// <c>PUT</c>, <c>GET</c>, <c>DELETE</c>, and <c>ETag</c>/<c>If-Match</c> optimistic locking.
/// </summary>
internal sealed class WebDavSyncProvider : ICloudStorageProvider
{
    private static readonly HttpMethod MethodMkcol = new("MKCOL");
    private static readonly HttpMethod MethodPropfind = new("PROPFIND");

    private static readonly byte[] PropfindBody = Encoding.UTF8.GetBytes(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<d:propfind xmlns:d=\"DAV:\"><d:prop>" +
        "<d:resourcetype/><d:getetag/><d:getcontentlength/><d:getlastmodified/>" +
        "</d:prop></d:propfind>");

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 8,
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(120) };

    private readonly string _endpointBase;
    private readonly string _rootFolder;
    private readonly AuthenticationHeaderValue? _authHeader;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, byte> _ensuredDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _dirLock = new(1, 1);

    public string ProviderName => "WebDAV";

    public WebDavSyncProvider(WebDavSyncConfig config, HttpClient? httpOverride = null)
        : this(
            config?.EndpointUrl ?? string.Empty,
            config?.Username,
            string.IsNullOrWhiteSpace(config?.ProtectedPassword) ? null : CloudSyncCrypto.UnprotectLocalString(config.ProtectedPassword),
            string.IsNullOrWhiteSpace(config?.RootFolder) ? GoogleDriveSyncProvider.DefaultRootFolderName : config.RootFolder,
            httpOverride)
    {
    }

    public WebDavSyncProvider(
        string endpointUrl,
        string? username = null,
        string? password = null,
        string rootFolder = GoogleDriveSyncProvider.DefaultRootFolderName,
        HttpClient? httpOverride = null)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl))
            throw new ArgumentException("WebDAV 服务地址不能为空。", nameof(endpointUrl));
        if (!Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("WebDAV 服务地址必须为有效的 http(s) URL。", nameof(endpointUrl));

        _endpointBase = endpointUrl.Trim().TrimEnd('/');
        _rootFolder = NormalizeRelPath(rootFolder);
        _http = httpOverride ?? SharedHttp;

        if (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username ?? string.Empty}:{password ?? string.Empty}"));
            _authHeader = new AuthenticationHeaderValue("Basic", token);
        }
    }

    public async Task<string> EnsureRootAsync(CancellationToken ct = default)
    {
        if (_ensuredDirs.ContainsKey(string.Empty))
            return string.IsNullOrEmpty(_rootFolder) ? "/" : _rootFolder;

        var rootUrl = BuildDirectoryUrl(string.Empty);
        using (var probe = await SendPropfindRawAsync(rootUrl, depth: "0", ct).ConfigureAwait(false))
        {
            if (probe.IsSuccessStatusCode || (int)probe.StatusCode == 207)
            {
                _ensuredDirs[string.Empty] = 1;
                return string.IsNullOrEmpty(_rootFolder) ? "/" : _rootFolder;
            }
            if (probe.StatusCode == HttpStatusCode.Unauthorized || probe.StatusCode == HttpStatusCode.Forbidden)
                throw new IOException($"WebDAV 认证失败（HTTP {(int)probe.StatusCode}），请检查用户名或应用密码。");
        }

        await EnsureDirectorySegmentsAsync(_rootFolder, includeRootPrefix: false, ct).ConfigureAwait(false);
        _ensuredDirs[string.Empty] = 1;
        return string.IsNullOrEmpty(_rootFolder) ? "/" : _rootFolder;
    }

    public async Task PreloadFoldersAsync(IEnumerable<string> relDirs, CancellationToken ct = default)
    {
        await EnsureRootAsync(ct).ConfigureAwait(false);
        var unique = relDirs
            .Select(NormalizeRelPath)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d.Count(c => c == '/'))
            .ThenBy(d => d, StringComparer.OrdinalIgnoreCase);

        foreach (var dir in unique)
        {
            ct.ThrowIfCancellationRequested();
            await EnsureRelativeDirectoryAsync(dir, ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<WebDavItem>> ListDirectoryAsync(string relDir = "", CancellationToken ct = default)
    {
        var normDir = NormalizeRelPath(relDir);
        var url = BuildDirectoryUrl(normDir);
        using var resp = await SendPropfindRawAsync(url, depth: "1", ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return [];
        if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 207)
            throw new IOException($"WebDAV PROPFIND 失败（HTTP {(int)resp.StatusCode}）：{normDir}");

        var xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParsePropfindResponse(xml, new Uri(url).AbsolutePath);
    }

    public async Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var res = await DownloadWithETagAsync(relPath, knownFileId, ct).ConfigureAwait(false);
        return res?.Bytes;
    }

    public async Task<RemoteDownloadResult?> DownloadWithETagAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var norm = NormalizeRelPath(relPath);
        if (string.IsNullOrEmpty(norm)) return null;

        var url = BuildFileUrl(norm);
        using var req = CreateRequest(HttpMethod.Get, url);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"WebDAV 下载 {norm} 失败（HTTP {(int)resp.StatusCode}）。");

        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var etag = GoogleDriveSyncProvider.ReadResponseETag(resp);
        return new RemoteDownloadResult(bytes, etag, norm);
    }

    public Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default) =>
        UploadWithIfMatchAsync(relPath, bytes, mimeType, expectedETag: null, existingFileId, ct);

    public async Task<RemoteFileRef> UploadWithIfMatchAsync(
        string relPath,
        byte[] bytes,
        string mimeType,
        string? expectedETag,
        string? existingFileId = null,
        CancellationToken ct = default)
    {
        var norm = NormalizeRelPath(relPath);
        if (string.IsNullOrEmpty(norm))
            throw new ArgumentException("相对路径不能为空。", nameof(relPath));

        var slash = norm.LastIndexOf('/');
        var parentDir = slash > 0 ? norm[..slash] : string.Empty;
        await EnsureRelativeDirectoryAsync(parentDir, ct).ConfigureAwait(false);

        var url = BuildFileUrl(norm);
        var effectiveMime = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType;
        bool hasIfMatch = !string.IsNullOrWhiteSpace(expectedETag);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = CreateRequest(HttpMethod.Put, url);
            if (hasIfMatch)
                req.Headers.TryAddWithoutValidation("If-Match", expectedETag!);
            req.Content = new ByteArrayContent(bytes);
            req.Content.Headers.TryAddWithoutValidation("Content-Type", effectiveMime);

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var respEtag = GoogleDriveSyncProvider.ReadResponseETag(resp);

            if (resp.StatusCode == HttpStatusCode.PreconditionFailed)
                throw new CloudSyncPreconditionFailedException(norm, expectedETag, respEtag);

            if (resp.IsSuccessStatusCode)
                return new RemoteFileRef(norm, norm, bytes.Length, DateTime.UtcNow, SkippedIdenticalRemote: false, ETag: respEtag);

            if (attempt == 0 && (resp.StatusCode == HttpStatusCode.Conflict || resp.StatusCode == HttpStatusCode.NotFound))
            {
                _ensuredDirs.Clear();
                await EnsureRelativeDirectoryAsync(parentDir, ct).ConfigureAwait(false);
                continue;
            }

            throw new IOException($"WebDAV 上传 {norm} 失败（HTTP {(int)resp.StatusCode}）。");
        }

        throw new IOException($"WebDAV 上传 {norm} 失败。");
    }

    public async Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var norm = NormalizeRelPath(relPath);
        if (string.IsNullOrEmpty(norm)) return false;

        var url = BuildFileUrl(norm);
        using var req = CreateRequest(HttpMethod.Delete, url);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NotFound;
    }

    private async Task EnsureRelativeDirectoryAsync(string normRelDir, CancellationToken ct)
    {
        if (!_ensuredDirs.ContainsKey(string.Empty))
            await EnsureRootAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(normRelDir) || _ensuredDirs.ContainsKey(normRelDir))
            return;
        await EnsureDirectorySegmentsAsync(normRelDir, includeRootPrefix: true, ct).ConfigureAwait(false);
    }

    private async Task EnsureDirectorySegmentsAsync(string path, bool includeRootPrefix, CancellationToken ct)
    {
        var norm = NormalizeRelPath(path);
        if (string.IsNullOrEmpty(norm)) return;

        await _dirLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var segments = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var built = string.Empty;
            foreach (var seg in segments)
            {
                built = string.IsNullOrEmpty(built) ? seg : $"{built}/{seg}";
                if (includeRootPrefix && _ensuredDirs.ContainsKey(built))
                    continue;

                var fullRel = includeRootPrefix && !string.IsNullOrEmpty(_rootFolder)
                    ? $"{_rootFolder}/{built}"
                    : built;
                var url = $"{_endpointBase}/{EncodePathSegments(fullRel)}/";

                using var req = CreateRequest(MethodMkcol, url);
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                bool existsOrCreated = resp.IsSuccessStatusCode
                    || resp.StatusCode == HttpStatusCode.MethodNotAllowed
                    || resp.StatusCode == HttpStatusCode.MovedPermanently
                    || resp.StatusCode == HttpStatusCode.Found;

                if (!existsOrCreated)
                {
                    if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.Conflict)
                    {
                        using var check = await SendPropfindRawAsync(url, depth: "0", ct).ConfigureAwait(false);
                        if (check.IsSuccessStatusCode || (int)check.StatusCode == 207)
                            existsOrCreated = true;
                    }
                }

                if (!existsOrCreated)
                    throw new IOException($"WebDAV 创建目录 {fullRel} 失败（HTTP {(int)resp.StatusCode}）。");

                if (includeRootPrefix)
                    _ensuredDirs[built] = 1;
            }
        }
        finally
        {
            _dirLock.Release();
        }
    }

    private async Task<HttpResponseMessage> SendPropfindRawAsync(string url, string depth, CancellationToken ct)
    {
        using var req = CreateRequest(MethodPropfind, url);
        req.Headers.TryAddWithoutValidation("Depth", depth);
        req.Content = new ByteArrayContent(PropfindBody);
        req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/xml; charset=utf-8");
        return await _http.SendAsync(req, ct).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        if (_authHeader is not null)
            req.Headers.Authorization = _authHeader;
        return req;
    }

    private string BuildFileUrl(string normRelPath)
    {
        var combined = string.IsNullOrEmpty(_rootFolder) ? normRelPath : $"{_rootFolder}/{normRelPath}";
        return $"{_endpointBase}/{EncodePathSegments(combined)}";
    }

    private string BuildDirectoryUrl(string normRelDir)
    {
        var combined = string.IsNullOrEmpty(_rootFolder)
            ? normRelDir
            : (string.IsNullOrEmpty(normRelDir) ? _rootFolder : $"{_rootFolder}/{normRelDir}");
        return string.IsNullOrEmpty(combined)
            ? $"{_endpointBase}/"
            : $"{_endpointBase}/{EncodePathSegments(combined)}/";
    }

    internal static IReadOnlyList<WebDavItem> ParsePropfindResponse(string xml, string requestedDirAbsolutePath)
    {
        var items = new List<WebDavItem>();
        if (string.IsNullOrWhiteSpace(xml)) return items;

        var reqNorm = Uri.UnescapeDataString(requestedDirAbsolutePath).TrimEnd('/');
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return items; }

        foreach (var respEl in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
        {
            var hrefRaw = respEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
            if (string.IsNullOrEmpty(hrefRaw)) continue;

            var hrefPath = Uri.TryCreate(hrefRaw, UriKind.Absolute, out var abs) ? abs.AbsolutePath : hrefRaw;
            var hrefDecoded = Uri.UnescapeDataString(hrefPath).TrimEnd('/');
            if (string.Equals(hrefDecoded, reqNorm, StringComparison.OrdinalIgnoreCase))
                continue;

            var propEl = respEl.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("prop", StringComparison.OrdinalIgnoreCase));
            bool isDir = hrefRaw.EndsWith("/", StringComparison.Ordinal);
            long size = 0;
            string? etag = null;
            DateTime? modified = null;

            if (propEl is not null)
            {
                var rt = propEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("resourcetype", StringComparison.OrdinalIgnoreCase));
                if (rt is not null && rt.Elements().Any(e => e.Name.LocalName.Equals("collection", StringComparison.OrdinalIgnoreCase)))
                    isDir = true;

                var lenStr = propEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("getcontentlength", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                long.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out size);

                var et = propEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("getetag", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                if (!string.IsNullOrEmpty(et)) etag = et;

                var lm = propEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("getlastmodified", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                if (DateTime.TryParse(lm, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                    modified = dt.ToUniversalTime();
            }

            var slash = hrefDecoded.LastIndexOf('/');
            var name = slash >= 0 ? hrefDecoded[(slash + 1)..] : hrefDecoded;
            items.Add(new WebDavItem(hrefRaw, name, isDir, size, etag, modified));
        }

        return items;
    }

    private static string EncodePathSegments(string normPath) =>
        string.Join("/", normPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    private static string NormalizeRelPath(string? relPath) =>
        (relPath ?? string.Empty).Replace('\\', '/').Trim('/');
}
