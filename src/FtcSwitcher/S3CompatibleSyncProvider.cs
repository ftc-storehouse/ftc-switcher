using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace FtcSwitcher;

internal sealed record S3ObjectSummary(string Key, long Size, string? ETag, DateTime? LastModifiedUtc);

/// <summary>
/// Zero-dependency S3-compatible storage provider (Cloudflare R2 / MinIO / AWS S3)
/// using pure C# AWS Signature Version 4 (<c>AWS4-HMAC-SHA256</c>) signing and
/// <c>ETag</c>/<c>If-Match</c> optimistic concurrency.
/// </summary>
internal sealed class S3CompatibleSyncProvider : ICloudStorageProvider
{
    private const string ServiceName = "s3";
    private const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 12,
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(120) };

    private readonly Uri _endpointUri;
    private readonly string _bucket;
    private readonly string _accessKeyId;
    private readonly string _secretAccessKey;
    private readonly string _region;
    private readonly string _prefix;
    private readonly bool _forcePathStyle;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _utcNow;

    public string ProviderName => "S3 / R2";

    public S3CompatibleSyncProvider(S3CompatibleSyncConfig config, HttpClient? httpOverride = null, Func<DateTimeOffset>? utcNowOverride = null)
        : this(
            config?.EndpointUrl ?? string.Empty,
            config?.Bucket ?? string.Empty,
            config?.AccessKeyId ?? string.Empty,
            string.IsNullOrWhiteSpace(config?.ProtectedSecretAccessKey) ? string.Empty : CloudSyncCrypto.UnprotectLocalString(config.ProtectedSecretAccessKey),
            string.IsNullOrWhiteSpace(config?.Region) ? "auto" : config.Region,
            config?.Prefix ?? GoogleDriveSyncProvider.DefaultRootFolderName,
            config?.ForcePathStyle ?? true,
            httpOverride,
            utcNowOverride)
    {
    }

    public S3CompatibleSyncProvider(
        string endpointUrl,
        string bucket,
        string accessKeyId,
        string secretAccessKey,
        string region = "auto",
        string prefix = GoogleDriveSyncProvider.DefaultRootFolderName,
        bool forcePathStyle = true,
        HttpClient? httpOverride = null,
        Func<DateTimeOffset>? utcNowOverride = null)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl))
            throw new ArgumentException("S3 Endpoint 地址不能为空。", nameof(endpointUrl));
        if (!Uri.TryCreate(endpointUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("S3 Endpoint 必须为有效的 http(s) URL。", nameof(endpointUrl));
        if (string.IsNullOrWhiteSpace(bucket))
            throw new ArgumentException("S3 Bucket 名称不能为空。", nameof(bucket));
        if (string.IsNullOrWhiteSpace(accessKeyId) || string.IsNullOrWhiteSpace(secretAccessKey))
            throw new ArgumentException("S3 Access Key ID 与 Secret Access Key 不能为空。", nameof(accessKeyId));

        _endpointUri = uri;
        _bucket = bucket.Trim().Trim('/');
        _accessKeyId = accessKeyId.Trim();
        _secretAccessKey = secretAccessKey.Trim();
        _region = string.IsNullOrWhiteSpace(region) ? "auto" : region.Trim();
        _prefix = NormalizeRelPath(prefix);
        _forcePathStyle = forcePathStyle;
        _http = httpOverride ?? SharedHttp;
        _utcNow = utcNowOverride ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<string> EnsureRootAsync(CancellationToken ct = default)
    {
        var url = BuildBucketUrl(query: null);
        using var req = new HttpRequestMessage(HttpMethod.Head, url);
        SignRequest(req, _accessKeyId, _secretAccessKey, _region, ServiceName, payloadBytes: null, _utcNow());

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"无法访问 S3 存储桶 {_bucket}（HTTP {(int)resp.StatusCode}），请检查 Endpoint、Bucket 与凭据。");

        return string.IsNullOrEmpty(_prefix) ? $"s3://{_bucket}" : $"s3://{_bucket}/{_prefix}";
    }

    public async Task<IReadOnlyList<S3ObjectSummary>> ListObjectsAsync(string? subPrefix = null, int maxKeys = 1000, CancellationToken ct = default)
    {
        var fullPrefix = CombineKey(subPrefix ?? string.Empty);
        var queryParts = new List<string> { "list-type=2", $"max-keys={Math.Clamp(maxKeys, 1, 1000)}" };
        if (!string.IsNullOrEmpty(fullPrefix))
            queryParts.Add($"prefix={AwsUriEncode(fullPrefix, encodeSlash: true)}");

        var url = BuildBucketUrl(string.Join("&", queryParts));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        SignRequest(req, _accessKeyId, _secretAccessKey, _region, ServiceName, payloadBytes: null, _utcNow());

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"S3 列举对象失败（HTTP {(int)resp.StatusCode}）。");

        var xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseListObjectsV2(xml);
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

        var key = CombineKey(norm);
        var url = BuildObjectUrl(key);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        SignRequest(req, _accessKeyId, _secretAccessKey, _region, ServiceName, payloadBytes: null, _utcNow());

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"S3 下载 {norm} 失败（HTTP {(int)resp.StatusCode}）。");

        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var etag = GoogleDriveSyncProvider.ReadResponseETag(resp);
        return new RemoteDownloadResult(bytes, etag, key);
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

        var key = CombineKey(norm);
        var url = BuildObjectUrl(key);
        var effectiveMime = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType;
        bool hasIfMatch = !string.IsNullOrWhiteSpace(expectedETag);

        using var req = new HttpRequestMessage(HttpMethod.Put, url);
        req.Content = new ByteArrayContent(bytes);
        req.Content.Headers.TryAddWithoutValidation("Content-Type", effectiveMime);
        if (hasIfMatch)
            req.Headers.TryAddWithoutValidation("If-Match", expectedETag!);

        SignRequest(req, _accessKeyId, _secretAccessKey, _region, ServiceName, bytes, _utcNow());

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var respEtag = GoogleDriveSyncProvider.ReadResponseETag(resp);

        if (hasIfMatch && (resp.StatusCode == HttpStatusCode.PreconditionFailed || resp.StatusCode == HttpStatusCode.Conflict))
            throw new CloudSyncPreconditionFailedException(norm, expectedETag, respEtag);

        if (!resp.IsSuccessStatusCode)
            throw new IOException($"S3 上传 {norm} 失败（HTTP {(int)resp.StatusCode}）。");

        return new RemoteFileRef(key, norm, bytes.Length, DateTime.UtcNow, SkippedIdenticalRemote: false, ETag: respEtag);
    }

    public async Task<bool> DeleteByRelPathAsync(string relPath, string? knownFileId = null, CancellationToken ct = default)
    {
        var norm = NormalizeRelPath(relPath);
        if (string.IsNullOrEmpty(norm)) return false;

        var key = CombineKey(norm);
        var url = BuildObjectUrl(key);
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        SignRequest(req, _accessKeyId, _secretAccessKey, _region, ServiceName, payloadBytes: null, _utcNow());

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NotFound;
    }

    internal static string SignRequest(
        HttpRequestMessage req,
        string accessKeyId,
        string secretAccessKey,
        string region,
        string service,
        byte[]? payloadBytes,
        DateTimeOffset timestampUtc)
    {
        var uri = req.RequestUri ?? throw new InvalidOperationException("请求缺少 RequestUri。");
        var utc = timestampUtc.ToUniversalTime();
        var amzDate = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = payloadBytes is { Length: > 0 }
            ? Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant()
            : EmptyPayloadHash;

        var host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        req.Headers.Host = host;
        req.Headers.Remove("x-amz-date");
        req.Headers.Remove("x-amz-content-sha256");
        req.Headers.Remove("Authorization");
        req.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);

        var headersToSign = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host,
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = amzDate
        };

        void CaptureHeader(string name, IEnumerable<string> values)
        {
            var lower = name.Trim().ToLowerInvariant();
            if (lower == "host" || lower == "x-amz-date" || lower == "x-amz-content-sha256" || lower == "authorization")
                return;
            if (lower.StartsWith("x-amz-", StringComparison.Ordinal)
                || lower == "content-type"
                || lower == "content-md5"
                || lower == "if-match"
                || lower == "if-none-match")
            {
                headersToSign[lower] = string.Join(",", values.Select(NormalizeHeaderValue));
            }
        }

        foreach (var h in req.Headers) CaptureHeader(h.Key, h.Value);
        if (req.Content is not null)
        {
            foreach (var h in req.Content.Headers) CaptureHeader(h.Key, h.Value);
        }

        var canonicalHeaders = new StringBuilder();
        foreach (var kv in headersToSign)
            canonicalHeaders.Append(kv.Key).Append(':').Append(kv.Value).Append('\n');
        var signedHeaders = string.Join(";", headersToSign.Keys);

        var canonicalUri = BuildCanonicalUri(uri.AbsolutePath);
        var canonicalQuery = BuildCanonicalQueryString(uri.Query);
        var canonicalRequest = $"{req.Method.Method.ToUpperInvariant()}\n{canonicalUri}\n{canonicalQuery}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var canonicalRequestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))).ToLowerInvariant();

        var credentialScope = $"{dateStamp}/{region}/{service}/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{credentialScope}\n{canonicalRequestHash}";

        var signingKey = DeriveSigningKey(secretAccessKey, dateStamp, region, service);
        string signature;
        try
        {
            signature = Convert.ToHexString(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signingKey);
        }

        var authValue = $"AWS4-HMAC-SHA256 Credential={accessKeyId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";
        req.Headers.TryAddWithoutValidation("Authorization", authValue);
        return signature;
    }

    private static byte[] DeriveSigningKey(string secretAccessKey, string dateStamp, string region, string service)
    {
        var kSecret = Encoding.UTF8.GetBytes("AWS4" + secretAccessKey);
        byte[]? kDate = null;
        byte[]? kRegion = null;
        byte[]? kService = null;
        try
        {
            kDate = HMACSHA256.HashData(kSecret, Encoding.UTF8.GetBytes(dateStamp));
            kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(region));
            kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes(service));
            return HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kSecret);
            if (kDate is not null) CryptographicOperations.ZeroMemory(kDate);
            if (kRegion is not null) CryptographicOperations.ZeroMemory(kRegion);
            if (kService is not null) CryptographicOperations.ZeroMemory(kService);
        }
    }

    internal static string BuildCanonicalUri(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath) || absolutePath == "/")
            return "/";

        var segments = absolutePath.Split('/');
        for (int i = 0; i < segments.Length; i++)
            segments[i] = AwsUriEncode(Uri.UnescapeDataString(segments[i]), encodeSlash: true);
        return string.Join("/", segments);
    }

    internal static string BuildCanonicalQueryString(string? query)
    {
        if (string.IsNullOrEmpty(query) || query == "?")
            return string.Empty;

        var trimmed = query.StartsWith("?", StringComparison.Ordinal) ? query[1..] : query;
        var pairs = new List<(string Key, string Value)>();
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var rawK = eq >= 0 ? part[..eq] : part;
            var rawV = eq >= 0 ? part[(eq + 1)..] : string.Empty;
            pairs.Add((
                AwsUriEncode(Uri.UnescapeDataString(rawK.Replace('+', ' ')), encodeSlash: true),
                AwsUriEncode(Uri.UnescapeDataString(rawV.Replace('+', ' ')), encodeSlash: true)));
        }

        pairs.Sort((a, b) =>
        {
            var cmp = string.CompareOrdinal(a.Key, b.Key);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Value, b.Value);
        });
        return string.Join("&", pairs.Select(p => $"{p.Key}={p.Value}"));
    }

    internal static string AwsUriEncode(string input, bool encodeSlash)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length * 2);
        foreach (byte b in Encoding.UTF8.GetBytes(input))
        {
            bool unreserved = (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9')
                              || b == '_' || b == '-' || b == '~' || b == '.';
            if (unreserved || (b == '/' && !encodeSlash))
                sb.Append((char)b);
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static string NormalizeHeaderValue(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.Contains("  ", StringComparison.Ordinal) && !trimmed.Contains('\t'))
            return trimmed;
        var sb = new StringBuilder(trimmed.Length);
        bool prevWs = false;
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevWs) { sb.Append(' '); prevWs = true; }
            }
            else
            {
                sb.Append(c);
                prevWs = false;
            }
        }
        return sb.ToString();
    }

    private string CombineKey(string normRelPath)
    {
        var norm = NormalizeRelPath(normRelPath);
        if (string.IsNullOrEmpty(_prefix)) return norm;
        if (string.IsNullOrEmpty(norm)) return _prefix;
        return $"{_prefix}/{norm}";
    }

    private string BuildBucketUrl(string? query)
    {
        string baseUrl;
        if (_forcePathStyle)
        {
            var basePath = _endpointUri.AbsolutePath.TrimEnd('/');
            var authority = _endpointUri.GetLeftPart(UriPartial.Authority);
            baseUrl = $"{authority}{basePath}/{AwsUriEncode(_bucket, encodeSlash: true)}";
        }
        else
        {
            var portPart = _endpointUri.IsDefaultPort ? string.Empty : $":{_endpointUri.Port}";
            baseUrl = $"{_endpointUri.Scheme}://{_bucket}.{_endpointUri.Host}{portPart}/";
        }
        return string.IsNullOrEmpty(query) ? baseUrl : $"{baseUrl}?{query}";
    }

    private string BuildObjectUrl(string objectKey)
    {
        var encodedKey = AwsUriEncode(objectKey, encodeSlash: false);
        if (_forcePathStyle)
        {
            var basePath = _endpointUri.AbsolutePath.TrimEnd('/');
            var authority = _endpointUri.GetLeftPart(UriPartial.Authority);
            return $"{authority}{basePath}/{AwsUriEncode(_bucket, encodeSlash: true)}/{encodedKey}";
        }
        var portPart = _endpointUri.IsDefaultPort ? string.Empty : $":{_endpointUri.Port}";
        return $"{_endpointUri.Scheme}://{_bucket}.{_endpointUri.Host}{portPart}/{encodedKey}";
    }

    private static IReadOnlyList<S3ObjectSummary> ParseListObjectsV2(string xml)
    {
        var list = new List<S3ObjectSummary>();
        if (string.IsNullOrWhiteSpace(xml)) return list;
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return list; }

        foreach (var el in doc.Descendants().Where(e => e.Name.LocalName.Equals("Contents", StringComparison.OrdinalIgnoreCase)))
        {
            var key = el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Key", StringComparison.OrdinalIgnoreCase))?.Value;
            if (string.IsNullOrEmpty(key)) continue;
            var sizeStr = el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Size", StringComparison.OrdinalIgnoreCase))?.Value;
            long.TryParse(sizeStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            var etag = el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("ETag", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
            var lmStr = el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("LastModified", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
            DateTime? lm = DateTime.TryParse(lmStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
                ? dt.ToUniversalTime()
                : null;
            list.Add(new S3ObjectSummary(key, size, etag, lm));
        }
        return list;
    }

    private static string NormalizeRelPath(string? relPath) =>
        (relPath ?? string.Empty).Replace('\\', '/').Trim('/');
}
