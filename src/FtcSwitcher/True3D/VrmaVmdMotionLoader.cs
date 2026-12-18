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
/// Plus 20 curated built-in living &amp; combat anime action clips!
/// </summary>
internal static class VrmaVmdMotionLoader
{
    private const uint GlbMagic = 0x46546C67;
    private const uint ChunkJson = 0x4E4F534A;
    private const uint ChunkBin = 0x004E4942;

    private static readonly Lazy<IReadOnlyDictionary<string, HumanoidMotionClip>> BuiltinMapLazy = new(BuildBuiltinClips);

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
                if (VrmSkeletonData.TryMapVrmBoneName(prop.Name, out var hId)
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
            .Replace("j_bip_c_", "", StringComparison.Ordinal)
            .Replace("j_bip_l_", "left", StringComparison.Ordinal)
            .Replace("j_bip_r_", "right", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal);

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

    // ==================== 4. Built-in Curated 20 Living & Combat Anime Actions ====================

    private static Quaternion EulerDeg(float pitchX, float yawY, float rollZ)
    {
        const float d2r = MathF.PI / 180f;
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(yawY * d2r, pitchX * d2r, rollZ * d2r));
    }

    private static MotionKeyframe Kf(float t, float rx, float ry, float rz, Vector3 pos = default, float bx1 = 0.35f, float by1 = 0.0f, float bx2 = 0.25f, float by2 = 1.0f) =>
        new(t, EulerDeg(rx, ry, rz), pos, bx1, by1, bx2, by2);

    private static IReadOnlyDictionary<string, HumanoidMotionClip> BuildBuiltinClips()
    {
        var dict = new Dictionary<string, HumanoidMotionClip>(StringComparer.OrdinalIgnoreCase);
        void Reg(HumanoidMotionClip c) => dict[c.Id] = c;

        // 1. Natural Living Breathing Idle
        {
            var c = new HumanoidMotionClip { Id = "idle_breath", DisplayName = "自然呼吸待机", DurationSec = 3.6f, Loop = true };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0f, 0f, 0f), Kf(1.8f, -2.5f, 1.5f, 0.8f), Kf(3.6f, 0f, 0f, 0f)]);
            c.SetTrack(HumanoidBoneId.Chest, [Kf(0f, 0f, 0f, 0f), Kf(1.8f, -3.5f, -1.2f, -0.8f), Kf(3.6f, 0f, 0f, 0f)]);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 1f, 0f, 1.2f), Kf(1.8f, -1.5f, 2.5f, -1.5f), Kf(3.6f, 1f, 0f, 1.2f)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 2f, 0f, 3f), Kf(1.8f, -2f, 0f, -2f), Kf(3.6f, 2f, 0f, 3f)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 2f, 0f, -3f), Kf(1.8f, -2f, 0f, 2f), Kf(3.6f, 2f, 0f, -3f)]);
            Reg(c);
        }

        // 2. Cheerful Wave Hello (also upper-body maskable while sitting!)
        {
            var c = new HumanoidMotionClip { Id = "wave_hello", DisplayName = "元气挥手打招呼", DurationSec = 2.0f, Loop = false, UpperBodyMaskAllowed = true, SuggestedSmileDelta = 42f };
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 0, 0, 0), Kf(0.35f, -4, 6, 10), Kf(1.5f, -4, -4, 8), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.Chest, [Kf(0f, 0, 0, 0), Kf(0.4f, -3, -6, 4), Kf(1.6f, -3, -6, 4), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.32f, -25, 18, 128), Kf(1.55f, -25, 18, 128), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.35f, -18, 0, 26), Kf(0.65f, -18, 0, -24), Kf(0.95f, -18, 0, 28), Kf(1.25f, -18, 0, -22), Kf(1.55f, -18, 0, 20), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.4f, 6, 0, -10), Kf(1.6f, 6, 0, -10), Kf(2.0f, 0, 0, 0)]);
            Reg(c);
        }

        // 3. Happy Celebration Jump (AI Task Completed!)
        {
            var c = new HumanoidMotionClip { Id = "happy_jump", DisplayName = "欢呼雀跃起跳", DurationSec = 1.45f, Loop = false, SuggestedSmileDelta = 68f };
            c.SetTrack(HumanoidBoneId.Hips, [
                Kf(0f, 0, 0, 0, Vector3.Zero),
                Kf(0.24f, 10, 0, 0, new Vector3(0, -0.10f, 0)),
                Kf(0.62f, -6, 0, 0, new Vector3(0, 0.24f, 0)),
                Kf(0.98f, 12, 0, 0, new Vector3(0, -0.08f, 0)),
                Kf(1.45f, 0, 0, 0, Vector3.Zero)
            ], hasPos: true);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.24f, 18, 0, -10), Kf(0.60f, -28, -14, -135), Kf(1.05f, -15, 0, -110), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.24f, 18, 0, 10), Kf(0.60f, -28, 14, 135), Kf(1.05f, -15, 0, 110), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperLeg, [Kf(0f, 0, 0, 0), Kf(0.24f, -32, 0, 0), Kf(0.62f, -24, 0, -8), Kf(0.98f, -28, 0, 0), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftLowerLeg, [Kf(0f, 0, 0, 0), Kf(0.24f, 56, 0, 0), Kf(0.62f, 62, 0, 0), Kf(0.98f, 48, 0, 0), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperLeg, [Kf(0f, 0, 0, 0), Kf(0.24f, -32, 0, 0), Kf(0.62f, -20, 0, 8), Kf(0.98f, -28, 0, 0), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerLeg, [Kf(0f, 0, 0, 0), Kf(0.24f, 56, 0, 0), Kf(0.62f, 58, 0, 0), Kf(0.98f, 48, 0, 0), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 0, 0, 0), Kf(0.62f, -12, 0, 6), Kf(1.45f, 0, 0, 0)]);
            Reg(c);
        }

        // 4. Thinking Chin Pose (AI Reasoning!)
        {
            var c = new HumanoidMotionClip { Id = "thinking_chin", DisplayName = "托腮沉思", DurationSec = 3.2f, Loop = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 4, -8, -11), Kf(1.6f, 8, -4, -14), Kf(3.2f, 4, -8, -11)]);
            c.SetTrack(HumanoidBoneId.Chest, [Kf(0f, 4, 6, -3), Kf(1.6f, 6, 8, -4), Kf(3.2f, 4, 6, -3)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, -52, 26, 48), Kf(1.6f, -56, 28, 52), Kf(3.2f, -52, 26, 48)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, -78, 35, 22), Kf(1.6f, -82, 35, 24), Kf(3.2f, -78, 35, 22)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, -22, -25, -24), Kf(1.6f, -20, -25, -22), Kf(3.2f, -22, -25, -24)]);
            c.SetTrack(HumanoidBoneId.LeftLowerArm, [Kf(0f, -45, -40, 0), Kf(1.6f, -45, -40, 0), Kf(3.2f, -45, -40, 0)]);
            Reg(c);
        }

        // 5. Stretch & Yawn (Sedentary Reminder!)
        {
            var c = new HumanoidMotionClip { Id = "stretch_yawn", DisplayName = "慵懒伸懒腰", DurationSec = 2.6f, Loop = false, UpperBodyMaskAllowed = true, SuggestedSmileDelta = 18f };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.8f, -14, 0, 0), Kf(1.8f, -16, 0, 0), Kf(2.6f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 0, 0, 0), Kf(0.9f, -18, 0, 6), Kf(1.8f, -15, 0, -6), Kf(2.6f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.8f, -22, -10, -148), Kf(1.8f, -18, -10, -152), Kf(2.6f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.8f, -22, 10, 148), Kf(1.8f, -18, 10, 152), Kf(2.6f, 0, 0, 0)]);
            Reg(c);
        }

        // 6. Sleepy Head Nod
        {
            var c = new HumanoidMotionClip { Id = "sleepy_nod", DisplayName = "深夜打瞌睡", DurationSec = 3.2f, Loop = true, UpperBodyMaskAllowed = true, SuggestedSmileDelta = -22f };
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 6, 0, 4), Kf(1.5f, 26, 4, 8), Kf(2.15f, 34, 6, 10), Kf(2.38f, -8, -2, -3), Kf(3.2f, 6, 0, 4)]);
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 4, 0, 0), Kf(2.1f, 12, 0, 0), Kf(2.4f, -2, 0, 0), Kf(3.2f, 4, 0, 0)]);
            Reg(c);
        }

        // 7. Sit On Window Edge (dangling legs swinging happily!)
        {
            var c = new HumanoidMotionClip { Id = "sit_edge", DisplayName = "坐窗口顶边晃腿", DurationSec = 2.4f, Loop = true, SuggestedSmileDelta = 26f };
            c.SetTrack(HumanoidBoneId.Hips, [Kf(0f, -6, 0, 0, new Vector3(0, -0.20f, 0)), Kf(1.2f, -4, 0, 0, new Vector3(0, -0.19f, 0)), Kf(2.4f, -6, 0, 0, new Vector3(0, -0.20f, 0))], hasPos: true);
            c.SetTrack(HumanoidBoneId.LeftUpperLeg, [Kf(0f, -86, 0, -5), Kf(1.2f, -84, 0, -5), Kf(2.4f, -86, 0, -5)]);
            c.SetTrack(HumanoidBoneId.RightUpperLeg, [Kf(0f, -86, 0, 5), Kf(1.2f, -84, 0, 5), Kf(2.4f, -86, 0, 5)]);
            c.SetTrack(HumanoidBoneId.LeftLowerLeg, [Kf(0f, 92, 0, 0), Kf(0.6f, 62, 0, 0), Kf(1.2f, 92, 0, 0), Kf(1.8f, 108, 0, 0), Kf(2.4f, 92, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerLeg, [Kf(0f, 92, 0, 0), Kf(0.6f, 108, 0, 0), Kf(1.2f, 92, 0, 0), Kf(1.8f, 62, 0, 0), Kf(2.4f, 92, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 10, 0, -14), Kf(1.2f, 14, 0, -16), Kf(2.4f, 10, 0, -14)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 10, 0, 14), Kf(1.2f, 14, 0, 16), Kf(2.4f, 10, 0, 14)]);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 2, -4, 5), Kf(1.2f, -2, 4, -5), Kf(2.4f, 2, -4, 5)]);
            Reg(c);
        }

        // 8. Peek From Window Side Edge
        {
            var c = new HumanoidMotionClip { Id = "peek_side", DisplayName = "扒窗口侧边偷看", DurationSec = 2.8f, Loop = true, SuggestedSmileDelta = 30f };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 4, -12, 18), Kf(1.4f, 2, -16, 22), Kf(2.8f, 4, -12, 18)]);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, -4, 18, -14), Kf(1.4f, -6, 24, -18), Kf(2.8f, -4, 18, -14)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, -62, 15, -45), Kf(1.4f, -64, 15, -48), Kf(2.8f, -62, 15, -45)]);
            c.SetTrack(HumanoidBoneId.LeftLowerArm, [Kf(0f, -35, 0, 0), Kf(2.8f, -35, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, -50, -10, 35), Kf(1.4f, -54, -10, 38), Kf(2.8f, -50, -10, 35)]);
            Reg(c);
        }

        // 9. Rhythm Groove Dance (also syncs to WASAPI music tempo!)
        {
            var c = new HumanoidMotionClip { Id = "dance_groove", DisplayName = "音乐节拍轻舞", DurationSec = 2.0f, Loop = true, SuggestedSmileDelta = 46f };
            c.SetTrack(HumanoidBoneId.Hips, [
                Kf(0f, 0, -8, -5, new Vector3(-0.04f, -0.02f, 0)),
                Kf(0.5f, 0, 0, 0, new Vector3(0f, 0.03f, 0)),
                Kf(1.0f, 0, 8, 5, new Vector3(0.04f, -0.02f, 0)),
                Kf(1.5f, 0, 0, 0, new Vector3(0f, 0.03f, 0)),
                Kf(2.0f, 0, -8, -5, new Vector3(-0.04f, -0.02f, 0))
            ], hasPos: true);
            c.SetTrack(HumanoidBoneId.Chest, [Kf(0f, -4, 10, 8), Kf(1.0f, -4, -10, -8), Kf(2.0f, -4, 10, 8)]);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 4, -8, -10), Kf(0.5f, -4, 0, 0), Kf(1.0f, 4, 8, 10), Kf(1.5f, -4, 0, 0), Kf(2.0f, 4, -8, -10)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, -45, -10, -78), Kf(1.0f, -20, 10, -28), Kf(2.0f, -45, -10, -78)]);
            c.SetTrack(HumanoidBoneId.LeftLowerArm, [Kf(0f, -55, 0, -20), Kf(1.0f, -25, 0, 15), Kf(2.0f, -55, 0, -20)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, -20, -10, 28), Kf(1.0f, -45, 10, 78), Kf(2.0f, -20, -10, 28)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, -25, 0, -15), Kf(1.0f, -55, 0, 20), Kf(2.0f, -25, 0, -15)]);
            Reg(c);
        }

        // 10. Heroic 360° Spin Pose
        {
            var c = new HumanoidMotionClip { Id = "spin_hero", DisplayName = "凌空回旋亮相", DurationSec = 1.5f, Loop = false, SuggestedSmileDelta = 38f };
            c.SetTrack(HumanoidBoneId.Hips, [
                Kf(0f, 0, 0, 0, Vector3.Zero),
                Kf(0.4f, -6, 120, 0, new Vector3(0, 0.14f, 0)),
                Kf(0.85f, -4, 240, 0, new Vector3(0, 0.16f, 0)),
                Kf(1.22f, 4, 355, 0, new Vector3(0, -0.03f, 0)),
                Kf(1.5f, 0, 360, 0, Vector3.Zero)
            ], hasPos: true);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.55f, -35, 15, 95), Kf(1.15f, -22, 18, 125), Kf(1.5f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.55f, -25, -15, -80), Kf(1.15f, 10, -20, -35), Kf(1.5f, 0, 0, 0)]);
            Reg(c);
        }

        // 11. Combo Hit 1: Crisp Horizontal Katana Slash
        {
            var c = new HumanoidMotionClip { Id = "combo_slash_1", DisplayName = "连招① · 疾风横斩", DurationSec = 0.72f, Loop = false, IsCombatAction = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.16f, 8, -36, -6), Kf(0.32f, 12, 46, 8), Kf(0.55f, 6, 32, 4), Kf(0.72f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.16f, -35, -45, 78), Kf(0.30f, -65, 62, 62), Kf(0.54f, -42, 48, 42), Kf(0.72f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.16f, -42, 0, 0), Kf(0.30f, -12, 0, 0), Kf(0.72f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.16f, -15, 25, -24), Kf(0.32f, 22, -30, -45), Kf(0.72f, 0, 0, 0)]);
            Reg(c);
        }

        // 12. Combo Hit 2: Rising Uppercut Slash
        {
            var c = new HumanoidMotionClip { Id = "combo_slash_2", DisplayName = "连招② · 逆刃上挑", DurationSec = 0.78f, Loop = false, IsCombatAction = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 10, 32, 0), Kf(0.18f, 18, 22, 8), Kf(0.38f, -14, -34, -8), Kf(0.78f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, -20, 40, 20), Kf(0.18f, 28, 35, 18), Kf(0.38f, -72, -22, 138), Kf(0.60f, -55, -18, 122), Kf(0.78f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, -20, 0, 0), Kf(0.38f, -14, 0, 0), Kf(0.78f, 0, 0, 0)]);
            Reg(c);
        }

        // 13. Combo Hit 3: Airborne Heavy Cleave
        {
            var c = new HumanoidMotionClip { Id = "combo_slash_3", DisplayName = "连招③ · 腾空重劈", DurationSec = 1.05f, Loop = false, IsCombatAction = true };
            c.SetTrack(HumanoidBoneId.Hips, [
                Kf(0f, 0, 0, 0, Vector3.Zero),
                Kf(0.30f, -12, -16, 0, new Vector3(0, 0.24f, 0.05f)),
                Kf(0.52f, 18, 24, 0, new Vector3(0, -0.10f, 0.12f)),
                Kf(0.80f, 12, 16, 0, new Vector3(0, -0.05f, 0.06f)),
                Kf(1.05f, 0, 0, 0, Vector3.Zero)
            ], hasPos: true);
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.28f, -22, -24, 0), Kf(0.52f, 28, 26, 6), Kf(1.05f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.28f, -58, -10, 152), Kf(0.50f, 18, 42, 22), Kf(0.82f, 12, 32, 18), Kf(1.05f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.28f, -45, 20, -128), Kf(0.50f, 14, -20, -32), Kf(1.05f, 0, 0, 0)]);
            Reg(c);
        }

        // 14. Iaijutsu Flash Draw (Zenitsu / Zoro / Ichigo)
        {
            var c = new HumanoidMotionClip { Id = "skill_iaijutsu", DisplayName = "居合拔刀瞬斩", DurationSec = 1.65f, Loop = false, IsCombatAction = true };
            c.SetTrack(HumanoidBoneId.Hips, [
                Kf(0f, 0, 0, 0, Vector3.Zero),
                Kf(0.45f, 22, -28, 0, new Vector3(0, -0.18f, -0.06f)),
                Kf(0.62f, 18, 52, 0, new Vector3(0.08f, -0.08f, 0.16f)),
                Kf(1.25f, 14, 44, 0, new Vector3(0.06f, -0.06f, 0.12f)),
                Kf(1.65f, 0, 0, 0, Vector3.Zero)
            ], hasPos: true);
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.45f, 24, -22, 0), Kf(0.62f, 12, 48, 10), Kf(1.25f, 10, 40, 8), Kf(1.65f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.45f, -25, 45, 16), Kf(0.60f, -68, -58, 118), Kf(1.25f, -56, -48, 106), Kf(1.65f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.45f, -85, 25, 0), Kf(0.60f, -8, 0, 0), Kf(1.65f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.45f, -30, 32, -22), Kf(0.62f, 24, -36, -54), Kf(1.65f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperLeg, [Kf(0f, 0, 0, 0), Kf(0.45f, -48, 0, 0), Kf(0.62f, -34, 0, -10), Kf(1.65f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftLowerLeg, [Kf(0f, 0, 0, 0), Kf(0.45f, 76, 0, 0), Kf(0.62f, 45, 0, 0), Kf(1.65f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperLeg, [Kf(0f, 0, 0, 0), Kf(0.45f, 26, 0, 0), Kf(0.62f, 22, 0, 10), Kf(1.65f, 0, 0, 0)]);
            Reg(c);
        }

        // 15. Domain Expansion Hand-Sign (Gojo / Sukuna / Wang Ye)
        {
            var c = new HumanoidMotionClip { Id = "skill_domain", DisplayName = "领域展开 · 结印", DurationSec = 2.0f, Loop = false, IsCombatAction = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Hips, [Kf(0f, 0, 0, 0, Vector3.Zero), Kf(0.5f, -4, 0, 0, new Vector3(0, 0.08f, 0)), Kf(1.5f, -4, 0, 0, new Vector3(0, 0.10f, 0)), Kf(2.0f, 0, 0, 0, Vector3.Zero)], hasPos: true);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 0, 0, 0), Kf(0.45f, -10, -8, 6), Kf(1.45f, -12, 4, -4), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.40f, -68, 32, 56), Kf(1.45f, -72, 36, 60), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.40f, -82, 38, 12), Kf(1.45f, -86, 40, 12), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.40f, -55, -28, -42), Kf(1.45f, -58, -30, -44), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftLowerArm, [Kf(0f, 0, 0, 0), Kf(0.40f, -74, -36, -12), Kf(1.45f, -78, -38, -12), Kf(2.0f, 0, 0, 0)]);
            Reg(c);
        }

        // 16. Hollow Purple Snap / Finger Gun (Gojo / Makima)
        {
            var c = new HumanoidMotionClip { Id = "skill_hollow_purple", DisplayName = "虚式茈 · 弹指抹杀", DurationSec = 1.85f, Loop = false, IsCombatAction = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.42f, -6, -18, 0), Kf(0.75f, 4, 20, 0), Kf(1.45f, 2, 16, 0), Kf(1.85f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.38f, -64, 18, 72), Kf(0.72f, -82, 8, 86), Kf(1.45f, -82, 8, 86), Kf(1.85f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.38f, -45, 0, 0), Kf(0.72f, -4, 0, 0), Kf(1.45f, -4, 0, 0), Kf(1.85f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.40f, -45, -22, -48), Kf(0.75f, 14, -18, -28), Kf(1.85f, 0, 0, 0)]);
            Reg(c);
        }

        // 17. Kamehameha / Twin-Palm Beam Blast (Goku / Naruto)
        {
            var c = new HumanoidMotionClip { Id = "skill_beam_charge", DisplayName = "双掌聚气 · 贯穿光束", DurationSec = 2.15f, Loop = false, IsCombatAction = true };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.65f, 16, -42, 0), Kf(0.92f, 18, 22, 0), Kf(1.70f, 16, 20, 0), Kf(2.15f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.65f, -24, -46, 26), Kf(0.90f, -84, 18, 76), Kf(1.70f, -84, 18, 76), Kf(2.15f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.65f, -76, 35, 0), Kf(0.90f, -6, 0, 0), Kf(1.70f, -6, 0, 0), Kf(2.15f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.65f, -34, 48, -24), Kf(0.90f, -84, -18, -76), Kf(1.70f, -84, -18, -76), Kf(2.15f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftLowerArm, [Kf(0f, 0, 0, 0), Kf(0.65f, -72, -35, 0), Kf(0.90f, -6, 0, 0), Kf(1.70f, -6, 0, 0), Kf(2.15f, 0, 0, 0)]);
            Reg(c);
        }

        // 18. Black Flash / Gear 5 Heavy Punch Shatter (Yuji / Luffy)
        {
            var c = new HumanoidMotionClip { Id = "skill_heavy_punch", DisplayName = "黑闪重拳碎镜", DurationSec = 1.45f, Loop = false, IsCombatAction = true };
            c.SetTrack(HumanoidBoneId.Hips, [Kf(0f, 0, 0, 0, Vector3.Zero), Kf(0.42f, 14, -32, 0, new Vector3(0, -0.10f, -0.08f)), Kf(0.58f, 10, 38, 0, new Vector3(0, 0.04f, 0.22f)), Kf(1.10f, 8, 30, 0, new Vector3(0, 0.02f, 0.14f)), Kf(1.45f, 0, 0, 0, Vector3.Zero)], hasPos: true);
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.42f, 16, -34, 0), Kf(0.58f, 14, 46, 0), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.42f, 36, -38, 28), Kf(0.58f, -86, 16, 84), Kf(1.10f, -82, 16, 82), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.42f, -92, 0, 0), Kf(0.58f, -4, 0, 0), Kf(1.45f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.42f, -68, -12, -62), Kf(0.58f, 26, -28, -42), Kf(1.45f, 0, 0, 0)]);
            Reg(c);
        }

        // 19. Arcane Staff High-Cast (Frieren / Fern / Emilia)
        {
            var c = new HumanoidMotionClip { Id = "skill_staff_cast", DisplayName = "高举法杖 · 星辰咏唱", DurationSec = 2.0f, Loop = false, IsCombatAction = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Hips, [Kf(0f, 0, 0, 0, Vector3.Zero), Kf(0.55f, -4, 0, 0, new Vector3(0, 0.12f, 0)), Kf(1.50f, -4, 0, 0, new Vector3(0, 0.12f, 0)), Kf(2.0f, 0, 0, 0, Vector3.Zero)], hasPos: true);
            c.SetTrack(HumanoidBoneId.Head, [Kf(0f, 0, 0, 0), Kf(0.5f, -14, 0, 4), Kf(1.5f, -10, 0, -4), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.48f, -48, 12, 146), Kf(1.48f, -52, 16, 152), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.48f, -14, 0, 0), Kf(2.0f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.50f, -38, -22, -64), Kf(1.50f, -42, -26, -72), Kf(2.0f, 0, 0, 0)]);
            Reg(c);
        }

        // 20. Coin Flick Railgun (Misaka Mikoto / Kaito Kid)
        {
            var c = new HumanoidMotionClip { Id = "skill_coin_flick", DisplayName = "硬币弹射 · 超电磁炮", DurationSec = 1.6f, Loop = false, IsCombatAction = true, UpperBodyMaskAllowed = true };
            c.SetTrack(HumanoidBoneId.Spine, [Kf(0f, 0, 0, 0), Kf(0.35f, -4, -18, 0), Kf(0.68f, 6, 16, 0), Kf(1.30f, 4, 14, 0), Kf(1.6f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightUpperArm, [Kf(0f, 0, 0, 0), Kf(0.32f, -60, 12, 68), Kf(0.65f, -86, 6, 88), Kf(1.30f, -84, 6, 86), Kf(1.6f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.RightLowerArm, [Kf(0f, 0, 0, 0), Kf(0.32f, -55, 0, 0), Kf(0.65f, -6, 0, 0), Kf(1.6f, 0, 0, 0)]);
            c.SetTrack(HumanoidBoneId.LeftUpperArm, [Kf(0f, 0, 0, 0), Kf(0.65f, 18, -14, -22), Kf(1.6f, 0, 0, 0)]);
            Reg(c);
        }

        return dict;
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
