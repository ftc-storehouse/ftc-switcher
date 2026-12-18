using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.True3D;

/// <summary>
/// Strict 1-entry desktop orb static cache for True 3D avatars in the main tray process.
/// Keeps ONLY ONE premultiplied 2x SSAA GPU snapshot (~200 KB) in memory + persists it on disk
/// so cold startup renders the user's 3D anime companion immediately with ZERO d3d11.dll loaded
/// and strictly &lt; 10 MB main-process Working Set!
/// </summary>
internal static class True3DStaticCache
{
    private static readonly object Gate = new();
    private static Bitmap? _orbSnapshot;
    private static string? _orbKey;
    private static int _refreshInFlight;

    public static string ComputeCacheKey(AvatarRecipe recipe, int px, float yawDeg, float pitchDeg, int quotaBucket)
    {
        var json = JsonSerializer.Serialize(recipe, JsonRead.Indented);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
        return $"{hash}|{px}|{(int)MathF.Round(yawDeg)}|{(int)MathF.Round(pitchDeg)}|{quotaBucket}";
    }

    public static void SetSnapshot(string cacheKey, Bitmap bmp, string? appDataRoot = null)
    {
        lock (Gate)
        {
            var old = _orbSnapshot;
            _orbSnapshot = (Bitmap)bmp.Clone();
            _orbKey = cacheKey;
            old?.Dispose();
        }

        // Persist lightweight PNG cache so next launch opens instantaneously without spawning GPU host!
        try
        {
            var dir = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRoot), "cache");
            Directory.CreateDirectory(dir);
            var pngPath = Path.Combine(dir, "true3d-orb.png");
            var keyPath = Path.Combine(dir, "true3d-orb.key");
            using var copy = (Bitmap)bmp.Clone();
            copy.Save(pngPath, ImageFormat.Png);
            File.WriteAllText(keyPath, cacheKey, Encoding.UTF8);
        }
        catch { }
    }

    public static Bitmap? TryGetCachedSnapshot(string cacheKey, string? appDataRoot, out bool isExactMatch)
    {
        lock (Gate)
        {
            if (_orbSnapshot is not null)
            {
                isExactMatch = string.Equals(_orbKey, cacheKey, StringComparison.Ordinal);
                return _orbSnapshot;
            }
        }

        // Try loading last persisted PNG on cold start
        try
        {
            var dir = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRoot), "cache");
            var pngPath = Path.Combine(dir, "true3d-orb.png");
            var keyPath = Path.Combine(dir, "true3d-orb.key");
            if (File.Exists(pngPath))
            {
                using var fs = File.OpenRead(pngPath);
                using var img = Image.FromStream(fs);
                var loaded = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(loaded))
                    g.DrawImage(img, 0, 0, loaded.Width, loaded.Height);
                var savedKey = File.Exists(keyPath) ? File.ReadAllText(keyPath, Encoding.UTF8).Trim() : string.Empty;
                lock (Gate)
                {
                    _orbSnapshot?.Dispose();
                    _orbSnapshot = loaded;
                    _orbKey = savedKey;
                    isExactMatch = string.Equals(_orbKey, cacheKey, StringComparison.Ordinal);
                    return _orbSnapshot;
                }
            }
        }
        catch { }

        isExactMatch = false;
        return null;
    }

    /// <summary>
    /// Draws the cached GPU-rendered True 3D character onto the destination graphics context (thread-safe).
    /// Returns false if no GPU snapshot exists yet (caller can trigger async refresh + show lightweight placeholder).
    /// </summary>
    public static bool TryDrawCached(Graphics g, RectangleF dstRect, string cacheKey, string? appDataRoot, out bool isExactMatch)
    {
        lock (Gate)
        {
            var bmp = TryGetCachedSnapshot(cacheKey, appDataRoot, out isExactMatch);
            if (bmp is null) return false;
            g.DrawImage(bmp, dstRect);
            return true;
        }
    }

    /// <summary>
    /// Triggers a deduplicated background one-shot isolated GPU snapshot render (zero d3d11.dll in main process!)
    /// and invokes `onReady` once the crisp 2x SSAA bitmap is ready for repaint.
    /// </summary>
    public static void RequestBackgroundRefresh(
        AvatarRecipe recipe, int pixelSize, float yawDeg, float pitchDeg, float quotaRatio,
        string? appDataRoot, Action onReady)
    {
        int quotaBucket = Math.Clamp((int)MathF.Round(quotaRatio * 20f) * 5, 0, 100);
        var key = ComputeCacheKey(recipe, pixelSize, yawDeg, pitchDeg, quotaBucket);
        if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0) return;

        var cloned = recipe.Clone();
        int renderSize = Math.Clamp(pixelSize * 2, 192, 512); // 2x SSAA crisp downsampling!
        _ = Task.Run(async () =>
        {
            try
            {
                using var bmp = await Gpu3DClientBridge.RenderOneShotSnapshotAsync(
                    cloned, renderSize, renderSize, yawDeg, pitchDeg, 1.02f, 0.03f, quotaRatio, 0f, null, 9000).ConfigureAwait(false);
                if (bmp is not null)
                {
                    SetSnapshot(key, bmp, appDataRoot);
                    onReady();
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _refreshInFlight, 0);
            }
        });
    }

    public static void ClearMemoryOnly()
    {
        lock (Gate)
        {
            _orbSnapshot?.Dispose();
            _orbSnapshot = null;
            _orbKey = null;
        }
    }
}
