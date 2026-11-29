using System.Numerics;

namespace AutoRetargetter.Core;

public enum RootMotionMode
{
    /// <summary>Keep the clip's root motion (scaled / axis-masked by the options).</summary>
    Keep,
    /// <summary>No root motion (all samples zero).</summary>
    None,
    /// <summary>Take the horizontal travel of a bone as root motion and remove it from the pose.</summary>
    ExtractFromBone,
    /// <summary>Move the root motion into the root bone (in-place → baked travel) and clear it.</summary>
    BakeIntoRootBone,
}

/// <summary>Everything the export dialog controls.</summary>
public sealed class ExportOptions
{
    /// <summary>First exported frame (inclusive). Null = 0.</summary>
    public int? StartFrame { get; set; }
    /// <summary>Last exported frame (inclusive). Null = last frame.</summary>
    public int? EndFrame { get; set; }
    /// <summary>Output frame rate. Null = keep the clip's.</summary>
    public float? Fps { get; set; }

    // ---- initial position
    /// <summary>Shift the pose so <see cref="OriginBone"/> starts at the origin on the selected axes.</summary>
    public bool MoveToOrigin { get; set; }
    public string OriginBone { get; set; } = "Pelvis";
    public bool OriginX { get; set; } = true;
    public bool OriginY { get; set; }
    public bool OriginZ { get; set; } = true;
    /// <summary>Extra offset added to the root bone's translation (model space).</summary>
    public Vector3 Offset { get; set; }
    /// <summary>Extra rotation (degrees) around the up axis applied to the whole animation.</summary>
    public float YawOffsetDegrees { get; set; }

    // ---- root motion
    public RootMotionMode RootMotion { get; set; } = RootMotionMode.Keep;
    public string RootMotionBone { get; set; } = "Pelvis";
    public bool RootMotionX { get; set; } = true;
    public bool RootMotionY { get; set; }
    public bool RootMotionZ { get; set; } = true;
    public bool RootMotionYaw { get; set; } = true;
    public Vector3 RootMotionScale { get; set; } = Vector3.One;
    /// <summary>Re-base root motion so the first exported frame is (0,0,0,0) — Havok expects this.</summary>
    public bool RebaseRootMotion { get; set; } = true;

    /// <summary>
    /// Follow rotation: FromSoftware animations turn the character with the <see cref="FollowRotationBone"/>
    /// (Master) and leave the root motion yaw at 0, so a camera that follows root motion (DS Anim Studio /
    /// Souls AI Studio preview) doesn't turn. This moves the bone's yaw (relative to the first frame) into the
    /// root motion yaw and counter-rotates the pose: the animation looks identical, the root motion turns.
    /// In game the character's facing then changes by the final yaw at the end of the animation.
    /// </summary>
    public bool FollowRotation { get; set; }
    public string FollowRotationBone { get; set; } = "Master";

    public ExportOptions Clone() => (ExportOptions)MemberwiseClone();
}

public static class ClipProcessor
{
    /// <summary>Applies trim → resample → root motion → origin. Never modifies <paramref name="clip"/>.</summary>
    public static AnimationClip Process(AnimationClip clip, ExportOptions o)
    {
        var c = Trim(clip, o.StartFrame ?? 0, o.EndFrame ?? clip.FrameCount - 1);
        if (o.Fps is > 0 && MathF.Abs(1f / o.Fps.Value - c.FrameDuration) > 1e-6f)
            c = Resample(c, o.Fps.Value);
        ApplyRootMotion(c, o);
        ApplyOrigin(c, o);
        return c;
    }

    public static AnimationClip Trim(AnimationClip clip, int start, int end)
    {
        start = Math.Clamp(start, 0, clip.FrameCount - 1);
        end = Math.Clamp(end, start, clip.FrameCount - 1);
        int n = end - start + 1;
        var frames = new BoneTransform[n][];
        for (int i = 0; i < n; i++) frames[i] = (BoneTransform[])clip.Frames[start + i].Clone();

        var rm = new RootMotion { Up = clip.RootMotion.Up, Forward = clip.RootMotion.Forward };
        if (!clip.RootMotion.IsEmpty)
            rm.Samples = Enumerable.Range(start, n).Select(f => clip.SampleRootMotion(f)).ToArray();

        return new AnimationClip
        {
            Name = clip.Name,
            Skeleton = clip.Skeleton,
            FrameDuration = clip.FrameDuration,
            Frames = frames,
            AnimatedBones = clip.AnimatedBones,
            RootMotion = rm,
        };
    }

    public static AnimationClip Resample(AnimationClip clip, float fps)
    {
        float dt = 1f / fps;
        float duration = clip.Duration;
        int n = Math.Max(2, (int)MathF.Round(duration / dt) + 1);
        var frames = new BoneTransform[n][];
        var rm = new List<Vector4>();
        for (int i = 0; i < n; i++)
        {
            float src = Math.Min(i * dt, duration) / clip.FrameDuration;
            frames[i] = clip.SamplePose(src);
            if (!clip.RootMotion.IsEmpty) rm.Add(clip.SampleRootMotion(src));
        }
        return new AnimationClip
        {
            Name = clip.Name,
            Skeleton = clip.Skeleton,
            FrameDuration = dt,
            Frames = frames,
            AnimatedBones = clip.AnimatedBones,
            RootMotion = new RootMotion { Samples = rm.ToArray(), Up = clip.RootMotion.Up, Forward = clip.RootMotion.Forward },
        };
    }

    private static void ApplyRootMotion(AnimationClip c, ExportOptions o)
    {
        int n = c.FrameCount;
        if (c.RootMotion.Samples.Length != n)
            c.RootMotion.Samples = Enumerable.Range(0, n).Select(f => c.SampleRootMotion(f)).ToArray();
        var s = c.RootMotion.Samples;

        switch (o.RootMotion)
        {
            case RootMotionMode.None:
                Array.Fill(s, Vector4.Zero);
                break;

            case RootMotionMode.ExtractFromBone:
            {
                int bone = c.Skeleton.IndexOf(o.RootMotionBone);
                if (bone < 0) throw new InvalidOperationException($"Root motion bone '{o.RootMotionBone}' not found.");
                var start = ModelPos(c, 0, bone);
                for (int f = 0; f < n; f++)
                {
                    var d = ModelPos(c, f, bone) - start;
                    d = Mask(d, o.RootMotionX, o.RootMotionY, o.RootMotionZ);
                    // The pose is in character space; root motion is in the clip's start frame,
                    // so the travel is rotated by the character's yaw at this frame.
                    var dw = Vector3.Transform(d, Quaternion.CreateFromAxisAngle(Vector3.UnitY, s[f].W));
                    s[f] += new Vector4(dw, 0);
                    // Remove the travel from the pose: the root bone has no parent, so its translation is model space.
                    c.Frames[f][0].Translation -= d;
                }
                break;
            }

            case RootMotionMode.BakeIntoRootBone:
                for (int f = 0; f < n; f++)
                {
                    var rm = s[f];
                    var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, o.RootMotionYaw ? rm.W : 0);
                    var t = Mask(new Vector3(rm.X, rm.Y, rm.Z), o.RootMotionX, o.RootMotionY, o.RootMotionZ);
                    ref var root = ref c.Frames[f][0];
                    root.Translation = t + Vector3.Transform(root.Translation, yaw);
                    root.Rotation = Quaternion.Normalize(yaw * root.Rotation);
                    s[f] = Vector4.Zero;
                }
                break;
        }

        if (o.RootMotion is RootMotionMode.Keep or RootMotionMode.ExtractFromBone)
        {
            for (int f = 0; f < n; f++)
            {
                var v = s[f];
                var p = Mask(new Vector3(v.X, v.Y, v.Z), o.RootMotionX, o.RootMotionY, o.RootMotionZ) * o.RootMotionScale;
                s[f] = new Vector4(p, o.RootMotionYaw ? v.W : 0);
            }
        }

        if (o.FollowRotation && o.RootMotion is RootMotionMode.Keep or RootMotionMode.ExtractFromBone)
            MoveBoneYawToRootMotion(c, o.FollowRotationBone);

        if (o.RebaseRootMotion && n > 0)
        {
            var s0 = s[0];
            var inv = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -s0.W);
            for (int f = 0; f < n; f++)
            {
                var d = Vector3.Transform(new Vector3(s[f].X - s0.X, s[f].Y - s0.Y, s[f].Z - s0.Z), inv);
                s[f] = new Vector4(d, s[f].W - s0.W);
            }
        }
    }

    /// <summary>
    /// Yaw (around +Y, radians, unwrapped) of a bone's model-space rotation relative to frame 0, per frame.
    /// Uses the swing-twist decomposition, so tilt/roll of the bone doesn't leak into the yaw.
    /// </summary>
    public static float[] BoneYawCurve(AnimationClip c, string boneName)
    {
        int bone = c.Skeleton.IndexOf(boneName);
        if (bone < 0) throw new InvalidOperationException($"Rotation bone '{boneName}' not found.");
        var yaw = new float[c.FrameCount];
        Quaternion q0 = default;
        float prev = 0;
        for (int f = 0; f < c.FrameCount; f++)
        {
            var (rot, _) = c.Skeleton.ToModelSpaceRT(c.Frames[f]);
            if (f == 0) q0 = rot[bone];
            var d = Quaternion.Normalize(rot[bone] * Quaternion.Inverse(q0));   // world-space delta since frame 0
            float a = 2 * MathF.Atan2(d.Y, d.W);
            // unwrap so the curve is continuous (a turn of 270° stays 270°, not -90°)
            while (a - prev > MathF.PI) a -= 2 * MathF.PI;
            while (a - prev < -MathF.PI) a += 2 * MathF.PI;
            yaw[f] = prev = a;
        }
        return yaw;
    }

    /// <summary>See <see cref="ExportOptions.FollowRotation"/>.</summary>
    public static void MoveBoneYawToRootMotion(AnimationClip c, string boneName)
    {
        var yaw = BoneYawCurve(c, boneName);
        var s = c.RootMotion.Samples;
        var roots = Enumerable.Range(0, c.Skeleton.BoneCount).Where(b => c.Skeleton.ParentIndices[b] < 0).ToArray();
        for (int f = 0; f < c.FrameCount; f++)
        {
            // world = T(rm) * R(rm.W) * pose: adding d to rm.W and pre-rotating the pose by -d leaves world unchanged.
            var inv = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw[f]);
            foreach (int r in roots)
            {
                ref var t = ref c.Frames[f][r];
                t.Rotation = Quaternion.Normalize(inv * t.Rotation);
                t.Translation = Vector3.Transform(t.Translation, inv);
            }
            s[f].W += yaw[f];
        }
    }

    private static void ApplyOrigin(AnimationClip c, ExportOptions o)
    {
        Vector3 shift = o.Offset;
        if (o.MoveToOrigin)
        {
            int bone = c.Skeleton.IndexOf(o.OriginBone);
            if (bone < 0) bone = 0;
            var p = ModelPos(c, 0, bone);
            shift -= Mask(p, o.OriginX, o.OriginY, o.OriginZ);
        }
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, o.YawOffsetDegrees * MathF.PI / 180f);
        bool rotate = MathF.Abs(o.YawOffsetDegrees) > 1e-4f;
        if (shift == Vector3.Zero && !rotate) return;

        // Rotating the whole animation also turns the direction it travels in.
        if (rotate)
        {
            var rs = c.RootMotion.Samples;
            for (int f = 0; f < rs.Length; f++)
            {
                var p = Vector3.Transform(new Vector3(rs[f].X, rs[f].Y, rs[f].Z), yaw);
                rs[f] = new Vector4(p, rs[f].W);
            }
        }

        // Root bones (no parent) are in model space.
        var roots = Enumerable.Range(0, c.Skeleton.BoneCount).Where(b => c.Skeleton.ParentIndices[b] < 0).ToArray();
        foreach (var frame in c.Frames)
            foreach (int r in roots)
            {
                if (rotate)
                {
                    frame[r].Translation = Vector3.Transform(frame[r].Translation, yaw);
                    frame[r].Rotation = Quaternion.Normalize(yaw * frame[r].Rotation);
                }
                frame[r].Translation += shift;
            }
    }

    public static Vector3 ModelPos(AnimationClip c, int frame, int bone)
    {
        var (_, pos) = c.Skeleton.ToModelSpaceRT(c.Frames[frame]);
        return pos[bone];
    }

    private static Vector3 Mask(Vector3 v, bool x, bool y, bool z) => new(x ? v.X : 0, y ? v.Y : 0, z ? v.Z : 0);
}
