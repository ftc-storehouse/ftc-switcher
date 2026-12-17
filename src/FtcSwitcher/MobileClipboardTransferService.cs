using System.Text;

namespace FtcSwitcher;

internal sealed record MobileImageTransferResult(
    bool Success,
    string Message,
    string? SavedPath,
    bool CopiedToClipboard,
    int SizeBytes);

/// <summary>
/// Cross-device clipboard sync and phone photo/image transfer service.
/// Runs Windows Clipboard operations safely on a dedicated short-lived STA thread so HTTP/WebSocket MTA threads never throw.
/// </summary>
internal static class MobileClipboardTransferService
{
    public const int MaxImageBytes = 15 * 1024 * 1024; // 15 MB

    public static (bool Success, string Text, string Message) ReadDesktopClipboardText()
    {
        string text = string.Empty;
        string? err = null;
        bool ok = RunOnSta(() =>
        {
            if (Clipboard.ContainsText())
                text = Clipboard.GetText();
        }, out err);
        return (ok, text, ok ? "已读取电脑剪贴板。" : $"读取剪贴板失败：{err}");
    }

    public static (bool Success, string Message) WriteDesktopClipboardText(string text)
    {
        if (text is null) return (false, "剪贴板文本为空。");
        bool ok = RunOnSta(() =>
        {
            if (text.Length == 0) Clipboard.Clear();
            else Clipboard.SetText(text);
        }, out var err);
        return (ok, ok ? $"已同步 {text.Length} 字符到电脑剪贴板。" : $"写入电脑剪贴板失败：{err}");
    }

    public static MobileImageTransferResult ReceiveImageFromMobile(
        byte[] imageBytes,
        string? fileNameHint,
        string targetMode, // "clipboard" | "workspace" | "both"
        string? workspaceDir)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return new(false, "图片内容为空。", null, false, 0);
        if (imageBytes.Length > MaxImageBytes)
            return new(false, $"图片超过大小限制（最大 {MaxImageBytes / (1024 * 1024)} MB）。", null, false, imageBytes.Length);

        var ext = DetectImageExtension(imageBytes, fileNameHint);
        if (ext is null)
            return new(false, "不支持的图片格式（仅支持 PNG / JPEG / WebP / BMP / GIF）。", null, false, imageBytes.Length);

        var mode = (targetMode ?? "both").Trim().ToLowerInvariant();
        string? savedPath = null;
        bool copiedClip = false;

        if (mode is "workspace" or "both")
        {
            var baseDir = !string.IsNullOrWhiteSpace(workspaceDir) && Directory.Exists(workspaceDir.Trim())
                ? Path.GetFullPath(workspaceDir.Trim())
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FTC-Mobile-Uploads");
            var uploadDir = Path.Combine(baseDir, ".ftc-mobile-uploads");
            Directory.CreateDirectory(uploadDir);

            var safeHint = SanitizeFileStem(fileNameHint);
            var finalName = $"{safeHint}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}{ext}";
            savedPath = Path.Combine(uploadDir, finalName);
            File.WriteAllBytes(savedPath, imageBytes);
        }

        if (mode is "clipboard" or "both")
        {
            copiedClip = RunOnSta(() =>
            {
                using var ms = new MemoryStream(imageBytes);
                using var img = Image.FromStream(ms);
                Clipboard.SetImage(img);
            }, out _);

            // If clipboard image failed (e.g. WebP not natively decoded by GDI+), put file drop list / path on clipboard
            if (!copiedClip && !string.IsNullOrWhiteSpace(savedPath))
            {
                copiedClip = RunOnSta(() => Clipboard.SetText(savedPath), out _);
            }
        }

        var parts = new List<string>(2);
        if (savedPath is not null) parts.Add($"已保存至 {savedPath}");
        if (copiedClip) parts.Add("已写入电脑剪贴板（可直接 Ctrl+V）");
        if (parts.Count == 0)
            return new(false, "传图未写入任何目标。", null, false, imageBytes.Length);

        return new(true, string.Join("，", parts), savedPath, copiedClip, imageBytes.Length);
    }

    public static string? DetectImageExtension(ReadOnlySpan<byte> data, string? fileNameHint)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return ".png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ".jpg";
        if (data.Length >= 6 && data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46) return ".gif";
        if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D) return ".bmp";
        if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46
            && data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50) return ".webp";
        return null;
    }

    private static string SanitizeFileStem(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "mobile-img";
        var stem = Path.GetFileNameWithoutExtension(raw.Trim());
        var sb = new StringBuilder(32);
        foreach (char c in stem)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
            if (sb.Length >= 28) break;
        }
        return sb.Length > 0 ? sb.ToString() : "mobile-img";
    }

    private static bool RunOnSta(Action action, out string? error)
    {
        string? capturedErr = null;
        bool ok = false;
        var t = new Thread(() =>
        {
            try { action(); ok = true; }
            catch (Exception ex) { capturedErr = ex.Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        if (!t.Join(4000)) { error = "STA 剪贴板超时"; return false; }
        error = capturedErr;
        return ok;
    }
}
