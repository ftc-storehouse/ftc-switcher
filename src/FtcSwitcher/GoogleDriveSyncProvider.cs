using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FtcSwitcher;

internal sealed record RemoteFileRef(
    string FileId,
    string RelPath,
    long Size,
    DateTime ModifiedUtc,
    bool SkippedIdenticalRemote = false,
    string? ETag = null);

internal sealed record RemoteDownloadResult(
    byte[] Bytes,
    string? ETag,
    string? FileId = null);

internal sealed class CloudSyncPreconditionFailedException : IOException
{
    public string RelPath { get; }
    public string? ExpectedETag { get; }
    public string? CurrentETag { get; }

    public CloudSyncPreconditionFailedException(string relPath, string? expectedETag, string? currentETag = null, string? message = null)
        : base(message ?? $"远端文件 {relPath} 已被其他设备修改（HTTP 412 Precondition Failed）。")
    {
        RelPath = relPath;
        ExpectedETag = expectedETag;
        CurrentETag = currentETag;
    }
}

internal interface ICloudStorageProvider
{
    string ProviderName { get; }
    Task<string> EnsureRootAsync(CancellationToken ct = default);
    Task PreloadFoldersAsync(IEnumerable<string> relDirs, CancellationToken ct = default) => Task.CompletedTask;
    Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default);
    Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default);
    Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default);

    async Task<RemoteDownloadResult?> DownloadWithETagAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var bytes = await DownloadByRelPathAsync(relPath, knownFileId, ct).ConfigureAwait(false);
        return bytes is null ? null : new RemoteDownloadResult(bytes, null, knownFileId);
    }

    Task<RemoteFileRef> UploadWithIfMatchAsync(
        string relPath,
        byte[] bytes,
        string mimeType,
        string? expectedETag,
        string? existingFileId = null,
        CancellationToken ct = default) =>
        UploadByRelPathAsync(relPath, bytes, mimeType, existingFileId, ct);
}

/// <summary>
/// Zero-dependency Google Drive REST API v3 storage provider scoped strictly to
/// <c>FTC-Switcher-Sync/</c> under <c>https://www.googleapis.com/auth/drive.file</c>.
/// Features thread-safe batch folder pre-indexing (eliminating N per-file search round-trips),
/// MD5 checksum fast-skip (preventing duplicate uploads after interrupted runs),
/// single-request <c>multipart/related</c> uploads, proxy inheritance, and soft-delete (trash).
/// </summary>
internal sealed class GoogleDriveSyncProvider : ICloudStorageProvider
{
    public const string DefaultRootFolderName = "FTC-Switcher-Sync";
    private const string DriveApiBase = "https://www.googleapis.com/drive/v3";
    private const string DriveUploadBase = "https://www.googleapis.com/upload/drive/v3";
    private const string FolderMimeType = "application/vnd.google-apps.folder";

    private sealed record IndexedDriveChild(string Id, string Name, bool IsFolder, string? Md5Checksum, long Size, DateTime ModifiedUtc);

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 12,
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(120) };

    private readonly Func<CancellationToken, Task<(string? AccessToken, string? Error)>> _tokenProvider;
    private readonly string? _appDataOverride;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, string> _folderIdCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _fileIdCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, IndexedDriveChild>> _folderChildrenIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _rootLock = new(1, 1);
    private readonly SemaphoreSlim _folderCreateLock = new(1, 1);
    private readonly SemaphoreSlim _tokenCacheLock = new(1, 1);
    private string? _rootFolderId;
    private string? _cachedToken;
    private DateTime _cachedTokenUntilUtc = DateTime.MinValue;

    public string ProviderName => "Google Drive";

    public GoogleDriveSyncProvider(
        string? appDataOverride = null,
        HttpClient? httpOverride = null,
        Func<CancellationToken, Task<(string? AccessToken, string? Error)>>? tokenProviderOverride = null)
    {
        _appDataOverride = appDataOverride;
        _http = httpOverride ?? SharedHttp;
        _tokenProvider = tokenProviderOverride ?? (ct => GoogleCloudAuthService.GetValidAccessTokenAsync(ct, _appDataOverride, _http));
    }

    public async Task<string> EnsureRootAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_rootFolderId))
            return _rootFolderId;

        await _rootLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(_rootFolderId))
                return _rootFolderId;

            var account = GoogleCloudAuthService.LoadAccount(_appDataOverride);
            if (!string.IsNullOrWhiteSpace(account?.DriveRootFolderId))
            {
                var verify = await SendDriveRequestAsync(HttpMethod.Get, $"{DriveApiBase}/files/{Uri.EscapeDataString(account.DriveRootFolderId)}?fields=id,trashed", null, ct).ConfigureAwait(false);
                if (verify.Ok && !string.IsNullOrWhiteSpace(verify.Body))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(verify.Body);
                        if (JsonRead.Bool(doc.RootElement, "trashed") != true)
                        {
                            _rootFolderId = account.DriveRootFolderId;
                            _folderIdCache[""] = _rootFolderId;
                            return _rootFolderId;
                        }
                    }
                    catch { }
                }
            }

            var existingId = await FindChildByNameAsync(parentId: null, DefaultRootFolderName, isFolder: true, ct).ConfigureAwait(false);
            _rootFolderId = !string.IsNullOrWhiteSpace(existingId)
                ? existingId
                : await CreateFolderAsync(parentId: null, DefaultRootFolderName, ct).ConfigureAwait(false);

            _folderIdCache[""] = _rootFolderId;
            if (account is not null && !string.Equals(account.DriveRootFolderId, _rootFolderId, StringComparison.Ordinal))
            {
                account.DriveRootFolderId = _rootFolderId;
                GoogleCloudAuthService.SaveAccount(account, _appDataOverride);
            }
            return _rootFolderId;
        }
        finally
        {
            _rootLock.Release();
        }
    }

    /// <summary>
    /// Pre-creates needed subdirectories and batch-lists all existing children (including MD5 checksums)
    /// in a handful of Drive API requests instead of issuing N per-file search queries.
    /// </summary>
    public async Task PreloadFoldersAsync(IEnumerable<string> relDirs, CancellationToken ct = default)
    {
        var rootId = await EnsureRootAsync(ct).ConfigureAwait(false);
        await EnsureFolderChildrenIndexedAsync(rootId, ct).ConfigureAwait(false);

        var uniqueDirs = relDirs
            .Select(NormalizeRelPath)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d.Count(c => c == '/'))
            .ThenBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var dir in uniqueDirs)
        {
            ct.ThrowIfCancellationRequested();
            var folderId = await EnsureFolderPathAsync(dir, ct).ConfigureAwait(false);
            await EnsureFolderChildrenIndexedAsync(folderId, ct).ConfigureAwait(false);
        }
    }

    public async Task<byte[]?> DownloadByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var res = await DownloadWithETagAsync(relPath, knownFileId, ct).ConfigureAwait(false);
        return res?.Bytes;
    }

    public async Task<RemoteDownloadResult?> DownloadWithETagAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var norm = NormalizeRelPath(relPath);
        var fileId = !string.IsNullOrWhiteSpace(knownFileId)
            ? knownFileId
            : await ResolveExistingFileIdAsync(norm, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(fileId))
            return null;

        var (ok, bytes, status, err, etag) = await SendDriveBinaryGetAsync($"{DriveApiBase}/files/{Uri.EscapeDataString(fileId)}?alt=media", ct).ConfigureAwait(false);
        if (ok && bytes is not null)
        {
            _fileIdCache[norm] = fileId;
            return new RemoteDownloadResult(bytes, etag, fileId);
        }

        if (status == HttpStatusCode.NotFound && !string.IsNullOrWhiteSpace(knownFileId))
        {
            _fileIdCache.TryRemove(norm, out _);
            var resolved = await ResolveExistingFileIdAsync(norm, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(resolved)) return null;
            var retry = await SendDriveBinaryGetAsync($"{DriveApiBase}/files/{Uri.EscapeDataString(resolved)}?alt=media", ct).ConfigureAwait(false);
            if (retry.Ok && retry.Bytes is not null)
            {
                _fileIdCache[norm] = resolved;
                return new RemoteDownloadResult(retry.Bytes, retry.ETag, resolved);
            }
            throw new IOException($"从 Google Drive 下载 {norm} 失败：{retry.Error}");
        }

        if (status == HttpStatusCode.NotFound) return null;
        throw new IOException($"从 Google Drive 下载 {norm} 失败：{err}");
    }

    public Task<RemoteFileRef> UploadByRelPathAsync(string relPath, byte[] bytes, string mimeType, string? existingFileId = null, CancellationToken ct = default) =>
        UploadCoreAsync(relPath, bytes, mimeType, expectedETag: null, existingFileId, ct);

    public Task<RemoteFileRef> UploadWithIfMatchAsync(
        string relPath,
        byte[] bytes,
        string mimeType,
        string? expectedETag,
        string? existingFileId = null,
        CancellationToken ct = default) =>
        UploadCoreAsync(relPath, bytes, mimeType, expectedETag, existingFileId, ct);

    private async Task<RemoteFileRef> UploadCoreAsync(
        string relPath,
        byte[] bytes,
        string mimeType,
        string? expectedETag,
        string? existingFileId,
        CancellationToken ct)
    {
        var norm = NormalizeRelPath(relPath);
        var (parentRelDir, fileName) = SplitParentAndName(norm);
        var parentFolderId = await EnsureFolderPathAsync(parentRelDir, ct).ConfigureAwait(false);
        var children = await EnsureFolderChildrenIndexedAsync(parentFolderId, ct).ConfigureAwait(false);

        var localMd5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        string? targetFileId = !string.IsNullOrWhiteSpace(existingFileId) ? existingFileId : null;
        bool hasIfMatch = !string.IsNullOrWhiteSpace(expectedETag);

        if (children.TryGetValue(fileName, out var indexedChild) && !indexedChild.IsFolder)
        {
            // Fast-skip: if Google Drive already holds the exact same file bytes (e.g. from an interrupted run),
            // adopt its FileId immediately with ZERO network upload (skipped when If-Match concurrency check is requested).
            if (!hasIfMatch
                && !string.IsNullOrWhiteSpace(indexedChild.Md5Checksum)
                && string.Equals(indexedChild.Md5Checksum, localMd5, StringComparison.OrdinalIgnoreCase))
            {
                _fileIdCache[norm] = indexedChild.Id;
                return new RemoteFileRef(indexedChild.Id, norm, bytes.Length, indexedChild.ModifiedUtc, SkippedIdenticalRemote: true);
            }
            targetFileId ??= indexedChild.Id;
        }

        if (hasIfMatch && string.IsNullOrWhiteSpace(targetFileId))
            throw new CloudSyncPreconditionFailedException(norm, expectedETag, null, $"远端文件 {norm} 不存在或已被删除，无法满足 If-Match 条件。");

        var effectiveMime = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType;
        var metadata = new JsonObject { ["name"] = fileName, ["mimeType"] = effectiveMime };
        if (string.IsNullOrWhiteSpace(targetFileId))
            metadata["parents"] = new JsonArray { parentFolderId };

        var boundary = "ftc_sync_" + Guid.NewGuid().ToString("N");
        var multipartBytes = BuildMultipartRelatedPayload(boundary, metadata.ToJsonString(JsonRead.Compact), effectiveMime, bytes);

        var method = string.IsNullOrWhiteSpace(targetFileId) ? HttpMethod.Post : HttpMethod.Patch;
        var url = string.IsNullOrWhiteSpace(targetFileId)
            ? $"{DriveUploadBase}/files?uploadType=multipart&fields=id,name,size,modifiedTime,md5Checksum"
            : $"{DriveUploadBase}/files/{Uri.EscapeDataString(targetFileId)}?uploadType=multipart&fields=id,name,size,modifiedTime,md5Checksum";

        var res = await SendDriveRawAsync(method, url, multipartBytes, $"multipart/related; boundary={boundary}", ct, hasIfMatch ? expectedETag : null).ConfigureAwait(false);
        if (hasIfMatch && res.Status == HttpStatusCode.PreconditionFailed)
            throw new CloudSyncPreconditionFailedException(norm, expectedETag, res.ETag);

        if (!res.Ok && res.Status == HttpStatusCode.NotFound && !string.IsNullOrWhiteSpace(targetFileId) && !hasIfMatch)
        {
            metadata["parents"] = new JsonArray { parentFolderId };
            multipartBytes = BuildMultipartRelatedPayload(boundary, metadata.ToJsonString(JsonRead.Compact), effectiveMime, bytes);
            res = await SendDriveRawAsync(
                HttpMethod.Post,
                $"{DriveUploadBase}/files?uploadType=multipart&fields=id,name,size,modifiedTime,md5Checksum",
                multipartBytes,
                $"multipart/related; boundary={boundary}",
                ct).ConfigureAwait(false);
        }

        if (!res.Ok || string.IsNullOrWhiteSpace(res.Body))
            throw new IOException($"上传 {norm} 至 Google Drive 失败：{res.Error}");

        using var doc = JsonDocument.Parse(res.Body);
        var id = JsonRead.Str(doc.RootElement, "id") ?? targetFileId ?? string.Empty;
        var modStr = JsonRead.Str(doc.RootElement, "modifiedTime");
        var remoteMd5 = JsonRead.Str(doc.RootElement, "md5Checksum") ?? localMd5;
        var modUtc = DateTime.TryParse(modStr, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime()
            : DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(id))
        {
            _fileIdCache[norm] = id;
            children[fileName] = new IndexedDriveChild(id, fileName, IsFolder: false, remoteMd5, bytes.Length, modUtc);
        }
        return new RemoteFileRef(id, norm, bytes.Length, modUtc, SkippedIdenticalRemote: false, ETag: res.ETag);
    }

    public async Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var norm = NormalizeRelPath(relPath);
        var fileId = !string.IsNullOrWhiteSpace(knownFileId)
            ? knownFileId
            : await ResolveExistingFileIdAsync(norm, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(fileId)) return false;

        var body = new JsonObject { ["trashed"] = true }.ToJsonString(JsonRead.Compact);
        var res = await SendDriveRequestAsync(HttpMethod.Patch, $"{DriveApiBase}/files/{Uri.EscapeDataString(fileId)}", body, ct).ConfigureAwait(false);
        _fileIdCache.TryRemove(norm, out _);
        var (parentRelDir, fileName) = SplitParentAndName(norm);
        if (_folderIdCache.TryGetValue(parentRelDir, out var pId) && _folderChildrenIndex.TryGetValue(pId, out var ch))
            ch.TryRemove(fileName, out _);
        return res.Ok || res.Status == HttpStatusCode.NotFound;
    }

    private async Task<string> EnsureFolderPathAsync(string relDir, CancellationToken ct)
    {
        var rootId = await EnsureRootAsync(ct).ConfigureAwait(false);
        var normDir = NormalizeRelPath(relDir);
        if (string.IsNullOrWhiteSpace(normDir)) return rootId;
        if (_folderIdCache.TryGetValue(normDir, out var cached)) return cached;

        await _folderCreateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_folderIdCache.TryGetValue(normDir, out cached)) return cached;

            var segments = normDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var currentParentId = rootId;
            var builtPath = string.Empty;

            foreach (var seg in segments)
            {
                builtPath = string.IsNullOrEmpty(builtPath) ? seg : $"{builtPath}/{seg}";
                if (_folderIdCache.TryGetValue(builtPath, out var segId))
                {
                    currentParentId = segId;
                    continue;
                }

                string? found = null;
                if (_folderChildrenIndex.TryGetValue(currentParentId, out var indexed)
                    && indexed.TryGetValue(seg, out var child) && child.IsFolder)
                {
                    found = child.Id;
                }
                else
                {
                    found = await FindChildByNameAsync(currentParentId, seg, isFolder: true, ct).ConfigureAwait(false);
                }

                var nextId = !string.IsNullOrWhiteSpace(found)
                    ? found
                    : await CreateFolderAsync(currentParentId, seg, ct).ConfigureAwait(false);

                _folderIdCache[builtPath] = nextId;
                if (_folderChildrenIndex.TryGetValue(currentParentId, out var parentIdx))
                    parentIdx[seg] = new IndexedDriveChild(nextId, seg, IsFolder: true, null, 0, DateTime.UtcNow);
                currentParentId = nextId;
            }

            return currentParentId;
        }
        finally
        {
            _folderCreateLock.Release();
        }
    }

    private async Task<ConcurrentDictionary<string, IndexedDriveChild>> EnsureFolderChildrenIndexedAsync(string folderId, CancellationToken ct)
    {
        if (_folderChildrenIndex.TryGetValue(folderId, out var existing))
            return existing;

        var map = new ConcurrentDictionary<string, IndexedDriveChild>(StringComparer.OrdinalIgnoreCase);
        string? pageToken = null;
        do
        {
            var q = $"'{folderId}' in parents and trashed = false";
            var url = $"{DriveApiBase}/files?q={Uri.EscapeDataString(q)}&fields=nextPageToken,files(id,name,mimeType,md5Checksum,size,modifiedTime)&orderBy=modifiedTime%20desc&pageSize=1000";
            if (!string.IsNullOrWhiteSpace(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            var res = await SendDriveRequestAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);
            if (!res.Ok || string.IsNullOrWhiteSpace(res.Body))
                break;

            try
            {
                using var doc = JsonDocument.Parse(res.Body);
                pageToken = JsonRead.Str(doc.RootElement, "nextPageToken");
                if (doc.RootElement.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var id = JsonRead.Str(item, "id");
                        var name = JsonRead.Str(item, "name");
                        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
                        var mime = JsonRead.Str(item, "mimeType");
                        var isFolder = string.Equals(mime, FolderMimeType, StringComparison.OrdinalIgnoreCase);
                        var md5 = JsonRead.Str(item, "md5Checksum");
                        var sizeStr = JsonRead.Str(item, "size");
                        long.TryParse(sizeStr, out var size);
                        var modStr = JsonRead.Str(item, "modifiedTime");
                        var modUtc = DateTime.TryParse(modStr, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                            ? parsed.ToUniversalTime()
                            : DateTime.UtcNow;

                        // Ordered by modifiedTime desc: keep newest entry as canonical (ignores older duplicates if any)
                        map.TryAdd(name, new IndexedDriveChild(id, name, isFolder, md5, size, modUtc));
                    }
                }
            }
            catch
            {
                break;
            }
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        return _folderChildrenIndex.GetOrAdd(folderId, map);
    }

    private async Task<string?> ResolveExistingFileIdAsync(string normRelPath, CancellationToken ct)
    {
        if (_fileIdCache.TryGetValue(normRelPath, out var cached))
            return cached;

        var rootId = await EnsureRootAsync(ct).ConfigureAwait(false);
        var (parentRelDir, fileName) = SplitParentAndName(normRelPath);

        string currentParentId = rootId;
        if (!string.IsNullOrWhiteSpace(parentRelDir))
        {
            var built = string.Empty;
            foreach (var seg in parentRelDir.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                built = string.IsNullOrEmpty(built) ? seg : $"{built}/{seg}";
                if (_folderIdCache.TryGetValue(built, out var cid))
                {
                    currentParentId = cid;
                    continue;
                }
                var parentChildren = await EnsureFolderChildrenIndexedAsync(currentParentId, ct).ConfigureAwait(false);
                if (parentChildren.TryGetValue(seg, out var sub) && sub.IsFolder)
                {
                    _folderIdCache[built] = sub.Id;
                    currentParentId = sub.Id;
                    continue;
                }
                return null;
            }
        }

        var children = await EnsureFolderChildrenIndexedAsync(currentParentId, ct).ConfigureAwait(false);
        if (children.TryGetValue(fileName, out var found) && !found.IsFolder)
        {
            _fileIdCache[normRelPath] = found.Id;
            return found.Id;
        }
        return null;
    }

    private async Task<string?> FindChildByNameAsync(string? parentId, string name, bool isFolder, CancellationToken ct)
    {
        var escaped = name.Replace("\\", "\\\\").Replace("'", "\\'");
        var mimeFilter = isFolder ? $"mimeType = '{FolderMimeType}'" : $"mimeType != '{FolderMimeType}'";
        var parentFilter = string.IsNullOrWhiteSpace(parentId) ? "'root' in parents" : $"'{parentId}' in parents";
        var q = $"{parentFilter} and name = '{escaped}' and {mimeFilter} and trashed = false";
        var url = $"{DriveApiBase}/files?q={Uri.EscapeDataString(q)}&fields=files(id,name,modifiedTime)&orderBy=modifiedTime%20desc&pageSize=5";

        var res = await SendDriveRequestAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrWhiteSpace(res.Body)) return null;

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            if (doc.RootElement.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var id = JsonRead.Str(item, "id");
                    if (!string.IsNullOrWhiteSpace(id)) return id;
                }
            }
        }
        catch { }
        return null;
    }

    private async Task<string> CreateFolderAsync(string? parentId, string name, CancellationToken ct)
    {
        var meta = new JsonObject
        {
            ["name"] = name,
            ["mimeType"] = FolderMimeType
        };
        if (!string.IsNullOrWhiteSpace(parentId))
            meta["parents"] = new JsonArray { parentId };

        var res = await SendDriveRequestAsync(HttpMethod.Post, $"{DriveApiBase}/files?fields=id", meta.ToJsonString(JsonRead.Compact), ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrWhiteSpace(res.Body))
            throw new IOException($"在 Google Drive 创建目录 {name} 失败：{res.Error}");

        using var doc = JsonDocument.Parse(res.Body);
        var id = JsonRead.Str(doc.RootElement, "id");
        if (string.IsNullOrWhiteSpace(id))
            throw new IOException($"Google Drive 创建目录 {name} 未返回有效 ID。");
        return id;
    }

    private async Task<(string? AccessToken, string? Error)> GetCachedTokenAsync(CancellationToken ct, bool forceRefresh = false)
    {
        if (!forceRefresh && !string.IsNullOrWhiteSpace(_cachedToken) && DateTime.UtcNow < _cachedTokenUntilUtc)
            return (_cachedToken, null);

        await _tokenCacheLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && !string.IsNullOrWhiteSpace(_cachedToken) && DateTime.UtcNow < _cachedTokenUntilUtc)
                return (_cachedToken, null);

            var (tok, err) = await _tokenProvider(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(tok))
            {
                _cachedToken = tok;
                _cachedTokenUntilUtc = DateTime.UtcNow.AddMinutes(5);
            }
            return (tok, err);
        }
        finally
        {
            _tokenCacheLock.Release();
        }
    }

    private static byte[] BuildMultipartRelatedPayload(string boundary, string metadataJson, string contentMime, byte[] contentBytes)
    {
        using var ms = new MemoryStream(contentBytes.Length + metadataJson.Length + 256);
        void WriteAscii(string s) { var b = Encoding.UTF8.GetBytes(s); ms.Write(b, 0, b.Length); }

        WriteAscii($"--{boundary}\r\n");
        WriteAscii("Content-Type: application/json; charset=UTF-8\r\n\r\n");
        WriteAscii(metadataJson);
        WriteAscii($"\r\n--{boundary}\r\n");
        WriteAscii($"Content-Type: {contentMime}\r\n\r\n");
        ms.Write(contentBytes, 0, contentBytes.Length);
        WriteAscii($"\r\n--{boundary}--\r\n");
        return ms.ToArray();
    }

    private async Task<(bool Ok, string? Body, HttpStatusCode Status, string Error)> SendDriveRequestAsync(
        HttpMethod method, string url, string? jsonBody, CancellationToken ct)
    {
        var bytes = jsonBody is null ? null : Encoding.UTF8.GetBytes(jsonBody);
        var res = await SendDriveRawAsync(method, url, bytes, "application/json; charset=UTF-8", ct).ConfigureAwait(false);
        return (res.Ok, res.Body, res.Status, res.Error);
    }

    private async Task<(bool Ok, string? Body, HttpStatusCode Status, string Error, string? ETag)> SendDriveRawAsync(
        HttpMethod method, string url, byte[]? contentBytes, string contentType, CancellationToken ct, string? ifMatch = null)
    {
        var (token, tokErr) = await GetCachedTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            return (false, null, HttpStatusCode.Unauthorized, tokErr ?? "缺少 Google 访问令牌。", null);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (!string.IsNullOrWhiteSpace(ifMatch))
                req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            if (contentBytes is not null)
            {
                req.Content = new ByteArrayContent(contentBytes);
                req.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            try
            {
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var etag = ReadResponseETag(resp);
                if (resp.IsSuccessStatusCode)
                    return (true, body, resp.StatusCode, string.Empty, etag);

                if (resp.StatusCode == HttpStatusCode.PreconditionFailed)
                    return (false, body, resp.StatusCode, ExtractDriveError(resp.StatusCode, body), etag);

                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    var refreshed = await GetCachedTokenAsync(ct, forceRefresh: true).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(refreshed.AccessToken))
                    {
                        token = refreshed.AccessToken;
                        continue;
                    }
                }

                if (((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500) && attempt < 2)
                {
                    await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
                    continue;
                }

                return (false, body, resp.StatusCode, ExtractDriveError(resp.StatusCode, body), etag);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                // Do not waste another 120s retrying a full HTTP timeout
                return (false, null, 0, ex.Message, null);
            }
            catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested)
            {
                await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
                if (attempt == 1) return (false, null, 0, ex.Message, null);
            }
            catch (Exception ex)
            {
                return (false, null, 0, ex.Message, null);
            }
        }
        return (false, null, 0, "Google Drive 请求失败。", null);
    }

    private async Task<(bool Ok, byte[]? Bytes, HttpStatusCode Status, string Error, string? ETag)> SendDriveBinaryGetAsync(string url, CancellationToken ct)
    {
        var (token, tokErr) = await GetCachedTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            return (false, null, HttpStatusCode.Unauthorized, tokErr ?? "缺少 Google 访问令牌。", null);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                var etag = ReadResponseETag(resp);
                if (resp.IsSuccessStatusCode)
                    return (true, await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), resp.StatusCode, string.Empty, etag);

                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    var refreshed = await GetCachedTokenAsync(ct, forceRefresh: true).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(refreshed.AccessToken))
                    {
                        token = refreshed.AccessToken;
                        continue;
                    }
                }

                var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500) && attempt < 2)
                {
                    await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
                    continue;
                }
                return (false, null, resp.StatusCode, ExtractDriveError(resp.StatusCode, errBody), etag);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                return (false, null, 0, ex.Message, null);
            }
            catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested)
            {
                await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
                if (attempt == 1) return (false, null, 0, ex.Message, null);
            }
            catch (Exception ex)
            {
                return (false, null, 0, ex.Message, null);
            }
        }
        return (false, null, 0, "Google Drive 下载失败。", null);
    }

    internal static string? ReadResponseETag(HttpResponseMessage resp)
    {
        if (resp.Headers.ETag is not null)
            return resp.Headers.ETag.ToString();
        if (resp.Headers.TryGetValues("ETag", out var vals))
        {
            var first = vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            if (!string.IsNullOrWhiteSpace(first)) return first.Trim();
        }
        return null;
    }

    private static string ExtractDriveError(HttpStatusCode status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var errObj) && errObj.ValueKind == JsonValueKind.Object)
            {
                var msg = JsonRead.Str(errObj, "message");
                if (!string.IsNullOrWhiteSpace(msg)) return $"HTTP {(int)status}: {msg}";
            }
        }
        catch { }
        return $"HTTP {(int)status}";
    }

    private static string NormalizeRelPath(string relPath) =>
        (relPath ?? string.Empty).Replace('\\', '/').Trim('/');

    private static (string ParentDir, string Name) SplitParentAndName(string normRelPath)
    {
        var idx = normRelPath.LastIndexOf('/');
        return idx < 0 ? (string.Empty, normRelPath) : (normRelPath[..idx], normRelPath[(idx + 1)..]);
    }
}
