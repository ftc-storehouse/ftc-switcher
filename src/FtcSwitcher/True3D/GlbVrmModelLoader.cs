using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.True3D;

internal enum VrmAlphaMode
{
    Opaque = 0,
    Mask = 1,
    Blend = 2
}

internal enum VrmRegionTag
{
    Skin = 0,
    Hair = 1,
    Eye = 2,
    FaceDecal = 3,
    Outfit = 4,
    Other = 5
}

internal readonly record struct VrmDecodedTexture(byte[] Rgba, int Width, int Height);

internal readonly record struct VrmSparseDelta(int VertexIndex, Vector3 PosDelta);

internal sealed class VrmMorphTarget
{
    public string Name { get; init; } = string.Empty;
    public VrmSparseDelta[] Deltas { get; init; } = Array.Empty<VrmSparseDelta>();
}

internal sealed class VrmSubMesh
{
    public string Name { get; init; } = string.Empty;
    public int MeshIndex { get; init; }
    public int MaterialIndex { get; init; }
    public int TextureIndex { get; init; } = -1;
    public Vector4 BaseColorFactor { get; init; } = Vector4.One;
    public Vector3 ShadeColorFactor { get; init; } = new(0.78f, 0.72f, 0.78f);
    public VrmAlphaMode AlphaMode { get; init; } = VrmAlphaMode.Opaque;
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }
    public int RenderQueue { get; init; } = 2000;
    public VrmRegionTag Region { get; init; } = VrmRegionTag.Other;
    public bool HasFaceMorphs => MorphTargets.Count > 0;

    public True3DVertex[] BaseVertices { get; set; } = Array.Empty<True3DVertex>();
    public True3DVertex[] WorkingVertices { get; set; } = Array.Empty<True3DVertex>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
    public List<VrmMorphTarget> MorphTargets { get; } = [];
}

internal sealed record VrmExpressionGroupInfo(
    string Name,
    string PresetName,
    int BindCount,
    IReadOnlyList<string> TargetNames);

internal sealed record VrmSkinWeightAudit(
    int SkinIndex,
    int TotalJointCount,
    int WeightedJointCount,
    int MaxWeightedJointIndex,
    int WeightedJointsAtOrAbovePaletteLimitCount,
    IReadOnlyList<string> WeightedJointsAtOrAbovePaletteLimit);

internal sealed record VrmBoneWeightAudit(
    int MaxGpuBones,
    int SkinCount,
    int MaxSkinJointCount,
    int TotalUniqueSkinJointCount,
    int UniqueWeightedJointCount,
    int UnweightedSkinJointCount,
    int PaletteAllocatedCount,
    int Priority1HumanoidAllocatedCount,
    int Priority2SpringNonTipAllocatedCount,
    int Priority3WeightedSkinAllocatedCount,
    int OverflowedWeightedJointCount,
    IReadOnlyList<string> OverflowedWeightedJointNames,
    int WeightedJointsAtOrAbovePaletteLimitRawCount,
    int MaxWeightedJointRawIndex,
    IReadOnlyList<VrmSkinWeightAudit> Skins)
{
    public bool HasWeightedOverflow => OverflowedWeightedJointCount > 0;
    public bool FitsWithoutWeightedLoss => OverflowedWeightedJointCount == 0 && UniqueWeightedJointCount <= MaxGpuBones;
}

internal sealed class LoadedExternalModel
{
    public string FilePath { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string License { get; init; } = string.Empty;
    public bool IsVrm0 { get; init; }
    public bool IsVrm1 { get; init; }
    public bool HasHumanoidSkeleton { get; init; }
    public int TotalTriangles { get; init; }
    public int TotalMorphTargets { get; init; }
    public int MaxMorphTargetsPerPrimitive { get; init; }

    public List<VrmDecodedTexture> Textures { get; } = [];
    public List<VrmSubMesh> SubMeshes { get; } = [];

    // Semantic VRM BlendShape bindings: key -> list of (meshIndex, targetIndex, weightScale)
    public Dictionary<string, List<(int MeshIndex, int TargetIndex, float Scale)>> SemanticMorphs { get; } = new(StringComparer.OrdinalIgnoreCase);

    // Read-only VRM expression groups & GPU bone-weight palette audit statistics
    public IReadOnlyList<VrmExpressionGroupInfo> ExpressionGroups { get; init; } = Array.Empty<VrmExpressionGroupInfo>();
    public VrmBoneWeightAudit? BoneWeightAudit { get; init; }

    // Auto-detected framing & artifact mounting anchors in normalized stage coordinates!
    public Vector3 HeadCenter { get; init; } = new(0f, 0.24f, 0f);
    public Vector3 BustTarget { get; init; } = new(0f, 0.08f, 0f);
    public Vector3 FullBodyTarget { get; init; } = new(0f, -0.52f, 0f);
    public Vector3 BackArtifactAnchor { get; init; } = new(0f, -0.02f, -0.26f);
    public float ArtifactAutoScale { get; init; } = 1.0f;
    public float FullBodyZoom { get; init; } = 0.44f;

    // Exact normalized bounding box & sphere (used by Zero-Clip Dynamic Bounding-Sphere Scaling!)
    public Vector3 BoundsMin { get; init; } = new(-0.5f, -1.2f, -0.4f);
    public Vector3 BoundsMax { get; init; } = new(0.5f, 0.6f, 0.4f);
    public float BoundingRadius { get; init; } = 1.1f;

    // Full VRM / glTF 2.0 real-time skeleton & SpringBone physics topology (immutable & shared across viewports!)
    public VrmSkeletonData? Skeleton { get; init; }

    private bool _hadExpression;
    private readonly Dictionary<(int Mesh, int Target), (float Weight, float AsymBias)> _exprWeights = [];

    public LoadedExternalModel CreateLightweightInstance()
    {
        var inst = new LoadedExternalModel
        {
            FilePath = FilePath,
            DisplayName = DisplayName,
            Author = Author,
            License = License,
            IsVrm0 = IsVrm0,
            IsVrm1 = IsVrm1,
            HasHumanoidSkeleton = HasHumanoidSkeleton,
            TotalTriangles = TotalTriangles,
            TotalMorphTargets = TotalMorphTargets,
            MaxMorphTargetsPerPrimitive = MaxMorphTargetsPerPrimitive,
            ExpressionGroups = ExpressionGroups,
            BoneWeightAudit = BoneWeightAudit,
            HeadCenter = HeadCenter,
            BustTarget = BustTarget,
            FullBodyTarget = FullBodyTarget,
            BackArtifactAnchor = BackArtifactAnchor,
            ArtifactAutoScale = ArtifactAutoScale,
            FullBodyZoom = FullBodyZoom,
            BoundsMin = BoundsMin,
            BoundsMax = BoundsMax,
            BoundingRadius = BoundingRadius,
            Skeleton = Skeleton
        };
        inst.Textures.AddRange(Textures);
        foreach (var kv in SemanticMorphs) inst.SemanticMorphs[kv.Key] = kv.Value;
        foreach (var sm in SubMeshes)
        {
            var workVerts = sm.HasFaceMorphs ? (True3DVertex[])sm.BaseVertices.Clone() : sm.BaseVertices;
            var cloned = new VrmSubMesh
            {
                Name = sm.Name,
                MeshIndex = sm.MeshIndex,
                MaterialIndex = sm.MaterialIndex,
                TextureIndex = sm.TextureIndex,
                BaseColorFactor = sm.BaseColorFactor,
                ShadeColorFactor = sm.ShadeColorFactor,
                AlphaMode = sm.AlphaMode,
                AlphaCutoff = sm.AlphaCutoff,
                DoubleSided = sm.DoubleSided,
                RenderQueue = sm.RenderQueue,
                Region = sm.Region,
                BaseVertices = sm.BaseVertices,
                WorkingVertices = workVerts,
                Indices = sm.Indices
            };
            cloned.MorphTargets.AddRange(sm.MorphTargets);
            inst.SubMeshes.Add(cloned);
        }
        return inst;
    }

    /// <summary>
    /// Drops CPU-side texture bytes and immutable vertex/index arrays on this live viewport instance
    /// once D3D11 has uploaded them into GPU resources. Keeps only morph-driven face vertices (~200 KB).
    /// </summary>
    public void ReleaseUploadedCpuBuffers()
    {
        Textures.Clear();
        Textures.TrimExcess();
        for (int i = 0; i < SubMeshes.Count; i++)
        {
            var sm = SubMeshes[i];
            sm.Indices = Array.Empty<uint>();
            if (!sm.HasFaceMorphs)
            {
                sm.BaseVertices = Array.Empty<True3DVertex>();
                sm.WorkingVertices = Array.Empty<True3DVertex>();
            }
        }
    }

    /// <summary>
    /// Evaluates continuous facial expression parameters (SmileArc, SmileAsymmetry, MouthOpenness,
    /// MouthCornerLift, Left/Right Eye Wink, BrowTilt, MouthOverlay Fang, Companion SmileDelta &amp; BlinkT)
    /// directly onto the real VRM / glTF morph targets!
    /// Returns true if any submesh vertex positions were modified.
    /// </summary>
    public bool ApplyExpressions(True3DAvatarConfig cfg, float blinkT = 0f, float smileDelta = 0f,
        float browDelta = 0f, float mouthOpen01 = 0f)
    {
        if (TotalMorphTargets == 0) return false;

        float effSmile = Math.Clamp(cfg.SmileArc + smileDelta, -100f, 100f) / 100f; // -1..+1
        float asym = Math.Clamp(cfg.SmileAsymmetry, -100, 100) / 100f;             // -1..+1
        float cornerUp = Math.Clamp(cfg.MouthCornerLift, -50, 50) / 50f;           // -1..+1
        float openNorm = Math.Clamp(cfg.MouthOpenness / 100f + mouthOpen01, 0f, 1f);             // 0..1
        float blinkL = Math.Clamp(MathF.Max(cfg.LeftEyeClose / 100f, blinkT), 0f, 1f);
        float blinkR = Math.Clamp(MathF.Max(cfg.RightEyeClose / 100f, blinkT), 0f, 1f);
        float browTilt = Math.Clamp(cfg.BrowTilt + browDelta, -45f, 45f) / 45f;                  // -1 sorrow .. +1 angry
        bool wantFang = cfg.MouthOverlay is True3DMouthOverlay.SingleFang or True3DMouthOverlay.TwinFangs;

        // Reuse per-instance weight map so blinking / expression frames allocate zero heap dictionaries!
        var weights = _exprWeights;
        weights.Clear();

        void AddSem(string semKey, float w, float asymBias = 0f)
        {
            if (w <= 0.004f) return;
            if (!SemanticMorphs.TryGetValue(semKey, out var list)) return;
            foreach (var (mIdx, tIdx, sc) in list)
            {
                float eff = Math.Clamp(w * sc, 0f, 1.35f);
                var key = (mIdx, tIdx);
                if (weights.TryGetValue(key, out var prev))
                    weights[key] = (MathF.Max(prev.Weight, eff), MathF.Abs(asymBias) > MathF.Abs(prev.AsymBias) ? asymBias : prev.AsymBias);
                else
                    weights[key] = (eff, asymBias);
            }
        }

        // 1. Continuous Smile Arc (-100..+100) + Asymmetric One-Sided Smirk!
        if (effSmile > 0.02f)
        {
            // Gentle closed smile (0..0.6) transitions smoothly into radiant smile (0.4..1.0)!
            float softSmile = MathF.Min(1f, effSmile * 1.25f);
            float bigSmile = Math.Clamp((effSmile - 0.35f) / 0.65f, 0f, 1f);

            // Prefer mouth-only morphs if available so eye blink/wink stays independently controllable!
            bool hasMouthOnly = SemanticMorphs.ContainsKey("mth_fun") || SemanticMorphs.ContainsKey("mth_joy") || SemanticMorphs.ContainsKey("mth_up");
            if (hasMouthOnly)
            {
                AddSem("mth_up", MathF.Min(1f, softSmile * 0.85f + MathF.Max(0f, cornerUp) * 0.45f), asym);
                AddSem("mth_fun", softSmile * (0.85f - openNorm * 0.35f), asym);
                if (bigSmile > 0.02f) AddSem("mth_joy", bigSmile * (0.65f - openNorm * 0.25f), asym);
                if (cfg.SmileLinkCheekAndEye && effSmile > 0.25f)
                {
                    float eyeJoy = (effSmile - 0.25f) * 0.72f;
                    if (blinkL < 0.7f) AddSem("eye_joy_l", eyeJoy);
                    if (blinkR < 0.7f) AddSem("eye_joy_r", eyeJoy);
                    AddSem("brw_joy", effSmile * 0.45f);
                }
            }
            else
            {
                // Fallback for models that only expose VRM preset Joy / Fun / Happy
                AddSem("fun", softSmile * 0.75f, asym);
                if (bigSmile > 0.02f) AddSem("joy", bigSmile * 0.85f, asym);
            }
        }
        else if (effSmile < -0.02f)
        {
            float neg = -effSmile;
            bool hasMouthDown = SemanticMorphs.ContainsKey("mth_down") || SemanticMorphs.ContainsKey("mth_sorrow");
            if (hasMouthDown)
            {
                AddSem("mth_down", neg * 0.90f, asym);
                AddSem("mth_sorrow", neg * 0.65f, asym);
                if (neg > 0.55f) AddSem("brw_sorrow", (neg - 0.55f) * 1.2f);
            }
            else
            {
                AddSem("sorrow", neg * 0.85f, asym);
            }
        }
        else if (MathF.Abs(cornerUp) > 0.08f)
        {
            if (cornerUp > 0) AddSem("mth_up", cornerUp * 0.85f, asym);
            else AddSem("mth_down", -cornerUp * 0.85f, asym);
        }

        // 2. Mouth Openness (0..100 -> smooth vocal A + subtle O)
        if (openNorm > 0.02f)
        {
            AddSem("mth_a", openNorm * 0.95f);
            if (effSmile < -0.2f) AddSem("mth_o", openNorm * 0.35f);
        }

        // 3. Cute Fangs (VRoid Fcl_HA_Fung1 / Fung2!)
        if (wantFang) AddSem("fang", 1.0f);

        // 4. Independent Left / Right Eye Wink & Blink!
        if (SemanticMorphs.ContainsKey("blink_l") && SemanticMorphs.ContainsKey("blink_r"))
        {
            AddSem("blink_l", blinkL);
            AddSem("blink_r", blinkR);
        }
        else if (blinkL > 0.02f || blinkR > 0.02f)
        {
            // Model only has symmetric blink -> use X-side asymmetry masking for real L/R wink!
            if (MathF.Abs(blinkL - blinkR) < 0.08f)
                AddSem("blink", MathF.Max(blinkL, blinkR));
            else if (blinkL > blinkR)
                AddSem("blink", blinkL, -1.0f);
            else
                AddSem("blink", blinkR, +1.0f);
        }

        // 5. Eyebrow Mood (BrowTilt: -45 worried/sorrow .. +45 fierce/angry)
        if (browTilt > 0.15f)
            AddSem("brw_angry", (browTilt - 0.15f) / 0.85f);
        else if (browTilt < -0.15f)
            AddSem("brw_sorrow", (-browTilt - 0.15f) / 0.85f);

        // 6. Sparkle / Starry eye overlay if EyeHighlight == SparkleCross
        if (cfg.EyeHighlight == True3DEyeHighlightStyle.SparkleCross && SemanticMorphs.ContainsKey("eye_extra"))
            AddSem("eye_extra", 0.95f);

        bool anyChanged = false;
        foreach (var sm in SubMeshes)
        {
            if (sm.MorphTargets.Count == 0) continue;
            Array.Copy(sm.BaseVertices, sm.WorkingVertices, sm.BaseVertices.Length);

            for (int t = 0; t < sm.MorphTargets.Count; t++)
            {
                if (!weights.TryGetValue((sm.MeshIndex, t), out var entry) || entry.Weight <= 0.004f)
                    continue;

                var deltas = sm.MorphTargets[t].Deltas;
                float w = entry.Weight;
                float bias = entry.AsymBias;

                if (MathF.Abs(bias) < 0.05f)
                {
                    for (int k = 0; k < deltas.Length; k++)
                        sm.WorkingVertices[deltas[k].VertexIndex].Pos += deltas[k].PosDelta * w;
                }
                else
                {
                    // Smooth horizontal asymmetry modulation across X=0 (turns symmetric Smile into real one-sided smirk!)
                    for (int k = 0; k < deltas.Length; k++)
                    {
                        int vi = deltas[k].VertexIndex;
                        float vx = sm.BaseVertices[vi].Pos.X;
                        // Smooth transition across [-0.04..+0.04] around face midline
                        float side = Math.Clamp(vx / 0.045f, -1f, 1f);
                        float sideMask = Math.Clamp(1f + bias * side * 0.95f - MathF.Abs(bias) * 0.25f, 0.05f, 1.35f);
                        sm.WorkingVertices[vi].Pos += deltas[k].PosDelta * (w * sideMask);
                    }
                }
                anyChanged = true;
            }
        }
        // A return to a neutral face must also upload the restored vertex buffer.
        bool dirty = anyChanged || _hadExpression;
        _hadExpression = anyChanged;
        return dirty;
    }
}

/// <summary>
/// Industrial-grade Zero-NuGet glTF 2.0 (.glb) &amp; VRM (.vrm 0.x / 1.0) loader:
/// - Full multi-mesh / multi-primitive / multi-material extraction with per-material RGBA textures
/// - VRM MToon metadata (_MainTex, _ShadeColor, renderQueue, AlphaMode OPAQUE/MASK/BLEND, doubleSided)
/// - Full scene graph hierarchy + Humanoid detection + unbaked skeletal bind pose
/// - Complete sparse BlendShape / Morph Target parsing (VRoid Fcl_*, VRM 0.x/1.0 presets, ARKit 52)
/// - Auto bust/full-body framing &amp; upper-back 3D Quota Artifact anchor calculation!
/// </summary>
internal static class GlbVrmModelLoader
{
    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint ChunkJson = 0x4E4F534A; // "JSON"
    private const uint ChunkBin = 0x004E4942;  // "BIN\0"

    private static readonly object ModelCacheGate = new();
    private static readonly List<(string CacheKey, LoadedExternalModel Model)> ModelLruCache = [];
    private const int MaxCachedModels = 1;

    /// <summary>
    /// Thread-safe bounded LRU cache returning a lightweight per-viewport instance in &lt;0.1ms (10,000x faster than cold VRM reload!).
    /// Shares immutable textures, base meshes, indices, and morph targets across Desktop Orb and Style Studio!
    /// </summary>
    public static bool TryGetCachedOrLoadGlbOrVrm(string filePath, out LoadedExternalModel? model, out string error)
    {
        model = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "3D 模型文件不存在。";
            return false;
        }

        string fullPath;
        string cacheKey;
        try
        {
            fullPath = Path.GetFullPath(filePath);
            var fi = new FileInfo(fullPath);
            cacheKey = $"{fullPath}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
        }
        catch
        {
            return TryLoadGlbOrVrm(filePath, out model, out error);
        }

        lock (ModelCacheGate)
        {
            for (int i = 0; i < ModelLruCache.Count; i++)
            {
                if (string.Equals(ModelLruCache[i].CacheKey, cacheKey, StringComparison.OrdinalIgnoreCase))
                {
                    var hit = ModelLruCache[i];
                    if (i > 0) { ModelLruCache.RemoveAt(i); ModelLruCache.Insert(0, hit); }
                    model = hit.Model.CreateLightweightInstance();
                    return true;
                }
            }
        }

        if (!TryLoadGlbOrVrm(fullPath, out var loaded, out error) || loaded is null)
            return false;

        lock (ModelCacheGate)
        {
            for (int i = ModelLruCache.Count - 1; i >= 0; i--)
                if (string.Equals(ModelLruCache[i].CacheKey, cacheKey, StringComparison.OrdinalIgnoreCase))
                    ModelLruCache.RemoveAt(i);
            ModelLruCache.Insert(0, (cacheKey, loaded));
            while (ModelLruCache.Count > MaxCachedModels)
                ModelLruCache.RemoveAt(ModelLruCache.Count - 1);
        }

        model = loaded.CreateLightweightInstance();
        return true;
    }

    public static void ClearModelCache()
    {
        lock (ModelCacheGate) ModelLruCache.Clear();
    }

    public static unsafe bool TryLoadGlbOrVrm(string filePath, out LoadedExternalModel? model, out string error)
    {
        model = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "3D 模型文件不存在。";
            return false;
        }

        try
        {
            long fileLen = new FileInfo(filePath).Length;
            if (fileLen < 20 || fileLen > int.MaxValue) { error = "文件过小或过大，不是有效的 .glb/.vrm 文件。"; return false; }

            using var mmf = MemoryMappedFile.CreateFromFile(filePath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            using var accessor = mmf.CreateViewAccessor(0, fileLen, MemoryMappedFileAccess.Read);
            byte* basePtr = null;
            accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
            try
            {
            int totalBytesLen = (int)fileLen;
            ReadOnlySpan<byte> allSpan = new(basePtr, totalBytesLen);

            uint magic = BitConverter.ToUInt32(allSpan[..4]);
            uint version = BitConverter.ToUInt32(allSpan.Slice(4, 4));
            if (magic != GlbMagic || version != 2)
            {
                error = "仅支持标准二进制 glTF 2.0 (.glb) 或 VRM (.vrm) 文件。";
                return false;
            }

            int binOffset = -1, binLength = 0;
            ReadOnlySpan<byte> jsonSpan = default;
            int offset = 12;
            while (offset + 8 <= totalBytesLen)
            {
                int chunkLen = BitConverter.ToInt32(allSpan.Slice(offset, 4));
                uint chunkType = BitConverter.ToUInt32(allSpan.Slice(offset + 4, 4));
                offset += 8;
                if (chunkLen < 0 || offset + chunkLen > totalBytesLen) break;
                if (chunkType == ChunkJson) jsonSpan = allSpan.Slice(offset, chunkLen);
                else if (chunkType == ChunkBin) { binOffset = offset; binLength = chunkLen; }
                offset += chunkLen;
            }

            if (jsonSpan.IsEmpty || binOffset < 0 || binLength <= 0) { error = "GLB/VRM 缺少 JSON 或 BIN 数据块。"; return false; }
            ReadOnlySpan<byte> binSpan = allSpan.Slice(binOffset, binLength);

            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(jsonSpan).TrimEnd('\0'));
            var root = doc.RootElement;
            if (!root.TryGetProperty("meshes", out var meshes) || !root.TryGetProperty("accessors", out var accessors) || !root.TryGetProperty("bufferViews", out var bufferViews))
            {
                error = "模型中未找到有效的网格数据。";
                return false;
            }

            // 1. Detect VRM 0.x vs VRM 1.0 + Metadata + Humanoid Bones + MToon Material Properties
            bool isVrm0 = false, isVrm1 = false;
            string title = Path.GetFileNameWithoutExtension(filePath);
            string author = string.Empty, license = string.Empty;
            var humanBones = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var vrm0MatProps = new Dictionary<int, (int RenderQueue, Vector3 ShadeColor, float Cutoff, int CullMode, int BlendMode, int MainTex)>();

            if (root.TryGetProperty("extensions", out var exts))
            {
                if (exts.TryGetProperty("VRM", out var vrm0))
                {
                    isVrm0 = true;
                    if (vrm0.TryGetProperty("meta", out var meta))
                    {
                        if (meta.TryGetProperty("title", out var tEl) && !string.IsNullOrWhiteSpace(tEl.GetString())) title = tEl.GetString()!;
                        if (meta.TryGetProperty("author", out var aEl)) author = aEl.GetString() ?? string.Empty;
                        if (meta.TryGetProperty("licenseName", out var lEl)) license = lEl.GetString() ?? string.Empty;
                    }
                    if (vrm0.TryGetProperty("humanoid", out var hum) && hum.TryGetProperty("humanBones", out var hbs) && hbs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var hb in hbs.EnumerateArray())
                        {
                            if (hb.TryGetProperty("bone", out var bn) && hb.TryGetProperty("node", out var nd) && nd.GetInt32() >= 0)
                                humanBones[bn.GetString() ?? ""] = nd.GetInt32();
                        }
                    }
                    if (vrm0.TryGetProperty("materialProperties", out var mps) && mps.ValueKind == JsonValueKind.Array)
                    {
                        int mi = 0;
                        foreach (var mp in mps.EnumerateArray())
                        {
                            int rq = mp.TryGetProperty("renderQueue", out var rqEl) ? rqEl.GetInt32() : 2000;
                            var shade = new Vector3(0.80f, 0.73f, 0.78f);
                            float cutoff = 0.5f;
                            int cullMode = 2;
                            int blendMode = 0;
                            int mainTex = -1;
                            if (mp.TryGetProperty("vectorProperties", out var vp) && vp.TryGetProperty("_ShadeColor", out var sc) && sc.GetArrayLength() >= 3)
                                shade = new Vector3(sc[0].GetSingle(), sc[1].GetSingle(), sc[2].GetSingle());
                            if (mp.TryGetProperty("floatProperties", out var fp))
                            {
                                if (fp.TryGetProperty("_Cutoff", out var cf)) cutoff = cf.GetSingle();
                                if (fp.TryGetProperty("_CullMode", out var cm)) cullMode = (int)MathF.Round(cm.GetSingle());
                                if (fp.TryGetProperty("_BlendMode", out var bm)) blendMode = (int)MathF.Round(bm.GetSingle());
                            }
                            if (mp.TryGetProperty("textureProperties", out var tp) && tp.TryGetProperty("_MainTex", out var mt))
                                mainTex = mt.GetInt32();
                            vrm0MatProps[mi++] = (rq, shade, cutoff, cullMode, blendMode, mainTex);
                        }
                    }
                }
                else if (exts.TryGetProperty("VRMC_vrm", out var vrm1))
                {
                    isVrm1 = true;
                    if (vrm1.TryGetProperty("meta", out var meta))
                    {
                        if (meta.TryGetProperty("name", out var tEl) && !string.IsNullOrWhiteSpace(tEl.GetString())) title = tEl.GetString()!;
                        if (meta.TryGetProperty("licenseUrl", out var lEl)) license = lEl.GetString() ?? string.Empty;
                    }
                    if (vrm1.TryGetProperty("humanoid", out var hum) && hum.TryGetProperty("humanBones", out var hbs) && hbs.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in hbs.EnumerateObject())
                        {
                            if (prop.Value.TryGetProperty("node", out var nd) && nd.GetInt32() >= 0)
                                humanBones[prop.Name] = nd.GetInt32();
                        }
                    }
                }
            }

            // 2. Parse Scene Graph Nodes & compute the original, unposed bind matrices.
            int nodeCount = root.TryGetProperty("nodes", out var nodesEl) ? nodesEl.GetArrayLength() : 0;
            var nodeNames = new string[nodeCount];
            var nodeChildren = new List<int>[nodeCount];
            var localT = new Vector3[nodeCount];
            var localR = new Quaternion[nodeCount];
            var localS = new Vector3[nodeCount];
            var localMatOverride = new Matrix4x4?[nodeCount];
            var parentIdx = new int[nodeCount];
            Array.Fill(parentIdx, -1);
            var nodeMesh = new int[nodeCount];
            var nodeSkin = new int[nodeCount];
            Array.Fill(nodeMesh, -1);
            Array.Fill(nodeSkin, -1);

            for (int i = 0; i < nodeCount; i++)
            {
                localR[i] = Quaternion.Identity;
                localS[i] = Vector3.One;
                nodeChildren[i] = [];
                var n = nodesEl[i];
                nodeNames[i] = n.TryGetProperty("name", out var nmEl) ? (nmEl.GetString() ?? $"Node_{i}") : $"Node_{i}";
                if (n.TryGetProperty("mesh", out var mEl)) nodeMesh[i] = mEl.GetInt32();
                if (n.TryGetProperty("skin", out var sEl)) nodeSkin[i] = sEl.GetInt32();
                if (n.TryGetProperty("matrix", out var matEl) && matEl.GetArrayLength() == 16)
                {
                    var matrix = ReadMat4Json(matEl);
                    if (!Matrix4x4.Decompose(matrix, out localS[i], out localR[i], out localT[i]))
                        localMatOverride[i] = matrix;
                }
                else
                {
                    if (n.TryGetProperty("translation", out var tEl) && tEl.GetArrayLength() >= 3)
                        localT[i] = new Vector3(tEl[0].GetSingle(), tEl[1].GetSingle(), tEl[2].GetSingle());
                    if (n.TryGetProperty("rotation", out var rEl) && rEl.GetArrayLength() >= 4)
                        localR[i] = Quaternion.Normalize(new Quaternion(rEl[0].GetSingle(), rEl[1].GetSingle(), rEl[2].GetSingle(), rEl[3].GetSingle()));
                    if (n.TryGetProperty("scale", out var scEl) && scEl.GetArrayLength() >= 3)
                        localS[i] = new Vector3(scEl[0].GetSingle(), scEl[1].GetSingle(), scEl[2].GetSingle());
                }
                if (n.TryGetProperty("children", out var chEl))
                {
                    foreach (var c in chEl.EnumerateArray())
                    {
                        int ci = c.GetInt32();
                        if (ci >= 0 && ci < nodeCount)
                        {
                            parentIdx[ci] = i;
                            nodeChildren[i].Add(ci);
                        }
                    }
                }
            }

            Matrix4x4[] ComputeAllWorld(Quaternion[] rotArr)
            {
                var world = new Matrix4x4[nodeCount];
                var computed = new bool[nodeCount];
                Matrix4x4 GetWorld(int idx)
                {
                    if (computed[idx]) return world[idx];
                    Matrix4x4 loc = localMatOverride[idx] ?? (Matrix4x4.CreateScale(localS[idx]) * Matrix4x4.CreateFromQuaternion(rotArr[idx]) * Matrix4x4.CreateTranslation(localT[idx]));
                    world[idx] = parentIdx[idx] >= 0 ? loc * GetWorld(parentIdx[idx]) : loc;
                    computed[idx] = true;
                    return world[idx];
                }
                for (int i = 0; i < nodeCount; i++) GetWorld(i);
                return world;
            }

            var bindWorld = ComputeAllWorld(localR);
            // Do not bake a relaxed pose into the vertices. Applying weighted skinning twice
            // permanently pinches the shoulders and twists cuffs on raised-arm performances.

            // 3. Parse Skins, SpringBone Chains & Build 128-Bone GPU Skinning Palette!
            var skinMatrices = new List<Matrix4x4[]>();
            var skinJointNodes = new List<int[]>();
            if (root.TryGetProperty("skins", out var skinsEl))
            {
                foreach (var sk in skinsEl.EnumerateArray())
                {
                    var joints = sk.GetProperty("joints").EnumerateArray().Select(j => j.GetInt32()).ToArray();
                    skinJointNodes.Add(joints);
                    Matrix4x4[]? ibms = sk.TryGetProperty("inverseBindMatrices", out var ibmEl)
                        ? ReadMat4Accessor(binSpan, accessors[ibmEl.GetInt32()], bufferViews)
                        : null;
                    var mats = new Matrix4x4[joints.Length];
                    for (int j = 0; j < joints.Length; j++)
                    {
                        var ibm = ibms is not null && j < ibms.Length ? ibms[j] : Matrix4x4.Identity;
                        var pw = joints[j] >= 0 && joints[j] < nodeCount ? bindWorld[joints[j]] : Matrix4x4.Identity;
                        mats[j] = ibm * pw;
                    }
                    skinMatrices.Add(mats);
                }
            }

            // Parse VRM 0.x secondaryAnimation & VRM 1.0 VRMC_springBone hair/skirt/ribbon physics chains + colliders
            var (springChains, springColliderGroups) = ParseVrmSpringBoneChainsAndColliders(root, nodeCount, nodeChildren, nodeNames);

            // Collect Mesh-to-Node/Skin instances early so we can audit real weighted joints (weight > 0) before GPU palette allocation!
            var meshInstances = new List<(int NodeIdx, int MeshIdx, int SkinIdx, Matrix4x4 NodeWorld)>();
            for (int n = 0; n < nodeCount; n++)
            {
                if (nodeMesh[n] >= 0)
                    meshInstances.Add((n, nodeMesh[n], nodeSkin[n], bindWorld[n]));
            }
            if (meshInstances.Count == 0)
            {
                for (int m = 0; m < meshes.GetArrayLength(); m++)
                    meshInstances.Add((-1, m, -1, Matrix4x4.Identity));
            }

            // Build prioritized 128-slot GPU Bone Palette:
            // Priority 1: Mapped Humanoid bones (core pose lossless)
            // Priority 2: VRM SpringBone non-tip chains (secondary motion protected)
            // Priority 3: Weighted skin joints ONLY (weight > 0) so unweighted joints never crowd out 128 GPU bone slots!
            var humanoidNodes = new int[(int)HumanoidBoneId.Count];
            Array.Fill(humanoidNodes, -1);
            foreach (var kv in humanBones)
            {
                if (VrmSkeletonData.TryMapVrmBoneName(kv.Key, out var hId, isVrm1) && kv.Value >= 0 && kv.Value < nodeCount)
                    humanoidNodes[(int)hId] = kv.Value;
            }

            var (paletteList, nodeToPalette, boneWeightAudit) = AllocateCompactedBonePalette(
                nodeCount,
                nodeNames,
                humanoidNodes,
                springChains,
                skinJointNodes,
                meshInstances,
                meshes,
                accessors,
                bufferViews,
                binSpan);

            int ResolvePaletteSlot(int nodeIdx)
            {
                int cur = nodeIdx;
                int guard = 0;
                while (cur >= 0 && cur < nodeCount && guard++ < 64)
                {
                    int slot = nodeToPalette[cur];
                    if (slot >= 0) return slot;
                    cur = parentIdx[cur];
                }
                return paletteList.Count > 0 ? 0 : -1;
            }

            // 4. Decode ONLY Referenced BaseColor / _MainTex Textures (skipping unused normal/emission/thumb PNGs!)
            var texturesEl = root.TryGetProperty("textures", out var tx) ? tx : default;
            var imagesEl = root.TryGetProperty("images", out var im) ? im : default;
            var materialsEl = root.TryGetProperty("materials", out var ml) ? ml : default;

            var decodedTexList = new List<VrmDecodedTexture>();
            var imageIdxToDecodedIdx = new Dictionary<int, int>();

            int totalImageCount = imagesEl.ValueKind == JsonValueKind.Array ? imagesEl.GetArrayLength() : 0;
            var parallelDecodedImages = new VrmDecodedTexture?[totalImageCount];
            if (totalImageCount > 0)
            {
                var imageUsed = new bool[totalImageCount];
                var imageMaxDims = new int[totalImageCount];
                Array.Fill(imageMaxDims, 512);
                if (materialsEl.ValueKind == JsonValueKind.Array && texturesEl.ValueKind == JsonValueKind.Array)
                {
                    int texCount = texturesEl.GetArrayLength();
                    int mCount = materialsEl.GetArrayLength();
                    for (int mi = 0; mi < mCount; mi++)
                    {
                        var mat = materialsEl[mi];
                        int tIdx = -1;
                        if (mat.TryGetProperty("pbrMetallicRoughness", out var pbr)
                            && pbr.TryGetProperty("baseColorTexture", out var bct)
                            && bct.TryGetProperty("index", out var bti))
                            tIdx = bti.GetInt32();
                        if (tIdx < 0 && vrm0MatProps.TryGetValue(mi, out var mp) && mp.MainTex >= 0)
                            tIdx = mp.MainTex;
                        if (tIdx >= 0 && tIdx < texCount && texturesEl[tIdx].TryGetProperty("source", out var se))
                        {
                            int ii = se.GetInt32();
                            if (ii >= 0 && ii < totalImageCount)
                            {
                                imageUsed[ii] = true;
                                imageMaxDims[ii] = 512;
                            }
                        }
                    }
                }
                else
                {
                    Array.Fill(imageUsed, true);
                }

                var jobs = new (int ImgIdx, int Offset, int Length, int MaxDim)[totalImageCount];
                int jobCount = 0;
                for (int ii = 0; ii < totalImageCount; ii++)
                {
                    if (!imageUsed[ii]) continue;
                    if (imagesEl[ii].TryGetProperty("bufferView", out var bvEl))
                    {
                        var bv = bufferViews[bvEl.GetInt32()];
                        int off = bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0;
                        int len = bv.GetProperty("byteLength").GetInt32();
                        if (off >= 0 && len > 0 && off + len <= binLength)
                            jobs[jobCount++] = (ii, binOffset + off, len, imageMaxDims[ii]);
                    }
                }

                // Cap ThreadPool fan-out so loading a VRM never spawns dozens of idle OS worker threads
                nint baseAddr = (nint)basePtr;
                var parOpts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4) };
                Parallel.For(0, jobCount, parOpts, j =>
                {
                    var job = jobs[j];
                    if (TryDecodeImageBytes((byte*)baseAddr, totalBytesLen, job.Offset, job.Length, job.MaxDim, out var rgba, out int w, out int h) && rgba is not null)
                        parallelDecodedImages[job.ImgIdx] = new VrmDecodedTexture(rgba, w, h);
                });
            }

            int ResolveTextureIndex(int gltfTexIdx, VrmRegionTag region)
            {
                if (gltfTexIdx < 0 || texturesEl.ValueKind != JsonValueKind.Array || gltfTexIdx >= texturesEl.GetArrayLength())
                    return -1;
                var texObj = texturesEl[gltfTexIdx];
                if (!texObj.TryGetProperty("source", out var srcEl)) return -1;
                int imgIdx = srcEl.GetInt32();
                if (imgIdx < 0 || imgIdx >= parallelDecodedImages.Length)
                    return -1;
                if (imageIdxToDecodedIdx.TryGetValue(imgIdx, out int existing))
                    return existing;
                if (parallelDecodedImages[imgIdx] is not { } pre)
                    return -1;

                int idx = decodedTexList.Count;
                decodedTexList.Add(pre);
                imageIdxToDecodedIdx[imgIdx] = idx;
                return idx;
            }

            // 5. VRM 0.x faces -Z, so rotate 180° around Y to face +Z toward our camera!
            Matrix4x4 facingFix = isVrm0 ? Matrix4x4.CreateRotationY(MathF.PI) : Matrix4x4.Identity;

            var subMeshes = new List<VrmSubMesh>();
            var minP = new Vector3(float.MaxValue);
            var maxP = new Vector3(float.MinValue);
            int totalTris = 0;
            int totalMorphs = 0;

            foreach (var (hostNodeIdx, meshIdx, skinIdx, nodeWorld) in meshInstances)
            {
                if (meshIdx < 0 || meshIdx >= meshes.GetArrayLength()) continue;
                var meshEl = meshes[meshIdx];
                string meshName = meshEl.TryGetProperty("name", out var mn) ? (mn.GetString() ?? $"Mesh_{meshIdx}") : $"Mesh_{meshIdx}";
                var meshTargetNames = ReadTargetNames(meshEl);

                if (!meshEl.TryGetProperty("primitives", out var prims)) continue;
                Matrix4x4[]? jointsMat = (skinIdx >= 0 && skinIdx < skinMatrices.Count) ? skinMatrices[skinIdx] : null;
                int[]? jointsNodes = (skinIdx >= 0 && skinIdx < skinJointNodes.Count) ? skinJointNodes[skinIdx] : null;
                int rigidFallbackSlot = hostNodeIdx >= 0 ? ResolvePaletteSlot(hostNodeIdx) : -1;
                Matrix4x4 rigidTransform = nodeWorld * facingFix;

                // Cache skinned vertex pools & morph delta accessors per unique accessor tuple inside this mesh!
                // VRoid VRM files often share ONE 15K-vertex POSITION accessor across 46 hair primitives (31x duplication!).
                var skinnedPoolCache = new Dictionary<(int Pos, int Nrm, int Uv, int J, int W), (Vector3[] Pos, Vector3[] Nrm, Vector2[]? Uvs, uint[] Bi0, uint[] Bi1, uint[] Bi2, uint[] Bi3, Vector4[] Bw, Matrix4x4[]? SkinRots, bool HasRawNrm)>();
                var morphDeltaCache = new Dictionary<int, Vector3[]>();

                // Batch identical-material non-morph primitives sharing the same vertex pool into 1 draw call!
                var mergeBuckets = new Dictionary<(int Pos, int Nrm, int Uv, int J, int W, int MatIdx, int TexIdx, VrmAlphaMode Alpha, bool Dbl, int Rq, VrmRegionTag Reg), (string Name, int MatIdx, int TexIdx, Vector4 BaseF, Vector3 ShadeF, VrmAlphaMode Alpha, float Cutoff, bool Dbl, int Rq, VrmRegionTag Reg, (int Pos, int Nrm, int Uv, int J, int W) PoolKey, List<uint> Indices)>();

                bool meshHasAnyTargets = false;
                foreach (var pCheck in prims.EnumerateArray())
                {
                    if (pCheck.TryGetProperty("targets", out var tc) && tc.ValueKind == JsonValueKind.Array && tc.GetArrayLength() > 0)
                    {
                        meshHasAnyTargets = true;
                        break;
                    }
                }

                int primNum = 0;
                foreach (var prim in prims.EnumerateArray())
                {
                    primNum++;
                    if (!prim.TryGetProperty("attributes", out var attrs) || !attrs.TryGetProperty("POSITION", out var posAccEl))
                        continue;

                    int posAcc = posAccEl.GetInt32();
                    int nrmAcc = attrs.TryGetProperty("NORMAL", out var nrmAccEl) ? nrmAccEl.GetInt32() : -1;
                    int uvAcc = attrs.TryGetProperty("TEXCOORD_0", out var uvAccEl) ? uvAccEl.GetInt32() : -1;
                    int jAcc = (jointsMat is not null && attrs.TryGetProperty("JOINTS_0", out var jEl)) ? jEl.GetInt32() : -1;
                    int wAcc = (jointsMat is not null && jAcc >= 0 && attrs.TryGetProperty("WEIGHTS_0", out var wEl)) ? wEl.GetInt32() : -1;
                    var poolKey = (posAcc, nrmAcc, uvAcc, jAcc, wAcc);

                    if (!skinnedPoolCache.TryGetValue(poolKey, out var pool))
                    {
                        var rawPos = ReadVec3Accessor(binSpan, accessors[posAcc], bufferViews);
                        if (rawPos.Length == 0) continue;
                        var rawNrm = nrmAcc >= 0 ? ReadVec3Accessor(binSpan, accessors[nrmAcc], bufferViews) : null;
                        var uvs = uvAcc >= 0 ? ReadVec2Accessor(binSpan, accessors[uvAcc], bufferViews) : null;
                        (ushort J0, ushort J1, ushort J2, ushort J3)[]? joints0 = jAcc >= 0 ? ReadJointsAccessor(binSpan, accessors[jAcc], bufferViews) : null;
                        var weights0 = wAcc >= 0 ? ReadWeightsAccessor(binSpan, accessors[wAcc], bufferViews) : null;

                        int vLen = rawPos.Length;
                        var pArr = new Vector3[vLen];
                        var nArr = new Vector3[vLen];
                        var bi0Arr = new uint[vLen];
                        var bi1Arr = new uint[vLen];
                        var bi2Arr = new uint[vLen];
                        var bi3Arr = new uint[vLen];
                        var bwArr = new Vector4[vLen];
                        bool hasSkin = jointsMat is not null && joints0 is not null && weights0 is not null;
                        var skinRots = (hasSkin && meshHasAnyTargets) ? new Matrix4x4[vLen] : null;

                        for (int i = 0; i < vLen; i++)
                        {
                            Vector3 p, n;
                            if (hasSkin && i < joints0!.Length && i < weights0!.Length)
                            {
                                var j = joints0[i];
                                var w = weights0[i];
                                float wSum = w.X + w.Y + w.Z + w.W;
                                if (wSum < 1e-4f) { w = new Vector4(1, 0, 0, 0); wSum = 1f; }
                                float nw0 = w.X / wSum, nw1 = w.Y / wSum, nw2 = w.Z / wSum, nw3 = w.W / wSum;
                                Matrix4x4 m = default;
                                if (nw0 > 0 && j.J0 < jointsMat!.Length) m += jointsMat[j.J0] * nw0;
                                if (nw1 > 0 && j.J1 < jointsMat!.Length) m += jointsMat[j.J1] * nw1;
                                if (nw2 > 0 && j.J2 < jointsMat!.Length) m += jointsMat[j.J2] * nw2;
                                if (nw3 > 0 && j.J3 < jointsMat!.Length) m += jointsMat[j.J3] * nw3;
                                m *= facingFix;
                                if (skinRots is not null) skinRots[i] = m;
                                p = Vector3.Transform(rawPos[i], m);
                                n = rawNrm is not null && i < rawNrm.Length ? Vector3.TransformNormal(rawNrm[i], m) : Vector3.UnitZ;

                                if (jointsNodes is not null && paletteList.Count > 0)
                                {
                                    int s0 = j.J0 < jointsNodes.Length ? ResolvePaletteSlot(jointsNodes[j.J0]) : 0;
                                    int s1 = j.J1 < jointsNodes.Length ? ResolvePaletteSlot(jointsNodes[j.J1]) : s0;
                                    int s2 = j.J2 < jointsNodes.Length ? ResolvePaletteSlot(jointsNodes[j.J2]) : s0;
                                    int s3 = j.J3 < jointsNodes.Length ? ResolvePaletteSlot(jointsNodes[j.J3]) : s0;
                                    bi0Arr[i] = (uint)Math.Max(0, s0);
                                    bi1Arr[i] = (uint)Math.Max(0, s1);
                                    bi2Arr[i] = (uint)Math.Max(0, s2);
                                    bi3Arr[i] = (uint)Math.Max(0, s3);
                                    bwArr[i] = new Vector4(nw0, nw1, nw2, nw3);
                                }
                            }
                            else
                            {
                                p = Vector3.Transform(rawPos[i], rigidTransform);
                                n = rawNrm is not null && i < rawNrm.Length ? Vector3.TransformNormal(rawNrm[i], rigidTransform) : Vector3.UnitZ;
                                if (rigidFallbackSlot >= 0)
                                {
                                    bi0Arr[i] = (uint)rigidFallbackSlot;
                                    bwArr[i] = new Vector4(1f, 0f, 0f, 0f);
                                }
                            }
                            float nl = n.Length();
                            pArr[i] = p;
                            nArr[i] = nl > 1e-5f ? n / nl : Vector3.UnitZ;
                        }

                        pool = (pArr, nArr, uvs, bi0Arr, bi1Arr, bi2Arr, bi3Arr, bwArr, skinRots, rawNrm is not null);
                        skinnedPoolCache[poolKey] = pool;
                    }

                    // Material resolution
                    int matIdx = prim.TryGetProperty("material", out var matEl) ? matEl.GetInt32() : -1;
                    string matName = meshName;
                    var baseFactor = Vector4.One;
                    var shadeFactor = new Vector3(0.80f, 0.73f, 0.78f);
                    var alphaMode = VrmAlphaMode.Opaque;
                    float alphaCutoff = 0.5f;
                    bool doubleSided = false;
                    int renderQueue = 2000;
                    int gltfTexIdx = -1;

                    if (matIdx >= 0 && materialsEl.ValueKind == JsonValueKind.Array && matIdx < materialsEl.GetArrayLength())
                    {
                        var mat = materialsEl[matIdx];
                        if (mat.TryGetProperty("name", out var matNEl)) matName = matNEl.GetString() ?? matName;
                        if (mat.TryGetProperty("doubleSided", out var dsEl)) doubleSided = dsEl.GetBoolean();
                        if (mat.TryGetProperty("alphaCutoff", out var acEl)) alphaCutoff = acEl.GetSingle();
                        if (mat.TryGetProperty("alphaMode", out var amEl))
                        {
                            alphaMode = (amEl.GetString() ?? "OPAQUE").ToUpperInvariant() switch
                            {
                                "MASK" => VrmAlphaMode.Mask,
                                "BLEND" => VrmAlphaMode.Blend,
                                _ => VrmAlphaMode.Opaque
                            };
                        }
                        if (mat.TryGetProperty("pbrMetallicRoughness", out var pbr))
                        {
                            if (pbr.TryGetProperty("baseColorFactor", out var bcf) && bcf.GetArrayLength() >= 4)
                                baseFactor = new Vector4(bcf[0].GetSingle(), bcf[1].GetSingle(), bcf[2].GetSingle(), bcf[3].GetSingle());
                            else if (pbr.TryGetProperty("baseColorFactor", out var bcf3) && bcf3.GetArrayLength() >= 3)
                                baseFactor = new Vector4(bcf3[0].GetSingle(), bcf3[1].GetSingle(), bcf3[2].GetSingle(), 1f);
                            if (pbr.TryGetProperty("baseColorTexture", out var bct) && bct.TryGetProperty("index", out var bti))
                                gltfTexIdx = bti.GetInt32();
                        }
                    }

                    if (vrm0MatProps.TryGetValue(matIdx, out var vmp))
                    {
                        renderQueue = vmp.RenderQueue;
                        shadeFactor = vmp.ShadeColor;
                        if (vmp.Cutoff > 0.01f && vmp.Cutoff < 0.99f) alphaCutoff = vmp.Cutoff;
                        if (vmp.CullMode == 0) doubleSided = true;
                        if (gltfTexIdx < 0 && vmp.MainTex >= 0) gltfTexIdx = vmp.MainTex;
                    }

                    var region = ClassifyMaterialRegion(matName, meshName);
                    if (alphaMode == VrmAlphaMode.Blend && matName.Contains("HairBack", StringComparison.OrdinalIgnoreCase))
                    {
                        alphaMode = VrmAlphaMode.Mask;
                        alphaCutoff = 0.25f;
                        renderQueue = 2450;
                    }
                    if (alphaMode == VrmAlphaMode.Blend && renderQueue < 2500) renderQueue = 3000;
                    if (alphaMode == VrmAlphaMode.Mask && renderQueue < 2200) renderQueue = 2450;

                    int decodedTexIdx = ResolveTextureIndex(gltfTexIdx, region);

                    uint[] rawIndices;
                    if (prim.TryGetProperty("indices", out var idxAccEl))
                        rawIndices = ReadIndexAccessor(binSpan, accessors[idxAccEl.GetInt32()], bufferViews);
                    else
                    {
                        rawIndices = new uint[pool.Pos.Length];
                        for (uint i = 0; i < (uint)pool.Pos.Length; i++) rawIndices[i] = i;
                    }
                    if (rawIndices.Length < 3) continue;
                    totalTris += rawIndices.Length / 3;

                    bool hasTargets = prim.TryGetProperty("targets", out var targetsEl) && targetsEl.ValueKind == JsonValueKind.Array && targetsEl.GetArrayLength() > 0;

                    if (!hasTargets)
                    {
                        // Merge sibling non-morph primitives sharing identical material & pool into a single compacted draw call!
                        var bKey = (posAcc, nrmAcc, uvAcc, jAcc, wAcc, matIdx, decodedTexIdx, alphaMode, doubleSided, renderQueue, region);
                        if (!mergeBuckets.TryGetValue(bKey, out var bucket))
                        {
                            bucket = ($"{matName}_{primNum}", matIdx, decodedTexIdx, baseFactor, shadeFactor, alphaMode, alphaCutoff, doubleSided, renderQueue, region, poolKey, new List<uint>(rawIndices.Length));
                            mergeBuckets[bKey] = bucket;
                        }
                        bucket.Indices.AddRange(rawIndices);
                        continue;
                    }

                    // Morph-driven primitive (e.g. Face.baked): compact to ONLY referenced vertices & remap sparse morph deltas!
                    int rawVCount = pool.Pos.Length;
                    var oldToNew = new int[rawVCount];
                    Array.Fill(oldToNew, -1);
                    int compactCount = 0;
                    for (int i = 0; i < rawIndices.Length; i++)
                    {
                        int oi = (int)rawIndices[i];
                        if ((uint)oi < (uint)rawVCount && oldToNew[oi] < 0)
                            oldToNew[oi] = compactCount++;
                    }
                    if (compactCount == 0) continue;

                    var vMeta = new Vector4(True3DMatType.ExternalTextured, True3DBoneGroup.Rigid, (float)region, decodedTexIdx >= 0 ? 1f : 0f);
                    var vCol = new Vector4(baseFactor.X, baseFactor.Y, baseFactor.Z, 1f);
                    var compactVerts = new True3DVertex[compactCount];
                    for (int oi = 0; oi < rawVCount; oi++)
                    {
                        int ni = oldToNew[oi];
                        if (ni < 0) continue;
                        var p = pool.Pos[oi];
                        minP = Vector3.Min(minP, p);
                        maxP = Vector3.Max(maxP, p);
                        compactVerts[ni] = new True3DVertex
                        {
                            Pos = p,
                            Normal = pool.Nrm[oi],
                            UV = pool.Uvs is not null && oi < pool.Uvs.Length ? pool.Uvs[oi] : Vector2.Zero,
                            Color = vCol,
                            Meta = vMeta,
                            BoneIdx0 = pool.Bi0[oi],
                            BoneIdx1 = pool.Bi1[oi],
                            BoneIdx2 = pool.Bi2[oi],
                            BoneIdx3 = pool.Bi3[oi],
                            BoneWeights = pool.Bw[oi]
                        };
                    }

                    var compactIndices = new uint[rawIndices.Length];
                    for (int i = 0; i < rawIndices.Length; i++)
                    {
                        int oi = (int)rawIndices[i];
                        compactIndices[i] = (uint)((uint)oi < (uint)rawVCount ? oldToNew[oi] : 0);
                    }
                    if (!pool.HasRawNrm) RecomputeNormals(compactVerts, compactIndices);

                    var sm = new VrmSubMesh
                    {
                        Name = $"{matName}_{primNum}",
                        MeshIndex = meshIdx,
                        MaterialIndex = matIdx,
                        TextureIndex = decodedTexIdx,
                        BaseColorFactor = baseFactor,
                        ShadeColorFactor = shadeFactor,
                        AlphaMode = alphaMode,
                        AlphaCutoff = alphaCutoff,
                        DoubleSided = doubleSided,
                        RenderQueue = renderQueue,
                        Region = region,
                        BaseVertices = compactVerts,
                        WorkingVertices = (True3DVertex[])compactVerts.Clone(),
                        Indices = compactIndices
                    };

                    var primTargetNames = ReadTargetNames(prim);
                    var tNames = primTargetNames.Length > 0 ? primTargetNames : meshTargetNames;
                    int tIdx = 0;
                    foreach (var tgt in targetsEl.EnumerateArray())
                    {
                        string tName = tIdx < tNames.Length ? tNames[tIdx] : $"Target_{tIdx}";
                        var sparse = new List<VrmSparseDelta>();
                        if (tgt.TryGetProperty("POSITION", out var dpEl))
                        {
                            int dpAcc = dpEl.GetInt32();
                            if (!morphDeltaCache.TryGetValue(dpAcc, out var deltas))
                            {
                                deltas = ReadVec3Accessor(binSpan, accessors[dpAcc], bufferViews);
                                morphDeltaCache[dpAcc] = deltas;
                            }
                            int lim = Math.Min(deltas.Length, rawVCount);
                            for (int vi = 0; vi < lim; vi++)
                            {
                                int ni = oldToNew[vi];
                                if (ni < 0 || deltas[vi].LengthSquared() < 1e-10f) continue;
                                Vector3 td = pool.SkinRots is not null
                                    ? Vector3.TransformNormal(deltas[vi], pool.SkinRots[vi])
                                    : Vector3.TransformNormal(deltas[vi], rigidTransform);
                                sparse.Add(new VrmSparseDelta(ni, td));
                            }
                        }
                        sm.MorphTargets.Add(new VrmMorphTarget { Name = tName, Deltas = sparse.ToArray() });
                        tIdx++;
                    }
                    totalMorphs = Math.Max(totalMorphs, sm.MorphTargets.Count);
                    subMeshes.Add(sm);
                }

                // Materialize merged non-morph submeshes compacted strictly to referenced vertices (31x less memory!)
                foreach (var bucket in mergeBuckets.Values)
                {
                    var pool = skinnedPoolCache[bucket.PoolKey];
                    int rawVCount = pool.Pos.Length;
                    var oldToNew = new int[rawVCount];
                    Array.Fill(oldToNew, -1);
                    int compactCount = 0;
                    var rawIdxList = bucket.Indices;
                    for (int i = 0; i < rawIdxList.Count; i++)
                    {
                        int oi = (int)rawIdxList[i];
                        if ((uint)oi < (uint)rawVCount && oldToNew[oi] < 0)
                            oldToNew[oi] = compactCount++;
                    }
                    if (compactCount == 0) continue;

                    var vMeta = new Vector4(True3DMatType.ExternalTextured, True3DBoneGroup.Rigid, (float)bucket.Reg, bucket.TexIdx >= 0 ? 1f : 0f);
                    var vCol = new Vector4(bucket.BaseF.X, bucket.BaseF.Y, bucket.BaseF.Z, 1f);
                    var compactVerts = new True3DVertex[compactCount];
                    for (int oi = 0; oi < rawVCount; oi++)
                    {
                        int ni = oldToNew[oi];
                        if (ni < 0) continue;
                        var p = pool.Pos[oi];
                        minP = Vector3.Min(minP, p);
                        maxP = Vector3.Max(maxP, p);
                        compactVerts[ni] = new True3DVertex
                        {
                            Pos = p,
                            Normal = pool.Nrm[oi],
                            UV = pool.Uvs is not null && oi < pool.Uvs.Length ? pool.Uvs[oi] : Vector2.Zero,
                            Color = vCol,
                            Meta = vMeta,
                            BoneIdx0 = pool.Bi0[oi],
                            BoneIdx1 = pool.Bi1[oi],
                            BoneIdx2 = pool.Bi2[oi],
                            BoneIdx3 = pool.Bi3[oi],
                            BoneWeights = pool.Bw[oi]
                        };
                    }

                    var compactIndices = new uint[rawIdxList.Count];
                    for (int i = 0; i < rawIdxList.Count; i++)
                    {
                        int oi = (int)rawIdxList[i];
                        compactIndices[i] = (uint)((uint)oi < (uint)rawVCount ? oldToNew[oi] : 0);
                    }
                    if (!pool.HasRawNrm) RecomputeNormals(compactVerts, compactIndices);

                    subMeshes.Add(new VrmSubMesh
                    {
                        Name = bucket.Name,
                        MeshIndex = meshIdx,
                        MaterialIndex = bucket.MatIdx,
                        TextureIndex = bucket.TexIdx,
                        BaseColorFactor = bucket.BaseF,
                        ShadeColorFactor = bucket.ShadeF,
                        AlphaMode = bucket.Alpha,
                        AlphaCutoff = bucket.Cutoff,
                        DoubleSided = bucket.Dbl,
                        RenderQueue = bucket.Rq,
                        Region = bucket.Reg,
                        BaseVertices = compactVerts,
                        WorkingVertices = compactVerts, // Zero clone for static non-morph geometry!
                        Indices = compactIndices
                    });
                }
            }

            if (subMeshes.Count == 0 || totalTris == 0)
            {
                error = "未在模型中解析出有效三角形网格。";
                return false;
            }

            // 6. Compute Intelligent Bust / Full-Body Normalization & Real Shoulder-Blade Artifact Anchor!
            Vector3 GetBonePos(string boneName, Vector3 fallback)
            {
                if (humanBones.TryGetValue(boneName, out int bi) && bi >= 0 && bi < nodeCount)
                    return Vector3.Transform(bindWorld[bi].Translation, facingFix);
                return fallback;
            }

            var size = maxP - minP;
            bool hasHumanoid = humanBones.ContainsKey("head") && (humanBones.ContainsKey("chest") || humanBones.ContainsKey("hips"));
            float normScale;
            Vector3 normOrigin;
            Vector3 headCenter;
            Vector3 bustTarget;
            Vector3 fullTarget;
            Vector3 backAnchor;
            float artifactScale;
            float fullZoom;

            if (hasHumanoid)
            {
                Vector3 rawHead = GetBonePos("head", new Vector3(0, maxP.Y - size.Y * 0.12f, 0));
                Vector3 rawUpperChest = GetBonePos("upperChest", GetBonePos("chest", new Vector3(0, rawHead.Y - size.Y * 0.16f, 0)));
                Vector3 rawHips = GetBonePos("hips", new Vector3(0, minP.Y + size.Y * 0.52f, 0));
                float bustHeight = MathF.Max(0.22f, (maxP.Y - rawUpperChest.Y));
                // Scale so top-of-head -> upper-chest fills ~0.82 stage units (identical ideal bust scale to our camera!)
                normScale = 0.82f / bustHeight;
                // Center stage origin slightly below chin/neck so bust fills orb & studio stage harmoniously!
                normOrigin = new Vector3((minP.X + maxP.X) * 0.5f, rawUpperChest.Y + bustHeight * 0.34f, rawHead.Z);

                headCenter = (rawHead - normOrigin) * normScale + new Vector3(0f, 0.14f, 0f);
                bustTarget = new Vector3(0f, 0.06f, 0f);
                float totalScaledH = size.Y * normScale;
                float midBodyY = ((minP.Y + maxP.Y) * 0.5f - normOrigin.Y) * normScale;
                fullTarget = new Vector3(0f, midBodyY, 0f);
                fullZoom = Math.Clamp(1.85f / MathF.Max(1.2f, totalScaledH), 0.30f, 0.72f);

                // Mount 3D wings/weapons/halos squarely behind her real upper-chest shoulder blades!
                Vector3 rawChestPos = (rawUpperChest - normOrigin) * normScale;
                backAnchor = new Vector3(0f, rawChestPos.Y + 0.12f, rawChestPos.Z - 0.24f);
                artifactScale = 0.96f;
            }
            else
            {
                float maxExtent = MathF.Max(0.001f, MathF.Max(size.X, MathF.Max(size.Y, size.Z)));
                bool looksTall = size.Y > size.X * 1.6f && size.Y > 0.8f;
                normScale = looksTall ? (2.15f / size.Y) : (1.35f / maxExtent);
                normOrigin = (minP + maxP) * 0.5f;
                if (looksTall) normOrigin.Y = minP.Y + size.Y * 0.72f;
                headCenter = new Vector3(0f, 0.22f, 0f);
                bustTarget = new Vector3(0f, 0.04f, 0f);
                fullTarget = new Vector3(0f, looksTall ? -0.45f : 0f, 0f);
                backAnchor = new Vector3(0f, 0.04f, -0.34f);
                artifactScale = 0.95f;
                fullZoom = looksTall ? 0.52f : 0.92f;
            }

            // Apply normalization to every submesh vertex AND every sparse morph delta!
            var normMinP = new Vector3(float.MaxValue);
            var normMaxP = new Vector3(float.MinValue);
            foreach (var sm in subMeshes)
            {
                for (int i = 0; i < sm.BaseVertices.Length; i++)
                {
                    var np = (sm.BaseVertices[i].Pos - normOrigin) * normScale;
                    sm.BaseVertices[i].Pos = np;
                    if (!ReferenceEquals(sm.WorkingVertices, sm.BaseVertices))
                        sm.WorkingVertices[i].Pos = np;
                    normMinP = Vector3.Min(normMinP, np);
                    normMaxP = Vector3.Max(normMaxP, np);
                }
                foreach (var mt in sm.MorphTargets)
                {
                    for (int k = 0; k < mt.Deltas.Length; k++)
                        mt.Deltas[k] = new VrmSparseDelta(mt.Deltas[k].VertexIndex, mt.Deltas[k].PosDelta * normScale);
                }
            }

            // Build immutable VrmSkeletonData for zero-overhead GPU 128-bone delta-from-bind skinning!
            VrmSkeletonData? skeletonData = null;
            if (nodeCount > 0 && paletteList.Count > 0)
            {
                var stageXform = facingFix * Matrix4x4.CreateTranslation(-normOrigin) * Matrix4x4.CreateScale(normScale);
                var topo = BuildTopologicalOrder(nodeCount, parentIdx);
                var restWorldStage = new Matrix4x4[nodeCount];
                for (int i = 0; i < nodeCount; i++)
                    restWorldStage[i] = bindWorld[i] * stageXform;

                var palArr = paletteList.ToArray();
                var invRestStage = new Matrix4x4[palArr.Length];
                for (int s = 0; s < palArr.Length; s++)
                {
                    int nIdx = palArr[s];
                    invRestStage[s] = Matrix4x4.Invert(restWorldStage[nIdx], out var inv) ? inv : Matrix4x4.Identity;
                }

                skeletonData = new VrmSkeletonData
                {
                    NodeCount = nodeCount,
                    NodeNames = nodeNames,
                    ParentIndices = parentIdx,
                    TopologicalOrder = topo,
                    BindLocalT = localT,
                    RestLocalR = localR,
                    BindLocalS = localS,
                    LocalMatOverride = localMatOverride,
                    StageTransform = stageXform,
                    NormScale = normScale,
                    SoleY = normMinP.Y,
                    IsVrm0 = isVrm0,
                    PaletteCount = palArr.Length,
                    PaletteToNode = palArr,
                    RestWorldStage = restWorldStage,
                    InvRestWorldStage = invRestStage,
                    HumanoidNodes = humanoidNodes,
                    SpringChains = springChains,
                    ColliderGroups = springColliderGroups
                };
                if (hasHumanoid && skeletonData.GetBoneNode(HumanoidBoneId.RightUpperArm) >= 0)
                {
                    // Static framing needs the relaxed subject, not the width of the source T pose.
                    var idle = new True3DSkeletonAnimator();
                    idle.BindSkeleton(skeletonData);
                    var palette = idle.GpuBoneMatricesTransposed.Select(Matrix4x4.Transpose).ToArray();
                    normMinP = new Vector3(float.MaxValue);
                    normMaxP = new Vector3(float.MinValue);
                    foreach (var sm in subMeshes)
                    foreach (ref readonly var v in sm.BaseVertices.AsSpan())
                    {
                        Vector4 w = v.BoneWeights;
                        var p = w == Vector4.Zero ? v.Pos :
                            Vector3.Transform(v.Pos, palette[v.BoneIdx0]) * w.X + Vector3.Transform(v.Pos, palette[v.BoneIdx1]) * w.Y +
                            Vector3.Transform(v.Pos, palette[v.BoneIdx2]) * w.Z + Vector3.Transform(v.Pos, palette[v.BoneIdx3]) * w.W;
                        normMinP = Vector3.Min(normMinP, p);
                        normMaxP = Vector3.Max(normMaxP, p);
                    }
                }
            }

            // Sort submeshes: Opaque -> Mask -> Blend (ordered by RenderQueue then MaterialIndex!)
            subMeshes.Sort((a, b) =>
            {
                int cmp = a.AlphaMode.CompareTo(b.AlphaMode);
                if (cmp != 0) return cmp;
                cmp = a.RenderQueue.CompareTo(b.RenderQueue);
                return cmp != 0 ? cmp : a.MaterialIndex.CompareTo(b.MaterialIndex);
            });

            var extHalf = (normMaxP - normMinP) * 0.5f;
            float boundRadius = MathF.Max(0.55f, extHalf.Length());

            var expressionGroups = ExtractExpressionGroups(root, meshes);

            var result = new LoadedExternalModel
            {
                FilePath = filePath,
                DisplayName = title,
                Author = author,
                License = license,
                IsVrm0 = isVrm0,
                IsVrm1 = isVrm1,
                HasHumanoidSkeleton = hasHumanoid,
                TotalTriangles = totalTris,
                TotalMorphTargets = totalMorphs,
                MaxMorphTargetsPerPrimitive = totalMorphs,
                ExpressionGroups = expressionGroups,
                BoneWeightAudit = boneWeightAudit,
                HeadCenter = headCenter,
                BustTarget = bustTarget,
                FullBodyTarget = fullTarget,
                BackArtifactAnchor = backAnchor,
                ArtifactAutoScale = artifactScale,
                FullBodyZoom = fullZoom,
                BoundsMin = normMinP,
                BoundsMax = normMaxP,
                BoundingRadius = boundRadius,
                Skeleton = skeletonData
            };
            result.Textures.AddRange(decodedTexList);
            result.SubMeshes.AddRange(subMeshes);

            // 7. Build Semantic Morph Map (VRM 0.x BlendShapeGroups + VRM 1.0 Expressions + VRoid Fcl_* + ARKit target names!)
            BuildSemanticMorphBindings(root, result);

            model = result;
            return true;
            }
            finally
            {
                if (basePtr != null)
                    accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }
        catch (Exception ex)
        {
            error = $"解析 3D 模型失败：{ex.Message}";
            return false;
        }
    }

    private static void BuildSemanticMorphBindings(JsonElement root, LoadedExternalModel model)
    {
        void Bind(string key, int meshIdx, int tgtIdx, float scale = 1f)
        {
            if (!model.SemanticMorphs.TryGetValue(key, out var list))
            {
                list = [];
                model.SemanticMorphs[key] = list;
            }
            if (!list.Any(x => x.MeshIndex == meshIdx && x.TargetIndex == tgtIdx))
                list.Add((meshIdx, tgtIdx, scale));
        }

        // A. Bind directly from per-target names (VRoid Fcl_*, ARKit 52, standard glTF names!)
        var seenMeshTarget = new HashSet<(int, int)>();
        foreach (var sm in model.SubMeshes)
        {
            for (int t = 0; t < sm.MorphTargets.Count; t++)
            {
                if (!seenMeshTarget.Add((sm.MeshIndex, t))) continue;
                string n = sm.MorphTargets[t].Name.ToLowerInvariant();
                if (n.Contains("mth_up") || n.Contains("mouthsmile")) Bind("mth_up", sm.MeshIndex, t);
                if (n.Contains("mth_down") || n.Contains("mouthfrown")) Bind("mth_down", sm.MeshIndex, t);
                if (n.Contains("mth_fun")) Bind("mth_fun", sm.MeshIndex, t);
                if (n.Contains("mth_joy")) Bind("mth_joy", sm.MeshIndex, t);
                if (n.Contains("mth_sorrow")) Bind("mth_sorrow", sm.MeshIndex, t);
                if (n.Contains("mth_angry")) Bind("mth_angry", sm.MeshIndex, t);
                if (n.Contains("mth_surprised")) Bind("mth_surprised", sm.MeshIndex, t);
                if (n.EndsWith("mth_a") || n == "a" || n == "aa" || n.Contains("jawopen")) Bind("mth_a", sm.MeshIndex, t);
                if (n.EndsWith("mth_o") || n == "o" || n == "oh") Bind("mth_o", sm.MeshIndex, t);
                if (n.Contains("fung1") && !n.Contains("low") && !n.Contains("up")) Bind("fang", sm.MeshIndex, t);
                if (n.Contains("eye_close_l") || n.Contains("eyeblinkleft") || n == "blink_l") Bind("blink_l", sm.MeshIndex, t);
                if (n.Contains("eye_close_r") || n.Contains("eyeblinkright") || n == "blink_r") Bind("blink_r", sm.MeshIndex, t);
                if (n.EndsWith("eye_close") || n == "blink") Bind("blink", sm.MeshIndex, t);
                if (n.Contains("eye_joy_l")) Bind("eye_joy_l", sm.MeshIndex, t);
                if (n.Contains("eye_joy_r")) Bind("eye_joy_r", sm.MeshIndex, t);
                if (n.Contains("eye_extra")) Bind("eye_extra", sm.MeshIndex, t);
                if (n.Contains("brw_joy")) Bind("brw_joy", sm.MeshIndex, t);
                if (n.Contains("brw_angry") || n.Contains("browdown")) Bind("brw_angry", sm.MeshIndex, t);
                if (n.Contains("brw_sorrow") || n.Contains("browinnerup")) Bind("brw_sorrow", sm.MeshIndex, t);
                if (n.Contains("all_joy")) Bind("joy", sm.MeshIndex, t);
                if (n.Contains("all_fun")) Bind("fun", sm.MeshIndex, t);
                if (n.Contains("all_sorrow")) Bind("sorrow", sm.MeshIndex, t);
                if (n.Contains("all_angry")) Bind("angry", sm.MeshIndex, t);
            }
        }

        // B. Also bind VRM 0.x blendShapeMaster groups as universal fallback for non-VRoid VRM models!
        if (root.TryGetProperty("extensions", out var exts) && exts.TryGetProperty("VRM", out var vrm0)
            && vrm0.TryGetProperty("blendShapeMaster", out var bsm) && bsm.TryGetProperty("blendShapeGroups", out var groups))
        {
            foreach (var g in groups.EnumerateArray())
            {
                string preset = (g.TryGetProperty("presetName", out var pe) ? pe.GetString() : null)?.ToLowerInvariant() ?? "";
                string gName = (g.TryGetProperty("name", out var ne) ? ne.GetString() : null)?.ToLowerInvariant() ?? "";
                string sem = preset switch
                {
                    "a" => "mth_a",
                    "o" => "mth_o",
                    "joy" => "joy",
                    "fun" => "fun",
                    "angry" => "angry",
                    "sorrow" => "sorrow",
                    "blink" => "blink",
                    "blink_l" => "blink_l",
                    "blink_r" => "blink_r",
                    _ => gName.Contains("surpris") ? "mth_surprised" : ""
                };
                if (string.IsNullOrEmpty(sem) || !g.TryGetProperty("binds", out var binds)) continue;
                foreach (var b in binds.EnumerateArray())
                {
                    int m = b.GetProperty("mesh").GetInt32();
                    int idx = b.GetProperty("index").GetInt32();
                    float w = b.TryGetProperty("weight", out var we) ? we.GetSingle() / 100f : 1f;
                    Bind(sem, m, idx, w);
                }
            }
        }

        // C. Also bind VRM 1.0 VRMC_vrm.expressions.preset!
        if (root.TryGetProperty("extensions", out var exts1) && exts1.TryGetProperty("VRMC_vrm", out var vrm1)
            && vrm1.TryGetProperty("expressions", out var exprs) && exprs.TryGetProperty("preset", out var presetObj)
            && presetObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in presetObj.EnumerateObject())
            {
                string sem = p.Name.ToLowerInvariant() switch
                {
                    "happy" => "joy",
                    "relaxed" => "fun",
                    "angry" => "angry",
                    "sad" => "sorrow",
                    "surprised" => "mth_surprised",
                    "aa" => "mth_a",
                    "oh" => "mth_o",
                    "blink" => "blink",
                    "blinkleft" => "blink_l",
                    "blinkright" => "blink_r",
                    _ => ""
                };
                if (string.IsNullOrEmpty(sem) || !p.Value.TryGetProperty("morphTargetBinds", out var binds)) continue;
                foreach (var b in binds.EnumerateArray())
                {
                    int nodeIdx = b.GetProperty("node").GetInt32();
                    int idx = b.GetProperty("index").GetInt32();
                    float w = b.TryGetProperty("weight", out var we) ? we.GetSingle() : 1f;
                    int meshIdx = root.TryGetProperty("nodes", out var nds) && nodeIdx >= 0 && nodeIdx < nds.GetArrayLength()
                        && nds[nodeIdx].TryGetProperty("mesh", out var me) ? me.GetInt32() : 0;
                    Bind(sem, meshIdx, idx, w);
                }
            }
        }
    }

    private static VrmRegionTag ClassifyMaterialRegion(string matName, string meshName)
    {
        string s = (matName + " " + meshName).ToLowerInvariant();
        if (s.Contains("eyeline") || s.Contains("eyelash") || s.Contains("brow") || s.Contains("highlight") || s.Contains("eyeextra"))
            return VrmRegionTag.FaceDecal;
        if (s.Contains("eye") || s.Contains("iris") || s.Contains("sclera"))
            return VrmRegionTag.Eye;
        if (s.Contains("hair"))
            return VrmRegionTag.Hair;
        if (s.Contains("skin") || s.Contains("face") || s.Contains("mouth"))
            return VrmRegionTag.Skin;
        if (s.Contains("cloth") || s.Contains("tops") || s.Contains("bottom") || s.Contains("shoe") || s.Contains("dress") || s.Contains("coat") || s.Contains("accessory"))
            return VrmRegionTag.Outfit;
        return VrmRegionTag.Other;
    }

    private static string[] ReadTargetNames(JsonElement el)
    {
        if (el.TryGetProperty("extras", out var ex) && ex.TryGetProperty("targetNames", out var tn) && tn.ValueKind == JsonValueKind.Array)
            return tn.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        return Array.Empty<string>();
    }

    private static void RecomputeNormals(True3DVertex[] verts, uint[] indices)
    {
        for (int i = 0; i < verts.Length; i++) verts[i].Normal = Vector3.Zero;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            uint ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
            if (ia >= verts.Length || ib >= verts.Length || ic >= verts.Length) continue;
            var fn = Vector3.Cross(verts[ib].Pos - verts[ia].Pos, verts[ic].Pos - verts[ia].Pos);
            verts[ia].Normal += fn; verts[ib].Normal += fn; verts[ic].Normal += fn;
        }
        for (int i = 0; i < verts.Length; i++)
        {
            float l = verts[i].Normal.Length();
            verts[i].Normal = l > 1e-6f ? verts[i].Normal / l : Vector3.UnitZ;
        }
    }

    private static unsafe bool TryDecodeImageBytes(byte* glbBasePtr, int totalBytesLen, int absOffset, int length, int maxDim, out byte[]? rgba, out int w, out int h)
    {
        rgba = null; w = h = 0;
        if (glbBasePtr == null || absOffset < 0 || length <= 0 || absOffset + length > totalBytesLen) return false;
        try
        {
            using var ums = new UnmanagedMemoryStream(glbBasePtr + absOffset, length, length, FileAccess.Read);
            using var raw = new Bitmap(ums);
            int tw = raw.Width, th = raw.Height;
            bool needScale = tw > maxDim || th > maxDim;
            if (needScale)
            {
                float s = maxDim / (float)Math.Max(tw, th);
                tw = Math.Max(16, (int)MathF.Round(tw * s));
                th = Math.Max(16, (int)MathF.Round(th * s));
            }
            Bitmap srcBmp = raw;
            Bitmap? scaled = null;
            try
            {
                if (needScale || raw.PixelFormat != PixelFormat.Format32bppArgb)
                {
                    scaled = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
                    using var g = Graphics.FromImage(scaled);
                    g.InterpolationMode = needScale
                        ? System.Drawing.Drawing2D.InterpolationMode.Bilinear
                        : System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.DrawImage(raw, 0, 0, tw, th);
                    srcBmp = scaled;
                }
                var data = new byte[tw * th * 4];
                var bd = srcBmp.LockBits(new Rectangle(0, 0, tw, th), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    unsafe
                    {
                        byte* src = (byte*)bd.Scan0;
                        fixed (byte* dstBase = data)
                        {
                            for (int y = 0; y < th; y++)
                            {
                                byte* row = src + y * bd.Stride;
                                byte* dst = dstBase + y * tw * 4;
                                for (int x = 0; x < tw; x++)
                                {
                                    int i = x * 4;
                                    dst[i] = row[i + 2];
                                    dst[i + 1] = row[i + 1];
                                    dst[i + 2] = row[i];
                                    dst[i + 3] = row[i + 3];
                                }
                            }
                        }
                    }
                }
                finally { srcBmp.UnlockBits(bd); }
                rgba = data; w = tw; h = th;
                return true;
            }
            finally { scaled?.Dispose(); }
        }
        catch { return false; }
    }

    private static Matrix4x4 ReadMat4Json(JsonElement arr) => new(
        arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle(), arr[3].GetSingle(),
        arr[4].GetSingle(), arr[5].GetSingle(), arr[6].GetSingle(), arr[7].GetSingle(),
        arr[8].GetSingle(), arr[9].GetSingle(), arr[10].GetSingle(), arr[11].GetSingle(),
        arr[12].GetSingle(), arr[13].GetSingle(), arr[14].GetSingle(), arr[15].GetSingle());

    private static Matrix4x4[] ReadMat4Accessor(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 64;
        if (stride < 64) stride = 64;
        var res = new Matrix4x4[count];
        for (int i = 0; i < count && off + i * stride + 64 <= bin.Length; i++)
        {
            int p = off + i * stride;
            res[i] = new Matrix4x4(
                BitConverter.ToSingle(bin.Slice(p + 0, 4)), BitConverter.ToSingle(bin.Slice(p + 4, 4)), BitConverter.ToSingle(bin.Slice(p + 8, 4)), BitConverter.ToSingle(bin.Slice(p + 12, 4)),
                BitConverter.ToSingle(bin.Slice(p + 16, 4)), BitConverter.ToSingle(bin.Slice(p + 20, 4)), BitConverter.ToSingle(bin.Slice(p + 24, 4)), BitConverter.ToSingle(bin.Slice(p + 28, 4)),
                BitConverter.ToSingle(bin.Slice(p + 32, 4)), BitConverter.ToSingle(bin.Slice(p + 36, 4)), BitConverter.ToSingle(bin.Slice(p + 40, 4)), BitConverter.ToSingle(bin.Slice(p + 44, 4)),
                BitConverter.ToSingle(bin.Slice(p + 48, 4)), BitConverter.ToSingle(bin.Slice(p + 52, 4)), BitConverter.ToSingle(bin.Slice(p + 56, 4)), BitConverter.ToSingle(bin.Slice(p + 60, 4)));
        }
        return res;
    }

    private static (ushort, ushort, ushort, ushort)[] ReadJointsAccessor(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        int compType = acc.GetProperty("componentType").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int elemSize = compType == 5121 ? 4 : 8;
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : elemSize;
        if (stride < elemSize) stride = elemSize;
        var res = new (ushort, ushort, ushort, ushort)[count];
        for (int i = 0; i < count && off + i * stride + elemSize <= bin.Length; i++)
        {
            int p = off + i * stride;
            if (compType == 5121)
                res[i] = (bin[p], bin[p + 1], bin[p + 2], bin[p + 3]);
            else
                res[i] = (BitConverter.ToUInt16(bin.Slice(p, 2)), BitConverter.ToUInt16(bin.Slice(p + 2, 2)), BitConverter.ToUInt16(bin.Slice(p + 4, 2)), BitConverter.ToUInt16(bin.Slice(p + 6, 2)));
        }
        return res;
    }

    private static Vector4[] ReadWeightsAccessor(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        int compType = acc.GetProperty("componentType").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int elemSize = compType == 5126 ? 16 : (compType == 5123 ? 8 : 4);
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : elemSize;
        if (stride < elemSize) stride = elemSize;
        var res = new Vector4[count];
        for (int i = 0; i < count && off + i * stride + elemSize <= bin.Length; i++)
        {
            int p = off + i * stride;
            if (compType == 5126)
                res[i] = new Vector4(BitConverter.ToSingle(bin.Slice(p, 4)), BitConverter.ToSingle(bin.Slice(p + 4, 4)), BitConverter.ToSingle(bin.Slice(p + 8, 4)), BitConverter.ToSingle(bin.Slice(p + 12, 4)));
            else if (compType == 5123)
                res[i] = new Vector4(BitConverter.ToUInt16(bin.Slice(p, 2)) / 65535f, BitConverter.ToUInt16(bin.Slice(p + 2, 2)) / 65535f, BitConverter.ToUInt16(bin.Slice(p + 4, 2)) / 65535f, BitConverter.ToUInt16(bin.Slice(p + 6, 2)) / 65535f);
            else
                res[i] = new Vector4(bin[p] / 255f, bin[p + 1] / 255f, bin[p + 2] / 255f, bin[p + 3] / 255f);
        }
        return res;
    }

    private static Vector3[] ReadVec3Accessor(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        var res = new Vector3[count];
        if (acc.TryGetProperty("bufferView", out var bvIdxEl))
        {
            var bv = bvs[bvIdxEl.GetInt32()];
            int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 12;
            if (stride < 12) stride = 12;
            for (int i = 0; i < count && off + i * stride + 12 <= bin.Length; i++)
            {
                int p = off + i * stride;
                res[i] = new Vector3(BitConverter.ToSingle(bin.Slice(p, 4)), BitConverter.ToSingle(bin.Slice(p + 4, 4)), BitConverter.ToSingle(bin.Slice(p + 8, 4)));
            }
        }
        // Support glTF sparse accessors (used by some VRM 1.0 / Blender morph targets!)
        if (acc.TryGetProperty("sparse", out var sp))
        {
            int spCount = sp.GetProperty("count").GetInt32();
            var idxObj = sp.GetProperty("indices");
            var valObj = sp.GetProperty("values");
            int idxComp = idxObj.GetProperty("componentType").GetInt32();
            var idxBv = bvs[idxObj.GetProperty("bufferView").GetInt32()];
            int idxOff = (idxBv.TryGetProperty("byteOffset", out var ibo) ? ibo.GetInt32() : 0) + (idxObj.TryGetProperty("byteOffset", out var iao) ? iao.GetInt32() : 0);
            var valBv = bvs[valObj.GetProperty("bufferView").GetInt32()];
            int valOff = (valBv.TryGetProperty("byteOffset", out var vbo) ? vbo.GetInt32() : 0) + (valObj.TryGetProperty("byteOffset", out var vao) ? vao.GetInt32() : 0);
            for (int i = 0; i < spCount; i++)
            {
                int vi = idxComp == 5123 ? BitConverter.ToUInt16(bin.Slice(idxOff + i * 2, 2))
                       : idxComp == 5125 ? (int)BitConverter.ToUInt32(bin.Slice(idxOff + i * 4, 4))
                       : bin[idxOff + i];
                int vp = valOff + i * 12;
                if (vi >= 0 && vi < count && vp + 12 <= bin.Length)
                    res[vi] = new Vector3(BitConverter.ToSingle(bin.Slice(vp, 4)), BitConverter.ToSingle(bin.Slice(vp + 4, 4)), BitConverter.ToSingle(bin.Slice(vp + 8, 4)));
            }
        }
        return res;
    }

    private static Vector2[] ReadVec2Accessor(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 8;
        if (stride < 8) stride = 8;
        var res = new Vector2[count];
        for (int i = 0; i < count && off + i * stride + 8 <= bin.Length; i++)
        {
            int p = off + i * stride;
            res[i] = new Vector2(BitConverter.ToSingle(bin.Slice(p, 4)), BitConverter.ToSingle(bin.Slice(p + 4, 4)));
        }
        return res;
    }

    private static uint[] ReadIndexAccessor(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        int compType = acc.GetProperty("componentType").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        var res = new uint[count];
        if (compType == 5123)
        {
            for (int i = 0; i < count && off + i * 2 + 2 <= bin.Length; i++)
                res[i] = BitConverter.ToUInt16(bin.Slice(off + i * 2, 2));
        }
        else if (compType == 5125)
        {
            for (int i = 0; i < count && off + i * 4 + 4 <= bin.Length; i++)
                res[i] = BitConverter.ToUInt32(bin.Slice(off + i * 4, 4));
        }
        else if (compType == 5121)
        {
            for (int i = 0; i < count && off + i < bin.Length; i++)
                res[i] = bin[off + i];
        }
        return res;
    }

    private static int[] BuildTopologicalOrder(int nodeCount, int[] parentIdx)
    {
        var order = new int[nodeCount];
        var visited = new byte[nodeCount];
        int cursor = 0;

        void Visit(int idx)
        {
            if (idx < 0 || idx >= nodeCount || visited[idx] != 0) return;
            visited[idx] = 1; // guard against malformed cycles
            int p = parentIdx[idx];
            if (p >= 0 && p < nodeCount && visited[p] == 0)
                Visit(p);
            visited[idx] = 2;
            order[cursor++] = idx;
        }

        for (int i = 0; i < nodeCount; i++) Visit(i);
        return order;
    }

    private static (VrmSpringBoneChain[] Chains, VrmSpringColliderGroup[] ColliderGroups) ParseVrmSpringBoneChainsAndColliders(
        JsonElement root, int nodeCount, List<int>[] children, string[] nodeNames)
    {
        var chains = new List<VrmSpringBoneChain>();
        var colliderGroups = new List<VrmSpringColliderGroup>();
        if (!root.TryGetProperty("extensions", out var exts))
            return (Array.Empty<VrmSpringBoneChain>(), Array.Empty<VrmSpringColliderGroup>());

        static bool NameHasAny(string comment, int[] branch, string[] names, string a, string b)
        {
            if (comment.Contains(a, StringComparison.OrdinalIgnoreCase) || comment.Contains(b, StringComparison.OrdinalIgnoreCase))
                return true;
            for (int i = 0; i < branch.Length; i++)
            {
                int idx = branch[i];
                if (idx >= 0 && idx < names.Length)
                {
                    var n = names[idx];
                    if (n.Contains(a, StringComparison.OrdinalIgnoreCase) || n.Contains(b, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        // VRM 0.x: extensions.VRM.secondaryAnimation.colliderGroups & boneGroups
        if (exts.TryGetProperty("VRM", out var vrm0)
            && vrm0.TryGetProperty("secondaryAnimation", out var sec))
        {
            int vrm0ColBase = colliderGroups.Count;
            if (sec.TryGetProperty("colliderGroups", out var cgs) && cgs.ValueKind == JsonValueKind.Array)
            {
                foreach (var cg in cgs.EnumerateArray())
                {
                    int nodeIdx = cg.TryGetProperty("node", out var ne) ? ne.GetInt32() : -1;
                    var cols = new List<VrmSpringCollider>();
                    if (nodeIdx >= 0 && nodeIdx < nodeCount
                        && cg.TryGetProperty("colliders", out var colArr) && colArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var col in colArr.EnumerateArray())
                        {
                            float r = col.TryGetProperty("radius", out var re) ? re.GetSingle() : 0.04f;
                            var off = Vector3.Zero;
                            if (col.TryGetProperty("offset", out var oe) && oe.ValueKind == JsonValueKind.Object)
                            {
                                float ox = oe.TryGetProperty("x", out var x) ? x.GetSingle() : 0f;
                                float oy = oe.TryGetProperty("y", out var y) ? y.GetSingle() : 0f;
                                float oz = oe.TryGetProperty("z", out var z) ? z.GetSingle() : 0f;
                                off = new Vector3(ox, oy, oz);
                            }
                            if (r > 1e-4f)
                                cols.Add(new VrmSpringCollider(nodeIdx, off, Math.Clamp(r, 0.005f, 0.35f)));
                        }
                    }
                    colliderGroups.Add(new VrmSpringColliderGroup { Colliders = cols.ToArray() });
                }
            }

            if (sec.TryGetProperty("boneGroups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var grp in groups.EnumerateArray())
                {
                    float stiff = grp.TryGetProperty("stiffiness", out var st1) ? st1.GetSingle()
                                : (grp.TryGetProperty("stiffness", out var st2) ? st2.GetSingle() : 0.7f);
                    float drag = grp.TryGetProperty("dragForce", out var dr) ? dr.GetSingle() : 0.42f;
                    float gravPow = grp.TryGetProperty("gravityPower", out var gp) ? gp.GetSingle() : 0.1f;
                    var gravDir = new Vector3(0f, -1f, 0f);
                    if (grp.TryGetProperty("gravityDir", out var gd) && gd.ValueKind == JsonValueKind.Object)
                    {
                        float gx = gd.TryGetProperty("x", out var x) ? x.GetSingle() : 0f;
                        float gy = gd.TryGetProperty("y", out var y) ? y.GetSingle() : -1f;
                        float gz = gd.TryGetProperty("z", out var z) ? z.GetSingle() : 0f;
                        var v = new Vector3(gx, gy, gz);
                        if (v.LengthSquared() > 1e-5f) gravDir = Vector3.Normalize(v);
                    }
                    float hitR = grp.TryGetProperty("hitRadius", out var hr) ? hr.GetSingle() : 0.025f;
                    string comment = grp.TryGetProperty("comment", out var cm) ? (cm.GetString() ?? "") : "";

                    var cgIdxList = new List<int>();
                    if (grp.TryGetProperty("colliderGroups", out var cgRefs) && cgRefs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var cr in cgRefs.EnumerateArray())
                        {
                            int gi = vrm0ColBase + cr.GetInt32();
                            if (gi >= 0 && gi < colliderGroups.Count) cgIdxList.Add(gi);
                        }
                    }
                    var cgIndices = cgIdxList.ToArray();

                    if (!grp.TryGetProperty("bones", out var bonesEl) || bonesEl.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var bEl in bonesEl.EnumerateArray())
                    {
                        int rootNode = bEl.GetInt32();
                        if (rootNode < 0 || rootNode >= nodeCount) continue;
                        CollectLinearBranches(rootNode, children, nodeCount, branch =>
                        {
                            if (branch.Length >= 2)
                            {
                                bool isSkirt = NameHasAny(comment, branch, nodeNames, "skirt", "coat");
                                bool isBust = !isSkirt && NameHasAny(comment, branch, nodeNames, "bust", "breast");
                                chains.Add(new VrmSpringBoneChain
                                {
                                    NodeIndices = branch,
                                    ColliderGroupIndices = cgIndices,
                                    Stiffness = Math.Clamp(stiff, 0.08f, 3.0f),
                                    DragForce = Math.Clamp(drag, 0.05f, 0.95f),
                                    GravityPower = Math.Clamp(gravPow, 0f, 1.5f),
                                    GravityDir = gravDir,
                                    HitRadius = Math.Clamp(hitR, 0.005f, 0.25f),
                                    Comment = comment,
                                    IsSkirt = isSkirt,
                                    IsBust = isBust
                                });
                            }
                        });
                    }
                }
            }
        }

        // VRM 1.0: extensions.VRMC_springBone.colliders, colliderGroups & springs
        if (exts.TryGetProperty("VRMC_springBone", out var sb1))
        {
            var rawVrm1Cols = new List<VrmSpringCollider>();
            if (sb1.TryGetProperty("colliders", out var cols1) && cols1.ValueKind == JsonValueKind.Array)
            {
                foreach (var cEl in cols1.EnumerateArray())
                {
                    int nodeIdx = cEl.TryGetProperty("node", out var ne) ? ne.GetInt32() : -1;
                    var off = Vector3.Zero;
                    var tail = Vector3.Zero;
                    float r = 0.04f;
                    bool isCap = false;
                    if (cEl.TryGetProperty("shape", out var shape))
                    {
                        if (shape.TryGetProperty("sphere", out var sph))
                        {
                            if (sph.TryGetProperty("radius", out var re)) r = re.GetSingle();
                            if (sph.TryGetProperty("offset", out var oe) && oe.ValueKind == JsonValueKind.Array && oe.GetArrayLength() >= 3)
                                off = new Vector3(oe[0].GetSingle(), oe[1].GetSingle(), oe[2].GetSingle());
                        }
                        else if (shape.TryGetProperty("capsule", out var cap))
                        {
                            isCap = true;
                            if (cap.TryGetProperty("radius", out var re)) r = re.GetSingle();
                            if (cap.TryGetProperty("offset", out var oe) && oe.ValueKind == JsonValueKind.Array && oe.GetArrayLength() >= 3)
                                off = new Vector3(oe[0].GetSingle(), oe[1].GetSingle(), oe[2].GetSingle());
                            if (cap.TryGetProperty("tail", out var te) && te.ValueKind == JsonValueKind.Array && te.GetArrayLength() >= 3)
                                tail = new Vector3(te[0].GetSingle(), te[1].GetSingle(), te[2].GetSingle());
                        }
                    }
                    rawVrm1Cols.Add(new VrmSpringCollider(nodeIdx, off, Math.Clamp(r, 0.005f, 0.35f), tail, isCap));
                }
            }

            int vrm1ColBase = colliderGroups.Count;
            if (sb1.TryGetProperty("colliderGroups", out var cgs1) && cgs1.ValueKind == JsonValueKind.Array)
            {
                foreach (var cg in cgs1.EnumerateArray())
                {
                    var list = new List<VrmSpringCollider>();
                    if (cg.TryGetProperty("colliders", out var idxArr) && idxArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ci in idxArr.EnumerateArray())
                        {
                            int k = ci.GetInt32();
                            if (k >= 0 && k < rawVrm1Cols.Count && rawVrm1Cols[k].NodeIndex >= 0 && rawVrm1Cols[k].NodeIndex < nodeCount)
                                list.Add(rawVrm1Cols[k]);
                        }
                    }
                    colliderGroups.Add(new VrmSpringColliderGroup { Colliders = list.ToArray() });
                }
            }

            if (sb1.TryGetProperty("springs", out var springs) && springs.ValueKind == JsonValueKind.Array)
            {
                foreach (var sp in springs.EnumerateArray())
                {
                    if (!sp.TryGetProperty("joints", out var joints) || joints.ValueKind != JsonValueKind.Array) continue;
                    var nodes = new List<int>();
                    float stiff = 0.7f, drag = 0.42f, gravPow = 0.1f, hitR = 0.025f;
                    var gravDir = new Vector3(0f, -1f, 0f);
                    foreach (var jt in joints.EnumerateArray())
                    {
                        if (!jt.TryGetProperty("node", out var ne)) continue;
                        int ni = ne.GetInt32();
                        if (ni < 0 || ni >= nodeCount) continue;
                        if (nodes.Count == 0)
                        {
                            if (jt.TryGetProperty("stiffness", out var s)) stiff = s.GetSingle();
                            if (jt.TryGetProperty("dragForce", out var d)) drag = d.GetSingle();
                            if (jt.TryGetProperty("gravityPower", out var g)) gravPow = g.GetSingle();
                            if (jt.TryGetProperty("hitRadius", out var r)) hitR = r.GetSingle();
                            if (jt.TryGetProperty("gravityDir", out var gd) && gd.ValueKind == JsonValueKind.Array && gd.GetArrayLength() >= 3)
                            {
                                var v = new Vector3(gd[0].GetSingle(), gd[1].GetSingle(), gd[2].GetSingle());
                                if (v.LengthSquared() > 1e-5f) gravDir = Vector3.Normalize(v);
                            }
                        }
                        nodes.Add(ni);
                    }
                    var cgIdxList = new List<int>();
                    if (sp.TryGetProperty("colliderGroups", out var cgRefs) && cgRefs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var cr in cgRefs.EnumerateArray())
                        {
                            int gi = vrm1ColBase + cr.GetInt32();
                            if (gi >= 0 && gi < colliderGroups.Count) cgIdxList.Add(gi);
                        }
                    }
                    if (nodes.Count >= 2)
                    {
                        var arr = nodes.ToArray();
                        string comment = sp.TryGetProperty("name", out var nm) ? (nm.GetString() ?? "") : "";
                        bool isSkirt = NameHasAny(comment, arr, nodeNames, "skirt", "coat");
                        bool isBust = !isSkirt && NameHasAny(comment, arr, nodeNames, "bust", "breast");
                        chains.Add(new VrmSpringBoneChain
                        {
                            NodeIndices = arr,
                            ColliderGroupIndices = cgIdxList.ToArray(),
                            Stiffness = Math.Clamp(stiff, 0.08f, 3.0f),
                            DragForce = Math.Clamp(drag, 0.05f, 0.95f),
                            GravityPower = Math.Clamp(gravPow, 0f, 1.5f),
                            GravityDir = gravDir,
                            HitRadius = Math.Clamp(hitR, 0.005f, 0.25f),
                            Comment = comment,
                            IsSkirt = isSkirt,
                            IsBust = isBust
                        });
                    }
                }
            }
        }

        // Cap total simulated spring chains to 24 most prominent chains (keeps skirt + primary hair chains first!)
        if (chains.Count > 24)
            chains = chains.OrderByDescending(c => c.IsSkirt ? 100 : c.NodeIndices.Length).Take(24).ToList();
        return (chains.ToArray(), colliderGroups.ToArray());
    }

    private static void CollectLinearBranches(int startNode, List<int>[] children, int nodeCount, Action<int[]> onBranch)
    {
        var path = new List<int>(8);
        var visited = new HashSet<int>();
        void Dfs(int cur)
        {
            if (cur < 0 || cur >= nodeCount || !visited.Add(cur) || path.Count >= 10) return;
            path.Add(cur);
            if (children[cur].Count == 0)
            {
                onBranch(path.ToArray());
            }
            else
            {
                foreach (int ch in children[cur])
                    Dfs(ch);
            }
            path.RemoveAt(path.Count - 1);
        }
        Dfs(startNode);
    }

    internal static bool TryExtractGlbChunks(
        ReadOnlySpan<byte> allSpan,
        out ReadOnlySpan<byte> jsonSpan,
        out ReadOnlySpan<byte> binSpan,
        out string error)
    {
        jsonSpan = default;
        binSpan = default;
        error = string.Empty;

        if (allSpan.Length < 20)
        {
            error = "文件过小，不是有效的 .glb/.vrm 文件。";
            return false;
        }

        uint magic = BitConverter.ToUInt32(allSpan[..4]);
        uint version = BitConverter.ToUInt32(allSpan.Slice(4, 4));
        if (magic != GlbMagic || version != 2)
        {
            error = "仅支持标准二进制 glTF 2.0 (.glb) 或 VRM (.vrm) 文件。";
            return false;
        }

        int binOffset = -1;
        int binLength = 0;
        int offset = 12;
        while (offset + 8 <= allSpan.Length)
        {
            int chunkLen = BitConverter.ToInt32(allSpan.Slice(offset, 4));
            uint chunkType = BitConverter.ToUInt32(allSpan.Slice(offset + 4, 4));
            offset += 8;
            if (chunkLen < 0 || offset + chunkLen > allSpan.Length) break;
            if (chunkType == ChunkJson) jsonSpan = allSpan.Slice(offset, chunkLen);
            else if (chunkType == ChunkBin) { binOffset = offset; binLength = chunkLen; }
            offset += chunkLen;
        }

        if (jsonSpan.IsEmpty)
        {
            error = "GLB/VRM 缺少 JSON 数据块。";
            return false;
        }

        binSpan = (binOffset >= 0 && binLength > 0)
            ? allSpan.Slice(binOffset, binLength)
            : ReadOnlySpan<byte>.Empty;
        return true;
    }

    /// <summary>
    /// Fast strictly read-only GPU bone-weight &amp; 128-slot palette compaction audit directly from a .vrm/.glb file
    /// without decoding textures or building render meshes.
    /// </summary>
    public static bool TryAuditBoneWeights(string filePath, out VrmBoneWeightAudit? audit, out string error)
    {
        audit = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "3D 模型文件不存在。";
            return false;
        }

        try
        {
            var bytes = File.ReadAllBytes(filePath);
            return TryAuditBoneWeights(bytes, out audit, out error);
        }
        catch (Exception ex)
        {
            error = $"审计骨骼权重失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryAuditBoneWeights(ReadOnlySpan<byte> glbBytes, out VrmBoneWeightAudit? audit, out string error)
    {
        audit = null;
        if (!TryExtractGlbChunks(glbBytes, out var jsonSpan, out var binSpan, out error))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(jsonSpan).TrimEnd('\0'));
            var root = doc.RootElement;
            audit = AuditBoneWeightsFromRoot(root, binSpan, out _, out _);
            return true;
        }
        catch (Exception ex)
        {
            error = $"解析骨骼权重失败：{ex.Message}";
            return false;
        }
    }

    internal static VrmBoneWeightAudit AuditBoneWeightsFromRoot(
        JsonElement root,
        ReadOnlySpan<byte> binSpan,
        out int[] humanoidNodes,
        out int[] paletteToNode)
    {
        int nodeCount = root.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array
            ? nodesEl.GetArrayLength()
            : 0;
        var nodeNames = new string[nodeCount];
        var nodeChildren = new List<int>[nodeCount];
        var nodeMesh = new int[nodeCount];
        var nodeSkin = new int[nodeCount];
        Array.Fill(nodeMesh, -1);
        Array.Fill(nodeSkin, -1);

        for (int i = 0; i < nodeCount; i++)
        {
            nodeChildren[i] = [];
            var n = nodesEl[i];
            nodeNames[i] = n.TryGetProperty("name", out var nmEl) ? (nmEl.GetString() ?? $"Node_{i}") : $"Node_{i}";
            if (n.TryGetProperty("mesh", out var mEl)) nodeMesh[i] = mEl.GetInt32();
            if (n.TryGetProperty("skin", out var sEl)) nodeSkin[i] = sEl.GetInt32();
            if (n.TryGetProperty("children", out var chEl) && chEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in chEl.EnumerateArray())
                {
                    int ci = c.GetInt32();
                    if (ci >= 0 && ci < nodeCount)
                        nodeChildren[i].Add(ci);
                }
            }
        }

        bool isVrm1 = false;
        var humanBones = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("extensions", out var exts))
        {
            if (exts.TryGetProperty("VRM", out var vrm0)
                && vrm0.TryGetProperty("humanoid", out var hum)
                && hum.TryGetProperty("humanBones", out var hbs)
                && hbs.ValueKind == JsonValueKind.Array)
            {
                foreach (var hb in hbs.EnumerateArray())
                {
                    if (hb.TryGetProperty("bone", out var bn) && hb.TryGetProperty("node", out var nd) && nd.GetInt32() >= 0)
                        humanBones[bn.GetString() ?? ""] = nd.GetInt32();
                }
            }
            else if (exts.TryGetProperty("VRMC_vrm", out var vrm1)
                && vrm1.TryGetProperty("humanoid", out var hum1)
                && hum1.TryGetProperty("humanBones", out var hbs1)
                && hbs1.ValueKind == JsonValueKind.Object)
            {
                isVrm1 = true;
                foreach (var prop in hbs1.EnumerateObject())
                {
                    if (prop.Value.TryGetProperty("node", out var nd) && nd.GetInt32() >= 0)
                        humanBones[prop.Name] = nd.GetInt32();
                }
            }
        }

        humanoidNodes = new int[(int)HumanoidBoneId.Count];
        Array.Fill(humanoidNodes, -1);
        foreach (var kv in humanBones)
        {
            if (VrmSkeletonData.TryMapVrmBoneName(kv.Key, out var hId, isVrm1) && kv.Value >= 0 && kv.Value < nodeCount)
                humanoidNodes[(int)hId] = kv.Value;
        }

        var skinJointNodes = new List<int[]>();
        if (root.TryGetProperty("skins", out var skinsEl) && skinsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var sk in skinsEl.EnumerateArray())
            {
                if (sk.TryGetProperty("joints", out var jEl) && jEl.ValueKind == JsonValueKind.Array)
                    skinJointNodes.Add(jEl.EnumerateArray().Select(j => j.GetInt32()).ToArray());
                else
                    skinJointNodes.Add(Array.Empty<int>());
            }
        }

        var (springChains, _) = ParseVrmSpringBoneChainsAndColliders(root, nodeCount, nodeChildren, nodeNames);

        var meshInstances = new List<(int NodeIdx, int MeshIdx, int SkinIdx, Matrix4x4 NodeWorld)>();
        for (int n = 0; n < nodeCount; n++)
        {
            if (nodeMesh[n] >= 0)
                meshInstances.Add((n, nodeMesh[n], nodeSkin[n], Matrix4x4.Identity));
        }

        var meshesEl = root.TryGetProperty("meshes", out var mProp) && mProp.ValueKind == JsonValueKind.Array ? mProp : default;
        var accessorsEl = root.TryGetProperty("accessors", out var aProp) && aProp.ValueKind == JsonValueKind.Array ? aProp : default;
        var bufferViewsEl = root.TryGetProperty("bufferViews", out var bvProp) && bvProp.ValueKind == JsonValueKind.Array ? bvProp : default;

        var (paletteList, _, audit) = AllocateCompactedBonePalette(
            nodeCount,
            nodeNames,
            humanoidNodes,
            springChains,
            skinJointNodes,
            meshInstances,
            meshesEl,
            accessorsEl,
            bufferViewsEl,
            binSpan);

        paletteToNode = paletteList.ToArray();
        return audit;
    }

    internal static (List<int> PaletteList, int[] NodeToPalette, VrmBoneWeightAudit Audit) AllocateCompactedBonePalette(
        int nodeCount,
        string[] nodeNames,
        int[] humanoidNodes,
        VrmSpringBoneChain[] springChains,
        List<int[]> skinJointNodes,
        List<(int NodeIdx, int MeshIdx, int SkinIdx, Matrix4x4 NodeWorld)> meshInstances,
        JsonElement meshes,
        JsonElement accessors,
        JsonElement bufferViews,
        ReadOnlySpan<byte> binSpan)
    {
        var paletteList = new List<int>(VrmSkeletonData.MaxGpuBones);
        var nodeToPalette = new int[nodeCount];
        Array.Fill(nodeToPalette, -1);

        var weightedNodeMask = new bool[nodeCount];
        var weightedNodeTotalWeight = new double[nodeCount];
        var skinUsedJointIndices = new HashSet<int>[skinJointNodes.Count];
        for (int si = 0; si < skinJointNodes.Count; si++)
            skinUsedJointIndices[si] = [];

        var allUniqueSkinNodes = new HashSet<int>();
        int maxSkinJointCount = 0;
        for (int si = 0; si < skinJointNodes.Count; si++)
        {
            var jArr = skinJointNodes[si];
            if (jArr.Length > maxSkinJointCount) maxSkinJointCount = jArr.Length;
            for (int k = 0; k < jArr.Length; k++)
            {
                int jn = jArr[k];
                if ((uint)jn < (uint)nodeCount)
                    allUniqueSkinNodes.Add(jn);
            }
        }

        if (skinJointNodes.Count > 0
            && meshes.ValueKind == JsonValueKind.Array
            && accessors.ValueKind == JsonValueKind.Array
            && bufferViews.ValueKind == JsonValueKind.Array
            && !binSpan.IsEmpty)
        {
            int meshCount = meshes.GetArrayLength();
            int accCount = accessors.GetArrayLength();
            var scannedPairs = new HashSet<(int SkinIdx, int JointsAcc, int WeightsAcc)>();

            foreach (var (_, meshIdx, skinIdx, _) in meshInstances)
            {
                if ((uint)skinIdx >= (uint)skinJointNodes.Count || (uint)meshIdx >= (uint)meshCount)
                    continue;
                var meshEl = meshes[meshIdx];
                if (!meshEl.TryGetProperty("primitives", out var prims) || prims.ValueKind != JsonValueKind.Array)
                    continue;

                var jointsNodes = skinJointNodes[skinIdx];
                var skinUsed = skinUsedJointIndices[skinIdx];

                foreach (var prim in prims.EnumerateArray())
                {
                    if (!prim.TryGetProperty("attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
                        continue;

                    ScanPrimitiveJointWeightSet(attrs, "JOINTS_0", "WEIGHTS_0", skinIdx, jointsNodes, accCount, accessors, bufferViews, binSpan, scannedPairs, skinUsed, weightedNodeMask, weightedNodeTotalWeight);
                    ScanPrimitiveJointWeightSet(attrs, "JOINTS_1", "WEIGHTS_1", skinIdx, jointsNodes, accCount, accessors, bufferViews, binSpan, scannedPairs, skinUsed, weightedNodeMask, weightedNodeTotalWeight);
                }
            }
        }

        bool TryAllocatePalette(int nIdx)
        {
            if ((uint)nIdx >= (uint)nodeCount || nodeToPalette[nIdx] >= 0 || paletteList.Count >= VrmSkeletonData.MaxGpuBones)
                return false;
            nodeToPalette[nIdx] = paletteList.Count;
            paletteList.Add(nIdx);
            return true;
        }

        // Priority 1: All mapped Humanoid bones so core pose is 100% lossless
        int p1Allocated = 0;
        for (int h = 0; h < humanoidNodes.Length; h++)
        {
            int hn = humanoidNodes[h];
            if (hn >= 0 && TryAllocatePalette(hn))
                p1Allocated++;
        }

        // Priority 2: VRM SpringBone non-tip chains (for silky dynamic secondary motion)
        int p2Allocated = 0;
        foreach (var ch in springChains)
        {
            // Tip-only nodes do not rotate; spending slots on them starves other chains.
            for (int k = 0; k + 1 < ch.NodeIndices.Length; k++)
            {
                if (TryAllocatePalette(ch.NodeIndices[k]))
                    p2Allocated++;
            }
        }

        // Priority 3 (P1 compaction): ONLY allocate skin joints with actual vertex weight > 0.
        // Unweighted tip/helper joints never crowd out the 128-slot GPU bone palette!
        var weightedCandidates = new List<int>(nodeCount);
        for (int n = 0; n < nodeCount; n++)
        {
            if (weightedNodeMask[n] && nodeToPalette[n] < 0)
                weightedCandidates.Add(n);
        }
        weightedCandidates.Sort((a, b) =>
        {
            int cmp = weightedNodeTotalWeight[b].CompareTo(weightedNodeTotalWeight[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        int p3Allocated = 0;
        for (int i = 0; i < weightedCandidates.Count; i++)
        {
            if (TryAllocatePalette(weightedCandidates[i]))
                p3Allocated++;
        }

        int uniqueWeightedCount = 0;
        var overflowedWeightedNames = new List<string>();
        for (int n = 0; n < nodeCount; n++)
        {
            if (!weightedNodeMask[n]) continue;
            uniqueWeightedCount++;
            if (nodeToPalette[n] < 0)
                overflowedWeightedNames.Add(n < nodeNames.Length ? nodeNames[n] : $"Node_{n}");
        }

        int unweightedSkinJointCount = 0;
        foreach (int sn in allUniqueSkinNodes)
        {
            if (!weightedNodeMask[sn])
                unweightedSkinJointCount++;
        }

        var skinAudits = new List<VrmSkinWeightAudit>(skinJointNodes.Count);
        int rawOverLimitTotal = 0;
        int maxWeightedRawIndex = -1;
        for (int si = 0; si < skinJointNodes.Count; si++)
        {
            var jArr = skinJointNodes[si];
            var used = skinUsedJointIndices[si];
            int maxIdx = -1;
            var overNames = new List<string>();
            foreach (int jIdx in used.OrderBy(x => x))
            {
                if (jIdx > maxIdx) maxIdx = jIdx;
                if (jIdx >= VrmSkeletonData.MaxGpuBones && jIdx < jArr.Length)
                {
                    int nIdx = jArr[jIdx];
                    overNames.Add((uint)nIdx < (uint)nodeNames.Length ? nodeNames[nIdx] : $"Node_{nIdx}");
                }
            }
            if (maxIdx > maxWeightedRawIndex) maxWeightedRawIndex = maxIdx;
            rawOverLimitTotal += overNames.Count;
            skinAudits.Add(new VrmSkinWeightAudit(
                SkinIndex: si,
                TotalJointCount: jArr.Length,
                WeightedJointCount: used.Count,
                MaxWeightedJointIndex: maxIdx,
                WeightedJointsAtOrAbovePaletteLimitCount: overNames.Count,
                WeightedJointsAtOrAbovePaletteLimit: overNames));
        }

        var audit = new VrmBoneWeightAudit(
            MaxGpuBones: VrmSkeletonData.MaxGpuBones,
            SkinCount: skinJointNodes.Count,
            MaxSkinJointCount: maxSkinJointCount,
            TotalUniqueSkinJointCount: allUniqueSkinNodes.Count,
            UniqueWeightedJointCount: uniqueWeightedCount,
            UnweightedSkinJointCount: unweightedSkinJointCount,
            PaletteAllocatedCount: paletteList.Count,
            Priority1HumanoidAllocatedCount: p1Allocated,
            Priority2SpringNonTipAllocatedCount: p2Allocated,
            Priority3WeightedSkinAllocatedCount: p3Allocated,
            OverflowedWeightedJointCount: overflowedWeightedNames.Count,
            OverflowedWeightedJointNames: overflowedWeightedNames,
            WeightedJointsAtOrAbovePaletteLimitRawCount: rawOverLimitTotal,
            MaxWeightedJointRawIndex: maxWeightedRawIndex,
            Skins: skinAudits);

        return (paletteList, nodeToPalette, audit);
    }

    private static void ScanPrimitiveJointWeightSet(
        JsonElement attrs,
        string jointsAttrName,
        string weightsAttrName,
        int skinIdx,
        int[] jointsNodes,
        int accCount,
        JsonElement accessors,
        JsonElement bufferViews,
        ReadOnlySpan<byte> binSpan,
        HashSet<(int SkinIdx, int JointsAcc, int WeightsAcc)> scannedPairs,
        HashSet<int> skinUsed,
        bool[] weightedNodeMask,
        double[] weightedNodeTotalWeight)
    {
        if (!attrs.TryGetProperty(jointsAttrName, out var jAccEl) || !attrs.TryGetProperty(weightsAttrName, out var wAccEl))
            return;

        int jAccIdx = jAccEl.GetInt32();
        int wAccIdx = wAccEl.GetInt32();
        if ((uint)jAccIdx >= (uint)accCount || (uint)wAccIdx >= (uint)accCount)
            return;
        if (!scannedPairs.Add((skinIdx, jAccIdx, wAccIdx)))
            return;

        var jAcc = accessors[jAccIdx];
        var wAcc = accessors[wAccIdx];
        if (!jAcc.TryGetProperty("bufferView", out var jBvEl) || !wAcc.TryGetProperty("bufferView", out var wBvEl))
            return;

        int jBvIdx = jBvEl.GetInt32();
        int wBvIdx = wBvEl.GetInt32();
        int bvCount = bufferViews.GetArrayLength();
        if ((uint)jBvIdx >= (uint)bvCount || (uint)wBvIdx >= (uint)bvCount)
            return;

        int count = Math.Min(jAcc.GetProperty("count").GetInt32(), wAcc.GetProperty("count").GetInt32());
        int jComp = jAcc.GetProperty("componentType").GetInt32();
        int wComp = wAcc.GetProperty("componentType").GetInt32();
        var jBv = bufferViews[jBvIdx];
        var wBv = bufferViews[wBvIdx];

        int jOff = (jBv.TryGetProperty("byteOffset", out var jbo) ? jbo.GetInt32() : 0) + (jAcc.TryGetProperty("byteOffset", out var jao) ? jao.GetInt32() : 0);
        int wOff = (wBv.TryGetProperty("byteOffset", out var wbo) ? wbo.GetInt32() : 0) + (wAcc.TryGetProperty("byteOffset", out var wao) ? wao.GetInt32() : 0);

        int jElemSize = jComp == 5121 ? 4 : 8;
        int wElemSize = wComp == 5126 ? 16 : (wComp == 5123 ? 8 : 4);
        int jStride = jBv.TryGetProperty("byteStride", out var jbs) ? Math.Max(jbs.GetInt32(), jElemSize) : jElemSize;
        int wStride = wBv.TryGetProperty("byteStride", out var wbs) ? Math.Max(wbs.GetInt32(), wElemSize) : wElemSize;

        int nodeCount = weightedNodeMask.Length;
        for (int i = 0; i < count; i++)
        {
            int jp = jOff + i * jStride;
            int wp = wOff + i * wStride;
            if (jp < 0 || wp < 0 || jp + jElemSize > binSpan.Length || wp + wElemSize > binSpan.Length)
                break;

            int j0, j1, j2, j3;
            if (jComp == 5121)
            {
                j0 = binSpan[jp];
                j1 = binSpan[jp + 1];
                j2 = binSpan[jp + 2];
                j3 = binSpan[jp + 3];
            }
            else
            {
                j0 = BitConverter.ToUInt16(binSpan.Slice(jp, 2));
                j1 = BitConverter.ToUInt16(binSpan.Slice(jp + 2, 2));
                j2 = BitConverter.ToUInt16(binSpan.Slice(jp + 4, 2));
                j3 = BitConverter.ToUInt16(binSpan.Slice(jp + 6, 2));
            }

            float w0, w1, w2, w3;
            if (wComp == 5126)
            {
                w0 = BitConverter.ToSingle(binSpan.Slice(wp, 4));
                w1 = BitConverter.ToSingle(binSpan.Slice(wp + 4, 4));
                w2 = BitConverter.ToSingle(binSpan.Slice(wp + 8, 4));
                w3 = BitConverter.ToSingle(binSpan.Slice(wp + 12, 4));
            }
            else if (wComp == 5123)
            {
                w0 = BitConverter.ToUInt16(binSpan.Slice(wp, 2)) / 65535f;
                w1 = BitConverter.ToUInt16(binSpan.Slice(wp + 2, 2)) / 65535f;
                w2 = BitConverter.ToUInt16(binSpan.Slice(wp + 4, 2)) / 65535f;
                w3 = BitConverter.ToUInt16(binSpan.Slice(wp + 6, 2)) / 65535f;
            }
            else
            {
                w0 = binSpan[wp] / 255f;
                w1 = binSpan[wp + 1] / 255f;
                w2 = binSpan[wp + 2] / 255f;
                w3 = binSpan[wp + 3] / 255f;
            }

            RecordWeightedLane(j0, w0, jointsNodes, nodeCount, skinUsed, weightedNodeMask, weightedNodeTotalWeight);
            RecordWeightedLane(j1, w1, jointsNodes, nodeCount, skinUsed, weightedNodeMask, weightedNodeTotalWeight);
            RecordWeightedLane(j2, w2, jointsNodes, nodeCount, skinUsed, weightedNodeMask, weightedNodeTotalWeight);
            RecordWeightedLane(j3, w3, jointsNodes, nodeCount, skinUsed, weightedNodeMask, weightedNodeTotalWeight);
        }
    }

    private static void RecordWeightedLane(
        int jointIdx,
        float weight,
        int[] jointsNodes,
        int nodeCount,
        HashSet<int> skinUsed,
        bool[] weightedNodeMask,
        double[] weightedNodeTotalWeight)
    {
        if (!float.IsFinite(weight) || weight <= 0f || (uint)jointIdx >= (uint)jointsNodes.Length)
            return;
        skinUsed.Add(jointIdx);
        int nodeIdx = jointsNodes[jointIdx];
        if ((uint)nodeIdx < (uint)nodeCount)
        {
            weightedNodeMask[nodeIdx] = true;
            weightedNodeTotalWeight[nodeIdx] += weight;
        }
    }

    internal static IReadOnlyList<VrmExpressionGroupInfo> ExtractExpressionGroups(JsonElement root, JsonElement meshes)
    {
        var groups = new List<VrmExpressionGroupInfo>();
        if (!root.TryGetProperty("extensions", out var exts))
            return groups;

        string ResolveTargetName(int meshIdx, int targetIdx)
        {
            if (meshes.ValueKind == JsonValueKind.Array && (uint)meshIdx < (uint)meshes.GetArrayLength())
            {
                var meshEl = meshes[meshIdx];
                var mNames = ReadTargetNames(meshEl);
                if ((uint)targetIdx < (uint)mNames.Length && !string.IsNullOrWhiteSpace(mNames[targetIdx]))
                    return mNames[targetIdx];
                if (meshEl.TryGetProperty("primitives", out var prims) && prims.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in prims.EnumerateArray())
                    {
                        var pNames = ReadTargetNames(p);
                        if ((uint)targetIdx < (uint)pNames.Length && !string.IsNullOrWhiteSpace(pNames[targetIdx]))
                            return pNames[targetIdx];
                    }
                }
            }
            return $"Target_{targetIdx}";
        }

        // VRM 0.x blendShapeMaster.blendShapeGroups
        if (exts.TryGetProperty("VRM", out var vrm0)
            && vrm0.TryGetProperty("blendShapeMaster", out var bsm)
            && bsm.TryGetProperty("blendShapeGroups", out var grpArr)
            && grpArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in grpArr.EnumerateArray())
            {
                string name = g.TryGetProperty("name", out var ne) ? (ne.GetString() ?? string.Empty) : string.Empty;
                string preset = g.TryGetProperty("presetName", out var pe) ? (pe.GetString() ?? string.Empty) : string.Empty;
                var targets = new List<string>();
                int bindCount = 0;
                if (g.TryGetProperty("binds", out var binds) && binds.ValueKind == JsonValueKind.Array)
                {
                    foreach (var b in binds.EnumerateArray())
                    {
                        bindCount++;
                        int mIdx = b.TryGetProperty("mesh", out var me) ? me.GetInt32() : -1;
                        int tIdx = b.TryGetProperty("index", out var ie) ? ie.GetInt32() : -1;
                        if (tIdx >= 0)
                            targets.Add(ResolveTargetName(mIdx, tIdx));
                    }
                }
                groups.Add(new VrmExpressionGroupInfo(
                    Name: string.IsNullOrWhiteSpace(name) ? preset : name,
                    PresetName: preset,
                    BindCount: bindCount,
                    TargetNames: targets));
            }
        }

        // VRM 1.0 VRMC_vrm.expressions (preset + custom)
        if (exts.TryGetProperty("VRMC_vrm", out var vrm1)
            && vrm1.TryGetProperty("expressions", out var exprs))
        {
            void AddVrm1Section(string propName, bool isPreset)
            {
                if (!exprs.TryGetProperty(propName, out var sec) || sec.ValueKind != JsonValueKind.Object)
                    return;
                foreach (var p in sec.EnumerateObject())
                {
                    var targets = new List<string>();
                    int bindCount = 0;
                    if (p.Value.TryGetProperty("morphTargetBinds", out var binds) && binds.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var b in binds.EnumerateArray())
                        {
                            bindCount++;
                            int nodeIdx = b.TryGetProperty("node", out var ne) ? ne.GetInt32() : -1;
                            int tIdx = b.TryGetProperty("index", out var ie) ? ie.GetInt32() : -1;
                            int meshIdx = root.TryGetProperty("nodes", out var nds)
                                && nds.ValueKind == JsonValueKind.Array
                                && (uint)nodeIdx < (uint)nds.GetArrayLength()
                                && nds[nodeIdx].TryGetProperty("mesh", out var me)
                                ? me.GetInt32()
                                : -1;
                            if (tIdx >= 0)
                                targets.Add(ResolveTargetName(meshIdx, tIdx));
                        }
                    }
                    groups.Add(new VrmExpressionGroupInfo(
                        Name: p.Name,
                        PresetName: isPreset ? p.Name : "custom",
                        BindCount: bindCount,
                        TargetNames: targets));
                }
            }

            AddVrm1Section("preset", isPreset: true);
            AddVrm1Section("custom", isPreset: false);
        }

        return groups;
    }
}
