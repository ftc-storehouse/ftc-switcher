using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher;

internal sealed record OcrLineBlock(string Text, RectangleF Bounds);

internal sealed record TranslatedLineBlock(string OriginalText, string TranslatedText, RectangleF Bounds, Color SampledBg, Color SampledFg);

internal sealed record ScreenshotTranslationResult(
    bool Success,
    string SourceLangHint,
    string TargetLang,
    string ProviderName,
    string FullOriginalText,
    string FullTranslatedText,
    IReadOnlyList<TranslatedLineBlock> Lines,
    string? ErrorMessage = null);

/// <summary>
/// Zero-NuGet, in-process Windows 10/11 WinRT OCR engine via direct COM ABI (combase.dll)
/// paired with fast multi-provider neural translation (Google dict-chrome-ex / Youdao / Clients5 / MyMemory).
/// Lazily initialized so idle app memory stays unaffected.
/// </summary>
internal static class ScreenshotOcrTranslateService
{
    private const string BrowserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly Lazy<HttpClient> LazyHttp = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(4),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseProxy = true
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", BrowserUa);
        return client;
    });

    public static async Task<ScreenshotTranslationResult> RecognizeAndTranslateAsync(
        Bitmap sourceBitmap,
        string? targetLangOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (sourceBitmap is null || sourceBitmap.Width < 4 || sourceBitmap.Height < 4)
            return new(false, "auto", targetLangOverride ?? "zh-CN", "none", "", "", [], "截图区域过小，无法识别文字。");

        // Clone bitmap for safe background OCR + pixel sampling without blocking UI thread
        using var workBmp = sourceBitmap.Clone(new Rectangle(0, 0, sourceBitmap.Width, sourceBitmap.Height), PixelFormat.Format32bppPArgb);

        IReadOnlyList<OcrLineBlock> ocrLines;
        try
        {
            ocrLines = await Task.Run(() => NativeWindowsOcr.Recognize(workBmp), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new(false, "auto", targetLangOverride ?? "zh-CN", "ocr", "", "", [], $"文字识别失败：{ex.Message}");
        }

        if (ocrLines.Count == 0)
            return new(false, "auto", targetLangOverride ?? "zh-CN", "ocr", "", "", [], "未在截图区域识别到文字。");

        var fullOrig = string.Join(Environment.NewLine, ocrLines.Select(l => l.Text));
        var isMostlyChinese = IsMostlyCjk(fullOrig);
        var srcHint = isMostlyChinese ? "zh-CN" : "en";
        var targetLang = string.IsNullOrWhiteSpace(targetLangOverride)
            ? (isMostlyChinese ? "en" : "zh-CN")
            : targetLangOverride.Trim();

        var origList = ocrLines.Select(l => l.Text).ToList();
        var (ok, provider, translatedList, err) = await TranslateBatchAsync(origList, srcHint, targetLang, cancellationToken).ConfigureAwait(false);
        if (!ok || translatedList is null || translatedList.Count == 0)
        {
            return new(false, srcHint, targetLang, provider, fullOrig, "",
                ocrLines.Select(l =>
                {
                    var (bg, fg) = SampleLineColors(workBmp, l.Bounds);
                    return new TranslatedLineBlock(l.Text, l.Text, l.Bounds, bg, fg);
                }).ToList(),
                err ?? "翻译服务暂不可用，请检查网络连接。");
        }

        var blocks = new List<TranslatedLineBlock>(ocrLines.Count);
        for (var i = 0; i < ocrLines.Count; i++)
        {
            var line = ocrLines[i];
            var tr = i < translatedList.Count && !string.IsNullOrWhiteSpace(translatedList[i])
                ? translatedList[i].Trim()
                : line.Text;
            var (bg, fg) = SampleLineColors(workBmp, line.Bounds);
            blocks.Add(new TranslatedLineBlock(line.Text, tr, line.Bounds, bg, fg));
        }

        var fullTrans = string.Join(Environment.NewLine, blocks.Select(b => b.TranslatedText));
        return new(true, srcHint, targetLang, provider, fullOrig, fullTrans, blocks);
    }

    internal static bool IsMostlyCjk(string text)
    {
        int cjk = 0, latin = 0;
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF') cjk++;
            else if (char.IsAsciiLetter(ch)) latin++;
        }
        return cjk > 0 && cjk * 2 >= latin;
    }

    internal static string CleanOcrLineText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim();
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == ' ' && sb.Length > 0 && i + 1 < s.Length)
            {
                var prev = sb[^1];
                var next = s[i + 1];
                if (IsCjkOrFullWidth(prev) && IsCjkOrFullWidth(next))
                    continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsCjkOrFullWidth(char c) =>
        c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3000' and <= '\u303F') or (>= '\uFF00' and <= '\uFFEF') or (>= '\u3400' and <= '\u4DBF');

    private static (Color Bg, Color Fg) SampleLineColors(Bitmap bmp, RectangleF rect)
    {
        // Robust median border sampling around the text line (immune to stray strokes) with fully opaque
        // background (A=255) so underlying source glyphs are 100% masked and Windows ClearType works natively.
        int x1 = Math.Clamp((int)MathF.Floor(rect.Left) - 3, 0, bmp.Width - 1);
        int x2 = Math.Clamp((int)MathF.Ceiling(rect.Right) + 3, 0, bmp.Width - 1);
        int y1 = Math.Clamp((int)MathF.Floor(rect.Top) - 3, 0, bmp.Height - 1);
        int y2 = Math.Clamp((int)MathF.Ceiling(rect.Bottom) + 3, 0, bmp.Height - 1);

        var rs = new List<byte>(24);
        var gs = new List<byte>(24);
        var bs = new List<byte>(24);
        int stepX = Math.Max(1, (x2 - x1) / 10);
        for (int x = x1; x <= x2; x += stepX)
        {
            var cTop = bmp.GetPixel(x, y1);
            var cBot = bmp.GetPixel(x, y2);
            rs.Add(cTop.R); gs.Add(cTop.G); bs.Add(cTop.B);
            rs.Add(cBot.R); gs.Add(cBot.G); bs.Add(cBot.B);
        }
        int midY = (y1 + y2) / 2;
        var cL = bmp.GetPixel(x1, midY);
        var cR = bmp.GetPixel(x2, midY);
        rs.Add(cL.R); gs.Add(cL.G); bs.Add(cL.B);
        rs.Add(cR.R); gs.Add(cR.G); bs.Add(cR.B);

        if (rs.Count == 0) return (Color.FromArgb(255, 248, 250, 252), Color.FromArgb(255, 11, 18, 32));
        rs.Sort(); gs.Sort(); bs.Sort();
        int mid = rs.Count / 2;
        var bg = Color.FromArgb(255, rs[mid], gs[mid], bs[mid]);
        var lum = bg.R * 0.299 + bg.G * 0.587 + bg.B * 0.114;
        var fg = lum < 142 ? Color.FromArgb(255, 248, 250, 252) : Color.FromArgb(255, 11, 18, 32);
        return (bg, fg);
    }

    // ==================== Multi-Provider Fast Translation ====================

    internal static async Task<(bool Ok, string Provider, List<string>? Lines, string? Error)> TranslateBatchAsync(
        IReadOnlyList<string> lines,
        string sourceHint,
        string targetLang,
        CancellationToken ct)
    {
        var joined = string.Join("\n", lines);
        var errors = new List<string>();

        // 1. Primary: Google dict-chrome-ex (preserves multi-line 1:1 & supports all languages!)
        try
        {
            var res = await TryGoogleDictSingleAsync(joined, targetLang, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(res))
                return (true, "Google", SplitAlignedLines(res, lines.Count), null);
        }
        catch (Exception ex) { errors.Add("Google:" + ex.Message); }

        // 2. Secondary (China direct, ~420ms, no proxy required): Youdao jsonapi_s
        try
        {
            var yd = await TryYoudaoJsonApiBatchAsync(lines, ct).ConfigureAwait(false);
            if (yd is { Count: > 0 })
                return (true, "Youdao", yd, null);
        }
        catch (Exception ex) { errors.Add("Youdao:" + ex.Message); }

        // 3. Tertiary: Google clients5
        try
        {
            var g5 = await TryGoogleClients5Async(joined, targetLang, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(g5))
                return (true, "Google-C5", SplitAlignedLines(g5, lines.Count), null);
        }
        catch (Exception ex) { errors.Add("C5:" + ex.Message); }

        // 4. Final fallback: MyMemory
        try
        {
            var mm = await TryMyMemoryAsync(joined, sourceHint, targetLang, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(mm))
                return (true, "MyMemory", SplitAlignedLines(mm, lines.Count), null);
        }
        catch (Exception ex) { errors.Add("MyMemory:" + ex.Message); }

        return (false, "none", null, errors.Count > 0 ? $"翻译请求失败（{errors[0]}）" : "翻译服务暂不可用");
    }

    private static List<string> SplitAlignedLines(string translatedJoined, int expectedCount)
    {
        var parts = translatedJoined.Replace("\r\n", "\n").Split('\n');
        if (parts.Length == expectedCount) return parts.Select(p => p.Trim()).ToList();
        if (expectedCount <= 1) return [translatedJoined.Trim()];

        // Align gracefully if provider merged or split an extra line
        var result = new List<string>(expectedCount);
        for (var i = 0; i < expectedCount; i++)
        {
            if (i < parts.Length)
            {
                if (i == expectedCount - 1 && parts.Length > expectedCount)
                    result.Add(string.Join(" ", parts.Skip(i).Select(p => p.Trim())));
                else
                    result.Add(parts[i].Trim());
            }
            else
            {
                result.Add(string.Empty);
            }
        }
        return result;
    }

    private static async Task<string?> TryGoogleDictSingleAsync(string text, string targetLang, CancellationToken ct)
    {
        var url = $"https://translate.googleapis.com/translate_a/single?client=dict-chrome-ex&sl=auto&tl={Uri.EscapeDataString(targetLang)}&dt=t&q={Uri.EscapeDataString(text)}";
        using var resp = await LazyHttp.Value.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json) || json.TrimStart().StartsWith('<')) return null;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
        var segs = doc.RootElement[0];
        if (segs.ValueKind != JsonValueKind.Array) return null;
        var sb = new StringBuilder();
        foreach (var seg in segs.EnumerateArray())
        {
            if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                sb.Append(seg[0].GetString());
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static async Task<List<string>?> TryYoudaoJsonApiBatchAsync(IReadOnlyList<string> lines, CancellationToken ct)
    {
        // Batch via newline first; if Youdao collapses newlines for >1 lines, fall back to parallel per-line calls (capped at 6)
        if (lines.Count == 1)
        {
            var single = await QueryYoudaoOneAsync(lines[0], ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(single) ? null : [single];
        }

        if (lines.Count <= 8)
        {
            var tasks = lines.Select(l => QueryYoudaoOneAsync(l, ct)).ToArray();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            if (results.Any(r => !string.IsNullOrWhiteSpace(r)))
                return results.Select((r, idx) => string.IsNullOrWhiteSpace(r) ? lines[idx] : r!).ToList();
            return null;
        }

        var joined = await QueryYoudaoOneAsync(string.Join("\n", lines), ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(joined) ? null : SplitAlignedLines(joined, lines.Count);
    }

    private static async Task<string?> QueryYoudaoOneAsync(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var url = $"https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4&q={Uri.EscapeDataString(text)}";
        using var resp = await LazyHttp.Value.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("fanyi", out var fanyi)
            && fanyi.ValueKind == JsonValueKind.Object
            && fanyi.TryGetProperty("tran", out var tran)
            && tran.ValueKind == JsonValueKind.String)
        {
            return tran.GetString();
        }
        // Single English word lookup fallback (Youdao returns dictionary card under ec.word[0].trs[0])
        if (doc.RootElement.TryGetProperty("ec", out var ec)
            && ec.TryGetProperty("word", out var words) && words.ValueKind == JsonValueKind.Array && words.GetArrayLength() > 0
            && words[0].TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array && trs.GetArrayLength() > 0)
        {
            var first = trs[0];
            if (first.TryGetProperty("tran", out var t1) && t1.ValueKind == JsonValueKind.String)
                return t1.GetString();
            if (first.TryGetProperty("tr", out var trArr) && trArr.ValueKind == JsonValueKind.Array && trArr.GetArrayLength() > 0
                && trArr[0].TryGetProperty("l", out var lObj) && lObj.TryGetProperty("i", out var iArr)
                && iArr.ValueKind == JsonValueKind.Array && iArr.GetArrayLength() > 0 && iArr[0].ValueKind == JsonValueKind.String)
                return iArr[0].GetString();
        }
        return null;
    }

    private static async Task<string?> TryGoogleClients5Async(string text, string targetLang, CancellationToken ct)
    {
        var url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl={Uri.EscapeDataString(targetLang)}&q={Uri.EscapeDataString(text)}";
        using var resp = await LazyHttp.Value.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json) || json.TrimStart().StartsWith('<')) return null;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
        {
            var first = doc.RootElement[0];
            if (first.ValueKind == JsonValueKind.String) return first.GetString();
            if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == JsonValueKind.String)
                return first[0].GetString();
        }
        return null;
    }

    private static async Task<string?> TryMyMemoryAsync(string text, string sourceHint, string targetLang, CancellationToken ct)
    {
        var pair = $"{sourceHint}|{targetLang}";
        var url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString(pair)}";
        using var resp = await LazyHttp.Value.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("responseData", out var rd)
            && rd.TryGetProperty("translatedText", out var tt)
            && tt.ValueKind == JsonValueKind.String)
            return tt.GetString();
        return null;
    }

    // ==================== Direct Native WinRT COM ABI OCR (0 NuGet, ~50ms) ====================

    internal static class NativeWindowsOcr
    {
        private const int RoInitMultithreaded = 1;
        private const int RpcEChangedMode = unchecked((int)0x80010106);
        private const int BitmapPixelFormatBgra8 = 87;

        private static readonly Guid IidBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
        private static readonly Guid IidBuffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
        private static readonly Guid IidBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
        private static readonly Guid IidSoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
        private static readonly Guid IidOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
        private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
        private static readonly Guid IidClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRtRect { public float X, Y, Width, Height; }

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoInitialize(int initType);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", PreserveSig = true, CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnBufferCreate(IntPtr self, uint capacity, out IntPtr buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnBufferPutLength(IntPtr self, uint length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnBufferByteAccess(IntPtr self, out IntPtr bytes);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnCreateCopyFromBuffer(IntPtr self, IntPtr buffer, int format, int width, int height, out IntPtr sbmp);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrGetAvailableLangs(IntPtr self, out IntPtr vectorView);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrTryCreateFromLang(IntPtr self, IntPtr lang, out IntPtr engine);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrTryCreateFromUserProfile(IntPtr self, out IntPtr engine);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrRecognizeAsync(IntPtr self, IntPtr sbmp, out IntPtr asyncOp);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnAsyncGetStatus(IntPtr self, out int status);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnAsyncGetErrorCode(IntPtr self, out int hr);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnAsyncGetResults(IntPtr self, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnClosableClose(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrResultGetLines(IntPtr self, out IntPtr vectorView);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnVectorGetAt(IntPtr self, uint index, out IntPtr item);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnVectorGetSize(IntPtr self, out uint size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrLineGetWords(IntPtr self, out IntPtr vectorView);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGetHString(IntPtr self, out IntPtr hstring);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOcrWordGetRect(IntPtr self, out WinRtRect rect);

        private static T GetVtbl<T>(IntPtr obj, int slot) where T : Delegate
        {
            var vtbl = Marshal.ReadIntPtr(obj);
            var fnPtr = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
        }

        private static IntPtr GetFactory(string runtimeClass, Guid iid)
        {
            CheckHr(WindowsCreateString(runtimeClass, (uint)runtimeClass.Length, out var hs), "WindowsCreateString");
            try
            {
                var g = iid;
                CheckHr(RoGetActivationFactory(hs, ref g, out var factory), $"RoGetActivationFactory({runtimeClass})");
                return factory;
            }
            finally { if (hs != IntPtr.Zero) WindowsDeleteString(hs); }
        }

        private static IntPtr Query(IntPtr obj, Guid iid)
        {
            var g = iid;
            CheckHr(Marshal.QueryInterface(obj, in g, out var res), $"QI({iid})");
            return res;
        }

        private static string ReadAndDeleteHString(IntPtr hstr)
        {
            if (hstr == IntPtr.Zero) return string.Empty;
            try
            {
                var ptr = WindowsGetStringRawBuffer(hstr, out var len);
                return ptr == IntPtr.Zero || len == 0 ? string.Empty : Marshal.PtrToStringUni(ptr, (int)len) ?? string.Empty;
            }
            finally { WindowsDeleteString(hstr); }
        }

        private static void SafeRelease(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero) { Marshal.Release(ptr); ptr = IntPtr.Zero; }
        }

        private static void SafeCloseAndRelease(ref IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return;
            try
            {
                var g = IidClosable;
                if (Marshal.QueryInterface(ptr, in g, out var closable) == 0 && closable != IntPtr.Zero)
                {
                    try { GetVtbl<FnClosableClose>(closable, 6)(closable); }
                    finally { Marshal.Release(closable); }
                }
            }
            catch { }
            Marshal.Release(ptr);
            ptr = IntPtr.Zero;
        }

        private static void CheckHr(int hr, string op)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        public static IReadOnlyList<OcrLineBlock> Recognize(Bitmap source)
        {
            var roHr = RoInitialize(RoInitMultithreaded);
            if (roHr < 0 && roHr != RpcEChangedMode) CheckHr(roHr, "RoInitialize");

            // Upscale + luminance-sharpen OCR input across small AND medium captures for crisp recognition
            var maxSide = Math.Max(source.Width, source.Height);
            float ocrScale = maxSide <= 1000 ? 2.0f : (maxSide <= 1650 ? 1.5f : 1.0f);
            using var preparedBmp = ScreenshotImageEnhancer.CreateSuperResSharpened(source, ocrScale, sharpenAmount: 0.72f, maxEdgePx: 2600);
            Bitmap target = preparedBmp;
            float invScaleX = source.Width / (float)target.Width;
            float invScaleY = source.Height / (float)target.Height;

            IntPtr bufFactory = IntPtr.Zero, ibuf = IntPtr.Zero, byteAccess = IntPtr.Zero;
            IntPtr sbStatics = IntPtr.Zero, sbmp = IntPtr.Zero;
            IntPtr ocrStatics = IntPtr.Zero, ocrEngine = IntPtr.Zero;
            IntPtr asyncOp = IntPtr.Zero, asyncInfo = IntPtr.Zero, ocrResult = IntPtr.Zero, linesView = IntPtr.Zero;

            try
            {
                int w = target.Width, h = target.Height;
                uint byteLen = checked((uint)(w * h * 4));

                // 1. Allocate WinRT IBuffer and copy raw BGRA8 pixels directly
                bufFactory = GetFactory("Windows.Storage.Streams.Buffer", IidBufferFactory);
                CheckHr(GetVtbl<FnBufferCreate>(bufFactory, 6)(bufFactory, byteLen, out ibuf), "Buffer.Create");
                CheckHr(GetVtbl<FnBufferPutLength>(ibuf, 8)(ibuf, byteLen), "IBuffer.put_Length");
                byteAccess = Query(ibuf, IidBufferByteAccess);
                CheckHr(GetVtbl<FnBufferByteAccess>(byteAccess, 3)(byteAccess, out var destPtr), "IBufferByteAccess.Buffer");

                var bd = target.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = w * 4;
                    if (bd.Stride == rowBytes)
                    {
                        CopyMemoryBlock(bd.Scan0, destPtr, rowBytes * h);
                    }
                    else
                    {
                        var rowBuf = new byte[rowBytes];
                        for (int y = 0; y < h; y++)
                        {
                            Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), rowBuf, 0, rowBytes);
                            Marshal.Copy(rowBuf, 0, IntPtr.Add(destPtr, y * rowBytes), rowBytes);
                        }
                    }
                }
                finally { target.UnlockBits(bd); }

                // 2. Create SoftwareBitmap(Bgra8) directly from IBuffer
                sbStatics = GetFactory("Windows.Graphics.Imaging.SoftwareBitmap", IidSoftwareBitmapStatics);
                CheckHr(GetVtbl<FnCreateCopyFromBuffer>(sbStatics, 9)(sbStatics, ibuf, BitmapPixelFormatBgra8, w, h, out sbmp), "SoftwareBitmap.CreateCopyFromBuffer");

                // 3. Create OcrEngine (user profile languages -> fallback first available recognizer)
                ocrStatics = GetFactory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
                CheckHr(GetVtbl<FnOcrTryCreateFromUserProfile>(ocrStatics, 10)(ocrStatics, out ocrEngine), "OcrEngine.TryCreateFromUserProfileLanguages");
                if (ocrEngine == IntPtr.Zero)
                {
                    IntPtr langsView = IntPtr.Zero, firstLang = IntPtr.Zero;
                    try
                    {
                        CheckHr(GetVtbl<FnOcrGetAvailableLangs>(ocrStatics, 7)(ocrStatics, out langsView), "OcrEngine.AvailableRecognizerLanguages");
                        if (langsView != IntPtr.Zero)
                        {
                            CheckHr(GetVtbl<FnVectorGetSize>(langsView, 7)(langsView, out var langCount), "Langs.Size");
                            if (langCount > 0)
                            {
                                CheckHr(GetVtbl<FnVectorGetAt>(langsView, 6)(langsView, 0, out firstLang), "Langs.GetAt(0)");
                                CheckHr(GetVtbl<FnOcrTryCreateFromLang>(ocrStatics, 9)(ocrStatics, firstLang, out ocrEngine), "OcrEngine.TryCreateFromLanguage");
                            }
                        }
                    }
                    finally { SafeRelease(ref firstLang); SafeRelease(ref langsView); }
                }
                if (ocrEngine == IntPtr.Zero)
                    throw new InvalidOperationException("系统未安装 Windows OCR 语言包。");

                // 4. Run RecognizeAsync and wait cleanly (typical latency 30-90ms)
                CheckHr(GetVtbl<FnOcrRecognizeAsync>(ocrEngine, 6)(ocrEngine, sbmp, out asyncOp), "OcrEngine.RecognizeAsync");
                asyncInfo = Query(asyncOp, IidAsyncInfo);
                var getStatus = GetVtbl<FnAsyncGetStatus>(asyncInfo, 7);
                var deadline = Environment.TickCount64 + 10_000;
                int status;
                while (true)
                {
                    CheckHr(getStatus(asyncInfo, out status), "IAsyncInfo.Status");
                    if (status != 0) break; // 0 = Started
                    if (Environment.TickCount64 > deadline) throw new TimeoutException("Windows OCR 识别超时。");
                    Thread.Sleep(5);
                }
                if (status == 3) // Error
                {
                    GetVtbl<FnAsyncGetErrorCode>(asyncInfo, 8)(asyncInfo, out var errHr);
                    CheckHr(errHr, "OcrRecognizeAsync.ErrorCode");
                }
                if (status != 1) return [];

                CheckHr(GetVtbl<FnAsyncGetResults>(asyncOp, 8)(asyncOp, out ocrResult), "IAsyncOperation.GetResults");
                if (ocrResult == IntPtr.Zero) return [];

                // 5. Extract each line text + exact union bounding rect of its words
                CheckHr(GetVtbl<FnOcrResultGetLines>(ocrResult, 6)(ocrResult, out linesView), "OcrResult.Lines");
                if (linesView == IntPtr.Zero) return [];
                CheckHr(GetVtbl<FnVectorGetSize>(linesView, 7)(linesView, out var lineCount), "Lines.Size");

                var lines = new List<OcrLineBlock>((int)lineCount);
                var getLineAt = GetVtbl<FnVectorGetAt>(linesView, 6);
                for (uint i = 0; i < lineCount; i++)
                {
                    IntPtr linePtr = IntPtr.Zero, wordsView = IntPtr.Zero;
                    try
                    {
                        CheckHr(getLineAt(linesView, i, out linePtr), "Lines.GetAt");
                        if (linePtr == IntPtr.Zero) continue;

                        CheckHr(GetVtbl<FnGetHString>(linePtr, 7)(linePtr, out var lineHs), "OcrLine.Text");
                        var text = CleanOcrLineText(ReadAndDeleteHString(lineHs));
                        if (string.IsNullOrWhiteSpace(text)) continue;

                        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                        CheckHr(GetVtbl<FnOcrLineGetWords>(linePtr, 6)(linePtr, out wordsView), "OcrLine.Words");
                        if (wordsView != IntPtr.Zero)
                        {
                            CheckHr(GetVtbl<FnVectorGetSize>(wordsView, 7)(wordsView, out var wordCount), "Words.Size");
                            var getWordAt = GetVtbl<FnVectorGetAt>(wordsView, 6);
                            for (uint j = 0; j < wordCount; j++)
                            {
                                IntPtr wordPtr = IntPtr.Zero;
                                try
                                {
                                    CheckHr(getWordAt(wordsView, j, out wordPtr), "Words.GetAt");
                                    if (wordPtr == IntPtr.Zero) continue;
                                    CheckHr(GetVtbl<FnOcrWordGetRect>(wordPtr, 6)(wordPtr, out var r), "OcrWord.BoundingRect");
                                    if (r.Width > 0 && r.Height > 0)
                                    {
                                        if (r.X < minX) minX = r.X;
                                        if (r.Y < minY) minY = r.Y;
                                        if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                                        if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
                                    }
                                }
                                finally { SafeRelease(ref wordPtr); }
                            }
                        }

                        var rect = minX < maxX && minY < maxY
                            ? new RectangleF(minX * invScaleX, minY * invScaleY, (maxX - minX) * invScaleX, (maxY - minY) * invScaleY)
                            : new RectangleF(4f, 4f + i * 22f, Math.Max(40f, source.Width - 8f), 20f);
                        lines.Add(new OcrLineBlock(text, rect));
                    }
                    finally
                    {
                        SafeRelease(ref wordsView);
                        SafeRelease(ref linePtr);
                    }
                }
                return lines;
            }
            finally
            {
                SafeRelease(ref linesView);
                SafeRelease(ref ocrResult);
                SafeCloseAndRelease(ref asyncInfo);
                SafeRelease(ref asyncOp);
                SafeRelease(ref ocrEngine);
                SafeRelease(ref ocrStatics);
                SafeCloseAndRelease(ref sbmp);
                SafeRelease(ref sbStatics);
                SafeRelease(ref byteAccess);
                SafeRelease(ref ibuf);
                SafeRelease(ref bufFactory);
            }
        }

        private static void CopyMemoryBlock(IntPtr src, IntPtr dst, int byteCount)
        {
            const int chunk = 65536;
            var buf = new byte[Math.Min(chunk, byteCount)];
            int offset = 0;
            while (offset < byteCount)
            {
                int n = Math.Min(buf.Length, byteCount - offset);
                Marshal.Copy(IntPtr.Add(src, offset), buf, 0, n);
                Marshal.Copy(buf, 0, IntPtr.Add(dst, offset), n);
                offset += n;
            }
        }
    }
}

/// <summary>
/// Fast zero-NuGet image clarity enhancer for screenshots:
/// - Edge-preserving luminance-only Unsharp Mask (USM) sharpening (zero color fringing, halo-clamped, flat-area noise gated)
/// - High-quality bicubic 2x super-resolution upscaling with TileFlipXY edge clamp for crisp zooming, OCR, and HD clipboard export
/// </summary>
internal static class ScreenshotImageEnhancer
{
    public static float ComputeAdaptiveSuperResScale(int width, int height, float requestedScale = 2.0f, int maxEdgePx = 3840)
    {
        var maxSide = Math.Max(1, Math.Max(width, height));
        var scale = requestedScale;
        if (maxSide > 2200) scale = Math.Min(scale, 1.0f);
        else if (maxSide > 1400) scale = Math.Min(scale, 1.5f);
        var capScale = maxEdgePx / (float)maxSide;
        return Math.Max(1.0f, Math.Min(scale, capScale));
    }

    public static Bitmap CreateSuperResSharpened(Bitmap source, float requestedScale = 2.0f, float sharpenAmount = 0.85f, int maxEdgePx = 3840, int noiseThreshold = 2)
    {
        var scale = ComputeAdaptiveSuperResScale(source.Width, source.Height, requestedScale, maxEdgePx);
        if (scale <= 1.02f)
            return CreateSharpened(source, sharpenAmount, noiseThreshold);

        int outW = Math.Max(source.Width, (int)MathF.Round(source.Width * scale));
        int outH = Math.Max(source.Height, (int)MathF.Round(source.Height * scale));
        using var upscaled = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        upscaled.SetResolution(source.HorizontalResolution * scale, source.VerticalResolution * scale);

        using (var g = Graphics.FromImage(upscaled))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var wrap = new ImageAttributes();
            wrap.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(source, new Rectangle(0, 0, outW, outH), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        }

        return CreateSharpened(upscaled, sharpenAmount, noiseThreshold);
    }

    public static Bitmap CreateSharpened(Bitmap source, float amount = 0.75f, int noiseThreshold = 3, int maxDelta = 52)
    {
        int w = source.Width, h = source.Height;
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        dst.SetResolution(source.HorizontalResolution, source.VerticalResolution);

        var rect = new Rectangle(0, 0, w, h);
        var srcData = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var dstData = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = srcData.Stride;
            int totalBytes = stride * h;
            var srcBuf = new byte[totalBytes];
            var dstBuf = new byte[totalBytes];
            Marshal.Copy(srcData.Scan0, srcBuf, 0, totalBytes);

            if (w < 3 || h < 3 || amount <= 0.01f)
            {
                Marshal.Copy(srcBuf, 0, dstData.Scan0, totalBytes);
                return dst;
            }

            // Precompute perceptual luminance plane (BT.601 integer approximation: 0..255)
            var lum = new byte[w * h];
            for (int y = 0; y < h; y++)
            {
                int rowOff = y * stride;
                int lumRow = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rowOff + (x << 2);
                    lum[lumRow + x] = (byte)((29 * srcBuf[p] + 150 * srcBuf[p + 1] + 77 * srcBuf[p + 2] + 128) >> 8);
                }
            }

            // Copy border rows directly and sharpen interior pixels on luminance channel only
            Buffer.BlockCopy(srcBuf, 0, dstBuf, 0, stride);
            Buffer.BlockCopy(srcBuf, (h - 1) * stride, dstBuf, (h - 1) * stride, stride);

            int amount256 = (int)MathF.Round(amount * 256f);
            for (int y = 1; y < h - 1; y++)
            {
                int rowOff = y * stride;
                int lPrev = (y - 1) * w;
                int lCurr = y * w;
                int lNext = (y + 1) * w;

                // Left & right border pixels untouched
                dstBuf[rowOff] = srcBuf[rowOff]; dstBuf[rowOff + 1] = srcBuf[rowOff + 1]; dstBuf[rowOff + 2] = srcBuf[rowOff + 2]; dstBuf[rowOff + 3] = 255;
                int lastP = rowOff + ((w - 1) << 2);
                dstBuf[lastP] = srcBuf[lastP]; dstBuf[lastP + 1] = srcBuf[lastP + 1]; dstBuf[lastP + 2] = srcBuf[lastP + 2]; dstBuf[lastP + 3] = 255;

                for (int x = 1; x < w - 1; x++)
                {
                    // 3x3 Gaussian blur on luminance: [1 2 1; 2 4 2; 1 2 1] / 16
                    int blur =
                        lum[lPrev + x - 1] + (lum[lPrev + x] << 1) + lum[lPrev + x + 1] +
                        (lum[lCurr + x - 1] << 1) + (lum[lCurr + x] << 2) + (lum[lCurr + x + 1] << 1) +
                        lum[lNext + x - 1] + (lum[lNext + x] << 1) + lum[lNext + x + 1];
                    int blurL = (blur + 8) >> 4;
                    int diff = lum[lCurr + x] - blurL;

                    int p = rowOff + (x << 2);
                    if (diff <= noiseThreshold && diff >= -noiseThreshold)
                    {
                        dstBuf[p] = srcBuf[p];
                        dstBuf[p + 1] = srcBuf[p + 1];
                        dstBuf[p + 2] = srcBuf[p + 2];
                        dstBuf[p + 3] = 255;
                        continue;
                    }

                    int delta = (diff * amount256) >> 8;
                    if (delta > maxDelta) delta = maxDelta;
                    else if (delta < -maxDelta) delta = -maxDelta;

                    int b = srcBuf[p] + delta;
                    int gVal = srcBuf[p + 1] + delta;
                    int r = srcBuf[p + 2] + delta;
                    dstBuf[p] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                    dstBuf[p + 1] = (byte)(gVal < 0 ? 0 : (gVal > 255 ? 255 : gVal));
                    dstBuf[p + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                    dstBuf[p + 3] = 255;
                }
            }

            Marshal.Copy(dstBuf, 0, dstData.Scan0, totalBytes);
        }
        finally
        {
            source.UnlockBits(srcData);
            dst.UnlockBits(dstData);
        }

        return dst;
    }
}
