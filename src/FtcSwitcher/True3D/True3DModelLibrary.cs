namespace FtcSwitcher.True3D;

internal readonly record struct True3DModelEntry(
    string Id,
    string DisplayName,
    string FilePath,
    string Tag,
    bool IsBuiltIn,
    string DefaultArtifactPrimaryHex,
    string DefaultArtifactSecondaryHex,
    True3DArtifactKind DefaultArtifact);

/// <summary>
/// Pure-C# (zero D3D11 dependency) catalog &amp; file manager for built-in CC0 anime .vrm models
/// and user-imported .vrm / .glb models stored under %LOCALAPPDATA%\FtcSwitcher\models\.
/// </summary>
internal static class True3DModelLibrary
{
    public const string BuiltInPrefix = "builtin:";

    public static string GetUserModelsDir(string? appDataRoot = null)
    {
        var dir = Path.Combine(SwitcherSettings.GetAppDataRoot(appDataRoot), "models");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string? ResolveBuiltInModelsDir()
    {
        // 1. Packaged models/ next to FtcSwitcher.exe
        var appModels = Path.Combine(AppContext.BaseDirectory, "models");
        if (Directory.Exists(appModels) && Directory.EnumerateFiles(appModels, "*.vrm").Any())
            return appModels;

        // 2. Development repo assets/models/
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
            {
                var devModels = Path.Combine(dir.FullName, "assets", "models");
                if (Directory.Exists(devModels) && Directory.EnumerateFiles(devModels, "*.vrm").Any())
                    return devModels;
            }
        }
        catch { }

        return null;
    }

    /// <summary>
    /// Resolves a stored ExternalModelPath (supports portable `builtin:Sendagaya_Shino.vrm` tokens OR absolute user paths).
    /// </summary>
    public static string? ResolveModelFilePath(string? storedPath, string? appDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            // Default to first available built-in CC0 anime VRM model!
            var list = ListAllModels(appDataRoot);
            return list.Count > 0 ? list[0].FilePath : null;
        }

        if (storedPath.StartsWith(BuiltInPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var fileName = storedPath[BuiltInPrefix.Length..].Trim();
            var dir = ResolveBuiltInModelsDir();
            if (dir is not null)
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate)) return candidate;
            }
            var fallback = ListAllModels(appDataRoot);
            return fallback.Count > 0 ? fallback[0].FilePath : null;
        }

        if (File.Exists(storedPath)) return storedPath;

        // Also check user models folder by basename in case synced across machines
        var baseName = Path.GetFileName(storedPath);
        if (!string.IsNullOrWhiteSpace(baseName))
        {
            var userCand = Path.Combine(GetUserModelsDir(appDataRoot), baseName);
            if (File.Exists(userCand)) return userCand;
            var builtDir = ResolveBuiltInModelsDir();
            if (builtDir is not null)
            {
                var builtCand = Path.Combine(builtDir, baseName);
                if (File.Exists(builtCand)) return builtCand;
            }
        }

        return null;
    }

    public static IReadOnlyList<True3DModelEntry> ListAllModels(string? appDataRoot = null)
    {
        var result = new List<True3DModelEntry>();
        var builtDir = ResolveBuiltInModelsDir();
        if (builtDir is not null)
        {
            AddBuiltInIfExists(result, builtDir, "Sendagaya_Shino.vrm", "千駄谷 篠 · 动漫少女 (CC0)", "官方高精 VRM · 41表情",
                "#38BDF8", "#818CF8", True3DArtifactKind.SeraphSixWings);
            AddBuiltInIfExists(result, builtDir, "Vita.vrm", "维塔 Vita · 元气少女 (CC0)", "官方高精 VRM · 41表情",
                "#EC4899", "#A855F7", True3DArtifactKind.CrystalButterflyWings);
            AddBuiltInIfExists(result, builtDir, "Sendagaya_Shibu.vrm", "千駄谷 渋 · 动漫少年 (CC0)", "官方高精 VRM · 41表情",
                "#06B6D4", "#3B82F6", True3DArtifactKind.CelestialSwordArray);

            // Any other built-in .vrm/.glb dropped in assets/models/
            foreach (var f in Directory.EnumerateFiles(builtDir).Where(IsSupportedModelFile).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var fn = Path.GetFileName(f);
                if (result.Any(e => Path.GetFileName(e.FilePath).Equals(fn, StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(new True3DModelEntry($"{BuiltInPrefix}{fn}", Path.GetFileNameWithoutExtension(f), f, "内置 3D 模型", true, "#38BDF8", "#818CF8", True3DArtifactKind.ApexTwinTechHalo));
            }
        }

        try
        {
            var userDir = GetUserModelsDir(appDataRoot);
            foreach (var f in Directory.EnumerateFiles(userDir).Where(IsSupportedModelFile).OrderByDescending(File.GetLastWriteTimeUtc))
            {
                var ext = Path.GetExtension(f).TrimStart('.').ToUpperInvariant();
                result.Add(new True3DModelEntry(f, Path.GetFileNameWithoutExtension(f), f, $"本地导入 {ext}", false, "#38BDF8", "#818CF8", True3DArtifactKind.SeraphSixWings));
            }
        }
        catch { }

        return result;
    }

    public static bool IsSupportedModelFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".vrm", StringComparison.OrdinalIgnoreCase) || ext.Equals(".glb", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryImportModelFile(string sourcePath, out string importedPath, out string error, string? appDataRoot = null)
    {
        importedPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            error = "未找到所选 3D 模型文件。";
            return false;
        }
        if (!IsSupportedModelFile(sourcePath))
        {
            error = "仅支持导入标准 .vrm 或 .glb 二进制 3D 模型文件。";
            return false;
        }

        try
        {
            // Verify glTF binary magic header ("glTF" v2) without loading D3D11
            using (var fs = File.OpenRead(sourcePath))
            {
                Span<byte> hdr = stackalloc byte[8];
                if (fs.Read(hdr) < 8 || BitConverter.ToUInt32(hdr[..4]) != 0x46546C67 || BitConverter.ToUInt32(hdr[4..8]) != 2)
                {
                    error = "文件头不是有效的二进制 glTF 2.0 / VRM 模型。";
                    return false;
                }
            }

            var userDir = GetUserModelsDir(appDataRoot);
            var safeName = Path.GetFileName(sourcePath);
            var dst = Path.Combine(userDir, safeName);
            if (!Path.GetFullPath(sourcePath).Equals(Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourcePath, dst, overwrite: true);

            importedPath = dst;
            return true;
        }
        catch (Exception ex)
        {
            error = $"导入 3D 模型失败：{ex.Message}";
            return false;
        }
    }

    private static void AddBuiltInIfExists(
        List<True3DModelEntry> list, string dir, string fileName, string displayName, string tag,
        string c1, string c2, True3DArtifactKind defArt)
    {
        var full = Path.Combine(dir, fileName);
        if (File.Exists(full))
            list.Add(new True3DModelEntry($"{BuiltInPrefix}{fileName}", displayName, full, tag, true, c1, c2, defArt));
    }
}
