using System.Numerics;

namespace AutoRetargetter.Core;

public enum AdjustSpace
{
    /// <summary>Rotate around the bone's own axes (after its animated rotation).</summary>
    Local,
    /// <summary>Rotate around the model axes (X right, Y up, Z forward) at the bone's pivot.</summary>
    World,
}

/// <summary>
/// A manual rotation tweak on top of the retargeted animation. <see cref="Frame"/> null = "absolute":
/// applied to every frame; otherwise only to that frame (frame index of the retargeted clip).
/// Per-frame tweaks are applied on top of the absolute one of the same bone.
/// </summary>
public sealed class PoseAdjustment
{
    public string Bone { get; set; }
    public int? Frame { get; set; }
    /// <summary>Rotation in degrees around X, Y, Z (applied X, then Y, then Z).</summary>
    public Vector3 EulerDegrees { get; set; }
    public AdjustSpace Space { get; set; } = AdjustSpace.Local;

    public bool IsZero => EulerDegrees.LengthSquared() < 1e-10f;

    public Quaternion Rotation
    {
        get
        {
            var r = EulerDegrees * (MathF.PI / 180f);
            // parent * local convention: X first, then Y, then Z.
            return Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, r.Z) *
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, r.Y) *
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, r.X));
        }
    }

    /// <summary>Euler degrees (same order as <see cref="Rotation"/>: X, then Y, then Z) of a rotation.</summary>
    public static Vector3 ToEulerDegrees(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float x = q.X, y = q.Y, z = q.Z, w = q.W;
        // Column-vector rotation matrix of q; Rotation = Rz * Ry * Rx.
        float r11 = 1 - 2 * (y * y + z * z), r21 = 2 * (x * y + w * z), r31 = 2 * (x * z - w * y);
        float r32 = 2 * (y * z + w * x), r33 = 1 - 2 * (x * x + y * y);
        float r12 = 2 * (x * y - w * z), r22 = 1 - 2 * (x * x + z * z);
        float ax, ay, az;
        if (MathF.Abs(r31) < 0.99999f)
        {
            ay = MathF.Asin(-r31);
            ax = MathF.Atan2(r32, r33);
            az = MathF.Atan2(r21, r11);
        }
        else
        {
            // Gimbal lock (Y = ±90°): only X ± Z is defined; put it all in Z.
            ay = r31 < 0 ? MathF.PI / 2 : -MathF.PI / 2;
            ax = 0;
            az = MathF.Atan2(-r12, r22);
        }
        const float k = 180f / MathF.PI;
        return new Vector3(ax * k, ay * k, az * k);
    }

    public PoseAdjustment Clone() => (PoseAdjustment)MemberwiseClone();
    public override string ToString() => $"{Bone} {(Frame is int f ? "frame " + f : "all frames")} ({EulerDegrees.X:0.#}, {EulerDegrees.Y:0.#}, {EulerDegrees.Z:0.#})° {Space}";
}

public static class PoseAdjuster
{
    /// <summary>
    /// Returns a copy of <paramref name="clip"/> with the adjustments applied (or the clip itself when there
    /// are none that apply). Adjustments of unknown bones or frames outside the clip are ignored.
    /// </summary>
    public static AnimationClip Apply(AnimationClip clip, IReadOnlyList<PoseAdjustment> adjustments)
    {
        if (clip == null || adjustments == null) return clip;
        var skel = clip.Skeleton;
        // Per bone: absolute adjustment + per-frame adjustments.
        var abs = new Dictionary<int, PoseAdjustment>();
        var perFrame = new Dictionary<(int Bone, int Frame), PoseAdjustment>();
        foreach (var a in adjustments)
        {
            if (a == null || a.IsZero || string.IsNullOrEmpty(a.Bone)) continue;
            int b = skel.IndexOf(a.Bone);
            if (b < 0) continue;
            if (a.Frame is int f) { if (f >= 0 && f < clip.FrameCount) perFrame[(b, f)] = a; }
            else abs[b] = a;
        }
        if (abs.Count == 0 && perFrame.Count == 0) return clip;

        bool anyWorld = abs.Values.Concat(perFrame.Values).Any(a => a.Space == AdjustSpace.World);
        var frames = new BoneTransform[clip.FrameCount][];
        var world = new Quaternion[skel.BoneCount];
        for (int f = 0; f < clip.FrameCount; f++)
        {
            var src = clip.Frames[f];
            var dst = (BoneTransform[])src.Clone();
            bool touched = false;
            for (int b = 0; b < skel.BoneCount; b++)
            {
                int parent = skel.ParentIndices[b];
                var parentWorld = parent >= 0 ? world[parent] : Quaternion.Identity;
                if (abs.TryGetValue(b, out var a)) { dst[b].Rotation = ApplyOne(dst[b].Rotation, parentWorld, a); touched = true; }
                if (perFrame.TryGetValue((b, f), out var k)) { dst[b].Rotation = ApplyOne(dst[b].Rotation, parentWorld, k); touched = true; }
                if (anyWorld) world[b] = Quaternion.Normalize(parentWorld * dst[b].Rotation);
            }
            frames[f] = touched ? dst : src;
        }
        return new AnimationClip
        {
            Name = clip.Name,
            Skeleton = skel,
            FrameDuration = clip.FrameDuration,
            Frames = frames,
            AnimatedBones = clip.AnimatedBones,
            RootMotion = clip.RootMotion.Clone(),
        };
    }

    private static Quaternion ApplyOne(Quaternion local, Quaternion parentWorld, PoseAdjustment a)
    {
        var q = a.Rotation;
        if (a.Space == AdjustSpace.Local) return Quaternion.Normalize(local * q);
        // World: newWorld = q * parentWorld * local  ⇒  newLocal = inv(parentWorld) * q * parentWorld * local
        return Quaternion.Normalize(Quaternion.Inverse(parentWorld) * q * parentWorld * local);
    }
}
