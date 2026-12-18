using System.Numerics;
using B = FtcSwitcher.True3D.HumanoidBoneId;

namespace FtcSwitcher.True3D;

// Face and contact keys are authored in clip seconds, never in wall-clock time.
internal readonly record struct MotionFace(float T, float Smile = 0, float Blink = 0, float Brow = 0,
    float Mouth = 0, float LookX = 0, float LookY = 0)
{
    public static MotionFace Blend(in MotionFace a, in MotionFace b, float k) => new(0,
        float.Lerp(a.Smile, b.Smile, k), float.Lerp(a.Blink, b.Blink, k), float.Lerp(a.Brow, b.Brow, k),
        float.Lerp(a.Mouth, b.Mouth, k), float.Lerp(a.LookX, b.LookX, k), float.Lerp(a.LookY, b.LookY, k));
}

// World offsets relative to the two bind ankles. A released leg uses FK (flight, seat, drag).
internal readonly record struct MotionPlant(float T, Vector3 L = default, Vector3 R = default, float Lock = 1)
{
    public static MotionPlant Blend(in MotionPlant a, in MotionPlant b, float k) => new(0,
        Vector3.Lerp(a.L, b.L, k), Vector3.Lerp(a.R, b.R, k), float.Lerp(a.Lock, b.Lock, k));
}

/// <summary>
/// Original blocking sheets compiled once into normalized humanoid tracks. X points screen-right,
/// +Z toward the viewer. Arms are mirrored shoulder-relative reach targets, in fractions of arm
/// length, not joint angles copied across different rigs. The elbow pole controls the silhouette.
/// </summary>
internal static partial class PerformanceMotions
{
    private const float Rad = MathF.PI / 180f;
    private enum Curve { Soft, In, Out, Flow, Strike }
    private readonly record struct Body(float X = 0, float Y = -.012f, float Z = 0, float Hip = 0,
        float Twist = 0, float Pitch = 0, float Lean = 0, float Turn = 0, float Nod = 0, float Tilt = 0);
    private readonly record struct Arm(float Out, float Up, float Front, float Elbow = 20,
        float Twist = 0, float Reach = 0, float Bend = 0, float Curl = .18f, float Point = 0, float Spread = 0);
    private readonly record struct Leg(float Lift, float Knee, float Toe = 0, float Out = 0);
    private readonly record struct Beat(float T, Body Body, Arm R, Arm L, Leg Right = default,
        Leg Left = default, Curve Ease = Curve.Soft);

    private static readonly Arm RestR = new(.177f, -.955f, .13f, 8, -7, -3, 3, .21f);
    private static readonly Arm RestL = new(.155f, -.966f, .11f, 6, -5, -2, 2, .16f);
    private static Beat Home(float t) => new(t, new(0), RestR, RestL);
    private static Quaternion Rot(float pitch, float yaw, float roll) => Quaternion.CreateFromYawPitchRoll(yaw * Rad, pitch * Rad, roll * Rad);
    private static MotionPlant Air(float t) => new(t, Lock: 0);

    public static IReadOnlyDictionary<string, HumanoidMotionClip> Build()
    {
        var map = new Dictionary<string, HumanoidMotionClip>(StringComparer.OrdinalIgnoreCase);
        Daily(map);
        Combat(map);
        Dawn(map);
        return map;
    }

    // Compile sparse performance key poses to the same tracks consumed by the base/overlay player.
    // Preserve the exact contact, with different tangents on its approach and follow-through.
    private static void Add(Dictionary<string, HumanoidMotionClip> map, string id, string title, Beat[] poses,
        MotionFace[] face, MotionPlant[]? plants = null, float hit = 0, bool loop = false, bool upper = false,
        float framing = 0, bool combat = false)
    {
        var clip = new HumanoidMotionClip
        {
            Id = id,
            DisplayName = title,
            DurationSec = poses[^1].T,
            Loop = loop,
            UpperBodyMaskAllowed = upper,
            IsCombatAction = combat,
            IsAbsoluteFromTPose = true,
            ContactSec = hit,
            FullBodyFraming = framing,
            Face = face,
            Plants = plants ?? [new(0)],
            SuggestedSmileDelta = face.Max(f => f.Smile)
        };
        var tracks = new MotionKeyframe[(int)B.Count][];
        for (int b = 0; b < tracks.Length; b++) tracks[b] = new MotionKeyframe[poses.Length];
        for (int i = 0; i < poses.Length; i++)
        {
            var p = poses[i];
            var body = p.Body;
            var (x1, y1, x2, y2) = p.Ease switch
            {
                Curve.In => (.50f, 0f, .85f, .50f),
                Curve.Out => (.15f, .55f, .40f, 1f),
                Curve.Strike => (.34f, .36f, .54f, .96f),
                Curve.Flow => (.25f, .25f, .75f, .75f),
                _ => (1f / 3, 0f, 2f / 3, 1f)
            };
            void Key(B b, Quaternion rot, Vector3 pos = default) =>
                tracks[(int)b][i] = new(p.T, Quaternion.Normalize(rot), pos, x1, y1, x2, y2);

            Key(B.Hips, Rot(body.Pitch * .19f, body.Hip, body.Lean * .27f), new(body.X, body.Y, body.Z));
            Key(B.Spine, Rot(body.Pitch * .36f, body.Twist * .38f, body.Lean * .33f));
            Key(B.Chest, Rot(body.Pitch * .27f, body.Twist * .36f, body.Lean * .25f));
            Key(B.UpperChest, Rot(body.Pitch * .18f, body.Twist * .26f, body.Lean * .15f));
            Key(B.Neck, Rot(body.Nod * .37f, body.Turn * .42f, body.Tilt * .30f));
            Key(B.Head, Rot(body.Nod * .63f, body.Turn * .58f, body.Tilt * .70f));

            void Limb(bool left, Arm a, Leg leg)
            {
                int s = left ? 1 : -1;
                var shoulder = left ? B.LeftShoulder : B.RightShoulder;
                var thigh = left ? B.LeftUpperLeg : B.RightUpperLeg;
                var v = new Vector3(s * a.Out, a.Up, a.Front);
                float d = Math.Clamp(v.Length(), .315f, .998f);
                var aim = Vector3.Normalize(v);
                // The pole travels with the reach, so a hand can pass through shoulder height
                // without flipping the elbow. Equal-length solve; actual FK keeps model lengths.
                var fromForward = Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitZ, aim), 1 + aim.Z));
                var pole = Vector3.Transform(new Vector3(s * MathF.Sin(a.Elbow * Rad), -MathF.Cos(a.Elbow * Rad), 0), fromForward);
                float h = MathF.Sqrt(1 - d * d);
                var x = s * (aim * d + pole * h);
                var z = aim * h - pole * d;
                var y = Vector3.Cross(z, x);
                var upperArm = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                    x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
                float shrug = Math.Clamp((a.Up + .45f) * 12f, 0, 17);
                var clavicle = Rot(0, -s * (a.Front * 9f - MathF.Min(0, a.Out) * 7), s * shrug);
                Key(shoulder, clavicle);
                Key(shoulder + 1, Quaternion.Conjugate(clavicle) * upperArm);
                // Distribute pronation over radius/ulna and wrist; never scale an arm to reach a key.
                Key(shoulder + 2, Rot(0, -s * 2 * MathF.Acos(d) / Rad, 0) * Rot(s * a.Twist * .72f, 0, 0));
                Key(shoulder + 3, Rot(s * a.Twist * .28f, 0, 0) * Rot(0, s * a.Reach, -s * a.Bend));
                for (int f = 0; f < 15; f++)
                    Key((left ? B.LeftThumbProximal : B.RightThumbProximal) + f,
                        Finger(left, f, a.Curl, a.Point, a.Spread));
                Key(thigh, Rot(-leg.Lift, 0, s * leg.Out));
                Key(thigh + 1, Rot(leg.Knee, 0, 0));
                Key(thigh + 2, Rot(leg.Toe, s * 3, 0));
                Key(thigh + 3, Rot(-leg.Toe * .24f, 0, 0));
            }
            Limb(false, p.R, p.Right);
            Limb(true, p.L, p.Left);
        }
        for (int b = 0; b < tracks.Length; b++)
        {
            var idBone = (B)b;
            if (idBone is B.LeftEye or B.RightEye)
                clip.SetTrack(idBone, face.Select(f => new MotionKeyframe(f.T, Rot(f.LookY * 7, f.LookX * 9, 0), default, 1f / 3, 0, 2f / 3, 1)).ToArray());
            else clip.SetTrack(idBone, tracks[b], idBone == B.Hips);
        }
        map.Add(id, clip);
    }

    internal static Quaternion Finger(bool left, int f, float curl, float point = 0, float spread = 0)
    {
        int s = left ? 1 : -1, digit = f / 3, joint = f % 3;
        if (digit == 0)
        {
            // Oppose the thumb across the handle instead of bending it like a fifth index.
            return joint switch
            {
                0 => Rot(31 * curl, s * (30 * curl - spread * 8), -s * 21 * curl),
                1 => Rot(12 * curl, s * 24 * curl, -s * 16 * curl),
                _ => Rot(0, s * 24 * curl, -s * 6 * curl)
            };
        }
        if (digit == 1) curl *= 1 - Math.Clamp(point, 0, 1);
        if (digit == 2) curl *= 1 - Math.Clamp(point - 1, 0, 1);
        float fold = Math.Clamp(curl * (.86f + .055f * digit), 0, 1) * (joint == 0 ? 63 : joint == 1 ? 83 : 48);
        return Rot(0, joint == 0 ? s * (digit - 2.3f) * 6 * spread : 0, -s * fold);
    }
}
