using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace FtcSwitcher.True3D;

internal readonly record struct MotionKeyframe(
    float TimeSec,
    Quaternion Rotation,
    Vector3 Position,
    float BezierX1 = 0.25f,
    float BezierY1 = 0.10f,
    float BezierX2 = 0.25f,
    float BezierY2 = 1.00f);

internal sealed class MotionBoneTrack
{
    public HumanoidBoneId Bone { get; init; }
    public MotionKeyframe[] Frames { get; init; } = Array.Empty<MotionKeyframe>();
    public bool HasPosition { get; init; }

    public (Quaternion Rot, Vector3 Pos) Sample(float timeSec, bool loop, float durationSec)
    {
        if (Frames.Length == 0) return (Quaternion.Identity, Vector3.Zero);
        if (Frames.Length == 1) return (Frames[0].Rotation, HasPosition ? Frames[0].Position : Vector3.Zero);

        float t = timeSec;
        if (durationSec > 1e-4f)
            t = loop ? ((t % durationSec) + durationSec) % durationSec : Math.Clamp(t, 0f, durationSec);

        if (t <= Frames[0].TimeSec)
            return (Frames[0].Rotation, HasPosition ? Frames[0].Position : Vector3.Zero);
        var last = Frames[^1];
        if (t >= last.TimeSec)
            return (last.Rotation, HasPosition ? last.Position : Vector3.Zero);

        // Binary search segment [lo, hi]
        int lo = 0, hi = Frames.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (Frames[mid].TimeSec <= t) lo = mid;
            else hi = mid;
        }

        ref readonly var a = ref Frames[lo];
        ref readonly var b = ref Frames[hi];
        float span = MathF.Max(1e-5f, b.TimeSec - a.TimeSec);
        float u = Math.Clamp((t - a.TimeSec) / span, 0f, 1f);
        float eased = EvaluateCubicBezier(u, b.BezierX1, b.BezierY1, b.BezierX2, b.BezierY2);

        var rot = Quaternion.Slerp(a.Rotation, b.Rotation, eased);
        var pos = HasPosition ? Vector3.Lerp(a.Position, b.Position, eased) : Vector3.Zero;
        return (rot, pos);
    }

    private static float EvaluateCubicBezier(float x, float x1, float y1, float x2, float y2)
    {
        if (x1 == 1f / 3f && x2 == 2f / 3f && y1 == 0f && y2 == 1f) return x * x * (3f - 2f * x);
        if (MathF.Abs(x1 - y1) < 0.01f && MathF.Abs(x2 - y2) < 0.01f) return x;
        float t = x;
        for (int i = 0; i < 4; i++)
        {
            float mt = 1f - t;
            float cx = 3f * mt * mt * t * x1 + 3f * mt * t * t * x2 + t * t * t;
            float dx = 3f * mt * mt * x1 + 6f * mt * t * (x2 - x1) + 3f * t * t * (1f - x2);
            if (MathF.Abs(dx) < 1e-5f) break;
            t = Math.Clamp(t - (cx - x) / dx, 0f, 1f);
        }
        float omt = 1f - t;
        return Math.Clamp(3f * omt * omt * t * y1 + 3f * omt * t * t * y2 + t * t * t, 0f, 1.15f);
    }
}

internal sealed class HumanoidMotionClip
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string SourceFormat { get; init; } = "builtin"; // builtin | vrma | vmd | bvh
    public string? SourcePath { get; init; }
    public float DurationSec { get; init; } = 2.0f;
    public bool Loop { get; init; } = true;
    public bool IsCombatAction { get; init; }
    public bool UpperBodyMaskAllowed { get; init; }
    public bool IsAbsoluteFromTPose { get; init; }
    public float SuggestedSmileDelta { get; init; }
    public float ContactSec { get; init; }
    public float FullBodyFraming { get; init; }
    public MotionFace[] Face { get; init; } = [];
    public MotionPlant[] Plants { get; init; } = [];
    public MotionBoneTrack?[] Tracks { get; } = new MotionBoneTrack?[(int)HumanoidBoneId.Count];

    public void SetTrack(HumanoidBoneId bone, MotionKeyframe[] frames, bool hasPos = false)
    {
        if ((int)bone < 0 || (int)bone >= Tracks.Length) return;
        Array.Sort(frames, static (a, b) => a.TimeSec.CompareTo(b.TimeSec));
        Tracks[(int)bone] = new MotionBoneTrack { Bone = bone, Frames = frames, HasPosition = hasPos };
    }
}

/// <summary>
/// Pure zero-NuGet universal humanoid animation loader &amp; built-in action library.
/// Supports ALL THREE global 3D anime motion standards:
/// 1) .vrma (VRM 1.0 VRMC_vrm_animation glTF 2.0 binary)
/// 2) .vmd  (MMD Vocaloid Motion Data with exact cubic Bezier curves &amp; Shift-JIS bone mapping)
/// 3) .bvh  (Biovision Hierarchy / Mixamo / CMU / AI Video-to-Mocap standard)
/// The built-in action library shares this track format with imported animation.
/// </summary>
internal static class VrmaVmdMotionLoader
{
    private const uint GlbMagic = 0x46546C67;
    private const uint ChunkJson = 0x4E4F534A;
    private const uint ChunkBin = 0x004E4942;

    private static readonly Lazy<IReadOnlyDictionary<string, HumanoidMotionClip>> BuiltinMapLazy = new(PerformanceMotions.Build);

    public static IReadOnlyDictionary<string, HumanoidMotionClip> BuiltinClips => BuiltinMapLazy.Value;

    public static bool IsSupportedMotionFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return ext.Equals(".vrma", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".vmd", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bvh", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".glb", StringComparison.OrdinalIgnoreCase);
    }

    public static HumanoidMotionClip GetBuiltinOrDefault(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && BuiltinClips.TryGetValue(id.Trim(), out var clip))
            return clip;
        return BuiltinClips["idle_breath"];
    }

    public static bool TryLoadMotionFile(string filePath, out HumanoidMotionClip? clip, out string error)
    {
        clip = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "动作文件不存在。";
            return false;
        }
        try
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ext switch
            {
                ".vrma" or ".glb" => TryParseVrma(File.ReadAllBytes(filePath), filePath, out clip, out error),
                ".vmd" => TryParseVmd(File.ReadAllBytes(filePath), filePath, out clip, out error),
                ".bvh" => TryParseBvh(File.ReadAllText(filePath, Encoding.UTF8), filePath, out clip, out error),
                _ => Fail("仅支持 .vrma / .vmd / .bvh 动作文件。", out error)
            };
        }
        catch (Exception ex)
        {
            error = $"解析动作文件失败：{ex.Message}";
            return false;
        }
    }

    // ==================== 1. VRMA (.vrma / glTF 2.0 VRMC_vrm_animation) ====================

    public static bool TryParseVrma(byte[] bytes, string sourceName, out HumanoidMotionClip? clip, out string error)
    {
        clip = null;
        error = string.Empty;
        if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != GlbMagic)
            return Fail("无效的 VRMA/GLB 文件头。", out error);

        int offset = 12;
        byte[]? jsonChunk = null;
        int binOffset = -1, binLen = 0;
        while (offset + 8 <= bytes.Length)
        {
            int chunkLen = BitConverter.ToInt32(bytes, offset);
            uint chunkType = BitConverter.ToUInt32(bytes, offset + 4);
            offset += 8;
            if (chunkLen < 0 || offset + chunkLen > bytes.Length) break;
            if (chunkType == ChunkJson) jsonChunk = bytes[offset..(offset + chunkLen)];
            else if (chunkType == ChunkBin) { binOffset = offset; binLen = chunkLen; }
            offset += chunkLen;
        }
        if (jsonChunk is null || binOffset < 0)
            return Fail("VRMA 缺少 JSON 或 BIN 数据块。", out error);

        using var doc = JsonDocument.Parse(jsonChunk);
        var root = doc.RootElement;
        if (!root.TryGetProperty("animations", out var anims) || anims.GetArrayLength() == 0)
            return Fail("VRMA 文件中未包含 animations 轨道。", out error);

        var accessors = root.GetProperty("accessors");
        var bufferViews = root.GetProperty("bufferViews");
        var binSpan = bytes.AsSpan(binOffset, binLen);

        // Map glTF node index -> HumanoidBoneId via VRMC_vrm_animation extension OR node name heuristic
        var nodeToBone = new Dictionary<int, HumanoidBoneId>();
        if (root.TryGetProperty("extensions", out var exts)
            && exts.TryGetProperty("VRMC_vrm_animation", out var vrmaExt)
            && vrmaExt.TryGetProperty("humanoid", out var hum)
            && hum.TryGetProperty("humanBones", out var hBones)
            && hBones.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in hBones.EnumerateObject())
            {
                if (VrmSkeletonData.TryMapVrmBoneName(prop.Name, out var hId, vrm1: true)
                    && prop.Value.TryGetProperty("node", out var nd))
                    nodeToBone[nd.GetInt32()] = hId;
            }
        }

        if (nodeToBone.Count == 0 && root.TryGetProperty("nodes", out var nodesEl))
        {
            int ni = 0;
            foreach (var n in nodesEl.EnumerateArray())
            {
                if (n.TryGetProperty("name", out var nm) && TryMapGenericBoneName(nm.GetString(), out var hId))
                    nodeToBone[ni] = hId;
                ni++;
            }
        }

        var anim = anims[0];
        var samplers = anim.GetProperty("samplers");
        var channels = anim.GetProperty("channels");

        var rotTracks = new Dictionary<HumanoidBoneId, (float[] Times, Quaternion[] Values)>();
        var posTracks = new Dictionary<HumanoidBoneId, (float[] Times, Vector3[] Values)>();
        float maxDuration = 0.5f;

        foreach (var ch in channels.EnumerateArray())
        {
            if (!ch.TryGetProperty("target", out var tgt) || !tgt.TryGetProperty("node", out var ndEl)) continue;
            int nodeIdx = ndEl.GetInt32();
            if (!nodeToBone.TryGetValue(nodeIdx, out var hId)) continue;
            string path = tgt.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
            int samplerIdx = ch.GetProperty("sampler").GetInt32();
            if (samplerIdx < 0 || samplerIdx >= samplers.GetArrayLength()) continue;

            var smp = samplers[samplerIdx];
            string interp = smp.TryGetProperty("interpolation", out var ie) ? (ie.GetString() ?? "LINEAR") : "LINEAR";
            int strideFactor = interp.Equals("CUBICSPLINE", StringComparison.OrdinalIgnoreCase) ? 3 : 1;
            int valOffset = strideFactor == 3 ? 1 : 0;

            var times = ReadScalarFloats(binSpan, accessors[smp.GetProperty("input").GetInt32()], bufferViews);
            if (times.Length == 0) continue;
            maxDuration = MathF.Max(maxDuration, times[^1]);

            if (path.Equals("rotation", StringComparison.OrdinalIgnoreCase))
            {
                var qRaw = ReadVec4Floats(binSpan, accessors[smp.GetProperty("output").GetInt32()], bufferViews);
                int cnt = Math.Min(times.Length, qRaw.Length / strideFactor);
                var qArr = new Quaternion[cnt];
                for (int i = 0; i < cnt; i++)
                {
                    var v = qRaw[i * strideFactor + valOffset];
                    qArr[i] = SafeNorm(new Quaternion(v.X, v.Y, v.Z, v.W));
                }
                rotTracks[hId] = (times[..cnt], qArr);
            }
            else if (path.Equals("translation", StringComparison.OrdinalIgnoreCase) && hId == HumanoidBoneId.Hips)
            {
                var pRaw = ReadVec3Floats(binSpan, accessors[smp.GetProperty("output").GetInt32()], bufferViews);
                int cnt = Math.Min(times.Length, pRaw.Length / strideFactor);
                var pArr = new Vector3[cnt];
                var basePos = cnt > 0 ? pRaw[valOffset] : Vector3.Zero;
                for (int i = 0; i < cnt; i++)
                    pArr[i] = pRaw[i * strideFactor + valOffset] - basePos;
                posTracks[hId] = (times[..cnt], pArr);
            }
        }

        if (rotTracks.Count == 0)
            return Fail("VRMA 文件未解析出有效人形骨骼旋转轨道。", out error);

        string title = Path.GetFileNameWithoutExtension(sourceName);
        var res = new HumanoidMotionClip
        {
            Id = $"vrma:{title}",
            DisplayName = title,
            SourceFormat = "vrma",
            SourcePath = sourceName,
            DurationSec = MathF.Max(0.2f, maxDuration),
            Loop = true,
            IsAbsoluteFromTPose = true
        };

        foreach (var (bone, (times, rots)) in rotTracks)
        {
            bool hasPos = posTracks.TryGetValue(bone, out var pt);
            var frames = new MotionKeyframe[times.Length];
            for (int i = 0; i < times.Length; i++)
            {
                Vector3 pos = hasPos && i < pt.Values.Length ? pt.Values[i] : Vector3.Zero;
                frames[i] = new MotionKeyframe(times[i], rots[i], pos, 0.25f, 0.25f, 0.75f, 0.75f);
            }
            res.SetTrack(bone, frames, hasPos);
        }

        clip = res;
        return true;
    }

    // ==================== 2. MMD VMD (.vmd Vocaloid Motion Data) ====================

    // Exact Shift-JIS byte patterns for standard MMD Japanese bone names (zero System.Text.Encoding.CodePages dependency!)
    private static readonly (byte[] Sjis, HumanoidBoneId Bone)[] MmdSjisBoneTable =
    [
        ([0x83, 0x5A, 0x83, 0x93, 0x83, 0x5E, 0x81, 0x5B], HumanoidBoneId.Hips),       // センター
        ([0x83, 0x4F, 0x83, 0x8B, 0x81, 0x5B, 0x83, 0x75], HumanoidBoneId.Hips),       // グルーブ
        ([0x8D, 0x98], HumanoidBoneId.Hips),                                           // 腰
        ([0x8F, 0xE3, 0x94, 0xBC, 0x90, 0x67, 0x32], HumanoidBoneId.Chest),            // 上半身2
        ([0x8F, 0xE3, 0x94, 0xBC, 0x90, 0x67], HumanoidBoneId.Spine),                  // 上半身
        ([0x8E, 0xF1], HumanoidBoneId.Neck),                                           // 首
        ([0x93, 0xAA], HumanoidBoneId.Head),                                           // 頭
        ([0x8D, 0xB6, 0x8C, 0xA8], HumanoidBoneId.LeftShoulder),                       // 左肩
        ([0x8D, 0xB6, 0x98, 0x72], HumanoidBoneId.LeftUpperArm),                       // 左腕
        ([0x8D, 0xB6, 0x82, 0xD0, 0x82, 0xB6], HumanoidBoneId.LeftLowerArm),           // 左ひじ
        ([0x8D, 0xB6, 0x8E, 0xE8, 0x8E, 0xF1], HumanoidBoneId.LeftHand),               // 左手首
        ([0x89, 0x45, 0x8C, 0xA8], HumanoidBoneId.RightShoulder),                      // 右肩
        ([0x89, 0x45, 0x98, 0x72], HumanoidBoneId.RightUpperArm),                      // 右腕
        ([0x89, 0x45, 0x82, 0xD0, 0x82, 0xB6], HumanoidBoneId.RightLowerArm),          // 右ひじ
        ([0x89, 0x45, 0x8E, 0xE8, 0x8E, 0xF1], HumanoidBoneId.RightHand),              // 右手首
        ([0x8D, 0xB6, 0x91, 0xAB, 0x8E, 0xF1], HumanoidBoneId.LeftFoot),               // 左足首
        ([0x8D, 0xB6, 0x82, 0xD0, 0x82, 0xB4], HumanoidBoneId.LeftLowerLeg),           // 左ひざ
        ([0x8D, 0xB6, 0x91, 0xAB], HumanoidBoneId.LeftUpperLeg),                       // 左足
        ([0x89, 0x45, 0x91, 0xAB, 0x8E, 0xF1], HumanoidBoneId.RightFoot),              // 右足首
        ([0x89, 0x45, 0x82, 0xD0, 0x82, 0xB4], HumanoidBoneId.RightLowerLeg),          // 右ひざ
        ([0x89, 0x45, 0x91, 0xAB], HumanoidBoneId.RightUpperLeg)                       // 右足
    ];

    public static bool TryParseVmd(byte[] bytes, string sourceName, out HumanoidMotionClip? clip, out string error)
    {
        clip = null;
        error = string.Empty;
        if (bytes.Length < 54) return Fail("VMD 文件头不完整。", out error);
        string magic = Encoding.ASCII.GetString(bytes, 0, 25);
        if (!magic.StartsWith("Vocaloid Motion Data", StringComparison.Ordinal))
            return Fail("不是有效的 MMD .vmd 动作文件。", out error);

        int pos = 50; // 30B header + 20B model name
        uint frameCount = BitConverter.ToUInt32(bytes, pos);
        pos += 4;

        var grouped = new Dictionary<HumanoidBoneId, List<MotionKeyframe>>();
        float maxTime = 0.5f;

        for (uint i = 0; i < frameCount && pos + 111 <= bytes.Length; i++)
        {
            var nameSlice = bytes.AsSpan(pos, 15);
            int nul = nameSlice.IndexOf((byte)0);
            if (nul >= 0) nameSlice = nameSlice[..nul];

            if (TryMatchMmdBone(nameSlice, out var boneId))
            {
                uint frameNum = BitConverter.ToUInt32(bytes, pos + 15);
                float tSec = frameNum / 30f;
                maxTime = MathF.Max(maxTime, tSec);

                float px = BitConverter.ToSingle(bytes, pos + 19);
                float py = BitConverter.ToSingle(bytes, pos + 23);
                float pz = BitConverter.ToSingle(bytes, pos + 27);
                float qx = BitConverter.ToSingle(bytes, pos + 31);
                float qy = BitConverter.ToSingle(bytes, pos + 35);
                float qz = BitConverter.ToSingle(bytes, pos + 39);
                float qw = BitConverter.ToSingle(bytes, pos + 43);

                // Convert MMD left-handed (1 unit ~ 0.08m) -> VRM right-handed meters
                var vrmPos = new Vector3(px * 0.08f, py * 0.08f, -pz * 0.08f);
                var vrmRot = SafeNorm(new Quaternion(-qx, -qy, qz, qw));

                // MMD rotation Bezier curve resides at interp[3], interp[7], interp[11], interp[15] (0..127 -> 0..1)
                int interpOff = pos + 47;
                float bx1 = Math.Clamp(bytes[interpOff + 3] / 127f, 0f, 1f);
                float by1 = Math.Clamp(bytes[interpOff + 7] / 127f, 0f, 1f);
                float bx2 = Math.Clamp(bytes[interpOff + 11] / 127f, 0f, 1f);
                float by2 = Math.Clamp(bytes[interpOff + 15] / 127f, 0f, 1f);

                if (!grouped.TryGetValue(boneId, out var list))
                {
                    list = [];
                    grouped[boneId] = list;
                }
                list.Add(new MotionKeyframe(tSec, vrmRot, boneId == HumanoidBoneId.Hips ? vrmPos : Vector3.Zero, bx1, by1, bx2, by2));
            }
            pos += 111;
        }

        if (grouped.Count == 0)
            return Fail("VMD 中未匹配到标准人形骨骼关键帧。", out error);

        string title = Path.GetFileNameWithoutExtension(sourceName);
        var res = new HumanoidMotionClip
        {
            Id = $"vmd:{title}",
            DisplayName = title,
            SourceFormat = "vmd",
            SourcePath = sourceName,
            DurationSec = MathF.Max(0.2f, maxTime),
            Loop = true,
            IsAbsoluteFromTPose = true
        };
        foreach (var (bone, list) in grouped)
            res.SetTrack(bone, list.ToArray(), hasPos: bone == HumanoidBoneId.Hips);

        clip = res;
        return true;
    }

    private static bool TryMatchMmdBone(ReadOnlySpan<byte> rawName, out HumanoidBoneId bone)
    {
        foreach (var (sjis, id) in MmdSjisBoneTable)
        {
            if (rawName.SequenceEqual(sjis)) { bone = id; return true; }
        }
        // Shift-JIS left/right + eye or digit + full-width joint number (thumb starts at zero).
        if (rawName.Length >= 4 && rawName[..2] is [0x8D, 0xB6] or [0x89, 0x45])
        {
            bool left = rawName[0] == 0x8D;
            if (rawName[2..] is [0x96, 0xDA]) { bone = left ? HumanoidBoneId.LeftEye : HumanoidBoneId.RightEye; return true; }
            if (rawName[2..] is [_, _, 0x8E, 0x77, 0x82, _])
            {
                int digit = rawName[2..4] switch
                {
                    [0x90, 0x65] => 0, [0x90, 0x6C] => 1, [0x92, 0x86] => 2,
                    [0x96, 0xF2] => 3, [0x8F, 0xAC] => 4, _ => -1
                };
                int joint = rawName[7] - (digit == 0 ? 0x4F : 0x50);
                if (digit >= 0 && joint is >= 0 and <= 2)
                {
                    bone = (left ? HumanoidBoneId.LeftThumbProximal : HumanoidBoneId.RightThumbProximal) + (3 * digit + joint);
                    return true;
                }
            }
        }
        // Fallback: ASCII / UTF-8 bone names
        string utf = Encoding.UTF8.GetString(rawName);
        return TryMapGenericBoneName(utf, out bone);
    }

    // ==================== 3. BVH (.bvh Biovision Hierarchy / Mixamo / CMU) ====================

    private sealed class BvhJointSpec
    {
        public string Name = "";
        public HumanoidBoneId? MappedBone;
        public string[] Channels = Array.Empty<string>();
        public int FirstChannelIndex;
    }

    public static bool TryParseBvh(string text, string sourceName, out HumanoidMotionClip? clip, out string error)
    {
        clip = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text) || !text.Contains("HIERARCHY", StringComparison.OrdinalIgnoreCase))
            return Fail("不是有效的 BVH 动捕文件。", out error);

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var joints = new List<BvhJointSpec>();
        int totalChannels = 0;
        BvhJointSpec? current = null;
        int motionLineIdx = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("MOTION", StringComparison.OrdinalIgnoreCase))
            {
                motionLineIdx = i;
                break;
            }
            if (line.StartsWith("ROOT ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("JOINT ", StringComparison.OrdinalIgnoreCase))
            {
                string jName = line[(line.IndexOf(' ') + 1)..].Trim();
                current = new BvhJointSpec
                {
                    Name = jName,
                    MappedBone = TryMapGenericBoneName(jName, out var hId) ? hId : null
                };
                joints.Add(current);
            }
            else if (line.StartsWith("End Site", StringComparison.OrdinalIgnoreCase))
            {
                current = null;
            }
            else if (current is not null && line.StartsWith("CHANNELS ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && int.TryParse(parts[1], out int chCount))
                {
                    current.FirstChannelIndex = totalChannels;
                    current.Channels = parts.Skip(2).Take(chCount).ToArray();
                    totalChannels += current.Channels.Length;
                }
            }
        }

        if (motionLineIdx < 0 || totalChannels == 0)
            return Fail("BVH 缺少 MOTION 数据段或有效通道。", out error);

        int frameCount = 0;
        float frameTime = 1f / 30f;
        int dataStart = motionLineIdx + 1;
        while (dataStart < lines.Length)
        {
            var l = lines[dataStart];
            if (l.StartsWith("Frames:", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(l["Frames:".Length..].Trim(), out frameCount);
                dataStart++;
            }
            else if (l.StartsWith("Frame Time:", StringComparison.OrdinalIgnoreCase))
            {
                float.TryParse(l["Frame Time:".Length..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out frameTime);
                if (frameTime <= 1e-4f) frameTime = 1f / 30f;
                dataStart++;
            }
            else break;
        }

        var mappedJoints = joints.Where(j => j.MappedBone.HasValue && j.Channels.Length > 0).ToList();
        if (mappedJoints.Count == 0)
            return Fail("BVH 中未识别到任何标准人形骨骼名称。", out error);

        var trackLists = new Dictionary<HumanoidBoneId, List<MotionKeyframe>>();
        Vector3? firstRootPos = null;
        int actualFrames = 0;

        for (int li = dataStart; li < lines.Length && (frameCount == 0 || actualFrames < frameCount); li++)
        {
            var toks = lines[li].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length < totalChannels) continue;
            var vals = new float[totalChannels];
            bool ok = true;
            for (int c = 0; c < totalChannels; c++)
            {
                if (!float.TryParse(toks[c], NumberStyles.Float, CultureInfo.InvariantCulture, out vals[c]))
                {
                    ok = false; break;
                }
            }
            if (!ok) continue;

            float tSec = actualFrames * frameTime;
            foreach (var jt in mappedJoints)
            {
                var bone = jt.MappedBone!.Value;
                var q = Quaternion.Identity;
                var pos = Vector3.Zero;
                for (int c = 0; c < jt.Channels.Length; c++)
                {
                    float v = vals[jt.FirstChannelIndex + c];
                    float rad = v * (MathF.PI / 180f);
                    string chName = jt.Channels[c].ToLowerInvariant();
                    if (chName == "xrotation") q = Quaternion.Normalize(q * Quaternion.CreateFromAxisAngle(Vector3.UnitX, rad));
                    else if (chName == "yrotation") q = Quaternion.Normalize(q * Quaternion.CreateFromAxisAngle(Vector3.UnitY, rad));
                    else if (chName == "zrotation") q = Quaternion.Normalize(q * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rad));
                    else if (chName == "xposition") pos.X = v * 0.01f;
                    else if (chName == "yposition") pos.Y = v * 0.01f;
                    else if (chName == "zposition") pos.Z = v * 0.01f;
                }
                if (bone == HumanoidBoneId.Hips)
                {
                    firstRootPos ??= pos;
                    pos -= firstRootPos.Value;
                }
                else pos = Vector3.Zero;

                if (!trackLists.TryGetValue(bone, out var lst))
                {
                    lst = [];
                    trackLists[bone] = lst;
                }
                lst.Add(new MotionKeyframe(tSec, SafeNorm(q), pos, 0.25f, 0.25f, 0.75f, 0.75f));
            }
            actualFrames++;
        }

        if (actualFrames == 0)
            return Fail("BVH 帧数据为空。", out error);

        string title = Path.GetFileNameWithoutExtension(sourceName);
        var res = new HumanoidMotionClip
        {
            Id = $"bvh:{title}",
            DisplayName = title,
            SourceFormat = "bvh",
            SourcePath = sourceName,
            DurationSec = MathF.Max(0.2f, actualFrames * frameTime),
            Loop = true,
            IsAbsoluteFromTPose = true
        };
        foreach (var (bone, list) in trackLists)
            res.SetTrack(bone, list.ToArray(), hasPos: bone == HumanoidBoneId.Hips);

        clip = res;
        return true;
    }

    public static bool TryMapGenericBoneName(string? rawName, out HumanoidBoneId bone)
    {
        bone = default;
        if (string.IsNullOrWhiteSpace(rawName)) return false;
        if (VrmSkeletonData.TryMapVrmBoneName(rawName, out bone)) return true;

        string s = rawName.Trim().ToLowerInvariant()
            .Replace("mixamorig:", "", StringComparison.Ordinal)
            .Replace("j_adj_l_", "left", StringComparison.Ordinal)
            .Replace("j_adj_r_", "right", StringComparison.Ordinal)
            .Replace("j_bip_c_", "", StringComparison.Ordinal)
            .Replace("j_bip_l_", "left", StringComparison.Ordinal)
            .Replace("j_bip_r_", "right", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal);

        if (VrmSkeletonData.TryMapVrmBoneName(s, out bone)) return true;
        if (s is "leftfaceeye" or "leye") { bone = HumanoidBoneId.LeftEye; return true; }
        if (s is "rightfaceeye" or "reye") { bone = HumanoidBoneId.RightEye; return true; }
        if (s is "hips" or "pelvis" or "root" or "center" or "bip01pelvis") { bone = HumanoidBoneId.Hips; return true; }
        if (s is "spine" or "spine0" or "spine1" or "lowerback") { bone = HumanoidBoneId.Spine; return true; }
        if (s is "chest" or "spine2" or "upperback") { bone = HumanoidBoneId.Chest; return true; }
        if (s is "upperchest" or "spine3") { bone = HumanoidBoneId.UpperChest; return true; }
        if (s is "neck" or "neck1") { bone = HumanoidBoneId.Neck; return true; }
        if (s is "head") { bone = HumanoidBoneId.Head; return true; }

        bool isL = s.StartsWith("left") || s.StartsWith("l") && (s.Contains("arm") || s.Contains("shoulder") || s.Contains("hand") || s.Contains("leg") || s.Contains("foot") || s.Contains("thigh") || s.Contains("shin"));
        bool isR = s.StartsWith("right") || s.StartsWith("r") && (s.Contains("arm") || s.Contains("shoulder") || s.Contains("hand") || s.Contains("leg") || s.Contains("foot") || s.Contains("thigh") || s.Contains("shin"));
        if (!isL && !isR)
        {
            isL = s.EndsWith("l") || s.Contains(".l");
            isR = s.EndsWith("r") || s.Contains(".r");
        }

        if ((isL || isR) && s[^1] is >= '1' and <= '3')
        {
            int digit = s.Contains("thumb") ? 0 : s.Contains("index") ? 1 : s.Contains("middle") ? 2 :
                s.Contains("ring") ? 3 : s.Contains("little") || s.Contains("pinky") ? 4 : -1;
            if (digit >= 0)
            {
                bone = (isR ? HumanoidBoneId.RightThumbProximal : HumanoidBoneId.LeftThumbProximal) + (3 * digit + s[^1] - '1');
                return true;
            }
        }
        if (s.Contains("hand") && s[^1] is >= '0' and <= '9') return false; // skip finger tips, not wrist keys
        if (s.Contains("shoulder") || s.Contains("clavicle")) { bone = isR ? HumanoidBoneId.RightShoulder : HumanoidBoneId.LeftShoulder; return isL || isR; }
        if (s.Contains("forearm") || s.Contains("lowerarm") || s.Contains("elbow")) { bone = isR ? HumanoidBoneId.RightLowerArm : HumanoidBoneId.LeftLowerArm; return isL || isR; }
        if (s.Contains("upperarm") || s.Contains("arm")) { bone = isR ? HumanoidBoneId.RightUpperArm : HumanoidBoneId.LeftUpperArm; return isL || isR; }
        if (s.Contains("hand") || s.Contains("wrist")) { bone = isR ? HumanoidBoneId.RightHand : HumanoidBoneId.LeftHand; return isL || isR; }
        if (s.Contains("thigh") || s.Contains("upleg") || s.Contains("upperleg")) { bone = isR ? HumanoidBoneId.RightUpperLeg : HumanoidBoneId.LeftUpperLeg; return isL || isR; }
        if (s.Contains("shin") || s.Contains("calf") || s.Contains("lowerleg") || s.Contains("knee") || s.Contains("leg")) { bone = isR ? HumanoidBoneId.RightLowerLeg : HumanoidBoneId.LeftLowerLeg; return isL || isR; }
        if (s.Contains("toe")) { bone = isR ? HumanoidBoneId.RightToes : HumanoidBoneId.LeftToes; return isL || isR; }
        if (s.Contains("foot") || s.Contains("ankle")) { bone = isR ? HumanoidBoneId.RightFoot : HumanoidBoneId.LeftFoot; return isL || isR; }
        return false;
    }

    // ==================== Binary glTF Accessor Helpers ====================

    private static float[] ReadScalarFloats(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 4;
        if (stride < 4) stride = 4;
        var res = new float[count];
        for (int i = 0; i < count && off + i * stride + 4 <= bin.Length; i++)
            res[i] = BitConverter.ToSingle(bin.Slice(off + i * stride, 4));
        return res;
    }

    private static Vector3[] ReadVec3Floats(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 12;
        if (stride < 12) stride = 12;
        var res = new Vector3[count];
        for (int i = 0; i < count && off + i * stride + 12 <= bin.Length; i++)
        {
            int p = off + i * stride;
            res[i] = new Vector3(BitConverter.ToSingle(bin.Slice(p, 4)), BitConverter.ToSingle(bin.Slice(p + 4, 4)), BitConverter.ToSingle(bin.Slice(p + 8, 4)));
        }
        return res;
    }

    private static Vector4[] ReadVec4Floats(ReadOnlySpan<byte> bin, JsonElement acc, JsonElement bvs)
    {
        int count = acc.GetProperty("count").GetInt32();
        var bv = bvs[acc.GetProperty("bufferView").GetInt32()];
        int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 16;
        if (stride < 16) stride = 16;
        var res = new Vector4[count];
        for (int i = 0; i < count && off + i * stride + 16 <= bin.Length; i++)
        {
            int p = off + i * stride;
            res[i] = new Vector4(BitConverter.ToSingle(bin.Slice(p, 4)), BitConverter.ToSingle(bin.Slice(p + 4, 4)), BitConverter.ToSingle(bin.Slice(p + 8, 4)), BitConverter.ToSingle(bin.Slice(p + 12, 4)));
        }
        return res;
    }

    private static Quaternion SafeNorm(Quaternion q)
    {
        float len = q.Length();
        return len > 1e-5f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private static bool Fail(string msg, out string err) { err = msg; return false; }
}
