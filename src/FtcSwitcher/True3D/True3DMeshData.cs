using System.Numerics;
using System.Runtime.InteropServices;

namespace FtcSwitcher.True3D;

/// <summary>
/// GPU vertex layout matching Anime3DShaders.MainHlsl VSIn (96 bytes, 16-byte aligned).
/// Supports up to 4-bone GPU Linear Blend Skinning (128-bone BoneCB) while remaining 100%
/// backwards-compatible with procedural meshes/artifacts (BoneWeights = 0 skips skinning).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct True3DVertex
{
    public Vector3 Pos;
    public Vector3 Normal;
    public Vector2 UV;
    public Vector4 Color;       // rgb = linear base albedo, a = ambient occlusion (0..1)
    public Vector4 Meta;        // x = matType (0..8), y = boneGroup (0..5), z = swayWeight/order, w = roughness/solidFlag
    public uint BoneIdx0;       // GPU skinning palette indices (0..127)
    public uint BoneIdx1;
    public uint BoneIdx2;
    public uint BoneIdx3;
    public Vector4 BoneWeights; // sum == 1 for skinned VRM vertices, 0 for rigid/procedural meshes
}

internal enum HumanoidBoneId
{
    Hips = 0,
    Spine = 1,
    Chest = 2,
    UpperChest = 3,
    Neck = 4,
    Head = 5,
    LeftShoulder = 6,
    LeftUpperArm = 7,
    LeftLowerArm = 8,
    LeftHand = 9,
    RightShoulder = 10,
    RightUpperArm = 11,
    RightLowerArm = 12,
    RightHand = 13,
    LeftUpperLeg = 14,
    LeftLowerLeg = 15,
    LeftFoot = 16,
    LeftToes = 17,
    RightUpperLeg = 18,
    RightLowerLeg = 19,
    RightFoot = 20,
    RightToes = 21,
    // Preserve the V4 joint numbers. Each hand is five contiguous, three-joint digits.
    LeftEye = 22, RightEye = 23,
    LeftThumbProximal = 24, LeftThumbIntermediate, LeftThumbDistal,
    LeftIndexProximal, LeftIndexIntermediate, LeftIndexDistal,
    LeftMiddleProximal, LeftMiddleIntermediate, LeftMiddleDistal,
    LeftRingProximal, LeftRingIntermediate, LeftRingDistal,
    LeftLittleProximal, LeftLittleIntermediate, LeftLittleDistal,
    RightThumbProximal = 39, RightThumbIntermediate, RightThumbDistal,
    RightIndexProximal, RightIndexIntermediate, RightIndexDistal,
    RightMiddleProximal, RightMiddleIntermediate, RightMiddleDistal,
    RightRingProximal, RightRingIntermediate, RightRingDistal,
    RightLittleProximal, RightLittleIntermediate, RightLittleDistal,
    Count = 54
}

internal readonly record struct VrmSpringCollider(
    int NodeIndex,
    Vector3 Offset,
    float Radius,
    Vector3 TailOffset = default,
    bool IsCapsule = false);

internal sealed class VrmSpringColliderGroup
{
    public VrmSpringCollider[] Colliders { get; init; } = Array.Empty<VrmSpringCollider>();
}

internal sealed class VrmSpringBoneChain
{
    public int[] NodeIndices { get; init; } = Array.Empty<int>();
    public int[] ColliderGroupIndices { get; init; } = Array.Empty<int>();
    public float Stiffness { get; init; } = 0.65f;
    public float DragForce { get; init; } = 0.42f;
    public float GravityPower { get; init; } = 0.12f;
    public Vector3 GravityDir { get; init; } = new(0f, -1f, 0f);
    public float HitRadius { get; init; } = 0.025f;
    public string Comment { get; init; } = string.Empty;
    public bool IsSkirt { get; init; }
    public bool IsBust { get; init; }
}

/// <summary>
/// Full immutable skeleton topology extracted from a VRM / glTF 2.0 model.
/// Shared across viewport instances (zero duplicate allocation); each viewport maintains
/// its own lightweight True3DSkeletonAnimator driving Delta-from-bind matrices into BoneCB[128].
/// </summary>
internal sealed class VrmSkeletonData
{
    public const int MaxGpuBones = 128;

    public int NodeCount { get; init; }
    public string[] NodeNames { get; init; } = Array.Empty<string>();
    public int[] ParentIndices { get; init; } = Array.Empty<int>();
    public int[] TopologicalOrder { get; init; } = Array.Empty<int>();
    public Vector3[] BindLocalT { get; init; } = Array.Empty<Vector3>();
    public Quaternion[] RestLocalR { get; init; } = Array.Empty<Quaternion>(); // Original bind rotation; skin only once, on the GPU.
    public Vector3[] BindLocalS { get; init; } = Array.Empty<Vector3>();
    public Matrix4x4?[] LocalMatOverride { get; init; } = Array.Empty<Matrix4x4?>();

    // Normalized stage transform applied to baked BaseVertices: (p * facingFix - normOrigin) * normScale
    public Matrix4x4 StageTransform { get; init; } = Matrix4x4.Identity;
    public float NormScale { get; init; } = 1f;
    public bool IsVrm0 { get; init; }
    public float? SoleY { get; init; }

    // Palette of up to 128 GPU bone slots: PaletteToNode[slot] = glTF node index
    public int PaletteCount { get; init; }
    public int[] PaletteToNode { get; init; } = Array.Empty<int>();
    public Matrix4x4[] RestWorldStage { get; init; } = Array.Empty<Matrix4x4>();     // [NodeCount]
    public Matrix4x4[] InvRestWorldStage { get; init; } = Array.Empty<Matrix4x4>();  // [PaletteCount]

    // HumanoidBoneId -> glTF node index (-1 if absent)
    public int[] HumanoidNodes { get; init; } = Array.Empty<int>();

    // VRM 0.x secondaryAnimation / VRM 1.0 VRMC_springBone hair/skirt/ribbon physics chains & colliders
    public VrmSpringBoneChain[] SpringChains { get; init; } = Array.Empty<VrmSpringBoneChain>();
    public VrmSpringColliderGroup[] ColliderGroups { get; init; } = Array.Empty<VrmSpringColliderGroup>();

    public int GetBoneNode(HumanoidBoneId id)
    {
        int i = (int)id;
        return i >= 0 && i < HumanoidNodes.Length ? HumanoidNodes[i] : -1;
    }

    private static readonly Dictionary<string, HumanoidBoneId> BoneNames = Enum.GetValues<HumanoidBoneId>()
        .Where(id => id != HumanoidBoneId.Count).ToDictionary(id => id.ToString(), StringComparer.OrdinalIgnoreCase);

    // Keep VRM0's names internally. VRM1 / VRMA rename the first two thumb joints.
    public static bool TryMapVrmBoneName(string? name, out HumanoidBoneId id, bool vrm1 = false)
    {
        string key = name?.Trim() ?? string.Empty;
        if (vrm1)
        {
            if (key.Equals("leftThumbProximal", StringComparison.OrdinalIgnoreCase)) key = "LeftThumbIntermediate";
            if (key.Equals("rightThumbProximal", StringComparison.OrdinalIgnoreCase)) key = "RightThumbIntermediate";
        }
        if (key.Equals("leftThumbMetacarpal", StringComparison.OrdinalIgnoreCase)) key = "LeftThumbProximal";
        if (key.Equals("rightThumbMetacarpal", StringComparison.OrdinalIgnoreCase)) key = "RightThumbProximal";
        return BoneNames.TryGetValue(key, out id);
    }
}

internal static class True3DMatType
{
    public const float SkinFace = 0f;
    public const float Hair = 1f;
    public const float Outfit = 2f;
    public const float MetalTrim = 3f;
    public const float ArtifactEnergy = 4f;
    public const float ArtifactFrame = 5f;
    public const float TranslucentGlass = 6f;
    public const float ExternalTextured = 7f;
}

internal static class True3DBoneGroup
{
    public const float Rigid = 0f;
    public const float HairPhysics = 1f;
    public const float WingLeft = 2f;
    public const float WingRight = 3f;
    public const float ArtifactFloat = 4f;
    public const float AhogePhysics = 5f;
}

internal sealed class True3DMeshAccumulator
{
    public readonly List<True3DVertex> Vertices;
    public readonly List<uint> Indices;

    public True3DMeshAccumulator(int initialVertices = 0, int initialIndices = 0)
    {
        Vertices = initialVertices > 0 ? new List<True3DVertex>(initialVertices) : [];
        Indices = initialIndices > 0 ? new List<uint>(initialIndices) : [];
    }

    public void Clear()
    {
        Vertices.Clear();
        Indices.Clear();
    }

    public void ReleaseMemory()
    {
        Vertices.Clear();
        Vertices.TrimExcess();
        Indices.Clear();
        Indices.TrimExcess();
    }

    public int AddVertex(Vector3 pos, Vector3 normal, Vector2 uv, Vector4 color, Vector4 meta)
    {
        int idx = Vertices.Count;
        Vertices.Add(new True3DVertex { Pos = pos, Normal = normal, UV = uv, Color = color, Meta = meta });
        return idx;
    }

    public void AddTriangle(int a, int b, int c)
    {
        Indices.Add((uint)a);
        Indices.Add((uint)b);
        Indices.Add((uint)c);
    }

    public void AddQuad(int a, int b, int c, int d)
    {
        Indices.Add((uint)a);
        Indices.Add((uint)b);
        Indices.Add((uint)c);
        Indices.Add((uint)a);
        Indices.Add((uint)c);
        Indices.Add((uint)d);
    }

    /// <summary>
    /// Recomputes smooth area-weighted vertex normals for a contiguous vertex/index subrange.
    /// </summary>
    public void RecomputeSmoothNormals(int vStart, int vCount, int iStart, int iCount)
    {
        if (vCount <= 0 || iCount <= 0) return;
        var span = CollectionsMarshal.AsSpan(Vertices);
        for (int i = vStart; i < vStart + vCount; i++)
            span[i].Normal = Vector3.Zero;

        var idxSpan = CollectionsMarshal.AsSpan(Indices);
        for (int i = iStart; i + 2 < iStart + iCount; i += 3)
        {
            int ia = (int)idxSpan[i], ib = (int)idxSpan[i + 1], ic = (int)idxSpan[i + 2];
            var ab = span[ib].Pos - span[ia].Pos;
            var ac = span[ic].Pos - span[ia].Pos;
            var fn = Vector3.Cross(ab, ac);
            if (ia >= vStart && ia < vStart + vCount) span[ia].Normal += fn;
            if (ib >= vStart && ib < vStart + vCount) span[ib].Normal += fn;
            if (ic >= vStart && ic < vStart + vCount) span[ic].Normal += fn;
        }

        for (int i = vStart; i < vStart + vCount; i++)
        {
            var n = span[i].Normal;
            float len = n.Length();
            span[i].Normal = len > 1e-6f ? n / len : Vector3.UnitZ;
        }
    }

    /// <summary>
    /// Extrudes a sculpted 3D tapered ribbon/lock along a spline (used for anime hair locks, feathers, tails, blades, ribbons!).
    /// </summary>
    public void AddSculptedRibbon(
        ReadOnlySpan<Vector3> spine,
        ReadOnlySpan<float> halfWidths,
        ReadOnlySpan<float> thicknesses,
        Vector3 hintNormal,
        Vector3 rootColor,
        Vector3 tipColor,
        float gradientStart,
        float matType,
        float boneGroup,
        float swayScale = 1f,
        float uvOrderStart = 0f,
        float uvOrderEnd = 1f,
        float solidFlag = 0f,
        int profileSegs = 6)
    {
        if (spine.Length < 2) return;
        int vStart = Vertices.Count;
        int iStart = Indices.Count;
        int segs = Math.Max(4, profileSegs);
        int rings = spine.Length;

        Vector3 prevRight = Vector3.UnitX;
        for (int r = 0; r < rings; r++)
        {
            float t = r / (float)(rings - 1);
            Vector3 tan = r == 0 ? spine[1] - spine[0]
                : (r == rings - 1 ? spine[r] - spine[r - 1] : spine[r + 1] - spine[r - 1]);
            if (tan.LengthSquared() < 1e-8f) tan = -Vector3.UnitY;
            tan = Vector3.Normalize(tan);

            Vector3 fwd = hintNormal - Vector3.Dot(hintNormal, tan) * tan;
            if (fwd.LengthSquared() < 1e-6f) fwd = Vector3.Cross(prevRight, tan);
            if (fwd.LengthSquared() < 1e-6f) fwd = Vector3.UnitZ;
            fwd = Vector3.Normalize(fwd);
            Vector3 right = Vector3.Normalize(Vector3.Cross(tan, fwd));
            prevRight = right;
            fwd = Vector3.Normalize(Vector3.Cross(right, tan));

            float hw = halfWidths[r];
            float th = thicknesses[r];

            float gradMix = Math.Clamp((t - gradientStart) / MathF.Max(0.05f, 1f - gradientStart), 0f, 1f);
            var col = Vector3.Lerp(rootColor, tipColor, gradMix);
            float ao = 0.80f + 0.20f * MathF.Sin(t * MathF.PI * 0.75f + 0.35f);
            float order = uvOrderStart + (uvOrderEnd - uvOrderStart) * t;
            float sway = boneGroup == True3DBoneGroup.HairPhysics || boneGroup == True3DBoneGroup.AhogePhysics
                ? t * swayScale
                : order;

            for (int s = 0; s <= segs; s++)
            {
                float a = s / (float)segs * MathF.PI * 2f;
                float ca = MathF.Cos(a);
                float sa = MathF.Sin(a);
                // Diamond-arched anime lock cross section (crisp outer ridge, tucked back)
                float archScale = sa >= 0f ? 1.15f : 0.65f;
                Vector3 offset = right * (ca * hw) + fwd * (sa * th * archScale);
                Vector3 nrm = Vector3.Normalize(right * (ca / MathF.Max(0.002f, hw)) + fwd * (sa / MathF.Max(0.002f, th)));
                var meta = new Vector4(matType, boneGroup, sway, solidFlag);
                AddVertex(spine[r] + offset, nrm, new Vector2(s / (float)segs, order), new Vector4(col, ao), meta);
            }
        }

        int stride = segs + 1;
        for (int r = 0; r < rings - 1; r++)
        {
            for (int s = 0; s < segs; s++)
            {
                int a = vStart + r * stride + s;
                int b = a + 1;
                int c = a + stride + 1;
                int d = a + stride;
                // Right-handed CCW outward winding: Cross(dP/dr, dP/ds) = Cross(tan, dP/ds) points OUTWARD!
                AddQuad(a, d, c, b);
            }
        }

        // Cap root cleanly (ring 0)
        Vector3 rootNrm = Vector3.Normalize(spine[0] - spine[1]);
        int rootCenter = AddVertex(spine[0], rootNrm, new Vector2(0.5f, uvOrderStart),
            new Vector4(rootColor, 0.84f), new Vector4(matType, boneGroup, boneGroup == True3DBoneGroup.HairPhysics ? 0f : uvOrderStart, solidFlag));
        for (int s = 0; s < segs; s++)
            AddTriangle(vStart + s, vStart + s + 1, rootCenter);

        // Cap tip cleanly (last ring)
        int tipCenter = AddVertex(spine[^1], Vector3.Normalize(spine[^1] - spine[^2]), new Vector2(0.5f, uvOrderEnd),
            new Vector4(tipColor, 0.94f), new Vector4(matType, boneGroup, boneGroup == True3DBoneGroup.HairPhysics ? swayScale : uvOrderEnd, solidFlag));
        int lastRingStart = vStart + (rings - 1) * stride;
        for (int s = 0; s < segs; s++)
            AddTriangle(lastRingStart + s + 1, lastRingStart + s, tipCenter);

        RecomputeSmoothNormals(vStart, Vertices.Count - vStart, iStart, Indices.Count - iStart);
    }

    public void AddEllipsoid(
        Vector3 center, Vector3 radii, Quaternion rotation, Vector3 color,
        float matType, float boneGroup = 0f, float metaZ = 0f, float metaW = 0f,
        int latSegs = 14, int lonSegs = 20, float ao = 0.96f, float uvYStart = 0f, float uvYEnd = 1f)
    {
        int vStart = Vertices.Count;
        for (int y = 0; y <= latSegs; y++)
        {
            float v = y / (float)latSegs;
            float phi = v * MathF.PI;
            float sp = MathF.Sin(phi), cp = MathF.Cos(phi);
            for (int x = 0; x <= lonSegs; x++)
            {
                float u = x / (float)lonSegs;
                float theta = u * MathF.PI * 2f;
                float st = MathF.Sin(theta), ct = MathF.Cos(theta);
                var local = new Vector3(sp * st * radii.X, cp * radii.Y, sp * ct * radii.Z);
                var nLocal = Vector3.Normalize(new Vector3(sp * st / MathF.Max(1e-4f, radii.X), cp / MathF.Max(1e-4f, radii.Y), sp * ct / MathF.Max(1e-4f, radii.Z)));
                var p = center + Vector3.Transform(local, rotation);
                var n = Vector3.Normalize(Vector3.Transform(nLocal, rotation));
                AddVertex(p, n, new Vector2(u, uvYStart + (uvYEnd - uvYStart) * v), new Vector4(color, ao), new Vector4(matType, boneGroup, metaZ, metaW));
            }
        }
        int stride = lonSegs + 1;
        for (int y = 0; y < latSegs; y++)
        {
            for (int x = 0; x < lonSegs; x++)
            {
                int a = vStart + y * stride + x;
                AddQuad(a, a + stride, a + stride + 1, a + 1);
            }
        }
    }

    public void AddTorusArc(
        Vector3 center, Quaternion rot, float majorRadius, float minorRadius,
        float startDeg, float sweepDeg, int majorSegs, int minorSegs,
        Vector3 colorA, Vector3 colorB, float matType, float boneGroup = 0f,
        float uvOrderStart = 0f, float uvOrderEnd = 1f, float solidFlag = 1f)
    {
        int vStart = Vertices.Count;
        float startRad = startDeg * (MathF.PI / 180f);
        float sweepRad = sweepDeg * (MathF.PI / 180f);

        for (int i = 0; i <= majorSegs; i++)
        {
            float t = i / (float)majorSegs;
            float ang = startRad + sweepRad * t;
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            var ringC = new Vector3(ca * majorRadius, sa * majorRadius, 0f);
            var radDir = new Vector3(ca, sa, 0f);
            var col = Vector3.Lerp(colorA, colorB, t);
            float ord = uvOrderStart + (uvOrderEnd - uvOrderStart) * t;

            for (int j = 0; j <= minorSegs; j++)
            {
                float u = j / (float)minorSegs;
                float phi = u * MathF.PI * 2f;
                float cp = MathF.Cos(phi), sp = MathF.Sin(phi);
                var nLocal = Vector3.Normalize(radDir * cp + Vector3.UnitZ * sp);
                var pLocal = ringC + nLocal * minorRadius;
                var p = center + Vector3.Transform(pLocal, rot);
                var n = Vector3.Normalize(Vector3.Transform(nLocal, rot));
                AddVertex(p, n, new Vector2(u, ord), new Vector4(col, 1f), new Vector4(matType, boneGroup, ord, solidFlag));
            }
        }

        int stride = minorSegs + 1;
        bool positiveSweep = sweepDeg >= 0f;
        for (int i = 0; i < majorSegs; i++)
        {
            for (int j = 0; j < minorSegs; j++)
            {
                int a = vStart + i * stride + j;
                // Maintain strictly outward CCW winding for both positive and negative sweeps
                if (positiveSweep)
                    AddQuad(a, a + stride, a + stride + 1, a + 1);
                else
                    AddQuad(a, a + 1, a + stride + 1, a + stride);
            }
        }
    }

    public static Vector3 HexToLinear(string? hex, Vector3 fallback)
    {
        if (!SwitcherPalette.TryParseHexColor(hex, out var c)) return fallback;
        return ColorToLinear(c);
    }

    public static Vector3 ColorToLinear(Color c) =>
        new(MathF.Pow(c.R / 255f, 2.2f), MathF.Pow(c.G / 255f, 2.2f), MathF.Pow(c.B / 255f, 2.2f));
}
