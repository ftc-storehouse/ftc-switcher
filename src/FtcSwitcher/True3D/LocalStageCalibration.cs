using System.Text.Json;
using System.Text.Json.Serialization;

namespace FtcSwitcher.True3D;

/// <summary>
/// Cross-machine syncable semantic work manifest.
/// Strictly excludes resolution, refresh rate, GPU identifiers, local file paths, and device calibration.
/// </summary>
internal sealed record StageWorkManifest(
    string Schema,
    string CharacterId,
    string DefaultMotionId,
    long DurationUs,
    Dictionary<string, long> MarkersUs,
    string? AudioCueId);

/// <summary>
/// Machine-local stage calibration profile (NEVER synced across devices; excluded by <see cref="CloudSyncFilter"/>).
/// </summary>
internal sealed record LocalDeviceCalibration(
    int SchemaVersion,
    string AdapterDescription,
    uint VendorId,
    uint DeviceId,
    string DriverVersion,
    StageBackendKind Backend,
    int DisplayRefreshHz,
    StageQualityTier InitialTier,
    StageQualityTier CurrentTier,
    StageQualityTier? UserMaxTier,
    double TargetIdleFps,
    double TargetInteractFps,
    double TargetSkillFps,
    string? LastDowngradeReason,
    DateTime UpdatedUtc)
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "stage-calibration.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ResolveDefaultPath(string? appDataOverride = null)
    {
        var root = !string.IsNullOrWhiteSpace(appDataOverride)
            ? appDataOverride
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FtcSwitcher");
        return Path.Combine(root, DefaultFileName);
    }

    /// <summary>
    /// Recommends initial quality tier and integer-divided refresh targets from local GPU &amp; display specs.
    /// Does not make cross-machine assumptions; unknown or low-VRAM hardware starts conservatively in PowerSaver.
    /// </summary>
    public static LocalDeviceCalibration RecommendInitialTier(
        string adapterDescription,
        uint vendorId,
        ulong dedicatedVideoMemoryBytes,
        int refreshHz)
    {
        var desc = (adapterDescription ?? string.Empty).Trim();
        int hz = Math.Clamp(refreshHz <= 0 ? 60 : refreshHz, 30, 480);

        bool isRtx50 = desc.Contains("RTX 50", StringComparison.OrdinalIgnoreCase);
        bool isGt730 = desc.Contains("GT 730", StringComparison.OrdinalIgnoreCase);
        const ulong gib = 1UL << 30;

        StageQualityTier initial;
        if (!isGt730 && (isRtx50 || dedicatedVideoMemoryBytes >= 12UL * gib))
        {
            initial = StageQualityTier.Quality;
        }
        else if (isGt730 || dedicatedVideoMemoryBytes <= 4UL * gib || string.IsNullOrEmpty(desc))
        {
            initial = StageQualityTier.PowerSaver;
        }
        else
        {
            initial = StageQualityTier.Balanced;
        }

        double idleFps, interactFps, skillFps;
        if (initial == StageQualityTier.PowerSaver)
        {
            // Integer refresh-rate divisors (e.g., 99 Hz -> 99/4=24.75, 99/2=49.5, 99/3=33.0)
            idleFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 25.0)), 2);
            interactFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 50.0)), 2);
            skillFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 33.0)), 2);
        }
        else if (initial == StageQualityTier.Quality)
        {
            idleFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 30.0)), 2);
            interactFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 60.0)), 2);
            skillFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 60.0)), 2);
        }
        else
        {
            idleFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 30.0)), 2);
            interactFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 50.0)), 2);
            skillFps = Math.Round(hz / (double)Math.Max(1, (int)Math.Round(hz / 45.0)), 2);
        }

        return new LocalDeviceCalibration(
            SchemaVersion: CurrentSchemaVersion,
            AdapterDescription: desc,
            VendorId: vendorId,
            DeviceId: 0,
            DriverVersion: string.Empty,
            Backend: StageBackendKind.LegacyD3D11,
            DisplayRefreshHz: hz,
            InitialTier: initial,
            CurrentTier: initial,
            UserMaxTier: null,
            TargetIdleFps: idleFps,
            TargetInteractFps: interactFps,
            TargetSkillFps: skillFps,
            LastDowngradeReason: null,
            UpdatedUtc: DateTime.UtcNow);
    }

    public static string Serialize(LocalDeviceCalibration calibration) =>
        JsonSerializer.Serialize(calibration, JsonOptions);

    public static LocalDeviceCalibration? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<LocalDeviceCalibration>(json, JsonOptions); }
        catch { return null; }
    }

    public static void SaveToFile(LocalDeviceCalibration calibration, string? path = null)
    {
        var target = string.IsNullOrWhiteSpace(path) ? ResolveDefaultPath() : path;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(target, Serialize(calibration));
    }

    public static LocalDeviceCalibration? LoadFromFile(string? path = null)
    {
        var target = string.IsNullOrWhiteSpace(path) ? ResolveDefaultPath() : path;
        if (!File.Exists(target)) return null;
        try { return Deserialize(File.ReadAllText(target)); }
        catch { return null; }
    }
}
