using System.Numerics;
using B = FtcSwitcher.True3D.HumanoidBoneId;

namespace FtcSwitcher.True3D;

internal sealed partial class True3DSkeletonAnimator
{
    private readonly Quaternion[] _bindAxes = new Quaternion[(int)B.Count];
    private MotionPlant _plant;
    public MotionFace Expression { get; private set; }
    public float ActionFraming01 { get; private set; }
    public Vector3 HeadWorld => GetBoneWorld(B.Head).Translation;
    public Vector3 HipsWorld => GetBoneWorld(B.Hips).Translation;
    public static float ContactTime(string clipId) => VrmaVmdMotionLoader.GetBuiltinOrDefault(clipId).ContactSec;
    public Matrix4x4 GetBoneWorld(B id) => _skel is { } s && s.GetBoneNode(id) is int i && i >= 0
        ? _worldMats[i] * s.StageTransform : Matrix4x4.Identity;

    public Matrix4x4 GripWorld(bool left, SummonWeaponKind weapon)
    {
        Matrix4x4 hand = left ? LeftHandWorld : RightHandWorld;
        if (_skel is not { } s || s.GetBoneNode(left ? B.LeftHand : B.RightHand) < 0) return Matrix4x4.CreateTranslation(hand.Translation);
        int side = left ? 1 : -1;
        Matrix4x4.Decompose(hand, out _, out var rotation, out var p);
        var q = rotation * Quaternion.Conjugate(_bindAxes[(int)(left ? B.LeftHand : B.RightHand)]);
        var reach = Vector3.Transform(new Vector3(side, 0, 0), q);
        var grip = p + reach * .083f;
        // The guard sits at the index finger. Tilt edge toward the reach, away from the wrist.
        var axis = Vector3.Transform(new Vector3(side * .56f, .10f, .82f), q);
        if (weapon == SummonWeaponKind.ArcaneStaff) axis = Vector3.Normalize(Vector3.Lerp(axis, Vector3.UnitY, .76f));
        var x = Vector3.Normalize(Vector3.Cross(axis, reach));
        var z = Vector3.Normalize(Vector3.Cross(x, axis));
        return new Matrix4x4(x.X, x.Y, x.Z, 0, axis.X, axis.Y, axis.Z, 0, z.X, z.Y, z.Z, 0, grip.X, grip.Y, grip.Z, 1);
    }

    private void UpdateDirection()
    {
        static (MotionFace, MotionPlant) At(HumanoidMotionClip c, float t)
        {
            if (c.Loop && c.DurationSec > 0) t %= c.DurationSec;
            MotionFace face = default;
            MotionPlant plant = default;
            for (int i = 0; i < c.Face.Length; i++)
            {
                var k = c.Face[i];
                if (t < k.T && i > 0) { face = MotionFace.Blend(face, k, PerformanceTimeline.Ease(face.T, k.T, t)); break; }
                face = k;
            }
            for (int i = 0; i < c.Plants.Length; i++)
            {
                var k = c.Plants[i];
                if (t < k.T && i > 0) { plant = MotionPlant.Blend(plant, k, PerformanceTimeline.Ease(plant.T, k.T, t)); break; }
                plant = k;
            }
            return (face, plant);
        }
        (Expression, _plant) = At(_baseClip, _baseTimeSec);
        ActionFraming01 = _baseClip.FullBodyFraming;
        if (_overlayClip != null)
        {
            var (face, plant) = At(_overlayClip, _overlayTimeSec);
            Expression = MotionFace.Blend(Expression, face, _overlayBlend);
            _plant = MotionPlant.Blend(_plant, plant, _overlayBlend);
            ActionFraming01 = float.Lerp(ActionFraming01, _overlayClip.FullBodyFraming, _overlayBlend);
        }
        ActiveSmileDelta = Expression.Smile;
    }

    public void SamplePerformance(HumanoidMotionClip clip, float clipSeconds, float deltaSeconds, float weight,
        float gazeX, float gazeY, SummonWeaponKind weapon, bool resetPhysics)
    {
        if (_skel is null) return;
        if (resetPhysics) { _springInitialized = false; ClearGhosts(); }
        var saved = (_overlayClip, _overlayTimeSec, _overlayBlend, _overlayUpperOnly, _lookX, _lookY);
        try
        {
            (_overlayClip, _overlayTimeSec, _overlayBlend, _overlayUpperOnly, _lookX, _lookY) = (clip, clipSeconds, weight, false, gazeX, gazeY);
            UpdateDirection();
            EvaluateSkeletonMatrices(Math.Clamp(deltaSeconds, .001f, .04f), 0, 0, true);
            RightWeaponTipWorld = Vector3.Transform(WeaponTip(weapon), GripWorld(false, weapon));
        }
        finally { (_overlayClip, _overlayTimeSec, _overlayBlend, _overlayUpperOnly, _lookX, _lookY) = saved; }
    }

    internal static Vector3 WeaponTip(SummonWeaponKind weapon) => weapon switch
    {
        SummonWeaponKind.GreatSword => new(0, 1.06f, 0),
        SummonWeaponKind.FireSpear => new(0, 1.08f, 0),
        SummonWeaponKind.WoodenSword => new(0, .966f, .071f),
        SummonWeaponKind.ArcaneStaff => new(0, .76f, 0),
        _ => new(0, .94f, .076f)
    };

    // Analytic two-link foot lock, preserving the FK ankle orientation and the original lengths.
    private void PlantLeg(VrmSkeletonData s, B upper, Vector3 offset)
    {
        if (_plant.Lock < .001f || _dragAirborne > .02f) return;
        int thigh = s.GetBoneNode(upper), knee = s.GetBoneNode(upper + 1), ankle = s.GetBoneNode(upper + 2);
        if (Math.Min(thigh, Math.Min(knee, ankle)) < 0 || !Matrix4x4.Invert(s.StageTransform, out var inverse)) return;
        var a = GetBoneWorld(upper).Translation;
        var b = GetBoneWorld(upper + 1).Translation;
        var c = GetBoneWorld(upper + 2).Translation;
        var goal = Vector3.Lerp(c, s.RestWorldStage[ankle].Translation + offset, _plant.Lock);
        float l = Vector3.Distance(a, b), r = Vector3.Distance(b, c);
        if (Math.Min(l, r) < .001f || Vector3.DistanceSquared(goal, a) < .0001f) return;
        var dir = Vector3.Normalize(goal - a);
        var pole = Vector3.UnitZ;
        pole -= dir * Vector3.Dot(dir, pole);
        if (pole.LengthSquared() < .001f) return;
        float d = Math.Clamp((goal - a).Length(), Math.Abs(l - r) + .0001f, l + r - .0001f);
        float along = (d * d + l * l - r * r) / (2 * d);
        var joint = a + dir * along + Vector3.Normalize(pole) * MathF.Sqrt(Math.Max(0, l * l - along * along));
        var end = a + dir * d;
        Matrix4x4 Move(Vector3 p, Vector3 q, Vector3 from, Vector3 to) =>
            s.StageTransform * Matrix4x4.CreateTranslation(-p) * Matrix4x4.CreateFromQuaternion(
                FromToRotation(Vector3.Normalize(from), Vector3.Normalize(to))) * Matrix4x4.CreateTranslation(q) * inverse;
        var hi = Move(a, a, b - a, joint - a);
        var lo = Move(b, joint, c - b, end - joint);
        var foot = s.StageTransform * Matrix4x4.CreateTranslation(end - c) * inverse;
        foreach (int n in s.TopologicalOrder)
        {
            for (int i = n; i >= 0; i = s.ParentIndices[i])
            {
                if (i == thigh || i == knee || i == ankle)
                {
                    _worldMats[n] *= i == ankle ? foot : i == knee ? lo : hi;
                    break;
                }
            }
        }
    }
}
