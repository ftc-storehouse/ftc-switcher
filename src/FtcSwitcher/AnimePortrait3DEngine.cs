using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency real-time 3D anime portrait rendering engine:
/// performs automatic studio-backdrop foreground segmentation (hair-safe flood-fill + color decontamination),
/// pre-bakes 3D spherical convex bulge + per-pixel Sobel normal-map volumetric lighting + cast shadow + rim mask,
/// and renders 7-layer depth-sorted 3D parallax spheres with Fresnel crystal dome, caustics bounce, extruded bevel,
/// figure pop-out bust, hologram scan/prism, and interactive mouse tilt.
/// </summary>
internal static partial class AnimePortrait3DEngine
{
    public static readonly (AvatarPortrait3DStyle Style, string Label, string ShortDesc, bool IsFlagship4D)[] Styles =
    [
        (AvatarPortrait3DStyle.NakedEyeHalo3D, "❖ 裸眼 3D · 功德神环（主推）", "2.5D 分层景深视差 + 背后 256° 双层悬浮科技额度环 + 4D 微动", true),
        (AvatarPortrait3DStyle.CrystalSphere3D, "✦ 水晶球 3D", "保留经典 · 凸镜球面折射 + 玻璃高光 + 焦散彩光", false),
        (AvatarPortrait3DStyle.FigurePopOut3D, "◈ 手办破框 3D", "保留经典 · 加厚立体边框 + 人物悬浮破框 + 压环投影", false),
        (AvatarPortrait3DStyle.Hologram3D, "⚡ 全息幻影 3D", "保留经典 · 深空能量腔 + 全息网格 + 棱镜重影", false),
        (AvatarPortrait3DStyle.StudioRelief3D, "◎ 景深浮雕 3D", "保留经典 · 影棚双色体积光 + 强浮雕法线 + 金属边", false)
    ];

    public static bool IsNakedEye4DStyle(AvatarPortrait3DStyle style) =>
        style == AvatarPortrait3DStyle.NakedEyeHalo3D;

    private sealed class Portrait3DAssets : IDisposable
    {
        public Bitmap? MainSubjectBmp { get; }
        public Bitmap? CastShadowBmp { get; }
        public Bitmap? PopOutUpperBmp { get; }
        public bool HasCleanCutout { get; }
        public float SubjectTopRatio { get; }

        // Compact 1-byte quantized 2.5D POM + DoF + contour-crispness buffers (allocated ONLY for NakedEyeHalo3D; ~576KB at 256px)
        public int SourceWidth { get; }
        public int SourceHeight { get; }
        public byte[]? BlendedBgra { get; }
        public byte[]? DepthMapByte { get; }
        public byte[]? AlphaMaskByte { get; }
        public sbyte[]? NormalXByte { get; }
        public sbyte[]? NormalYByte { get; }
        public byte[]? NormalZByte { get; }
        public byte[]? EdgeRimByte { get; }

        public Portrait3DAssets(
            Bitmap? mainSubject,
            Bitmap? castShadow,
            Bitmap? popOutUpper,
            bool hasCleanCutout,
            float subjectTopRatio,
            int sourceWidth = 0,
            int sourceHeight = 0,
            byte[]? blendedBgra = null,
            byte[]? depthMapByte = null,
            byte[]? alphaMaskByte = null,
            sbyte[]? normalXByte = null,
            sbyte[]? normalYByte = null,
            byte[]? normalZByte = null,
            byte[]? edgeRimByte = null)
        {
            MainSubjectBmp = mainSubject;
            CastShadowBmp = castShadow;
            PopOutUpperBmp = popOutUpper;
            HasCleanCutout = hasCleanCutout;
            SubjectTopRatio = subjectTopRatio;
            SourceWidth = sourceWidth;
            SourceHeight = sourceHeight;
            BlendedBgra = blendedBgra;
            DepthMapByte = depthMapByte;
            AlphaMaskByte = alphaMaskByte;
            NormalXByte = normalXByte;
            NormalYByte = normalYByte;
            NormalZByte = normalZByte;
            EdgeRimByte = edgeRimByte;
        }

        public void Dispose()
        {
            try { MainSubjectBmp?.Dispose(); } catch { }
            try { CastShadowBmp?.Dispose(); } catch { }
            try { PopOutUpperBmp?.Dispose(); } catch { }
        }
    }

    private const int MaxFull3DCache = 3;
    private const int MaxThumb3DCache = 48;

    private static readonly object Cache3DLock = new();
    private static readonly LinkedList<string> Full3DOrder = new();
    private static readonly Dictionary<string, (Portrait3DAssets Assets, LinkedListNode<string> Node)> Full3DCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Thumb3DOrder = new();
    private static readonly Dictionary<string, (Portrait3DAssets Assets, LinkedListNode<string> Node)> Thumb3DCache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearThumbnailCache()
    {
        lock (Cache3DLock)
        {
            foreach (var v in Thumb3DCache.Values) v.Assets.Dispose();
            Thumb3DCache.Clear();
            Thumb3DOrder.Clear();
        }
    }

    public static void TrimToActiveOnly(string? keepPortraitId)
    {
        var prefix = string.IsNullOrWhiteSpace(keepPortraitId) ? null : keepPortraitId.Trim() + "|";
        lock (Cache3DLock)
        {
            foreach (var v in Thumb3DCache.Values) v.Assets.Dispose();
            Thumb3DCache.Clear();
            Thumb3DOrder.Clear();

            var toRemove = new List<string>();
            foreach (var k in Full3DCache.Keys)
            {
                if (prefix is null || !k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    toRemove.Add(k);
            }
            // Keep at most 1 matching active full entry in idle background mode
            bool keptOne = false;
            foreach (var k in Full3DCache.Keys)
            {
                if (prefix is not null && k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (!keptOne) keptOne = true;
                    else toRemove.Add(k);
                }
            }
            foreach (var k in toRemove)
            {
                if (Full3DCache.Remove(k, out var item))
                {
                    Full3DOrder.Remove(item.Node);
                    item.Assets.Dispose();
                }
            }
        }
        ReleaseThreadScratchBuffer();
    }

    public static void ClearAllCaches()
    {
        lock (Cache3DLock)
        {
            foreach (var v in Full3DCache.Values) v.Assets.Dispose();
            Full3DCache.Clear();
            Full3DOrder.Clear();
            foreach (var v in Thumb3DCache.Values) v.Assets.Dispose();
            Thumb3DCache.Clear();
            Thumb3DOrder.Clear();
        }
        ReleaseThreadScratchBuffer();
    }

    public static void InvalidateKey(string portraitId)
    {
        lock (Cache3DLock)
        {
            RemoveMatchingUnsafe(Full3DCache, Full3DOrder, portraitId);
            RemoveMatchingUnsafe(Thumb3DCache, Thumb3DOrder, portraitId);
        }
    }

    public static void Paint3DPortraitOrb(
        Graphics g,
        RectangleF orbRect,
        AvatarRecipe recipe,
        double? quotaPct,
        string shortChipText,
        Color themeAccent,
        SwitcherPalette palette,
        bool healthy,
        bool busy,
        bool hovered,
        double dpi,
        float busyAngleDeg,
        float hoverT,
        bool showOuterRing,
        float tiltX,
        float tiltY,
        string? appDataRoot,
        bool preferPortraitThumb,
        Action? onPortraitAsyncLoaded,
        Action<Graphics, RectangleF, float, float, AvatarRingStyle, double?, Color, SwitcherPalette, bool, bool, float, float> drawOuterRing,
        float animTimeSec = 0f)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighSpeed;

        var style = recipe.Portrait3DStyle ?? AvatarPortrait3DStyle.NakedEyeHalo3D;
        if (IsNakedEye4DStyle(style))
        {
            PaintNakedEyeHaloScene(g, orbRect, recipe, quotaPct, shortChipText, themeAccent, palette,
                healthy, busy, hovered, dpi, busyAngleDeg, hoverT, showOuterRing, tiltX, tiltY,
                appDataRoot, preferPortraitThumb, onPortraitAsyncLoaded, animTimeSec);
            return;
        }

        var cx = orbRect.X + orbRect.Width / 2f;
        var cy = orbRect.Y + orbRect.Height / 2f;
        var r = orbRect.Width / 2f;
        var u = r / 30f;
        var effHover = MathF.Max(hoverT, hovered ? 1f : 0f);
        var depth = Math.Clamp(recipe.Portrait3DDepth ?? 88, 0, 100) / 100f;

        // Clamp interactive tilt and blend with subtle resting 3D studio angle so even static cards look unmistakably 3D
        var tx = Math.Clamp(tiltX, -1f, 1f);
        var ty = Math.Clamp(tiltY, -1f, 1f);
        var visTiltX = tx * 0.88f + (-0.16f) * (1f - MathF.Min(1f, MathF.Abs(tx) * 1.4f));
        var visTiltY = ty * 0.88f + (-0.12f) * (1f - MathF.Min(1f, MathF.Abs(ty) * 1.4f));

        var ringBase = string.IsNullOrWhiteSpace(recipe.RingHex)
            ? themeAccent
            : (SwitcherPalette.TryParseHexColor(recipe.RingHex, out var rc) ? rc : themeAccent);
        var ringColor = busy || !healthy ? palette.WarningDot : UiRings.QuotaToneColor(quotaPct, ringBase, palette);
        var ink = Color.FromArgb(38, 42, 56);

        var useThumb = preferPortraitThumb && orbRect.Width <= 96f;
        var assets = TryGetOrBuild3DAssets(recipe, ringBase, style, depth, appDataRoot, useThumb, onPortraitAsyncLoaded);

        // ==================== Layer 0: 3D Floating Contact Shadow ====================
        var shOffX = (-visTiltX * 4.2f * depth + 1.0f) * u;
        var shOffY = (4.2f + effHover * 1.4f - visTiltY * 2.6f * depth) * u;
        var shadowRect = new RectangleF(orbRect.X + shOffX - 1.4f * u, orbRect.Y + shOffY, orbRect.Width + 2.8f * u, orbRect.Height * 0.98f);
        using (var shPath = new GraphicsPath())
        {
            shPath.AddEllipse(shadowRect);
            using var shBr = new PathGradientBrush(shPath)
            {
                CenterColor = Color.FromArgb(palette.IsDark ? 155 : (int)(108 + effHover * 28), 8, 12, 28),
                SurroundColors = [Color.FromArgb(0, 8, 12, 28)]
            };
            g.FillPath(shBr, shPath);
        }

        // ==================== Layer 1: 3D Extruded Bevel Side Wall (Real 3D Thickness!) ====================
        if (depth > 0.08f)
        {
            var sideThick = style switch
            {
                AvatarPortrait3DStyle.FigurePopOut3D => 4.8f,
                AvatarPortrait3DStyle.StudioRelief3D => 4.4f,
                AvatarPortrait3DStyle.CrystalSphere3D => 3.4f,
                _ => 3.0f
            } * depth * u;
            var sideOffX = -visTiltX * sideThick * 1.45f;
            var sideOffY = -visTiltY * sideThick * 1.25f + 1.45f * depth * u;

            var rimLightCol = style == AvatarPortrait3DStyle.StudioRelief3D
                ? Color.FromArgb(245, 224, 178)
                : SwitcherPalette.BlendColor(ringBase, Color.White, 0.52);
            var rimMidCol = style == AvatarPortrait3DStyle.StudioRelief3D
                ? SwitcherPalette.BlendColor(Color.FromArgb(148, 126, 94), ringBase, 0.25)
                : SwitcherPalette.BlendColor(ringBase, Color.FromArgb(30, 40, 68), 0.32);
            var rimDarkCol = style == AvatarPortrait3DStyle.StudioRelief3D
                ? Color.FromArgb(32, 36, 48)
                : SwitcherPalette.BlendColor(ringBase, Color.FromArgb(10, 14, 28), 0.78);

            // Stacked 2-step chamfered extrusion for crisp physical coin/badge thickness
            for (int step = 2; step >= 1; step--)
            {
                float frac = step / 2f;
                var sideRect = new RectangleF(orbRect.X + sideOffX * frac, orbRect.Y + sideOffY * frac, orbRect.Width, orbRect.Height);
                using var sideGrad = new LinearGradientBrush(
                    new PointF(sideRect.Left, sideRect.Top),
                    new PointF(sideRect.Right, sideRect.Bottom),
                    step == 2 ? rimMidCol : rimLightCol,
                    rimDarkCol);
                g.FillEllipse(sideGrad, sideRect);
            }

            var outerSideRect = new RectangleF(orbRect.X + sideOffX, orbRect.Y + sideOffY, orbRect.Width, orbRect.Height);
            g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb((int)(120 * depth), Color.FromArgb(10, 14, 26)), MathF.Max(0.8f, 0.9f * u)), outerSideRect);
            using var specSeamPen = new Pen(Color.FromArgb((int)(135 * depth), Color.White), MathF.Max(0.8f, 0.95f * u))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(specSeamPen, RectangleF.Inflate(outerSideRect, -0.45f * u, -0.45f * u), 192f + visTiltX * 14f, 88f);
        }

        // ==================== Layer 2..5: Inside 3D Sphere Chamber ====================
        var innerRingInset = showOuterRing ? MathF.Max(2.2f, 2.2f * u) : MathF.Max(0.9f, 0.9f * u);
        var clipRect = RectangleF.Inflate(orbRect, -innerRingInset, -innerRingInset);
        var zoom = Math.Clamp(recipe.PortraitZoom ?? 100, 80, 180) / 100f;
        var offX = Math.Clamp(recipe.PortraitOffsetX ?? 0, -45, 45) / 100f;
        var offY = Math.Clamp(recipe.PortraitOffsetY ?? 0, -45, 45) / 100f;
        var isPopOutCutout = style == AvatarPortrait3DStyle.FigurePopOut3D && assets is { HasCleanCutout: true };
        var hasTopHeadroom = assets is { SubjectTopRatio: >= 0.028f };
        var baseZoomBoost = isPopOutCutout ? (hasTopHeadroom ? 1.15f : 1.07f) : 1.03f;
        var popLiftY = isPopOutCutout ? (hasTopHeadroom ? -3.4f : -1.2f) * depth * u : 0f;

        using (var clipPath = new GraphicsPath())
        {
            clipPath.AddEllipse(clipRect);
            var st = g.Save();
            g.SetClip(clipPath);

            // 2a. Deep 3D Studio Sphere Chamber Backdrop (Z = -0.9, inverse parallax!)
            Paint3DChamberBackdrop(g, clipRect, u, style, depth, ringBase, palette, visTiltX, visTiltY, assets is { HasCleanCutout: true });

            if (assets is { MainSubjectBmp: not null })
            {
                lock (Cache3DLock)
                {
                    var prevInterp = g.InterpolationMode;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    var effZoom = zoom * baseZoomBoost;
                    var drawW = clipRect.Width * effZoom;
                    var drawH = clipRect.Height * effZoom;
                    var parX = visTiltX * (assets.HasCleanCutout ? 3.2f : 2.1f) * depth * u;
                    var parY = visTiltY * (assets.HasCleanCutout ? 2.6f : 1.8f) * depth * u;
                    var baseDx = clipRect.X + (clipRect.Width - drawW) / 2f + offX * clipRect.Width + parX;
                    var baseDy = clipRect.Y + (clipRect.Height - drawH) / 2f + offY * clipRect.Height + parY + popLiftY;

                    // 3. Cast 3D Figure Drop Shadow onto back sphere wall (Z = -0.35)
                    if (assets.HasCleanCutout && assets.CastShadowBmp is not null && depth > 0.05f)
                    {
                        var shScale = style == AvatarPortrait3DStyle.FigurePopOut3D ? 1.08f : 1.04f;
                        var shDist = style == AvatarPortrait3DStyle.FigurePopOut3D ? 1.45f : 1.0f;
                        var castDx = baseDx + (3.2f - visTiltX * 5.8f) * shDist * depth * u - drawW * (shScale - 1f) * 0.5f;
                        var castDy = baseDy + (3.8f - visTiltY * 4.4f) * shDist * depth * u - drawH * (shScale - 1f) * 0.5f;
                        var shPts = Build3DTiltParallelogram(castDx, castDy, drawW * shScale, drawH * shScale, visTiltX * 0.65f, visTiltY * 0.65f, depth);
                        g.DrawImage(assets.CastShadowBmp, shPts);
                    }

                    // 4. 3D Sculpted Subject Layer with Real Perspective Parallelogram Tilt (Z = +0.20)
                    var subjPts = Build3DTiltParallelogram(baseDx, baseDy, drawW, drawH, visTiltX, visTiltY, depth);
                    if (style == AvatarPortrait3DStyle.Hologram3D && depth > 0.1f)
                    {
                        // Vivid cyan/magenta 3D chromatic aberration echo behind hologram subject
                        var holoShift = (1.6f + MathF.Abs(visTiltX) * 1.8f) * depth * u;
                        var cyanPts = OffsetPoints(subjPts, -holoShift, -0.35f * u);
                        var magPts = OffsetPoints(subjPts, holoShift, 0.35f * u);
                        using var cyanAttr = CreateTintMatrix(0.18f, 0.98f, 1.25f, 0.48f * depth);
                        using var magAttr = CreateTintMatrix(1.22f, 0.22f, 0.96f, 0.42f * depth);
                        g.DrawImage(assets.MainSubjectBmp, cyanPts, new RectangleF(0, 0, assets.MainSubjectBmp.Width, assets.MainSubjectBmp.Height), GraphicsUnit.Pixel, cyanAttr);
                        g.DrawImage(assets.MainSubjectBmp, magPts, new RectangleF(0, 0, assets.MainSubjectBmp.Width, assets.MainSubjectBmp.Height), GraphicsUnit.Pixel, magAttr);
                    }

                    g.DrawImage(assets.MainSubjectBmp, subjPts);

                    if (style == AvatarPortrait3DStyle.Hologram3D && depth > 0.08f)
                    {
                        PaintHologramScanlines(g, clipRect, u, depth, ringBase, visTiltY);
                    }

                    g.InterpolationMode = prevInterp;
                }
            }
            else
            {
                // Graceful 3D placeholder while remote portrait downloads
                using var phGrad = new LinearGradientBrush(clipRect, SwitcherPalette.BlendColor(Color.FromArgb(24, 30, 48), ringBase, 0.28), SwitcherPalette.BlendColor(Color.FromArgb(14, 18, 30), ringBase, 0.52), 45f);
                g.FillEllipse(phGrad, clipRect);
                var initial = string.IsNullOrWhiteSpace(recipe.Name) ? "★" : recipe.Name.Trim()[..1];
                var phFontPx = Math.Clamp(clipRect.Width * 0.34 * 96.0 / Math.Max(96.0, dpi), 10.0, 42.0);
                using var sfPh = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(initial, UiPaintCache.ExactPixelFont(phFontPx, true, dpi), UiPaintCache.Brush(Color.White), clipRect, sfPh);
            }

            // 5a. 3D Foreground Floating Depth Particles (Z = +0.65, strong forward parallax!)
            if (depth > 0.12f)
                Paint3DForegroundParticles(g, clipRect, u, style, depth, ringBase, visTiltX, visTiltY);

            // 5b. 3D Sphere Ambient Occlusion (curved volume inner shadow around perimeter — center stays 100% crisp!)
            if (depth > 0.08f)
                Paint3DSphereVolumeOverlay(g, clipRect, u, style, depth, ringBase, visTiltX, visTiltY);

            g.Restore(st);
        }

        // ==================== Layer 6: 3D Outer Quota Progress Ring + Bevel Rim ====================
        if (showOuterRing)
        {
            drawOuterRing(g, orbRect, r, u, recipe.RingStyle, quotaPct, ringColor, palette, healthy, busy, effHover, busyAngleDeg);
            // Crisp dark inner bezel groove separates outer ring from recessed 3D chamber
            if (depth > 0.15f)
            {
                var grooveRect = RectangleF.Inflate(clipRect, 0.35f * u, 0.35f * u);
                g.DrawEllipse(UiPaintCache.Pen(Color.FromArgb((int)(105 * depth), 10, 14, 28), MathF.Max(0.9f, 1.0f * u)), grooveRect);
                if (!isPopOutCutout)
                {
                    var gleamRect = RectangleF.Inflate(orbRect, -0.6f * u, -0.6f * u);
                    using var gleamPen = new Pen(Color.FromArgb((int)(160 * depth), Color.White), MathF.Max(1.0f, 1.35f * u))
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    };
                    g.DrawArc(gleamPen, gleamRect, 206f + visTiltX * 18f, 76f);
                }
            }
        }
        else
        {
            var bevelRect = RectangleF.Inflate(orbRect, -0.6f * u, -0.6f * u);
            using var rimGrad = new LinearGradientBrush(new PointF(bevelRect.Left, bevelRect.Top), new PointF(bevelRect.Right, bevelRect.Bottom),
                Color.FromArgb(220, Color.White), Color.FromArgb(165, SwitcherPalette.BlendColor(ringBase, ink, 0.55)));
            using var rimPen = new Pen(rimGrad, MathF.Max(1.4f, 1.75f * u));
            g.DrawEllipse(rimPen, bevelRect);
        }

        // ==================== Layer 6b: True Naked-Eye 3D Figure Pop-Out Head/Bust Pass! ====================
        // In FigurePopOut3D mode for cutout anime figures, the upper head/hair/hat pops cleanly ABOVE the sphere rim!
        if (isPopOutCutout && depth > 0.25f && assets is { PopOutUpperBmp: not null })
        {
            lock (Cache3DLock)
            {
                var popExpand = (hasTopHeadroom ? 9.5f : 5.5f) * depth * u;
                using var baseEllipsePath = new GraphicsPath();
                baseEllipsePath.AddEllipse(clipRect);
                // Use Region.Union (NOT GraphicsPath default FillMode.Alternate, which XOR-punched a hole in the upper semicircle!)
                using var popRegion = new Region(baseEllipsePath);
                popRegion.Union(new RectangleF(orbRect.X - popExpand, orbRect.Y - popExpand * 1.45f, orbRect.Width + popExpand * 2f, orbRect.Height * 0.58f + popExpand * 1.45f));

                var pst = g.Save();
                g.SetClip(popRegion, CombineMode.Intersect);
                var prevInterp = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                var effZoom = zoom * baseZoomBoost;
                var drawW = clipRect.Width * effZoom;
                var drawH = clipRect.Height * effZoom;
                var parX = visTiltX * 3.2f * depth * u;
                var parY = visTiltY * 2.6f * depth * u;
                var baseDx = clipRect.X + (clipRect.Width - drawW) / 2f + offX * clipRect.Width + parX;
                var baseDy = clipRect.Y + (clipRect.Height - drawH) / 2f + offY * clipRect.Height + parY + popLiftY;

                // Soft overlapping shadow cast by the pop-out head/ears right onto the outer ring bezel!
                if (assets.CastShadowBmp is not null)
                {
                    var ringShSt = g.Save();
                    using var ringBand = new Region(new RectangleF(orbRect.X - 2f * u, orbRect.Y - 2f * u, orbRect.Width + 4f * u, orbRect.Height * 0.58f));
                    using var innerPath = new GraphicsPath();
                    innerPath.AddEllipse(clipRect);
                    ringBand.Exclude(innerPath);
                    g.SetClip(ringBand, CombineMode.Intersect);
                    var rShPts = Build3DTiltParallelogram(baseDx + (1.2f - visTiltX * 1.6f) * u, baseDy + 1.8f * u, drawW, drawH, visTiltX, visTiltY, depth);
                    g.DrawImage(assets.CastShadowBmp, rShPts);
                    g.Restore(ringShSt);
                }

                var popPts = Build3DTiltParallelogram(baseDx, baseDy, drawW, drawH, visTiltX, visTiltY, depth);
                g.DrawImage(assets.PopOutUpperBmp, popPts);

                g.InterpolationMode = prevInterp;
                g.Restore(pst);
            }
        }

        // ==================== Layer 7: Optional 3D Floating Quota Percentage Chip ====================
        if (showOuterRing && recipe.ShowQuotaChip && !string.IsNullOrWhiteSpace(shortChipText))
        {
            var scale = (float)(dpi / 96.0);
            var chipW = Math.Max(orbRect.Width * 0.48f, 29f * scale);
            var chipH = Math.Clamp(orbRect.Width * 0.19f, 11.5f * scale, 22f * scale);
            var chipRect = new Rectangle(
                (int)Math.Round(cx - chipW / 2f + visTiltX * 1.2f * depth * u),
                (int)Math.Round(orbRect.Bottom - chipH * 0.38f + visTiltY * 0.8f * depth * u),
                (int)Math.Round(chipW),
                (int)Math.Round(chipH));
            // Tiny 3D drop shadow under chip
            UiPaintCache.DrawRounded(g, new Rectangle(chipRect.X, chipRect.Y + (int)MathF.Max(1f, 1.3f * scale), chipRect.Width, chipRect.Height),
                Color.FromArgb(72, 10, 16, 36), Color.Transparent, (int)(chipH / 2f));
            UiPaintCache.DrawRounded(g, chipRect, ringColor, Color.FromArgb(242, Color.White), (int)(chipH / 2f), Math.Max(1f, 1.15f * scale));
            var fPx = Math.Clamp(orbRect.Width * 0.145 * 96.0 / Math.Max(96.0, dpi), 9.5, 13.5);
            UiTypography.DrawLayeredAlphaText(g, shortChipText, UiPaintCache.NumericBadgeFont(fPx, dpi), chipRect, Color.White, addContrastShadow: true);
        }
    }

    private static void Paint3DChamberBackdrop(
        Graphics g,
        RectangleF clipRect,
        float u,
        AvatarPortrait3DStyle style,
        float depth,
        Color accent,
        SwitcherPalette palette,
        float tiltX,
        float tiltY,
        bool hasCutout)
    {
        // Distinct, high-contrast 3D concave chamber backdrops for each of the 4 3D styles
        Color centerCol, midCol, edgeCol;
        if (style == AvatarPortrait3DStyle.Hologram3D)
        {
            centerCol = SwitcherPalette.BlendColor(Color.FromArgb(14, 42, 74), accent, 0.42);
            midCol = SwitcherPalette.BlendColor(Color.FromArgb(8, 18, 40), accent, 0.24);
            edgeCol = Color.FromArgb(4, 8, 18);
        }
        else if (style == AvatarPortrait3DStyle.FigurePopOut3D)
        {
            // Vibrant collectible display-case radial spotlight (makes white/silver hair & pop-out figure leap out!)
            centerCol = SwitcherPalette.BlendColor(Color.White, accent, 0.14);
            midCol = SwitcherPalette.BlendColor(Color.FromArgb(132, 162, 214), accent, 0.62);
            edgeCol = SwitcherPalette.BlendColor(Color.FromArgb(18, 24, 48), accent, 0.55);
        }
        else if (style == AvatarPortrait3DStyle.StudioRelief3D)
        {
            // Moody luxury dark-slate photography studio sweep (warm key highlight, dramatic figure separation!)
            centerCol = SwitcherPalette.BlendColor(Color.FromArgb(88, 96, 118), accent, 0.22);
            midCol = Color.FromArgb(42, 48, 66);
            edgeCol = Color.FromArgb(16, 19, 28);
        }
        else // CrystalSphere3D
        {
            // Translucent deep jewel-tinted crystal globe interior
            centerCol = SwitcherPalette.BlendColor(Color.FromArgb(238, 248, 255), accent, 0.26);
            midCol = SwitcherPalette.BlendColor(Color.FromArgb(118, 174, 228), accent, 0.54);
            edgeCol = SwitcherPalette.BlendColor(Color.FromArgb(12, 26, 58), accent, 0.58);
        }

        using (var bgPath = new GraphicsPath())
        {
            var expandRect = RectangleF.Inflate(clipRect, 4f * u, 4f * u);
            bgPath.AddEllipse(expandRect);
            using var pgb = new PathGradientBrush(bgPath)
            {
                CenterPoint = new PointF(
                    clipRect.X + clipRect.Width * (0.42f - tiltX * 0.16f * depth),
                    clipRect.Y + clipRect.Height * (0.34f - tiltY * 0.16f * depth)),
                CenterColor = centerCol,
                SurroundColors = [edgeCol]
            };
            pgb.InterpolationColors = new ColorBlend
            {
                Colors = [edgeCol, midCol, centerCol],
                Positions = [0f, 0.42f, 1f]
            };
            g.FillPath(pgb, bgPath);
        }

        if (!hasCutout && style != AvatarPortrait3DStyle.Hologram3D) return;

        var px = -tiltX * 4.8f * depth * u;
        var py = -tiltY * 4.0f * depth * u;
        var cx = clipRect.X + clipRect.Width / 2f + px;
        var cy = clipRect.Y + clipRect.Height / 2f + py;

        if (style == AvatarPortrait3DStyle.Hologram3D)
        {
            // Upward-projecting volumetric hologram cone beam from bottom emitter!
            using (var beamPath = new GraphicsPath())
            {
                beamPath.AddPolygon(
                [
                    new PointF(cx - 10f * u, clipRect.Bottom + 2f * u),
                    new PointF(cx + 10f * u, clipRect.Bottom + 2f * u),
                    new PointF(cx + 28f * u, clipRect.Top - 2f * u),
                    new PointF(cx - 28f * u, clipRect.Top - 2f * u)
                ]);
                var beamCol = SwitcherPalette.BlendColor(accent, Color.Cyan, 0.55);
                using var beamBr = new LinearGradientBrush(
                    new PointF(cx, clipRect.Bottom), new PointF(cx, clipRect.Top),
                    Color.FromArgb(95, beamCol), Color.FromArgb(0, beamCol));
                g.FillPath(beamBr, beamPath);
            }
            // Perspective 3D concentric grid rings on floor
            var gridCol = Color.FromArgb(120, SwitcherPalette.BlendColor(accent, Color.Cyan, 0.6));
            for (int k = 1; k <= 3; k++)
            {
                float gw = clipRect.Width * (0.28f * k);
                float gh = clipRect.Height * (0.09f * k);
                g.DrawEllipse(UiPaintCache.Pen(gridCol, MathF.Max(0.8f, 0.9f * u)), cx - gw / 2f, clipRect.Bottom - 9f * u - gh / 2f, gw, gh);
            }
        }

        // Dual warm/cool studio backlight rim halos behind cutout character in StudioRelief3D
        if (style == AvatarPortrait3DStyle.StudioRelief3D)
        {
            var warmRect = new RectangleF(cx - 32f * u, cy - 26f * u, 38f * u, 42f * u);
            using (var wp = new GraphicsPath())
            {
                wp.AddEllipse(warmRect);
                using var wb = new PathGradientBrush(wp)
                {
                    CenterColor = Color.FromArgb(110, 255, 198, 128),
                    SurroundColors = [Color.FromArgb(0, 255, 198, 128)]
                };
                g.FillPath(wb, wp);
            }
            var coolRect = new RectangleF(cx - 6f * u, cy - 18f * u, 38f * u, 42f * u);
            using (var cp = new GraphicsPath())
            {
                cp.AddEllipse(coolRect);
                using var cb = new PathGradientBrush(cp)
                {
                    CenterColor = Color.FromArgb(115, SwitcherPalette.BlendColor(accent, Color.FromArgb(96, 178, 255), 0.55)),
                    SurroundColors = [Color.FromArgb(0, 96, 178, 255)]
                };
                g.FillPath(cb, cp);
            }
            return;
        }

        // Tilted 3D orbital halo(s) behind character
        var st = g.Save();
        g.TranslateTransform(cx, cy + 2.5f * u);
        g.RotateTransform(-16f + tiltX * 16f);
        var ringW = clipRect.Width * 0.96f;
        var ringH = clipRect.Height * (0.34f + MathF.Abs(tiltY) * 0.10f);
        var orbitCol = style == AvatarPortrait3DStyle.Hologram3D
            ? Color.FromArgb(165, SwitcherPalette.BlendColor(accent, Color.Cyan, 0.50))
            : Color.FromArgb(style == AvatarPortrait3DStyle.FigurePopOut3D ? 165 : 130, Color.White);
        g.DrawEllipse(UiPaintCache.Pen(orbitCol, MathF.Max(1.0f, 1.55f * u)), -ringW / 2f, -ringH / 2f, ringW, ringH);
        if (style is AvatarPortrait3DStyle.Hologram3D or AvatarPortrait3DStyle.FigurePopOut3D)
        {
            g.RotateTransform(34f);
            var secondCol = style == AvatarPortrait3DStyle.Hologram3D ? Color.FromArgb(115, accent) : Color.FromArgb(85, Color.White);
            g.DrawEllipse(UiPaintCache.Pen(secondCol, MathF.Max(0.9f, 1.1f * u)), -ringW * 0.43f, -ringH * 0.43f, ringW * 0.86f, ringH * 0.86f);
        }
        g.Restore(st);

        // Soft 3D bokeh depth orbs floating in background chamber
        var bokehCol = style == AvatarPortrait3DStyle.Hologram3D
            ? Color.FromArgb(92, SwitcherPalette.BlendColor(accent, Color.White, 0.35))
            : Color.FromArgb(96, Color.White);
        (float bx, float by, float br)[] bokehs =
        [
            (-16f, -14f, 6.2f), (17f, -10f, 4.8f), (-18f, 10f, 5.4f),
            (15f, 14f, 6.8f), (4f, -18f, 3.8f)
        ];
        foreach (var (bx, by, br) in bokehs)
        {
            var rB = br * u;
            g.FillEllipse(UiPaintCache.Brush(bokehCol), cx + bx * u - rB, cy + by * u - rB, rB * 2f, rB * 2f);
        }
    }

    private static void Paint3DForegroundParticles(
        Graphics g,
        RectangleF clipRect,
        float u,
        AvatarPortrait3DStyle style,
        float depth,
        Color accent,
        float tiltX,
        float tiltY)
    {
        // Forward Z-depth floating micro-sparkles (shift WITH tilt, larger amplitude than figure -> vivid 3-layer 3D depth!)
        var fx = tiltX * 5.2f * depth * u;
        var fy = tiltY * 4.4f * depth * u;
        var cx = clipRect.X + clipRect.Width / 2f + fx;
        var cy = clipRect.Y + clipRect.Height / 2f + fy;
        var alpha = style == AvatarPortrait3DStyle.Hologram3D ? (int)(190 * depth) : (int)(135 * depth);
        var pCol = Color.FromArgb(alpha, Color.White);
        var pGlow = Color.FromArgb(alpha / 2, SwitcherPalette.BlendColor(accent, Color.White, 0.55));

        (float px, float py, float pr)[] sparks =
        [
            (-19f, -11f, 1.35f), (18f, -15f, 1.15f), (20f, 7f, 1.45f),
            (-15f, 16f, 1.05f), (11f, -20f, 0.95f)
        ];
        foreach (var (px, py, pr) in sparks)
        {
            var rr = MathF.Max(0.9f, pr * u);
            var x = cx + px * u;
            var y = cy + py * u;
            g.FillEllipse(UiPaintCache.Brush(pGlow), x - rr * 2.1f, y - rr * 2.1f, rr * 4.2f, rr * 4.2f);
            g.FillEllipse(UiPaintCache.Brush(pCol), x - rr, y - rr, rr * 2f, rr * 2f);
        }
    }

    private static void PaintHologramScanlines(Graphics g, RectangleF clipRect, float u, float depth, Color accent, float tiltY)
    {
        var step = MathF.Max(2.2f, 2.5f * u);
        var scanCol = Color.FromArgb((int)(28 * depth), SwitcherPalette.BlendColor(accent, Color.Cyan, 0.5));
        using var pen = new Pen(scanCol, MathF.Max(0.75f, 0.75f * u));
        var phase = (tiltY * 3f * u) % step;
        for (float y = clipRect.Top + phase; y < clipRect.Bottom; y += step)
            g.DrawLine(pen, clipRect.Left, y, clipRect.Right, y);

        // Diagonal holographic shimmer band reacting to tilt
        var bandY = clipRect.Y + clipRect.Height * (0.38f + tiltY * 0.25f);
        var bandRect = new RectangleF(clipRect.X, bandY - 8f * u, clipRect.Width, 16f * u);
        using var bandGrad = new LinearGradientBrush(bandRect, Color.FromArgb(0, Color.Cyan), Color.FromArgb(0, Color.Cyan), 90f);
        bandGrad.InterpolationColors = new ColorBlend
        {
            Colors = [Color.FromArgb(0, Color.Cyan), Color.FromArgb((int)(42 * depth), SwitcherPalette.BlendColor(accent, Color.Cyan, 0.5)), Color.FromArgb(0, Color.Cyan)],
            Positions = [0f, 0.5f, 1f]
        };
        g.FillRectangle(bandGrad, bandRect);
    }

    private static void Paint3DSphereVolumeOverlay(
        Graphics g,
        RectangleF clipRect,
        float u,
        AvatarPortrait3DStyle style,
        float depth,
        Color accent,
        float tiltX,
        float tiltY)
    {
        // 1. Spherical Ambient Occlusion around outer rim (bulbous 3D globe volume while center face stays crisp!)
        var aoAlpha = style switch
        {
            AvatarPortrait3DStyle.CrystalSphere3D => (int)(152 * depth),
            AvatarPortrait3DStyle.Hologram3D => (int)(145 * depth),
            AvatarPortrait3DStyle.StudioRelief3D => (int)(132 * depth),
            _ => (int)(86 * depth)
        };
        using (var aoPath = new GraphicsPath())
        {
            aoPath.AddEllipse(clipRect);
            using var aoBr = new PathGradientBrush(aoPath)
            {
                CenterPoint = new PointF(
                    clipRect.X + clipRect.Width * (0.46f + tiltX * 0.12f * depth),
                    clipRect.Y + clipRect.Height * (0.44f + tiltY * 0.12f * depth)),
                CenterColor = Color.FromArgb(0, 10, 14, 30),
                SurroundColors = [Color.FromArgb(aoAlpha, 10, 14, 30)]
            };
            aoBr.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(aoAlpha, 10, 14, 30), Color.FromArgb((int)(aoAlpha * 0.42f), 10, 14, 30), Color.FromArgb(0, 10, 14, 30)],
                Positions = [0f, 0.28f, 1f]
            };
            g.FillPath(aoBr, aoPath);
        }

        // 2. Bottom Crystal Caustics Bounce Light (translucent colored light refracted through bottom of 3D sphere!)
        var causticsAlpha = style switch
        {
            AvatarPortrait3DStyle.CrystalSphere3D => (int)(172 * depth),
            AvatarPortrait3DStyle.Hologram3D => (int)(125 * depth),
            AvatarPortrait3DStyle.StudioRelief3D => (int)(72 * depth),
            _ => (int)(92 * depth)
        };
        var causticsCol = style == AvatarPortrait3DStyle.StudioRelief3D
            ? Color.FromArgb(255, 204, 138)
            : SwitcherPalette.BlendColor(accent, Color.White, 0.32);
        var cRect = new RectangleF(
            clipRect.X + clipRect.Width * (0.12f - tiltX * 0.12f * depth),
            clipRect.Y + clipRect.Height * (0.68f - tiltY * 0.06f * depth),
            clipRect.Width * 0.76f,
            clipRect.Height * 0.34f);
        using (var cPath = new GraphicsPath())
        {
            cPath.AddEllipse(cRect);
            using var cBr = new PathGradientBrush(cPath)
            {
                CenterColor = Color.FromArgb(causticsAlpha, causticsCol),
                SurroundColors = [Color.FromArgb(0, causticsCol)]
            };
            g.FillPath(cBr, cPath);
        }

        // 3. Top Curved Fresnel Glass Dome Crescent Specular (only on CrystalSphere3D & subtle on Hologram3D — kept high near rim so it never blurs eyes/white hair!)
        var specStrength = style switch
        {
            AvatarPortrait3DStyle.CrystalSphere3D => 1.0f,
            AvatarPortrait3DStyle.Hologram3D => 0.48f,
            _ => 0.0f
        } * depth;

        if (specStrength > 0.08f)
        {
            // Razor-clean curved upper rim crescent (outer ellipse minus shifted inner ellipse -> authentic glass orb refraction!)
            var crescentOuter = RectangleF.Inflate(clipRect, -1.6f * u, -1.6f * u);
            var crescentInner = new RectangleF(
                crescentOuter.X + crescentOuter.Width * 0.04f - tiltX * 1.4f * u,
                crescentOuter.Y + crescentOuter.Height * 0.14f - tiltY * 0.9f * u,
                crescentOuter.Width * 0.92f,
                crescentOuter.Height * 0.92f);
            using var cOuterPath = new GraphicsPath();
            using var cInnerPath = new GraphicsPath();
            cOuterPath.AddEllipse(crescentOuter);
            cInnerPath.AddEllipse(crescentInner);
            using var crescentRegion = new Region(cOuterPath);
            crescentRegion.Exclude(cInnerPath);

            var cst = g.Save();
            g.SetClip(crescentRegion, CombineMode.Intersect);
            g.SetClip(new RectangleF(clipRect.X, clipRect.Y, clipRect.Width, clipRect.Height * 0.36f), CombineMode.Intersect);
            using var domeGrad = new LinearGradientBrush(
                new PointF(clipRect.X, clipRect.Top),
                new PointF(clipRect.X, clipRect.Top + clipRect.Height * 0.36f),
                Color.FromArgb((int)(195 * specStrength), Color.White),
                Color.FromArgb(0, Color.White));
            g.FillRectangle(domeGrad, clipRect.X, clipRect.Y, clipRect.Width, clipRect.Height * 0.36f);
            g.Restore(cst);

            // Tiny crisp tilted lens catchlight pill on upper-left shoulder of crystal sphere
            var st = g.Save();
            g.TranslateTransform(clipRect.X + clipRect.Width * (0.27f + tiltX * 0.05f), clipRect.Y + clipRect.Height * (0.20f + tiltY * 0.04f));
            g.RotateTransform(-36f + tiltX * 12f);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb((int)(210 * specStrength), Color.White)), -4.2f * u, -1.7f * u, 8.4f * u, 3.4f * u);
            g.FillEllipse(UiPaintCache.Brush(Color.FromArgb((int)(155 * specStrength), Color.White)), -6.8f * u, 1.8f * u, 2.5f * u, 1.8f * u);
            g.Restore(st);

            // Inner Fresnel glass rim refraction arcs (top-left cool white + bottom-right caustics tint)
            var fresnelRect = RectangleF.Inflate(clipRect, -1.1f * u, -1.1f * u);
            using var fresnelPen = new Pen(Color.FromArgb((int)(145 * specStrength), Color.White), MathF.Max(1.0f, 1.55f * u))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(fresnelPen, fresnelRect, 194f + tiltX * 18f, 112f);
            using var bouncePen = new Pen(Color.FromArgb((int)(155 * specStrength), causticsCol), MathF.Max(1.0f, 1.45f * u))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(bouncePen, fresnelRect, 26f - tiltX * 16f, 108f);
        }
    }

    private static PointF[] Build3DTiltParallelogram(float x, float y, float w, float h, float tiltX, float tiltY, float depth)
    {
        // Real 3D yaw/pitch foreshortening + subtle perspective shear (keeps face sharp while imparting unmistakable 3D rotation!)
        var sx = 1f - MathF.Abs(tiltX) * 0.055f * depth;
        var sy = 1f - MathF.Abs(tiltY) * 0.045f * depth;
        var cx = x + w / 2f;
        var cy = y + h / 2f;
        var hw = w * sx / 2f;
        var hh = h * sy / 2f;
        var shearY = tiltX * h * 0.042f * depth;
        var shearX = tiltY * w * 0.036f * depth;

        var tl = new PointF(cx - hw - shearX, cy - hh - shearY);
        var tr = new PointF(cx + hw - shearX, cy - hh + shearY);
        var bl = new PointF(cx - hw + shearX, cy + hh - shearY);
        return [tl, tr, bl];
    }

    private static PointF[] OffsetPoints(PointF[] pts, float dx, float dy) =>
        [new PointF(pts[0].X + dx, pts[0].Y + dy), new PointF(pts[1].X + dx, pts[1].Y + dy), new PointF(pts[2].X + dx, pts[2].Y + dy)];

    private static ImageAttributes CreateTintMatrix(float rScale, float gScale, float bScale, float alphaScale)
    {
        var cm = new ColorMatrix(new float[][]
        {
            [rScale, 0, 0, 0, 0],
            [0, gScale, 0, 0, 0],
            [0, 0, bScale, 0, 0],
            [0, 0, 0, alphaScale, 0],
            [0, 0, 0, 0, 1]
        });
        var ia = new ImageAttributes();
        ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        return ia;
    }

    // ==================== 3D Per-Pixel Sculpting, Cutout Segmentation & Caching ====================

    private static Portrait3DAssets? TryGetOrBuild3DAssets(
        AvatarRecipe recipe,
        Color accent,
        AvatarPortrait3DStyle style,
        float depth,
        string? appDataRoot,
        bool preferThumb,
        Action? onAsyncLoaded)
    {
        if (string.IsNullOrWhiteSpace(recipe.PortraitId)) return null;
        var depthBucket = (int)MathF.Round(depth * 4f); // Quantize depth into 5 buckets to avoid thrashing cache while dragging slider
        var accentKey = $"{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        var cacheKey = $"{recipe.PortraitId.Trim()}|{(int)style}|{depthBucket}|{accentKey}";

        lock (Cache3DLock)
        {
            var map = preferThumb ? Thumb3DCache : Full3DCache;
            var order = preferThumb ? Thumb3DOrder : Full3DOrder;
            if (map.TryGetValue(cacheKey, out var hit))
            {
                order.Remove(hit.Node);
                order.AddFirst(hit.Node);
                return hit.Assets;
            }
        }

        // Clone raw source pixels inside AnimePortraitLibrary lock, then process outside it
        Bitmap? srcClone = null;
        var loaded = AnimePortraitLibrary.DrawPortraitLocked(
            recipe, appDataRoot, preferThumb,
            bmp =>
            {
                srcClone = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(srcClone);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
            },
            onAsyncLoaded);

        if (!loaded || srcClone is null) return null;

        Portrait3DAssets built;
        using (srcClone)
        {
            built = Build3DAssetsFromSource(srcClone, accent, style, depth);
        }

        lock (Cache3DLock)
        {
            var map = preferThumb ? Thumb3DCache : Full3DCache;
            var order = preferThumb ? Thumb3DOrder : Full3DOrder;
            var max = preferThumb ? MaxThumb3DCache : MaxFull3DCache;
            if (map.TryGetValue(cacheKey, out var old))
            {
                order.Remove(old.Node);
                old.Assets.Dispose();
                map.Remove(cacheKey);
            }
            var node = order.AddFirst(cacheKey);
            map[cacheKey] = (built, node);
            while (map.Count > max && order.Last is not null)
            {
                var victimKey = order.Last.Value;
                order.RemoveLast();
                if (map.Remove(victimKey, out var victim)) victim.Assets.Dispose();
            }
            return built;
        }
    }

    private static Portrait3DAssets Build3DAssetsFromSource(Bitmap src, Color accent, AvatarPortrait3DStyle style, float depth)
    {
        int w = src.Width, h = src.Height;
        int stride = w * 4;
        var srcBytes = new byte[stride * h];
        var rect = new Rectangle(0, 0, w, h);
        var bd = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(bd.Scan0, srcBytes, 0, srcBytes.Length); }
        finally { src.UnlockBits(bd); }

        // Step 1: Universal backdrop segmentation (hair-safe pure-white + uniform-color studio backdrop with gradient barrier)
        var alphaMask = TrySegmentCleanBackdrop(srcBytes, w, h, out bool hasCleanCutout, out float subjectTopRatio);
        if (!hasCleanCutout)
            alphaMask = TrySegmentUniformBackdrop(srcBytes, w, h, out hasCleanCutout, out subjectTopRatio);

        // Step 2: Luminance + subtle anime contour unsharp clarity protection (crisp lineart across all DPIs!)
        var lum = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            lum[i] = (srcBytes[o + 2] * 0.299f + srcBytes[o + 1] * 0.587f + srcBytes[o] * 0.114f) / 255f;
        }

        // Fast compact branch for NakedEyeHalo3D: skips unused classic sphere bitmap (~256KB saved) and builds
        // 1-byte quantized depth/alpha/normal/rim maps + pre-blended DoF & contour crispness for <1ms 300+ FPS POM!
        if (IsNakedEye4DStyle(style))
        {
            return BuildCompactNakedEye4DAssets(srcBytes, lum, alphaMask, hasCleanCutout, subjectTopRatio, w, h, accent, depth);
        }

        // Step 3 (Classic 4 sphere modes): Build 3D Sculpted Subject Bitmap with subtle unsharp clarity protection
        ApplySubtleContourSharpenInPlace(srcBytes, lum, w, h, strength: 0.16f);
        var outBytes = new byte[stride * h];
        float invHalfW = 2f / Math.Max(1, w - 1);
        float invHalfH = 2f / Math.Max(1, h - 1);
        float bulgeStrength = style switch
        {
            AvatarPortrait3DStyle.CrystalSphere3D => (hasCleanCutout ? 0.24f : 0.36f) * depth,
            AvatarPortrait3DStyle.FigurePopOut3D => (hasCleanCutout ? 0.14f : 0.24f) * depth,
            AvatarPortrait3DStyle.Hologram3D => 0.22f * depth,
            _ => 0.18f * depth
        };

        // Normalized 3D key light direction (upper-left-front studio light)
        const float lx = -0.46f, ly = -0.50f, lz = 0.733f;
        float rimR = accent.R / 255f, rimG = accent.G / 255f, rimB = accent.B / 255f;
        float reliefWeight = style == AvatarPortrait3DStyle.StudioRelief3D ? 0.72f * depth : 0.32f * depth;

        for (int y = 0; y < h; y++)
        {
            float ny = y * invHalfH - 1f;
            for (int x = 0; x < w; x++)
            {
                float nx = x * invHalfW - 1f;
                float r2 = nx * nx + ny * ny;

                // 3D convex spherical refraction warp
                float sxF = x, syF = y;
                if (bulgeStrength > 0.005f && r2 < 1.15f)
                {
                    float rClamped = MathF.Min(1f, r2);
                    float factor = 1f / (1f + bulgeStrength * (1f - rClamped));
                    sxF = (nx * factor + 1f) * 0.5f * (w - 1);
                    syF = (ny * factor + 1f) * 0.5f * (h - 1);
                }

                SampleBilinear(srcBytes, alphaMask, hasCleanCutout, w, h, sxF, syF, out float b, out float gCol, out float rCol, out float a);

                int dstIdx = (y * w + x) * 4;
                if (a <= 0.004f)
                {
                    outBytes[dstIdx] = 0;
                    outBytes[dstIdx + 1] = 0;
                    outBytes[dstIdx + 2] = 0;
                    outBytes[dstIdx + 3] = 0;
                    continue;
                }

                // Compute 3D surface normal: blend hemisphere normal + local Sobel micro-relief normal
                int ix = Math.Clamp((int)MathF.Round(sxF), 1, w - 2);
                int iy = Math.Clamp((int)MathF.Round(syF), 1, h - 2);
                float gx = (lum[iy * w + ix + 1] - lum[iy * w + ix - 1]) * reliefWeight;
                float gy = (lum[(iy + 1) * w + ix] - lum[(iy - 1) * w + ix]) * reliefWeight;

                float spZ = MathF.Sqrt(MathF.Max(0.08f, 1f - MathF.Min(0.92f, r2)));
                float spWeight = (hasCleanCutout ? 0.34f : 0.58f) * depth;
                float nrmX = nx * spWeight - gx;
                float nrmY = ny * spWeight - gy;
                float nrmZ = MathF.Max(0.25f, spZ);
                float nLen = MathF.Sqrt(nrmX * nrmX + nrmY * nrmY + nrmZ * nrmZ);
                nrmX /= nLen; nrmY /= nLen; nrmZ /= nLen;

                // Studio 3-point diffuse lighting (balanced so anime skin & hair stay vibrant and crisp, stronger sculptural contrast in StudioRelief3D!)
                float ndotl = Math.Clamp(nrmX * lx + nrmY * ly + nrmZ * lz, 0f, 1f);
                float shadeGain = style == AvatarPortrait3DStyle.StudioRelief3D ? 0.56f : 0.40f;
                float shade = 1f + (ndotl - 0.66f) * (shadeGain * depth);

                // Subtle 3D specular highlight on curved brow/hair peaks
                float hx = lx, hy = ly, hz = lz + 1f;
                float hLen = MathF.Sqrt(hx * hx + hy * hy + hz * hz);
                float ndoth = Math.Clamp((nrmX * hx + nrmY * hy + nrmZ * hz) / hLen, 0f, 1f);
                float spec = MathF.Pow(ndoth, 16f) * (style == AvatarPortrait3DStyle.StudioRelief3D ? 0.19f : (style == AvatarPortrait3DStyle.CrystalSphere3D ? 0.14f : 0.10f)) * depth;

                // 3D Fresnel Rim Light along grazing silhouette edge (either cutout alpha boundary or sphere edge!)
                float rimFactor = 0f;
                if (hasCleanCutout)
                {
                    float aL = alphaMask![iy * w + ix - 1];
                    float aR = alphaMask[iy * w + ix + 1];
                    float aT = alphaMask[(iy - 1) * w + ix];
                    float aB = alphaMask[(iy + 1) * w + ix];
                    float edgeGrad = MathF.Abs(aR - aL) + MathF.Abs(aB - aT);
                    float rimStrength = style == AvatarPortrait3DStyle.StudioRelief3D ? 0.78f : (style == AvatarPortrait3DStyle.FigurePopOut3D ? 0.55f : 0.42f);
                    rimFactor = Math.Clamp(edgeGrad * 1.55f, 0f, 1f) * rimStrength * depth;
                }
                else
                {
                    float fresnel = MathF.Pow(Math.Clamp(1f - spZ, 0f, 1f), 2.2f);
                    rimFactor = fresnel * (style == AvatarPortrait3DStyle.Hologram3D ? 0.58f : (style == AvatarPortrait3DStyle.StudioRelief3D ? 0.48f : 0.36f)) * depth;
                }

                // Dual-tone warm/cool volumetric tint for StudioRelief3D (warm key from left, cool fill from right)
                float warmBias = style == AvatarPortrait3DStyle.StudioRelief3D ? Math.Clamp(-nx, 0f, 1f) * 0.08f * depth : 0f;
                float coolBias = style == AvatarPortrait3DStyle.StudioRelief3D ? Math.Clamp(nx, 0f, 1f) * 0.09f * depth : 0f;
                float nr = Math.Clamp(rCol * shade + spec + warmBias - coolBias * 0.35f + rimFactor * (style == AvatarPortrait3DStyle.StudioRelief3D && nx < 0 ? 1.0f : (rimR * 0.68f + 0.32f)), 0f, 1f);
                float ng = Math.Clamp(gCol * shade + spec + warmBias * 0.45f + coolBias * 0.15f + rimFactor * (style == AvatarPortrait3DStyle.StudioRelief3D && nx < 0 ? 0.80f : (rimG * 0.68f + 0.32f)), 0f, 1f);
                float nb = Math.Clamp(b * shade + spec - warmBias * 0.35f + coolBias + rimFactor * (style == AvatarPortrait3DStyle.StudioRelief3D && nx < 0 ? 0.52f : (rimB * 0.68f + 0.32f)), 0f, 1f);

                if (style == AvatarPortrait3DStyle.Hologram3D && depth > 0.1f)
                {
                    float holoMix = 0.24f * depth;
                    // Gentle highlight roll-off so white/silver hair glows cyan-tinted instead of flat blown-out white
                    nr = Math.Clamp(nr * 0.88f, 0f, 1f) * (1f - holoMix) + (rimR * 0.45f + 0.16f) * holoMix;
                    ng = Math.Clamp(ng * 0.92f, 0f, 1f) * (1f - holoMix) + (rimG * 0.45f + 0.52f) * holoMix;
                    nb = Math.Clamp(nb * 0.96f, 0f, 1f) * (1f - holoMix) + (rimB * 0.45f + 0.62f) * holoMix;
                }

                // Premultiply ARGB cleanly for GDI+ Format32bppPArgb (zero dark/white halo artifacts!)
                byte aByte = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
                outBytes[dstIdx] = (byte)Math.Clamp((int)MathF.Round(nb * aByte), 0, 255);
                outBytes[dstIdx + 1] = (byte)Math.Clamp((int)MathF.Round(ng * aByte), 0, 255);
                outBytes[dstIdx + 2] = (byte)Math.Clamp((int)MathF.Round(nr * aByte), 0, 255);
                outBytes[dstIdx + 3] = aByte;
            }
        }

        var mainBmp = CreatePArgbBitmap(outBytes, w, h);

        // Step 4: For clean studio cutouts, bake real blurred 3D Cast Drop Shadow + Pop-Out Upper Bust Bitmap
        Bitmap? castShadowBmp = null;
        Bitmap? popOutBmp = null;
        if (hasCleanCutout && alphaMask is not null)
        {
            castShadowBmp = BuildBlurredShadowBitmap(alphaMask, w, h, accent);
            if (style == AvatarPortrait3DStyle.FigurePopOut3D)
            {
                // Clone upper portion with crisp fade-out near waist so pop-out head blends seamlessly into orb!
                var popBytes = (byte[])outBytes.Clone();
                int fadeStart = (int)(h * 0.44f);
                int fadeEnd = (int)(h * 0.60f);
                for (int y = fadeStart; y < h; y++)
                {
                    float keep = y >= fadeEnd ? 0f : 1f - (y - fadeStart) / (float)Math.Max(1, fadeEnd - fadeStart);
                    int rowOff = y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        int o = rowOff + x * 4;
                        popBytes[o] = (byte)(popBytes[o] * keep);
                        popBytes[o + 1] = (byte)(popBytes[o + 1] * keep);
                        popBytes[o + 2] = (byte)(popBytes[o + 2] * keep);
                        popBytes[o + 3] = (byte)(popBytes[o + 3] * keep);
                    }
                }
                popOutBmp = CreatePArgbBitmap(popBytes, w, h);
            }
        }

        return new Portrait3DAssets(mainBmp, castShadowBmp, popOutBmp, hasCleanCutout, subjectTopRatio);
    }

    /// <summary>
    /// Hair-safe studio backdrop segmentation: checks outer border uniformity; if pure/near-white studio background,
    /// performs 4-connected flood-fill from image borders with edge feathering and color decontamination.
    /// </summary>
    private static float[]? TrySegmentCleanBackdrop(byte[] bgra, int w, int h, out bool hasCleanCutout, out float subjectTopRatio)
    {
        hasCleanCutout = false;
        subjectTopRatio = 0.08f;

        // Sample border pixels along top, left, right edges (skip bottom edge where torso touches frame)
        int borderTotal = 0, nearWhiteCount = 0;
        for (int x = 0; x < w; x += 2)
        {
            borderTotal++;
            if (IsStudioWhite(bgra, x * 4)) nearWhiteCount++;
        }
        for (int y = 0; y < (int)(h * 0.72f); y += 2)
        {
            borderTotal += 2;
            if (IsStudioWhite(bgra, (y * w) * 4)) nearWhiteCount++;
            if (IsStudioWhite(bgra, (y * w + (w - 1)) * 4)) nearWhiteCount++;
        }

        // Require at least 62% of upper+side border pixels to be clean studio white
        if (borderTotal == 0 || nearWhiteCount / (float)borderTotal < 0.62f)
            return null;

        int n = w * h;
        var visited = new byte[n];
        var queue = new int[n];
        int qHead = 0, qTail = 0;

        void TrySeed(int idx)
        {
            if (visited[idx] != 0) return;
            if (!IsStudioWhite(bgra, idx * 4)) return;
            visited[idx] = 1;
            queue[qTail++] = idx;
        }

        // Seed ONLY from upper corners/top margins and upper-side borders — NEVER seed the bottom edge (where white cloaks/shirts
        // like Frieren, Kaito Kid, Lan Wangji, Rei touch the frame) and avoid seeding the top-center crown where white hair touches y=0!
        int crownLeft = (int)(w * 0.24f);
        int crownRight = (int)(w * 0.76f);
        for (int x = 0; x < w; x++)
        {
            if (x < crownLeft || x > crownRight) TrySeed(x);
        }
        int sideMaxY = (int)(h * 0.72f);
        for (int y = 0; y < sideMaxY; y++)
        {
            TrySeed(y * w);
            TrySeed(y * w + (w - 1));
        }

        // Flood-fill only across near-white low-chroma background pixels (stops strictly at anime line-art & colored/silver hair!)
        while (qHead < qTail)
        {
            int cur = queue[qHead++];
            int cx = cur % w;
            int cy = cur / w;

            if (cx > 0) TryGrow(cur - 1);
            if (cx + 1 < w) TryGrow(cur + 1);
            if (cy > 0) TryGrow(cur - w);
            if (cy + 1 < h) TryGrow(cur + w);
        }

        void TryGrow(int next)
        {
            if (visited[next] != 0) return;
            int o = next * 4;
            int b = bgra[o], g = bgra[o + 1], r = bgra[o + 2];
            int minC = Math.Min(r, Math.Min(g, b));
            int maxC = Math.Max(r, Math.Max(g, b));
            // Ultra-strict studio-white tolerance: protects bright silver/white hair & pale skin (Frieren/Gojo/Rei)
            if (minC >= 248 && (maxC - minC) <= 5)
            {
                visited[next] = 1;
                queue[qTail++] = next;
            }
        }

        float bgRatio = qTail / (float)n;
        // Sanity check: background must be meaningful (10%..76%) so we never eat white characters or leave junk
        if (bgRatio < 0.10f || bgRatio > 0.76f)
            return null;

        // Core subject integrity guard: ensure neither the face nor center chest was chewed through by flood-fill
        int faceTot = 0, faceFg = 0;
        for (int y = (int)(h * 0.22f); y < (int)(h * 0.56f); y += 2)
        {
            for (int x = (int)(w * 0.34f); x < (int)(w * 0.66f); x += 2)
            {
                faceTot++;
                if (visited[y * w + x] == 0) faceFg++;
            }
        }
        if (faceTot == 0 || faceFg / (float)faceTot < 0.85f)
            return null;

        // Build smooth anti-aliased alpha mask (1-pixel soft feather along silhouette boundary to eliminate jaggies & white fringe)
        var alpha = new float[n];
        int topRow = h;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (visited[idx] != 0)
                {
                    alpha[idx] = 0f;
                    continue;
                }
                if (y < topRow) topRow = y;
                // Check if bordering a background pixel -> soften bright anti-aliased edge fringe
                bool adjBg = (x > 0 && visited[idx - 1] != 0)
                    || (x + 1 < w && visited[idx + 1] != 0)
                    || (y > 0 && visited[idx - w] != 0)
                    || (y + 1 < h && visited[idx + w] != 0);
                if (adjBg)
                {
                    int o = idx * 4;
                    float lum = (bgra[o + 2] * 0.299f + bgra[o + 1] * 0.587f + bgra[o] * 0.114f) / 255f;
                    alpha[idx] = lum > 0.94f ? Math.Clamp((1f - lum) / 0.06f, 0.25f, 0.85f) : 0.96f;
                }
                else
                {
                    alpha[idx] = 1f;
                }
            }
        }

        hasCleanCutout = true;
        subjectTopRatio = Math.Clamp(topRow / (float)h, 0f, 0.5f);
        return alpha;
    }

    private static bool IsStudioWhite(byte[] bgra, int o)
    {
        int b = bgra[o], g = bgra[o + 1], r = bgra[o + 2];
        int minC = Math.Min(r, Math.Min(g, b));
        int maxC = Math.Max(r, Math.Max(g, b));
        return minC >= 247 && (maxC - minC) <= 6;
    }

    private static void SampleBilinear(
        byte[] bgra, float[]? alphaMask, bool hasCutout, int w, int h, float fx, float fy,
        out float b, out float g, out float r, out float a)
    {
        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, w - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, h - 1);
        int x1 = Math.Min(x0 + 1, w - 1);
        int y1 = Math.Min(y0 + 1, h - 1);
        float tx = Math.Clamp(fx - x0, 0f, 1f);
        float ty = Math.Clamp(fy - y0, 0f, 1f);

        int i00 = y0 * w + x0, i10 = y0 * w + x1, i01 = y1 * w + x0, i11 = y1 * w + x1;
        float w00 = (1f - tx) * (1f - ty);
        float w10 = tx * (1f - ty);
        float w01 = (1f - tx) * ty;
        float w11 = tx * ty;

        const float inv255 = 1f / 255f;
        b = (bgra[i00 * 4] * w00 + bgra[i10 * 4] * w10 + bgra[i01 * 4] * w01 + bgra[i11 * 4] * w11) * inv255;
        g = (bgra[i00 * 4 + 1] * w00 + bgra[i10 * 4 + 1] * w10 + bgra[i01 * 4 + 1] * w01 + bgra[i11 * 4 + 1] * w11) * inv255;
        r = (bgra[i00 * 4 + 2] * w00 + bgra[i10 * 4 + 2] * w10 + bgra[i01 * 4 + 2] * w01 + bgra[i11 * 4 + 2] * w11) * inv255;
        a = hasCutout && alphaMask is not null
            ? (alphaMask[i00] * w00 + alphaMask[i10] * w10 + alphaMask[i01] * w01 + alphaMask[i11] * w11)
            : 1f;
    }

    private static Bitmap BuildBlurredShadowBitmap(float[] alphaMask, int w, int h, Color accent)
    {
        // Fast separable box blur (2 passes) on alpha channel -> velvety 3D studio drop shadow!
        int rad = Math.Max(2, w / 28);
        var bufA = (float[])alphaMask.Clone();
        var bufB = new float[w * h];

        for (int pass = 0; pass < 2; pass++)
        {
            // Horizontal pass
            float invSpan = 1f / (rad * 2 + 1);
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                float sum = 0f;
                for (int k = -rad; k <= rad; k++)
                    sum += bufA[row + Math.Clamp(k, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    bufB[row + x] = sum * invSpan;
                    int addX = Math.Min(w - 1, x + rad + 1);
                    int subX = Math.Max(0, x - rad);
                    sum += bufA[row + addX] - bufA[row + subX];
                }
            }
            // Vertical pass
            for (int x = 0; x < w; x++)
            {
                float sum = 0f;
                for (int k = -rad; k <= rad; k++)
                    sum += bufB[Math.Clamp(k, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    bufA[y * w + x] = sum * invSpan;
                    int addY = Math.Min(h - 1, y + rad + 1);
                    int subY = Math.Max(0, y - rad);
                    sum += bufB[addY * w + x] - bufB[subY * w + x];
                }
            }
        }

        // Deep tinted studio shadow color (premultiplied ARGB)
        var shCol = SwitcherPalette.BlendColor(Color.FromArgb(10, 16, 36), accent, 0.20);
        var bytes = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            byte a = (byte)Math.Clamp((int)MathF.Round(bufA[i] * 148f), 0, 255);
            int o = i * 4;
            bytes[o] = (byte)(shCol.B * a / 255);
            bytes[o + 1] = (byte)(shCol.G * a / 255);
            bytes[o + 2] = (byte)(shCol.R * a / 255);
            bytes[o + 3] = a;
        }

        return CreatePArgbBitmap(bytes, w, h);
    }

    private static Bitmap CreatePArgbBitmap(byte[] bytes, int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try { Marshal.Copy(bytes, 0, bd.Scan0, bytes.Length); }
        finally { bmp.UnlockBits(bd); }
        return bmp;
    }

    private static void RemoveMatchingUnsafe(
        Dictionary<string, (Portrait3DAssets Assets, LinkedListNode<string> Node)> map,
        LinkedList<string> order,
        string prefix)
    {
        var keys = map.Keys.Where(k => k.StartsWith(prefix + "|", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys)
        {
            if (map.Remove(k, out var item))
            {
                order.Remove(item.Node);
                item.Assets.Dispose();
            }
        }
    }
}
