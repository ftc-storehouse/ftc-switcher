using System.Drawing;
using System.Numerics;

namespace FtcSwitcher.True3D;

internal enum CursorUnavailablePolicy
{
    YieldActiveWindow = 0,
    AutoRetract = 1
}

internal enum SpatialLandingKind
{
    WindowTopEdge = 0,
    TaskbarFallback = 1,
    Retracted = 2
}

internal enum PortalHopKind
{
    None = 0,
    Pending = 1,
    CommitHop = 2,
    OutputLostFallback = 3,
    AllOutputsUnavailable = 4
}

internal readonly record struct SpatialMonitorInfo(
    string MonitorId,
    Rectangle Bounds,
    Rectangle WorkingArea,
    int Dpi = 96,
    bool IsPrimary = false,
    bool IsAvailable = true)
{
    public float DpiScale => Math.Max(48, Dpi) / 96f;

    public bool HasValidGeometry =>
        IsAvailable
        && !string.IsNullOrWhiteSpace(MonitorId)
        && Bounds.Width > 0
        && Bounds.Height > 0;

    public Rectangle EffectiveWorkingArea
    {
        get
        {
            if (WorkingArea.Width <= 0 || WorkingArea.Height <= 0)
                return Bounds;
            var clipped = Rectangle.Intersect(Bounds, WorkingArea);
            return clipped.Width > 0 && clipped.Height > 0 ? clipped : Bounds;
        }
    }
}

/// <summary>
/// Visible desktop window descriptor for deterministic spatial geometry planning.
/// Higher <see cref="ZIndex"/> means closer to the viewer (frontmost) and occludes windows with lower <see cref="ZIndex"/>.
/// </summary>
internal readonly record struct SpatialWindowInfo(
    string WindowId,
    Rectangle Bounds,
    int ZIndex,
    bool IsVisible = true,
    bool IsMinimized = false,
    bool IsActive = false,
    bool IsDockable = true,
    bool IsOccluding = true);

internal readonly record struct WindowTopEdgeSegment(
    string WindowId,
    int ZIndex,
    bool IsActive,
    int Y,
    float LeftX,
    float RightX,
    string MonitorId)
{
    public float Length => Math.Max(0f, RightX - LeftX);
}

internal readonly record struct DesktopSpatialSnapshot(
    IReadOnlyList<SpatialMonitorInfo> Monitors,
    IReadOnlyList<SpatialWindowInfo> Windows,
    Point? CursorPosition,
    string? PreferredWindowId = null,
    string? OutputLostMonitorId = null,
    DateTime? ObservedUtc = null);

internal sealed record DesktopSpatialPlannerOptions
{
    public static DesktopSpatialPlannerOptions Default { get; } = new();

    public float CompanionWidthDip { get; init; } = 128f;
    public float CompanionHeightDip { get; init; } = 160f;
    public float SeatFootWidthDip { get; init; } = 48f;
    public float CursorSafetyRadiusDip { get; init; } = 72f;
    public float InertiaHalfLifeSec { get; init; } = 0.085f;
    public double PortalStabilityDurationSec { get; init; } = 1.0;
    public CursorUnavailablePolicy CursorUnavailablePolicy { get; init; } = CursorUnavailablePolicy.YieldActiveWindow;
    public float ActiveWindowYieldMarginDip { get; init; } = 16f;
}

internal readonly record struct PortalHopCommand(
    PortalHopKind Kind,
    string? FromMonitorId,
    string? ToMonitorId,
    int FromDpi,
    int ToDpi,
    bool DpiChanged,
    bool DisableOldOutputImmediately,
    bool ReconfigureTargetOutputAndDpi,
    double DwellDurationSec,
    double RemainingDwellSec,
    Rectangle DestinationViewportBounds,
    string? Reason);

internal readonly record struct DesktopSpatialPlan(
    string? ActiveMonitorId,
    int ActiveDpi,
    float ActiveDpiScale,
    SpatialLandingKind LandingKind,
    bool ShouldRetract,
    string? DockedWindowId,
    Vector2 TargetAnchor,
    Vector2 SmoothedAnchor,
    Vector2 Velocity,
    Rectangle ViewportBounds,
    bool IsStrictlyWithinSingleMonitor,
    bool CursorAvoidanceApplied,
    bool WindowFallbackTriggered,
    PortalHopCommand PortalHop,
    IReadOnlyList<WindowTopEdgeSegment> VisibleSegments,
    string Reason);

/// <summary>
/// Pure-logic desktop spatial geometry planner and heterogeneous-DPI multi-monitor Portal Hop coordinator
/// (00 §3.1, §5.2 &amp; 06 P-09).
/// Supports injectable clocks and deterministic offline snapshots with zero Win32 P/Invoke dependencies:
/// <list type="bullet">
///   <item>Analytical visible window top-edge snapping with higher-Z-order occlusion culling.</item>
///   <item>DPI-scaled cursor safety zone avoidance and cursor-unavailable auto-retract / active-window yield.</item>
///   <item>Nearest legal landing fallback on window disappearance and critically damped spring inertia.</item>
///   <item>Heterogeneous-DPI Portal Hop (never stitches viewports across monitors; commits only after >= 1.0s stability)
///         plus immediate old-output disable &amp; safe-monitor recovery on unplug or output loss.</item>
/// </list>
/// </summary>
internal sealed class DesktopSpatialPlanner
{
    private const double StabilityEpsilon = 1e-9;

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly DesktopSpatialPlannerOptions _options;

    private bool _initialized;
    private string? _currentMonitorId;
    private int _currentDpi = 96;
    private string? _dockedWindowId;
    private float _smoothedX;
    private float _smoothedY;
    private float _velX;
    private float _velY;
    private DateTime? _lastUpdateUtc;
    private string? _pendingPortalMonitorId;
    private DateTime? _pendingPortalSinceUtc;

    public DesktopSpatialPlanner(
        Func<DateTime>? utcNow = null,
        DesktopSpatialPlannerOptions? options = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _options = options ?? DesktopSpatialPlannerOptions.Default;
    }

    public string? CurrentMonitorId
    {
        get { lock (_gate) return _currentMonitorId; }
    }

    public int CurrentDpi
    {
        get { lock (_gate) return _currentDpi; }
    }

    public string? DockedWindowId
    {
        get { lock (_gate) return _dockedWindowId; }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _initialized = false;
            _currentMonitorId = null;
            _currentDpi = 96;
            _dockedWindowId = null;
            _smoothedX = 0f;
            _smoothedY = 0f;
            _velX = 0f;
            _velY = 0f;
            _lastUpdateUtc = null;
            _pendingPortalMonitorId = null;
            _pendingPortalSinceUtc = null;
        }
    }

    /// <summary>
    /// Computes all unoccluded analytical horizontal top-edge segments on <paramref name="monitor"/>.
    /// Any interval covered by a visible, non-minimized occluding window with strictly higher
    /// <see cref="SpatialWindowInfo.ZIndex"/> is subtracted before filtering by <paramref name="minSeatWidthPx"/>.
    /// </summary>
    public static IReadOnlyList<WindowTopEdgeSegment> ComputeVisibleTopEdgeSegments(
        IReadOnlyList<SpatialWindowInfo>? windows,
        in SpatialMonitorInfo monitor,
        float minSeatWidthPx)
    {
        if (windows is null || windows.Count == 0 || !monitor.HasValidGeometry)
            return Array.Empty<WindowTopEdgeSegment>();

        var wa = monitor.EffectiveWorkingArea;
        float minSpan = Math.Max(1f, minSeatWidthPx);
        var result = new List<WindowTopEdgeSegment>();

        // Collect all visible non-minimized occluders once
        var occluders = new List<SpatialWindowInfo>(windows.Count);
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.IsVisible && !w.IsMinimized && w.IsOccluding && w.Bounds.Width > 0 && w.Bounds.Height > 0)
                occluders.Add(w);
        }

        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (!w.IsVisible || w.IsMinimized || !w.IsDockable || w.Bounds.Width <= 0 || w.Bounds.Height <= 0)
                continue;

            int edgeY = w.Bounds.Top;
            if (edgeY < wa.Top || edgeY > wa.Bottom)
                continue;

            float segLeft = Math.Max(w.Bounds.Left, wa.Left);
            float segRight = Math.Min(w.Bounds.Right, wa.Right);
            if (segRight - segLeft < minSpan)
                continue;

            var cutIntervals = new List<(float Start, float End)>();
            for (int j = 0; j < occluders.Count; j++)
            {
                var occ = occluders[j];
                if (occ.ZIndex <= w.ZIndex)
                    continue;
                if (string.Equals(occ.WindowId, w.WindowId, StringComparison.Ordinal))
                    continue;
                // Strictly covers y = edgeY
                if (occ.Bounds.Top <= edgeY && occ.Bounds.Bottom > edgeY)
                {
                    float oLeft = Math.Max(occ.Bounds.Left, segLeft);
                    float oRight = Math.Min(occ.Bounds.Right, segRight);
                    if (oRight > oLeft)
                        cutIntervals.Add((oLeft, oRight));
                }
            }

            var remaining = SubtractIntervals(segLeft, segRight, cutIntervals);
            for (int k = 0; k < remaining.Count; k++)
            {
                var (a, b) = remaining[k];
                if (b - a >= minSpan)
                {
                    result.Add(new WindowTopEdgeSegment(
                        WindowId: w.WindowId,
                        ZIndex: w.ZIndex,
                        IsActive: w.IsActive,
                        Y: edgeY,
                        LeftX: a,
                        RightX: b,
                        MonitorId: monitor.MonitorId));
                }
            }
        }

        // Highest ZIndex first, then active, then deterministic window id / left-to-right
        result.Sort((a, b) =>
        {
            int cmp = b.ZIndex.CompareTo(a.ZIndex);
            if (cmp != 0) return cmp;
            cmp = b.IsActive.CompareTo(a.IsActive);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(a.WindowId, b.WindowId);
            if (cmp != 0) return cmp;
            return a.LeftX.CompareTo(b.LeftX);
        });

        return result;
    }

    public DesktopSpatialPlan Update(in DesktopSpatialSnapshot snapshot)
    {
        DateTime nowUtc = snapshot.ObservedUtc ?? _utcNow();
        var availableMonitors = CollectAvailableMonitors(snapshot.Monitors, snapshot.OutputLostMonitorId);
        var windows = snapshot.Windows ?? Array.Empty<SpatialWindowInfo>();

        lock (_gate)
        {
            double dtSec = _lastUpdateUtc.HasValue
                ? Math.Clamp((nowUtc - _lastUpdateUtc.Value).TotalSeconds, 0.0, 1.0)
                : 0.0;
            _lastUpdateUtc = nowUtc;

            // 1. No available monitors at all -> immediate retract and disable old output
            if (availableMonitors.Count == 0)
            {
                string? lostMon = _currentMonitorId;
                int lostDpi = _currentDpi;
                _currentMonitorId = null;
                _dockedWindowId = null;
                _pendingPortalMonitorId = null;
                _pendingPortalSinceUtc = null;
                _velX = 0f;
                _velY = 0f;

                var noOutCmd = new PortalHopCommand(
                    Kind: PortalHopKind.AllOutputsUnavailable,
                    FromMonitorId: lostMon,
                    ToMonitorId: null,
                    FromDpi: lostDpi,
                    ToDpi: 96,
                    DpiChanged: false,
                    DisableOldOutputImmediately: true,
                    ReconfigureTargetOutputAndDpi: false,
                    DwellDurationSec: 0.0,
                    RemainingDwellSec: 0.0,
                    DestinationViewportBounds: Rectangle.Empty,
                    Reason: "AllMonitorOutputsUnavailable");

                return new DesktopSpatialPlan(
                    ActiveMonitorId: null,
                    ActiveDpi: 96,
                    ActiveDpiScale: 1f,
                    LandingKind: SpatialLandingKind.Retracted,
                    ShouldRetract: true,
                    DockedWindowId: null,
                    TargetAnchor: new Vector2(_smoothedX, _smoothedY),
                    SmoothedAnchor: new Vector2(_smoothedX, _smoothedY),
                    Velocity: Vector2.Zero,
                    ViewportBounds: Rectangle.Empty,
                    IsStrictlyWithinSingleMonitor: true,
                    CursorAvoidanceApplied: false,
                    WindowFallbackTriggered: false,
                    PortalHop: noOutCmd,
                    VisibleSegments: Array.Empty<WindowTopEdgeSegment>(),
                    Reason: "AllMonitorOutputsUnavailable");
            }

            // 2. Initial binding OR immediate monitor-unplug / output-lost recovery
            PortalHopCommand portalCmd = new(
                Kind: PortalHopKind.None,
                FromMonitorId: _currentMonitorId,
                ToMonitorId: _currentMonitorId,
                FromDpi: _currentDpi,
                ToDpi: _currentDpi,
                DpiChanged: false,
                DisableOldOutputImmediately: false,
                ReconfigureTargetOutputAndDpi: false,
                DwellDurationSec: 0.0,
                RemainingDwellSec: 0.0,
                DestinationViewportBounds: Rectangle.Empty,
                Reason: null);

            bool forceSnap = false;
            SpatialMonitorInfo activeMonitor;

            if (!_initialized || string.IsNullOrWhiteSpace(_currentMonitorId))
            {
                activeMonitor = SelectInitialMonitor(availableMonitors, windows, snapshot.PreferredWindowId);
                _currentMonitorId = activeMonitor.MonitorId;
                _currentDpi = activeMonitor.Dpi;
                _initialized = true;
                forceSnap = true;
            }
            else if (!TryFindMonitor(availableMonitors, _currentMonitorId, out activeMonitor))
            {
                // Monitor unplugged or output lost -> IMMEDIATELY disable old output and fall back to safe monitor (0s wait)
                string lostMonId = _currentMonitorId!;
                int lostDpi = _currentDpi;
                activeMonitor = SelectSafeFallbackMonitor(availableMonitors);
                _currentMonitorId = activeMonitor.MonitorId;
                _currentDpi = activeMonitor.Dpi;
                _pendingPortalMonitorId = null;
                _pendingPortalSinceUtc = null;
                forceSnap = true;

                portalCmd = new PortalHopCommand(
                    Kind: PortalHopKind.OutputLostFallback,
                    FromMonitorId: lostMonId,
                    ToMonitorId: activeMonitor.MonitorId,
                    FromDpi: lostDpi,
                    ToDpi: activeMonitor.Dpi,
                    DpiChanged: lostDpi != activeMonitor.Dpi,
                    DisableOldOutputImmediately: true,
                    ReconfigureTargetOutputAndDpi: true,
                    DwellDurationSec: 0.0,
                    RemainingDwellSec: 0.0,
                    DestinationViewportBounds: Rectangle.Empty,
                    Reason: $"MonitorOutputLost:{lostMonId}->Fallback:{activeMonitor.MonitorId}");
            }
            else
            {
                // Keep DPI synced if same monitor changed DPI live
                _currentDpi = activeMonitor.Dpi;

                // Cancel pending portal if pending destination vanished
                if (_pendingPortalMonitorId is not null && !TryFindMonitor(availableMonitors, _pendingPortalMonitorId, out _))
                {
                    _pendingPortalMonitorId = null;
                    _pendingPortalSinceUtc = null;
                }

                // 3. Check cross-monitor target stability for Portal Hop (>= 1.0s dwell)
                var desiredDest = ResolveDesiredDestinationMonitor(availableMonitors, windows, snapshot.PreferredWindowId, _dockedWindowId);
                if (desiredDest.HasValue
                    && !string.Equals(desiredDest.Value.MonitorId, activeMonitor.MonitorId, StringComparison.OrdinalIgnoreCase))
                {
                    var destMon = desiredDest.Value;
                    if (!string.Equals(_pendingPortalMonitorId, destMon.MonitorId, StringComparison.OrdinalIgnoreCase))
                    {
                        _pendingPortalMonitorId = destMon.MonitorId;
                        _pendingPortalSinceUtc = nowUtc;
                    }

                    double dwellSec = _pendingPortalSinceUtc.HasValue
                        ? Math.Max(0.0, (nowUtc - _pendingPortalSinceUtc.Value).TotalSeconds)
                        : 0.0;
                    double required = Math.Max(0.0, _options.PortalStabilityDurationSec);

                    if (dwellSec + StabilityEpsilon >= required)
                    {
                        // Commit Portal Hop atomically: no cross-viewport pixel stitching!
                        string fromMonId = activeMonitor.MonitorId;
                        int fromDpi = activeMonitor.Dpi;
                        activeMonitor = destMon;
                        _currentMonitorId = destMon.MonitorId;
                        _currentDpi = destMon.Dpi;
                        _pendingPortalMonitorId = null;
                        _pendingPortalSinceUtc = null;
                        forceSnap = true;

                        portalCmd = new PortalHopCommand(
                            Kind: PortalHopKind.CommitHop,
                            FromMonitorId: fromMonId,
                            ToMonitorId: destMon.MonitorId,
                            FromDpi: fromDpi,
                            ToDpi: destMon.Dpi,
                            DpiChanged: fromDpi != destMon.Dpi,
                            DisableOldOutputImmediately: true,
                            ReconfigureTargetOutputAndDpi: true,
                            DwellDurationSec: dwellSec,
                            RemainingDwellSec: 0.0,
                            DestinationViewportBounds: Rectangle.Empty,
                            Reason: $"PortalHopCommitted:{fromMonId}({fromDpi}dpi)->{destMon.MonitorId}({destMon.Dpi}dpi)");
                    }
                    else
                    {
                        // Stay strictly clamped on current monitor during dwell window
                        portalCmd = new PortalHopCommand(
                            Kind: PortalHopKind.Pending,
                            FromMonitorId: activeMonitor.MonitorId,
                            ToMonitorId: destMon.MonitorId,
                            FromDpi: activeMonitor.Dpi,
                            ToDpi: destMon.Dpi,
                            DpiChanged: activeMonitor.Dpi != destMon.Dpi,
                            DisableOldOutputImmediately: false,
                            ReconfigureTargetOutputAndDpi: false,
                            DwellDurationSec: dwellSec,
                            RemainingDwellSec: Math.Max(0.0, required - dwellSec),
                            DestinationViewportBounds: Rectangle.Empty,
                            Reason: $"PortalHopStabilizing:{dwellSec:F2}s/{required:F2}s");
                    }
                }
                else
                {
                    _pendingPortalMonitorId = null;
                    _pendingPortalSinceUtc = null;
                }
            }

            // 4. Resolve analytical segments & legal landing point strictly inside activeMonitor
            float dpiScale = activeMonitor.DpiScale;
            float minSeatWidthPx = Math.Max(8f, _options.SeatFootWidthDip * dpiScale);
            float halfFootPx = minSeatWidthPx * 0.5f;
            int compW = Math.Max(16, (int)Math.Round(_options.CompanionWidthDip * dpiScale));
            int compH = Math.Max(16, (int)Math.Round(_options.CompanionHeightDip * dpiScale));
            float safetyRadiusPx = Math.Max(0f, _options.CursorSafetyRadiusDip * dpiScale);

            var visibleSegments = ComputeVisibleTopEdgeSegments(windows, in activeMonitor, minSeatWidthPx);

            Vector2 referencePos = forceSnap
                ? new Vector2(
                    activeMonitor.EffectiveWorkingArea.Left + activeMonitor.EffectiveWorkingArea.Width * 0.5f,
                    activeMonitor.EffectiveWorkingArea.Bottom)
                : new Vector2(_smoothedX, _smoothedY);

            var resolved = ResolveLandingOnMonitor(
                in activeMonitor,
                windows,
                visibleSegments,
                snapshot.CursorPosition,
                snapshot.PreferredWindowId,
                _dockedWindowId,
                referencePos,
                halfFootPx,
                compW,
                compH,
                safetyRadiusPx);

            if (resolved.ShouldRetract)
            {
                _dockedWindowId = null;
                _velX = 0f;
                _velY = 0f;
                return new DesktopSpatialPlan(
                    ActiveMonitorId: activeMonitor.MonitorId,
                    ActiveDpi: activeMonitor.Dpi,
                    ActiveDpiScale: dpiScale,
                    LandingKind: SpatialLandingKind.Retracted,
                    ShouldRetract: true,
                    DockedWindowId: null,
                    TargetAnchor: new Vector2(_smoothedX, _smoothedY),
                    SmoothedAnchor: new Vector2(_smoothedX, _smoothedY),
                    Velocity: Vector2.Zero,
                    ViewportBounds: Rectangle.Empty,
                    IsStrictlyWithinSingleMonitor: true,
                    CursorAvoidanceApplied: resolved.CursorAvoidanceApplied,
                    WindowFallbackTriggered: resolved.WindowFallbackTriggered,
                    PortalHop: portalCmd,
                    VisibleSegments: visibleSegments,
                    Reason: resolved.Reason);
            }

            _dockedWindowId = resolved.DockedWindowId;

            // 5. Critically damped spring inertia (or atomic snap on init / Portal Hop / output loss)
            if (forceSnap || dtSec <= 1e-6)
            {
                _smoothedX = resolved.TargetAnchor.X;
                _smoothedY = resolved.TargetAnchor.Y;
                _velX = 0f;
                _velY = 0f;
            }
            else
            {
                CriticallyDampedSpring.Step(ref _smoothedX, ref _velX, resolved.TargetAnchor.X, _options.InertiaHalfLifeSec, (float)dtSec);
                CriticallyDampedSpring.Step(ref _smoothedY, ref _velY, resolved.TargetAnchor.Y, _options.InertiaHalfLifeSec, (float)dtSec);
            }

            // Clamp smoothed anchor & viewport strictly inside single monitor (zero cross-viewport stitching!)
            var viewport = BuildSingleMonitorViewport(in activeMonitor, _smoothedX, _smoothedY, compW, compH);
            bool strictlyInside = activeMonitor.Bounds.Contains(viewport);

            if (portalCmd.Kind is PortalHopKind.CommitHop or PortalHopKind.OutputLostFallback)
                portalCmd = portalCmd with { DestinationViewportBounds = viewport };

            return new DesktopSpatialPlan(
                ActiveMonitorId: activeMonitor.MonitorId,
                ActiveDpi: activeMonitor.Dpi,
                ActiveDpiScale: dpiScale,
                LandingKind: resolved.LandingKind,
                ShouldRetract: false,
                DockedWindowId: _dockedWindowId,
                TargetAnchor: resolved.TargetAnchor,
                SmoothedAnchor: new Vector2(_smoothedX, _smoothedY),
                Velocity: new Vector2(_velX, _velY),
                ViewportBounds: viewport,
                IsStrictlyWithinSingleMonitor: strictlyInside,
                CursorAvoidanceApplied: resolved.CursorAvoidanceApplied,
                WindowFallbackTriggered: resolved.WindowFallbackTriggered,
                PortalHop: portalCmd,
                VisibleSegments: visibleSegments,
                Reason: resolved.Reason);
        }
    }

    private readonly record struct ResolvedMonitorLanding(
        SpatialLandingKind LandingKind,
        bool ShouldRetract,
        string? DockedWindowId,
        Vector2 TargetAnchor,
        bool CursorAvoidanceApplied,
        bool WindowFallbackTriggered,
        string Reason);

    private ResolvedMonitorLanding ResolveLandingOnMonitor(
        in SpatialMonitorInfo monitor,
        IReadOnlyList<SpatialWindowInfo> windows,
        IReadOnlyList<WindowTopEdgeSegment> visibleSegments,
        Point? cursorPos,
        string? preferredWindowId,
        string? currentDockedWindowId,
        Vector2 referencePos,
        float halfFootPx,
        int compW,
        int compH,
        float safetyRadiusPx)
    {
        var wa = monitor.EffectiveWorkingArea;

        // Cursor unavailable -> AutoRetract or YieldActiveWindow (00 §5.2)
        if (!cursorPos.HasValue)
        {
            if (_options.CursorUnavailablePolicy == CursorUnavailablePolicy.AutoRetract)
            {
                return new ResolvedMonitorLanding(
                    SpatialLandingKind.Retracted,
                    ShouldRetract: true,
                    DockedWindowId: null,
                    TargetAnchor: referencePos,
                    CursorAvoidanceApplied: false,
                    WindowFallbackTriggered: false,
                    Reason: "CursorUnavailable_AutoRetract");
            }

            return ResolveYieldActiveWindowLanding(in monitor, windows, visibleSegments, referencePos, halfFootPx, compW, compH);
        }

        Point cursor = cursorPos.Value;
        bool hadDockedWindow = !string.IsNullOrWhiteSpace(currentDockedWindowId);
        bool dockedWindowStillPresent = hadDockedWindow && HasSegmentForWindow(visibleSegments, currentDockedWindowId!);

        // Priority 1: Preferred window (explicit) or Active window on this monitor
        string? priorityWindowId = ResolvePriorityWindowOnMonitor(visibleSegments, preferredWindowId);
        if (priorityWindowId is not null)
        {
            if (TryPickSafePointOnWindow(
                visibleSegments, priorityWindowId, referencePos, cursor, halfFootPx, compH, safetyRadiusPx,
                out var pt, out bool dodged))
            {
                bool switchedFromDisappeared = hadDockedWindow
                    && !dockedWindowStillPresent
                    && !string.Equals(priorityWindowId, currentDockedWindowId, StringComparison.Ordinal);
                return new ResolvedMonitorLanding(
                    SpatialLandingKind.WindowTopEdge,
                    ShouldRetract: false,
                    DockedWindowId: priorityWindowId,
                    TargetAnchor: pt,
                    CursorAvoidanceApplied: dodged,
                    WindowFallbackTriggered: switchedFromDisappeared,
                    Reason: dodged ? "WindowTopEdge_CursorDodged" : "WindowTopEdge_Snapped");
            }
        }

        // Priority 2: Keep current docked window if still visible & safe
        if (dockedWindowStillPresent && !string.Equals(currentDockedWindowId, priorityWindowId, StringComparison.Ordinal))
        {
            if (TryPickSafePointOnWindow(
                visibleSegments, currentDockedWindowId!, referencePos, cursor, halfFootPx, compH, safetyRadiusPx,
                out var pt, out bool dodged))
            {
                return new ResolvedMonitorLanding(
                    SpatialLandingKind.WindowTopEdge,
                    ShouldRetract: false,
                    DockedWindowId: currentDockedWindowId,
                    TargetAnchor: pt,
                    CursorAvoidanceApplied: dodged,
                    WindowFallbackTriggered: false,
                    Reason: dodged ? "DockedWindow_CursorDodged" : "DockedWindow_Held");
            }
        }

        // Priority 3: Nearest legal landing point across all remaining unoccluded window top edges + taskbar
        bool fallbackTriggered = hadDockedWindow && !dockedWindowStillPresent;
        bool foundNearest = false;
        float bestDistSq = float.PositiveInfinity;
        SpatialLandingKind bestKind = SpatialLandingKind.TaskbarFallback;
        string? bestWindowId = null;
        Vector2 bestAnchor = default;
        bool bestDodged = false;

        for (int i = 0; i < visibleSegments.Count; i++)
        {
            var seg = visibleSegments[i];
            if (TryPickClosestSafePointOnSegment(
                seg.LeftX, seg.RightX, seg.Y, referencePos, cursor, halfFootPx, compH, safetyRadiusPx,
                out float safeX, out bool dodged))
            {
                float dx = safeX - referencePos.X;
                float dy = seg.Y - referencePos.Y;
                float distSq = dx * dx + dy * dy;
                if (!foundNearest || distSq < bestDistSq)
                {
                    foundNearest = true;
                    bestDistSq = distSq;
                    bestKind = SpatialLandingKind.WindowTopEdge;
                    bestWindowId = seg.WindowId;
                    bestAnchor = new Vector2(safeX, seg.Y);
                    bestDodged = dodged;
                }
            }
        }

        // Always include monitor taskbar bottom edge as legal fallback candidate
        if (TryPickClosestSafePointOnSegment(
            wa.Left, wa.Right, wa.Bottom, referencePos, cursor, halfFootPx, compH, safetyRadiusPx,
            out float tbX, out bool tbDodged))
        {
            float dx = tbX - referencePos.X;
            float dy = wa.Bottom - referencePos.Y;
            float distSq = dx * dx + dy * dy;
            // When recovering from a disappeared window, pick strictly nearest legal landing point (window or taskbar).
            // When no window existed yet, prefer any valid window segment first; use taskbar if no window segment is safe.
            if (!foundNearest || (fallbackTriggered && distSq < bestDistSq))
            {
                foundNearest = true;
                bestDistSq = distSq;
                bestKind = SpatialLandingKind.TaskbarFallback;
                bestWindowId = null;
                bestAnchor = new Vector2(tbX, wa.Bottom);
                bestDodged = tbDodged;
            }
        }

        if (!foundNearest)
        {
            return new ResolvedMonitorLanding(
                SpatialLandingKind.Retracted,
                ShouldRetract: true,
                DockedWindowId: null,
                TargetAnchor: referencePos,
                CursorAvoidanceApplied: true,
                WindowFallbackTriggered: fallbackTriggered,
                Reason: "NoSafeLandingSpot_Retracted");
        }

        string reason = fallbackTriggered
            ? (bestKind == SpatialLandingKind.TaskbarFallback ? "DockedWindowDisappeared_TaskbarFallback" : "DockedWindowDisappeared_NearestWindowFallback")
            : (bestKind == SpatialLandingKind.TaskbarFallback
                ? (bestDodged ? "TaskbarFallback_CursorDodged" : "TaskbarFallback")
                : (bestDodged ? "NearestWindow_CursorDodged" : "NearestWindow_Snapped"));

        return new ResolvedMonitorLanding(
            bestKind,
            ShouldRetract: false,
            DockedWindowId: bestWindowId,
            TargetAnchor: bestAnchor,
            CursorAvoidanceApplied: bestDodged,
            WindowFallbackTriggered: fallbackTriggered,
            Reason: reason);
    }

    private ResolvedMonitorLanding ResolveYieldActiveWindowLanding(
        in SpatialMonitorInfo monitor,
        IReadOnlyList<SpatialWindowInfo> windows,
        IReadOnlyList<WindowTopEdgeSegment> visibleSegments,
        Vector2 referencePos,
        float halfFootPx,
        int compW,
        int compH)
    {
        var wa = monitor.EffectiveWorkingArea;
        SpatialWindowInfo? activeWin = null;
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.IsVisible && !w.IsMinimized && w.IsActive && w.Bounds.IntersectsWith(monitor.Bounds))
            {
                activeWin = w;
                break;
            }
        }

        if (!activeWin.HasValue)
        {
            // No active window to collide with -> sit calmly on taskbar working area edge
            float x = Math.Clamp(referencePos.X, wa.Left + halfFootPx, Math.Max(wa.Left + halfFootPx, wa.Right - halfFootPx));
            return new ResolvedMonitorLanding(
                SpatialLandingKind.TaskbarFallback,
                ShouldRetract: false,
                DockedWindowId: null,
                TargetAnchor: new Vector2(x, wa.Bottom),
                CursorAvoidanceApplied: false,
                WindowFallbackTriggered: false,
                Reason: "CursorUnavailable_NoActiveWindow_Taskbar");
        }

        int pad = Math.Max(0, (int)Math.Round(_options.ActiveWindowYieldMarginDip * monitor.DpiScale));
        var forbidden = Rectangle.Inflate(activeWin.Value.Bounds, pad, pad);

        // Try non-active visible window segments whose resulting viewport does not intersect active window
        bool found = false;
        float bestDistSq = float.PositiveInfinity;
        SpatialLandingKind bestKind = SpatialLandingKind.TaskbarFallback;
        string? bestWinId = null;
        Vector2 bestAnchor = default;

        for (int i = 0; i < visibleSegments.Count; i++)
        {
            var seg = visibleSegments[i];
            if (string.Equals(seg.WindowId, activeWin.Value.WindowId, StringComparison.Ordinal))
                continue;

            float minX = seg.LeftX + halfFootPx;
            float maxX = seg.RightX - halfFootPx;
            if (minX > maxX) continue;

            float[] candidates = [Math.Clamp(referencePos.X, minX, maxX), minX, maxX];
            foreach (float cx in candidates)
            {
                var vp = BuildSingleMonitorViewport(in monitor, cx, seg.Y, compW, compH);
                if (!vp.IntersectsWith(forbidden))
                {
                    float dx = cx - referencePos.X;
                    float dy = seg.Y - referencePos.Y;
                    float distSq = dx * dx + dy * dy;
                    if (!found || distSq < bestDistSq)
                    {
                        found = true;
                        bestDistSq = distSq;
                        bestKind = SpatialLandingKind.WindowTopEdge;
                        bestWinId = seg.WindowId;
                        bestAnchor = new Vector2(cx, seg.Y);
                    }
                }
            }
        }

        // Also check taskbar left/right/nearest spots outside the active window horizontal span
        float tbMinX = wa.Left + halfFootPx;
        float tbMaxX = wa.Right - halfFootPx;
        if (tbMinX <= tbMaxX)
        {
            var taskbarExclusions = new List<(float Start, float End)>();
            // If companion standing on taskbar vertically intersects forbidden rect, exclude horizontal overlap
            if (wa.Bottom > forbidden.Top && (wa.Bottom - compH) < forbidden.Bottom)
                taskbarExclusions.Add((forbidden.Left - compW * 0.5f, forbidden.Right + compW * 0.5f));

            var safeIntervals = SubtractIntervals(tbMinX, tbMaxX, taskbarExclusions);
            foreach (var (a, b) in safeIntervals)
            {
                if (a > b) continue;
                float cx = Math.Clamp(referencePos.X, a, b);
                var vp = BuildSingleMonitorViewport(in monitor, cx, wa.Bottom, compW, compH);
                if (!vp.IntersectsWith(forbidden))
                {
                    float dx = cx - referencePos.X;
                    float dy = wa.Bottom - referencePos.Y;
                    float distSq = dx * dx + dy * dy;
                    if (!found || distSq < bestDistSq)
                    {
                        found = true;
                        bestDistSq = distSq;
                        bestKind = SpatialLandingKind.TaskbarFallback;
                        bestWinId = null;
                        bestAnchor = new Vector2(cx, wa.Bottom);
                    }
                }
            }
        }

        if (!found)
        {
            return new ResolvedMonitorLanding(
                SpatialLandingKind.Retracted,
                ShouldRetract: true,
                DockedWindowId: null,
                TargetAnchor: referencePos,
                CursorAvoidanceApplied: false,
                WindowFallbackTriggered: false,
                Reason: "CursorUnavailable_ActiveWindowCoversMonitor_AutoRetract");
        }

        return new ResolvedMonitorLanding(
            bestKind,
            ShouldRetract: false,
            DockedWindowId: bestWinId,
            TargetAnchor: bestAnchor,
            CursorAvoidanceApplied: false,
            WindowFallbackTriggered: false,
            Reason: "CursorUnavailable_YieldedActiveWindow");
    }

    private static bool TryPickSafePointOnWindow(
        IReadOnlyList<WindowTopEdgeSegment> visibleSegments,
        string windowId,
        Vector2 referencePos,
        Point cursor,
        float halfFootPx,
        int compH,
        float safetyRadiusPx,
        out Vector2 bestPoint,
        out bool cursorDodged)
    {
        bool found = false;
        float bestDistSq = float.PositiveInfinity;
        bestPoint = default;
        cursorDodged = false;

        for (int i = 0; i < visibleSegments.Count; i++)
        {
            var seg = visibleSegments[i];
            if (!string.Equals(seg.WindowId, windowId, StringComparison.Ordinal))
                continue;

            if (TryPickClosestSafePointOnSegment(
                seg.LeftX, seg.RightX, seg.Y, referencePos, cursor, halfFootPx, compH, safetyRadiusPx,
                out float safeX, out bool dodged))
            {
                float dx = safeX - referencePos.X;
                float dy = seg.Y - referencePos.Y;
                float distSq = dx * dx + dy * dy;
                if (!found || distSq < bestDistSq)
                {
                    found = true;
                    bestDistSq = distSq;
                    bestPoint = new Vector2(safeX, seg.Y);
                    cursorDodged = dodged;
                }
            }
        }

        return found;
    }

    private static bool TryPickClosestSafePointOnSegment(
        float segLeft,
        float segRight,
        float segY,
        Vector2 referencePos,
        Point cursor,
        float halfFootPx,
        int compH,
        float safetyRadiusPx,
        out float safeX,
        out bool cursorDodged)
    {
        float minX = segLeft + halfFootPx;
        float maxX = segRight - halfFootPx;
        if (minX > maxX)
        {
            safeX = 0f;
            cursorDodged = false;
            return false;
        }

        float desiredX = Math.Clamp(referencePos.X, minX, maxX);
        if (safetyRadiusPx <= 0f)
        {
            safeX = desiredX;
            cursorDodged = false;
            return true;
        }

        // Check vertical distance from cursor to companion torso spine [segY - bodySpan, segY]
        float bodyTopY = segY - compH * 0.65f;
        float closestSpineY = Math.Clamp(cursor.Y, bodyTopY, segY);
        float dy = cursor.Y - closestSpineY;

        if (Math.Abs(dy) >= safetyRadiusPx)
        {
            safeX = desiredX;
            cursorDodged = false;
            return true;
        }

        float dx = MathF.Sqrt(Math.Max(0f, safetyRadiusPx * safetyRadiusPx - dy * dy)) + 0.5f;
        float exLeft = cursor.X - dx;
        float exRight = cursor.X + dx;

        if (desiredX <= exLeft || desiredX >= exRight)
        {
            safeX = desiredX;
            cursorDodged = false;
            return true;
        }

        var safeIntervals = SubtractIntervals(minX, maxX, [(exLeft, exRight)]);
        if (safeIntervals.Count == 0)
        {
            safeX = 0f;
            cursorDodged = true;
            return false;
        }

        float bestX = 0f;
        float bestDist = float.PositiveInfinity;
        for (int i = 0; i < safeIntervals.Count; i++)
        {
            var (a, b) = safeIntervals[i];
            if (a > b) continue;
            float candidate = Math.Clamp(desiredX, a, b);
            float dist = Math.Abs(candidate - desiredX);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestX = candidate;
            }
        }

        if (float.IsPositiveInfinity(bestDist))
        {
            safeX = 0f;
            cursorDodged = true;
            return false;
        }

        safeX = bestX;
        cursorDodged = true;
        return true;
    }

    private static Rectangle BuildSingleMonitorViewport(
        in SpatialMonitorInfo monitor,
        float anchorX,
        float anchorY,
        int compW,
        int compH)
    {
        int w = Math.Min(compW, monitor.Bounds.Width);
        int h = Math.Min(compH, monitor.Bounds.Height);
        int rawLeft = (int)Math.Round(anchorX - w * 0.5f);
        int rawTop = (int)Math.Round(anchorY - h);

        int maxLeft = Math.Max(monitor.Bounds.Left, monitor.Bounds.Right - w);
        int maxTop = Math.Max(monitor.Bounds.Top, monitor.Bounds.Bottom - h);

        int left = Math.Clamp(rawLeft, monitor.Bounds.Left, maxLeft);
        int top = Math.Clamp(rawTop, monitor.Bounds.Top, maxTop);
        return new Rectangle(left, top, w, h);
    }

    private static List<(float Start, float End)> SubtractIntervals(
        float baseStart,
        float baseEnd,
        List<(float Start, float End)> cuts)
    {
        var output = new List<(float Start, float End)>();
        if (baseEnd < baseStart)
            return output;
        if (cuts.Count == 0)
        {
            output.Add((baseStart, baseEnd));
            return output;
        }

        cuts.Sort((a, b) => a.Start.CompareTo(b.Start));
        float cursor = baseStart;

        for (int i = 0; i < cuts.Count; i++)
        {
            var (cStart, cEnd) = cuts[i];
            if (cEnd <= cursor)
                continue;
            if (cStart >= baseEnd)
                break;

            if (cStart > cursor)
                output.Add((cursor, Math.Min(cStart, baseEnd)));

            cursor = Math.Max(cursor, cEnd);
            if (cursor >= baseEnd)
                break;
        }

        if (cursor <= baseEnd && (output.Count == 0 || cursor < baseEnd || (baseStart == baseEnd && cursor == baseEnd)))
        {
            if (cursor < baseEnd || (cuts.All(c => c.End <= baseStart || c.Start >= baseEnd)))
                output.Add((cursor, baseEnd));
        }

        return output;
    }

    private static List<SpatialMonitorInfo> CollectAvailableMonitors(
        IReadOnlyList<SpatialMonitorInfo>? monitors,
        string? outputLostMonitorId)
    {
        var list = new List<SpatialMonitorInfo>();
        if (monitors is null)
            return list;

        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            if (!m.HasValidGeometry)
                continue;
            if (!string.IsNullOrWhiteSpace(outputLostMonitorId)
                && string.Equals(m.MonitorId, outputLostMonitorId, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(m);
        }
        return list;
    }

    private static bool TryFindMonitor(
        List<SpatialMonitorInfo> monitors,
        string monitorId,
        out SpatialMonitorInfo found)
    {
        for (int i = 0; i < monitors.Count; i++)
        {
            if (string.Equals(monitors[i].MonitorId, monitorId, StringComparison.OrdinalIgnoreCase))
            {
                found = monitors[i];
                return true;
            }
        }
        found = default;
        return false;
    }

    private static SpatialMonitorInfo SelectSafeFallbackMonitor(List<SpatialMonitorInfo> monitors)
    {
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
                return monitors[i];
        }
        return monitors[0];
    }

    private SpatialMonitorInfo SelectInitialMonitor(
        List<SpatialMonitorInfo> monitors,
        IReadOnlyList<SpatialWindowInfo> windows,
        string? preferredWindowId)
    {
        var dest = ResolveDesiredDestinationMonitor(monitors, windows, preferredWindowId, currentDockedWindowId: null);
        return dest ?? SelectSafeFallbackMonitor(monitors);
    }

    private SpatialMonitorInfo? ResolveDesiredDestinationMonitor(
        List<SpatialMonitorInfo> monitors,
        IReadOnlyList<SpatialWindowInfo> windows,
        string? preferredWindowId,
        string? currentDockedWindowId)
    {
        SpatialWindowInfo? targetWin = null;

        // 1. Explicit preferred window
        if (!string.IsNullOrWhiteSpace(preferredWindowId))
            targetWin = FindDockableWindow(windows, preferredWindowId!);

        // 2. Active visible dockable window (highest ZIndex if multiple flagged active)
        if (!targetWin.HasValue)
        {
            int bestZ = int.MinValue;
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                if (w.IsVisible && !w.IsMinimized && w.IsDockable && w.IsActive && w.Bounds.Width > 0 && w.Bounds.Height > 0)
                {
                    if (!targetWin.HasValue || w.ZIndex > bestZ)
                    {
                        targetWin = w;
                        bestZ = w.ZIndex;
                    }
                }
            }
        }

        // 3. Previously docked window (if still visible)
        if (!targetWin.HasValue && !string.IsNullOrWhiteSpace(currentDockedWindowId))
            targetWin = FindDockableWindow(windows, currentDockedWindowId!);

        if (!targetWin.HasValue)
            return null;

        // Pick the single monitor holding the largest overlap area with targetWin
        SpatialMonitorInfo? bestMon = null;
        long bestArea = 0;
        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            var inter = Rectangle.Intersect(m.Bounds, targetWin.Value.Bounds);
            long area = (long)Math.Max(0, inter.Width) * Math.Max(0, inter.Height);
            if (area > bestArea)
            {
                bestArea = area;
                bestMon = m;
            }
        }

        return bestMon;
    }

    private static SpatialWindowInfo? FindDockableWindow(IReadOnlyList<SpatialWindowInfo> windows, string windowId)
    {
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.IsVisible && !w.IsMinimized && w.IsDockable && w.Bounds.Width > 0 && w.Bounds.Height > 0
                && string.Equals(w.WindowId, windowId, StringComparison.Ordinal))
            {
                return w;
            }
        }
        return null;
    }

    private static string? ResolvePriorityWindowOnMonitor(
        IReadOnlyList<WindowTopEdgeSegment> visibleSegments,
        string? preferredWindowId)
    {
        if (!string.IsNullOrWhiteSpace(preferredWindowId) && HasSegmentForWindow(visibleSegments, preferredWindowId!))
            return preferredWindowId;

        for (int i = 0; i < visibleSegments.Count; i++)
        {
            if (visibleSegments[i].IsActive)
                return visibleSegments[i].WindowId;
        }
        return null;
    }

    private static bool HasSegmentForWindow(IReadOnlyList<WindowTopEdgeSegment> segments, string windowId)
    {
        for (int i = 0; i < segments.Count; i++)
        {
            if (string.Equals(segments[i].WindowId, windowId, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
