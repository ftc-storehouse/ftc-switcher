using System.Drawing;
using System.Text.Json;

namespace FtcSwitcher.Remote;

internal enum VirtualDisplayOrientation
{
    Portrait = 0,
    Landscape = 1
}

internal enum VirtualDisplayPlacementSide
{
    Right = 0,
    Left = 1,
    Top = 2,
    Bottom = 3
}

internal enum VirtualDisplayEdgeAlignment
{
    Start = 0,
    Center = 1,
    End = 2
}

internal enum VirtualDisplayPlanRejectReason
{
    None = 0,
    InvalidDimensions = 1,
    DimensionsOutOfRange = 2,
    InvalidDpi = 3,
    InvalidRefreshRate = 4,
    InvalidOrientation = 5
}

internal enum WindowRestoreState
{
    Normal = 0,
    Maximized = 1,
    Minimized = 2
}

internal readonly record struct PhoneDisplaySpec(
    int PhysicalWidth,
    int PhysicalHeight,
    int Dpi,
    VirtualDisplayOrientation Orientation = VirtualDisplayOrientation.Portrait,
    int RefreshHz = VirtualDisplayPlanner.DefaultRefreshHz,
    bool PixelExactOneToOne = true);

internal readonly record struct VirtualDisplayProfile(
    int Width,
    int Height,
    int Dpi,
    int ScalePercent,
    VirtualDisplayOrientation Orientation,
    int RefreshHz,
    bool PixelExactOneToOne,
    bool WidthAlignedToEven,
    bool HeightAlignedToEven,
    int RequestedWidth,
    int RequestedHeight,
    int RequestedRefreshHz,
    bool RefreshRateClamped)
{
    public int EffectiveWindowsDpi => (int)Math.Round(VirtualDisplayPlanner.StandardDpi * ScalePercent / 100.0);
    public int LogicalWidth => Math.Max(1, (int)Math.Round(Width * (double)VirtualDisplayPlanner.StandardDpi / Dpi));
    public int LogicalHeight => Math.Max(1, (int)Math.Round(Height * (double)VirtualDisplayPlanner.StandardDpi / Dpi));
    public long PixelCount => (long)Width * Height;
}

internal readonly record struct VirtualDisplayPlanResult(
    bool Success,
    VirtualDisplayPlanRejectReason RejectReason,
    VirtualDisplayProfile? Profile,
    string Message);

internal readonly record struct PhysicalDisplayInfo(
    string DisplayId,
    string DeviceName,
    Rectangle Bounds,
    Rectangle WorkArea,
    int Dpi,
    bool IsPrimary,
    bool IsAttached = true)
{
    public Rectangle EffectiveWorkArea =>
        WorkArea.Width > 0 && WorkArea.Height > 0 ? WorkArea : Bounds;
}

internal readonly record struct VirtualDisplayLayout(
    Rectangle Bounds,
    Rectangle WorkArea,
    Rectangle PhysicalBoundingBox,
    VirtualDisplayPlacementSide PlacementSide,
    VirtualDisplayEdgeAlignment EdgeAlignment,
    string? AnchorDisplayId);

internal readonly record struct WindowMigrationEntry(
    long Hwnd,
    string? WindowTitle,
    string OriginalDisplayId,
    int OriginalDpi,
    Rectangle OriginalNormalBounds,
    Rectangle OriginalBounds,
    WindowRestoreState RestoreState,
    DateTimeOffset MigratedAtUtc,
    string SessionId);

internal readonly record struct WindowRestorePlan(
    long Hwnd,
    string? WindowTitle,
    string TargetDisplayId,
    Rectangle TargetNormalBounds,
    Rectangle TargetBounds,
    WindowRestoreState TargetState,
    int TargetDpi,
    bool FellBackToPrimary,
    bool ClampedToWorkArea,
    string Reason);

/// <summary>
/// Implements SR-3 / R-03 planning logic:
/// 1. Validates phone display specs and produces even-aligned 1:1 portrait/landscape <see cref="VirtualDisplayProfile"/>s
///    with a safe refresh-rate cap.
/// 2. Places the virtual display strictly outside the bounding box of all attached physical monitors (zero overlap).
/// 3. Computes target IDE window rectangles and safe restore plans (including primary-monitor fallback when the
///    original physical monitor has been unplugged).
/// </summary>
internal static class VirtualDisplayPlanner
{
    public const int StandardDpi = 96;
    public const int MinDimensionPx = 320;
    public const int MaxDimensionPx = 7680;
    public const long MaxTotalPixels = 7680L * 4320L;
    public const int MinDpi = 96;
    public const int MaxDpi = 960;
    public const int MinScalePercent = 100;
    public const int MaxScalePercent = 500;
    public const int ScaleStepPercent = 25;
    public const int MinRefreshHz = 24;
    public const int DefaultRefreshHz = 60;
    public const int DefaultMaxSafeRefreshHz = 120;
    public const int HardMaxRefreshHz = 480;
    public const int MinRestoredWindowWidth = 200;
    public const int MinRestoredWindowHeight = 120;
    public const int FallbackWindowWidth = 1080;
    public const int FallbackWindowHeight = 720;

    public static VirtualDisplayPlanResult PlanProfile(
        PhoneDisplaySpec spec,
        int maxSafeRefreshHz = DefaultMaxSafeRefreshHz)
    {
        if (spec.PhysicalWidth <= 0 || spec.PhysicalHeight <= 0)
        {
            return new VirtualDisplayPlanResult(
                false,
                VirtualDisplayPlanRejectReason.InvalidDimensions,
                null,
                $"手机物理分辨率必须为正整数（收到 {spec.PhysicalWidth}x{spec.PhysicalHeight}）。");
        }

        if (spec.PhysicalWidth < MinDimensionPx || spec.PhysicalWidth > MaxDimensionPx
            || spec.PhysicalHeight < MinDimensionPx || spec.PhysicalHeight > MaxDimensionPx)
        {
            return new VirtualDisplayPlanResult(
                false,
                VirtualDisplayPlanRejectReason.DimensionsOutOfRange,
                null,
                $"分辨率 {spec.PhysicalWidth}x{spec.PhysicalHeight} 超出允许边界（单边 {MinDimensionPx}..{MaxDimensionPx} px）。");
        }

        long rawPixels = (long)spec.PhysicalWidth * spec.PhysicalHeight;
        if (rawPixels > MaxTotalPixels)
        {
            return new VirtualDisplayPlanResult(
                false,
                VirtualDisplayPlanRejectReason.DimensionsOutOfRange,
                null,
                $"总像素数 {rawPixels} 超过上限 {MaxTotalPixels}（8K UHD）。");
        }

        if (spec.Dpi < MinDpi || spec.Dpi > MaxDpi)
        {
            return new VirtualDisplayPlanResult(
                false,
                VirtualDisplayPlanRejectReason.InvalidDpi,
                null,
                $"DPI {spec.Dpi} 超出允许边界（{MinDpi}..{MaxDpi}）。");
        }

        if (spec.RefreshHz < MinRefreshHz || spec.RefreshHz > HardMaxRefreshHz)
        {
            return new VirtualDisplayPlanResult(
                false,
                VirtualDisplayPlanRejectReason.InvalidRefreshRate,
                null,
                $"刷新率 {spec.RefreshHz} Hz 超出允许边界（{MinRefreshHz}..{HardMaxRefreshHz} Hz）。");
        }

        if (!Enum.IsDefined(spec.Orientation))
        {
            return new VirtualDisplayPlanResult(
                false,
                VirtualDisplayPlanRejectReason.InvalidOrientation,
                null,
                $"不支持的屏幕方向枚举值：{(int)spec.Orientation}。");
        }

        int orientedWidth;
        int orientedHeight;
        if (spec.Orientation == VirtualDisplayOrientation.Portrait)
        {
            orientedWidth = Math.Min(spec.PhysicalWidth, spec.PhysicalHeight);
            orientedHeight = Math.Max(spec.PhysicalWidth, spec.PhysicalHeight);
        }
        else
        {
            orientedWidth = Math.Max(spec.PhysicalWidth, spec.PhysicalHeight);
            orientedHeight = Math.Min(spec.PhysicalWidth, spec.PhysicalHeight);
        }

        // Align down to even pixels for hardware encoder (H.264/HEVC/AV1) & IDD compatibility
        // without exceeding the phone's physical panel or MaxDimensionPx/MaxTotalPixels.
        int alignedWidth = AlignDownToEven(orientedWidth);
        int alignedHeight = AlignDownToEven(orientedHeight);
        bool widthAligned = alignedWidth != orientedWidth;
        bool heightAligned = alignedHeight != orientedHeight;

        int effectiveCap = Math.Clamp(maxSafeRefreshHz, MinRefreshHz, HardMaxRefreshHz);
        int refreshHz = Math.Min(spec.RefreshHz, effectiveCap);
        bool clamped = refreshHz != spec.RefreshHz;

        int scalePercent = ComputeWindowsScalePercent(spec.Dpi);

        var profile = new VirtualDisplayProfile(
            Width: alignedWidth,
            Height: alignedHeight,
            Dpi: spec.Dpi,
            ScalePercent: scalePercent,
            Orientation: spec.Orientation,
            RefreshHz: refreshHz,
            PixelExactOneToOne: spec.PixelExactOneToOne,
            WidthAlignedToEven: widthAligned,
            HeightAlignedToEven: heightAligned,
            RequestedWidth: orientedWidth,
            RequestedHeight: orientedHeight,
            RequestedRefreshHz: spec.RefreshHz,
            RefreshRateClamped: clamped);

        string note = widthAligned || heightAligned
            ? $"（已偶数对齐：{orientedWidth}x{orientedHeight} -> {alignedWidth}x{alignedHeight}）"
            : string.Empty;
        string hzNote = clamped ? $"（刷新率已限幅至安全上限 {refreshHz} Hz）" : string.Empty;

        return new VirtualDisplayPlanResult(
            true,
            VirtualDisplayPlanRejectReason.None,
            profile,
            $"已规划 {spec.Orientation} 虚拟副屏 {alignedWidth}x{alignedHeight}@{refreshHz}Hz，DPI={spec.Dpi}（{scalePercent}%）{note}{hzNote}。");
    }

    public static int AlignDownToEven(int value) => value & ~1;

    public static int ComputeWindowsScalePercent(int dpi)
    {
        double raw = dpi * 100.0 / StandardDpi;
        int snapped = (int)Math.Round(raw / ScaleStepPercent, MidpointRounding.AwayFromZero) * ScaleStepPercent;
        return Math.Clamp(snapped, MinScalePercent, MaxScalePercent);
    }

    public static VirtualDisplayLayout PlanTopologyLayout(
        IReadOnlyList<PhysicalDisplayInfo>? physicalDisplays,
        VirtualDisplayProfile profile,
        VirtualDisplayPlacementSide preferredSide = VirtualDisplayPlacementSide.Right,
        VirtualDisplayEdgeAlignment alignment = VirtualDisplayEdgeAlignment.Start,
        int gapPx = 0,
        int reservedTopInsetPx = 0,
        int reservedBottomInsetPx = 0,
        int reservedLeftInsetPx = 0,
        int reservedRightInsetPx = 0)
    {
        if (profile.Width <= 0 || profile.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(profile), "Virtual display profile dimensions must be positive.");

        int gap = Math.Max(0, gapPx);
        var attached = CollectAttachedDisplays(physicalDisplays);

        Rectangle bbox = Rectangle.Empty;
        string? anchorId = null;
        int x = 0;
        int y = 0;

        if (attached.Count > 0)
        {
            int minX = attached[0].Bounds.Left;
            int minY = attached[0].Bounds.Top;
            int maxX = attached[0].Bounds.Right;
            int maxY = attached[0].Bounds.Bottom;
            anchorId = attached[0].DisplayId;

            for (int i = 0; i < attached.Count; i++)
            {
                var d = attached[i];
                if (d.Bounds.Left < minX) minX = d.Bounds.Left;
                if (d.Bounds.Top < minY) minY = d.Bounds.Top;
                if (d.Bounds.Right > maxX) maxX = d.Bounds.Right;
                if (d.Bounds.Bottom > maxY) maxY = d.Bounds.Bottom;
                if (d.IsPrimary) anchorId = d.DisplayId;
            }

            bbox = Rectangle.FromLTRB(minX, minY, maxX, maxY);

            switch (preferredSide)
            {
                case VirtualDisplayPlacementSide.Left:
                    x = bbox.Left - gap - profile.Width;
                    y = AlignAxis(bbox.Top, bbox.Height, profile.Height, alignment);
                    break;
                case VirtualDisplayPlacementSide.Top:
                    x = AlignAxis(bbox.Left, bbox.Width, profile.Width, alignment);
                    y = bbox.Top - gap - profile.Height;
                    break;
                case VirtualDisplayPlacementSide.Bottom:
                    x = AlignAxis(bbox.Left, bbox.Width, profile.Width, alignment);
                    y = bbox.Bottom + gap;
                    break;
                case VirtualDisplayPlacementSide.Right:
                default:
                    preferredSide = VirtualDisplayPlacementSide.Right;
                    x = bbox.Right + gap;
                    y = AlignAxis(bbox.Top, bbox.Height, profile.Height, alignment);
                    break;
            }
        }

        var bounds = new Rectangle(x, y, profile.Width, profile.Height);
        var workArea = ApplyInsets(bounds, reservedLeftInsetPx, reservedTopInsetPx, reservedRightInsetPx, reservedBottomInsetPx);

        return new VirtualDisplayLayout(
            Bounds: bounds,
            WorkArea: workArea,
            PhysicalBoundingBox: bbox,
            PlacementSide: preferredSide,
            EdgeAlignment: alignment,
            AnchorDisplayId: anchorId);
    }

    public static bool HasOverlapWithAttachedDisplays(
        Rectangle candidate,
        IReadOnlyList<PhysicalDisplayInfo>? physicalDisplays)
    {
        if (candidate.Width <= 0 || candidate.Height <= 0 || physicalDisplays is null || physicalDisplays.Count == 0)
            return false;

        for (int i = 0; i < physicalDisplays.Count; i++)
        {
            var d = physicalDisplays[i];
            if (!d.IsAttached || d.Bounds.Width <= 0 || d.Bounds.Height <= 0)
                continue;
            var inter = Rectangle.Intersect(candidate, d.Bounds);
            if (inter.Width > 0 && inter.Height > 0)
                return true;
        }

        return false;
    }

    public static Rectangle ComputeTargetWindowRect(
        VirtualDisplayLayout layout,
        int paddingPx = 0,
        int topReservePx = 0,
        bool fillWorkArea = true,
        Size? preferredSize = null)
    {
        var baseArea = layout.WorkArea.Width > 0 && layout.WorkArea.Height > 0
            ? Rectangle.Intersect(layout.Bounds, layout.WorkArea)
            : layout.Bounds;
        if (baseArea.Width <= 0 || baseArea.Height <= 0)
            baseArea = layout.Bounds;
        if (baseArea.Width <= 0 || baseArea.Height <= 0)
            return Rectangle.Empty;

        int pad = Math.Max(0, paddingPx);
        int topReserve = Math.Max(0, topReservePx);
        var usable = ApplyInsets(baseArea, pad, pad + topReserve, pad, pad);

        if (fillWorkArea || preferredSize is null)
            return usable;

        int targetW = Math.Clamp(preferredSize.Value.Width, 1, usable.Width);
        int targetH = Math.Clamp(preferredSize.Value.Height, 1, usable.Height);
        int targetX = usable.Left + (usable.Width - targetW) / 2;
        int targetY = usable.Top + (usable.Height - targetH) / 2;
        return new Rectangle(targetX, targetY, targetW, targetH);
    }

    public static WindowRestorePlan PlanWindowRestore(
        WindowMigrationEntry entry,
        IReadOnlyList<PhysicalDisplayInfo>? currentPhysicalDisplays)
    {
        var attached = CollectAttachedDisplays(currentPhysicalDisplays);

        if (attached.Count == 0)
        {
            int w = ClampDimension(entry.OriginalNormalBounds.Width, FallbackWindowWidth, 1280, MinRestoredWindowWidth);
            int h = ClampDimension(entry.OriginalNormalBounds.Height, FallbackWindowHeight, 720, MinRestoredWindowHeight);
            var safe = new Rectangle(0, 0, w, h);
            return new WindowRestorePlan(
                Hwnd: entry.Hwnd,
                WindowTitle: entry.WindowTitle,
                TargetDisplayId: string.Empty,
                TargetNormalBounds: safe,
                TargetBounds: safe,
                TargetState: entry.RestoreState,
                TargetDpi: entry.OriginalDpi > 0 ? entry.OriginalDpi : StandardDpi,
                FellBackToPrimary: true,
                ClampedToWorkArea: true,
                Reason: "当前未检测到任何已连接的实体显示器，已回落至安全原点矩形。");
        }

        PhysicalDisplayInfo? matched = null;
        if (!string.IsNullOrWhiteSpace(entry.OriginalDisplayId))
        {
            for (int i = 0; i < attached.Count; i++)
            {
                if (string.Equals(attached[i].DisplayId, entry.OriginalDisplayId, StringComparison.OrdinalIgnoreCase))
                {
                    matched = attached[i];
                    break;
                }
            }
        }

        bool fellBack = matched is null;
        PhysicalDisplayInfo target = matched ?? SelectPrimaryDisplay(attached);
        Rectangle safeWork = target.EffectiveWorkArea;
        if (safeWork.Width <= 0 || safeWork.Height <= 0)
            safeWork = target.Bounds;

        Rectangle sourceNormal = entry.OriginalNormalBounds.Width > 0 && entry.OriginalNormalBounds.Height > 0
            ? entry.OriginalNormalBounds
            : entry.OriginalBounds;

        Rectangle fittedNormal = FitRectInsideWorkArea(sourceNormal, safeWork, centerIfDisjoint: fellBack, out bool clamped);
        Rectangle targetBounds = entry.RestoreState == WindowRestoreState.Maximized
            ? safeWork
            : fittedNormal;
        if (entry.RestoreState == WindowRestoreState.Maximized && targetBounds != entry.OriginalBounds)
            clamped = true;

        int targetDpi = target.Dpi > 0 ? target.Dpi : (entry.OriginalDpi > 0 ? entry.OriginalDpi : StandardDpi);
        string reason = fellBack
            ? $"原实体显示器 {entry.OriginalDisplayId} 已断开或拔出，已自动回落至主实体显示器 {target.DisplayId} 的安全可见工作区。"
            : clamped
                ? $"已归还至原实体显示器 {target.DisplayId}，并将越界窗口裁剪回安全可见工作区。"
                : $"已按账本原样归还至原实体显示器 {target.DisplayId}。";

        return new WindowRestorePlan(
            Hwnd: entry.Hwnd,
            WindowTitle: entry.WindowTitle,
            TargetDisplayId: target.DisplayId,
            TargetNormalBounds: fittedNormal,
            TargetBounds: targetBounds,
            TargetState: entry.RestoreState,
            TargetDpi: targetDpi,
            FellBackToPrimary: fellBack,
            ClampedToWorkArea: clamped,
            Reason: reason);
    }

    internal static List<PhysicalDisplayInfo> CollectAttachedDisplays(IReadOnlyList<PhysicalDisplayInfo>? displays)
    {
        var result = new List<PhysicalDisplayInfo>();
        if (displays is null) return result;
        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            if (d.IsAttached && d.Bounds.Width > 0 && d.Bounds.Height > 0)
                result.Add(d);
        }
        return result;
    }

    internal static PhysicalDisplayInfo SelectPrimaryDisplay(IReadOnlyList<PhysicalDisplayInfo> attached)
    {
        for (int i = 0; i < attached.Count; i++)
        {
            if (attached[i].IsPrimary)
                return attached[i];
        }
        return attached[0];
    }

    private static int AlignAxis(int origin, int referenceLength, int candidateLength, VirtualDisplayEdgeAlignment alignment) =>
        alignment switch
        {
            VirtualDisplayEdgeAlignment.Center => origin + (referenceLength - candidateLength) / 2,
            VirtualDisplayEdgeAlignment.End => origin + referenceLength - candidateLength,
            _ => origin
        };

    private static Rectangle ApplyInsets(Rectangle bounds, int left, int top, int right, int bottom)
    {
        int l = Math.Max(0, left);
        int t = Math.Max(0, top);
        int r = Math.Max(0, right);
        int b = Math.Max(0, bottom);

        int maxHoriz = Math.Max(0, bounds.Width - 1);
        if (l + r > maxHoriz)
        {
            l = Math.Min(l, maxHoriz);
            r = Math.Max(0, maxHoriz - l);
        }

        int maxVert = Math.Max(0, bounds.Height - 1);
        if (t + b > maxVert)
        {
            t = Math.Min(t, maxVert);
            b = Math.Max(0, maxVert - t);
        }

        return new Rectangle(
            bounds.Left + l,
            bounds.Top + t,
            Math.Max(1, bounds.Width - l - r),
            Math.Max(1, bounds.Height - t - b));
    }

    private static Rectangle FitRectInsideWorkArea(
        Rectangle source,
        Rectangle workArea,
        bool centerIfDisjoint,
        out bool clamped)
    {
        int w = ClampDimension(source.Width, FallbackWindowWidth, workArea.Width, MinRestoredWindowWidth);
        int h = ClampDimension(source.Height, FallbackWindowHeight, workArea.Height, MinRestoredWindowHeight);

        int x;
        int y;
        if (source.Width <= 0 || source.Height <= 0)
        {
            x = workArea.Left + (workArea.Width - w) / 2;
            y = workArea.Top + (workArea.Height - h) / 2;
        }
        else if (centerIfDisjoint && !workArea.IntersectsWith(source))
        {
            x = workArea.Left + (workArea.Width - w) / 2;
            y = workArea.Top + (workArea.Height - h) / 2;
        }
        else
        {
            x = Math.Clamp(source.Left, workArea.Left, workArea.Right - w);
            y = Math.Clamp(source.Top, workArea.Top, workArea.Bottom - h);
        }

        var fitted = new Rectangle(x, y, w, h);
        clamped = fitted != source;
        return fitted;
    }

    private static int ClampDimension(int value, int fallback, int maxAllowed, int minPreferred)
    {
        int max = Math.Max(1, maxAllowed);
        int min = Math.Min(Math.Max(1, minPreferred), max);
        int candidate = value > 0 ? value : fallback;
        return Math.Clamp(candidate, min, max);
    }
}

/// <summary>
/// Thread-safe, atomic-persisted write-ahead ledger tracking windows migrated onto a virtual display.
/// Stored under the local <c>cache/</c> directory by default so machine-local monitor IDs and HWNDs
/// stay strictly excluded from cloud/P2P sync (08 §2).
/// </summary>
internal sealed class WindowMigrationLedger
{
    public const int SchemaVersion = 1;
    public const string DefaultLedgerFileName = "virtual-display-window-ledger.json";

    private sealed class PersistedRect
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public static PersistedRect From(Rectangle r) => new() { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
        public Rectangle ToRectangle() => new(X, Y, Width, Height);
    }

    private sealed class PersistedEntry
    {
        public long Hwnd { get; set; }
        public string? WindowTitle { get; set; }
        public string OriginalDisplayId { get; set; } = string.Empty;
        public int OriginalDpi { get; set; } = VirtualDisplayPlanner.StandardDpi;
        public PersistedRect OriginalNormalBounds { get; set; } = new();
        public PersistedRect OriginalBounds { get; set; } = new();
        public WindowRestoreState RestoreState { get; set; }
        public DateTimeOffset MigratedAtUtc { get; set; }
        public string SessionId { get; set; } = string.Empty;

        public static PersistedEntry From(WindowMigrationEntry e) => new()
        {
            Hwnd = e.Hwnd,
            WindowTitle = e.WindowTitle,
            OriginalDisplayId = e.OriginalDisplayId ?? string.Empty,
            OriginalDpi = e.OriginalDpi,
            OriginalNormalBounds = PersistedRect.From(e.OriginalNormalBounds),
            OriginalBounds = PersistedRect.From(e.OriginalBounds),
            RestoreState = e.RestoreState,
            MigratedAtUtc = e.MigratedAtUtc,
            SessionId = e.SessionId ?? string.Empty
        };

        public WindowMigrationEntry ToDomain() => new(
            Hwnd: Hwnd,
            WindowTitle: WindowTitle,
            OriginalDisplayId: OriginalDisplayId ?? string.Empty,
            OriginalDpi: OriginalDpi > 0 ? OriginalDpi : VirtualDisplayPlanner.StandardDpi,
            OriginalNormalBounds: (OriginalNormalBounds ?? new PersistedRect()).ToRectangle(),
            OriginalBounds: (OriginalBounds ?? new PersistedRect()).ToRectangle(),
            RestoreState: Enum.IsDefined(RestoreState) ? RestoreState : WindowRestoreState.Normal,
            MigratedAtUtc: MigratedAtUtc,
            SessionId: SessionId ?? string.Empty);
    }

    private sealed class PersistedLedgerState
    {
        public int Version { get; set; } = SchemaVersion;
        public string? ActiveSessionId { get; set; }
        public string? ActiveVirtualDisplayId { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
        public List<PersistedEntry> Entries { get; set; } = new();
    }

    private readonly object _gate = new();
    private readonly Dictionary<long, WindowMigrationEntry> _entries = new();
    private readonly List<long> _order = new();
    private string? _activeSessionId;
    private string? _activeVirtualDisplayId;

    public string? StoragePath { get; }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public bool HasPendingEntries
    {
        get { lock (_gate) return _entries.Count > 0; }
    }

    public bool HasPendingSessionContext
    {
        get { lock (_gate) return _entries.Count > 0 || !string.IsNullOrWhiteSpace(_activeVirtualDisplayId); }
    }

    public string? ActiveSessionId
    {
        get { lock (_gate) return _activeSessionId; }
    }

    public string? ActiveVirtualDisplayId
    {
        get { lock (_gate) return _activeVirtualDisplayId; }
    }

    public WindowMigrationLedger(string? storagePath = null)
    {
        StoragePath = string.IsNullOrWhiteSpace(storagePath) ? null : storagePath;
    }

    public static string GetDefaultLedgerPath(string? appDataOverride = null) =>
        Path.Combine(SwitcherSettings.GetAppDataRoot(appDataOverride), "cache", DefaultLedgerFileName);

    public static WindowMigrationLedger LoadOrCreate(string? storagePath = null, string? appDataOverride = null)
    {
        string path = string.IsNullOrWhiteSpace(storagePath)
            ? GetDefaultLedgerPath(appDataOverride)
            : storagePath;
        var ledger = new WindowMigrationLedger(path);
        ledger.Reload();
        return ledger;
    }

    public void SetSessionContext(string? sessionId, string? virtualDisplayId, bool persist = true)
    {
        lock (_gate)
        {
            _activeSessionId = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId.Trim();
            _activeVirtualDisplayId = string.IsNullOrWhiteSpace(virtualDisplayId) ? null : virtualDisplayId.Trim();
            if (persist) PersistLocked();
        }
    }

    /// <summary>
    /// Records the window's original physical-display snapshot before migration.
    /// If the window handle is already present in the ledger, the original snapshot is preserved
    /// so repeated migrations never overwrite its true physical home with the virtual display.
    /// </summary>
    public bool RecordMigration(WindowMigrationEntry entry, bool persist = true)
    {
        if (entry.Hwnd == 0)
            throw new ArgumentOutOfRangeException(nameof(entry), "Window handle (Hwnd) cannot be zero.");

        lock (_gate)
        {
            if (_entries.ContainsKey(entry.Hwnd))
                return false;

            _entries.Add(entry.Hwnd, entry);
            _order.Add(entry.Hwnd);
            if (persist) PersistLocked();
            return true;
        }
    }

    public bool TryGetEntry(long hwnd, out WindowMigrationEntry entry)
    {
        lock (_gate)
            return _entries.TryGetValue(hwnd, out entry);
    }

    public bool Remove(long hwnd, bool persist = true)
    {
        lock (_gate)
        {
            if (!_entries.Remove(hwnd))
                return false;
            _order.Remove(hwnd);
            if (persist) PersistLocked();
            return true;
        }
    }

    public void Clear(bool clearSessionContext = true, bool persist = true)
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
            if (clearSessionContext)
            {
                _activeSessionId = null;
                _activeVirtualDisplayId = null;
            }
            if (persist) PersistLocked();
        }
    }

    public IReadOnlyList<WindowMigrationEntry> GetEntries()
    {
        lock (_gate)
        {
            var list = new List<WindowMigrationEntry>(_order.Count);
            for (int i = 0; i < _order.Count; i++)
            {
                if (_entries.TryGetValue(_order[i], out var e))
                    list.Add(e);
            }
            return list;
        }
    }

    public IReadOnlyList<WindowRestorePlan> BuildRestorePlans(IReadOnlyList<PhysicalDisplayInfo>? currentPhysicalDisplays)
    {
        var entries = GetEntries();
        var plans = new List<WindowRestorePlan>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
            plans.Add(VirtualDisplayPlanner.PlanWindowRestore(entries[i], currentPhysicalDisplays));
        return plans;
    }

    public void Save()
    {
        lock (_gate)
            PersistLocked();
    }

    public bool Reload()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
            _activeSessionId = null;
            _activeVirtualDisplayId = null;

            if (string.IsNullOrWhiteSpace(StoragePath) || !File.Exists(StoragePath))
                return false;

            try
            {
                var json = AtomicIo.ReadTextShared(StoragePath);
                var state = JsonSerializer.Deserialize<PersistedLedgerState>(json, JsonRead.Indented);
                if (state is null) return false;

                _activeSessionId = string.IsNullOrWhiteSpace(state.ActiveSessionId) ? null : state.ActiveSessionId.Trim();
                _activeVirtualDisplayId = string.IsNullOrWhiteSpace(state.ActiveVirtualDisplayId) ? null : state.ActiveVirtualDisplayId.Trim();

                if (state.Entries is not null)
                {
                    for (int i = 0; i < state.Entries.Count; i++)
                    {
                        var item = state.Entries[i];
                        if (item is null || item.Hwnd == 0) continue;
                        var domain = item.ToDomain();
                        if (_entries.TryAdd(domain.Hwnd, domain))
                            _order.Add(domain.Hwnd);
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private void PersistLocked()
    {
        if (string.IsNullOrWhiteSpace(StoragePath))
            return;

        var state = new PersistedLedgerState
        {
            Version = SchemaVersion,
            ActiveSessionId = _activeSessionId,
            ActiveVirtualDisplayId = _activeVirtualDisplayId,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Entries = new List<PersistedEntry>(_order.Count)
        };

        for (int i = 0; i < _order.Count; i++)
        {
            if (_entries.TryGetValue(_order[i], out var e))
                state.Entries.Add(PersistedEntry.From(e));
        }

        AtomicIo.WriteText(StoragePath, JsonSerializer.Serialize(state, JsonRead.Indented));
    }
}
