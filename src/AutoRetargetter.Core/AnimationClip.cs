using System.Numerics;
using AutoRetargetter.Core.Havok;
using Havoc.Objects;

namespace AutoRetargetter.Core;

/// <summary>
/// Root motion of an animation (hkaDefaultAnimatedReferenceFrame): one sample per frame,
/// XYZ translation plus yaw (radians) around the up axis, relative to the start of the clip.
/// </summary>
public sealed class RootMotion
{
    public Vector4[] Samples { get; set; } = Array.Empty<Vector4>();
    public Vector4 Up { get; set; } = new(0, 1, 0, 0);
    public Vector4 Forward { get; set; } = new(0, 0, 1, 0);

    public bool IsEmpty => Samples.Length == 0;

    public RootMotion Clone() => new() { Samples = (Vector4[])Samples.Clone(), Up = Up, Forward = Forward };

    /// <summary>Sample at a (fractional) frame; clamps outside the range.</summary>
    public Vector4 SampleAt(float frame)
    {
        if (Samples.Length == 0) return Vector4.Zero;
        if (frame <= 0) return Samples[0];
        if (frame >= Samples.Length - 1) return Samples[^1];
        int i = (int)frame;
        float a = frame - i;
        var s0 = Samples[i];
        var s1 = Samples[i + 1];
        // Yaw: interpolate along the shortest arc in case a file stores it wrapped at ±π.
        float dy = s1.W - s0.W;
        if (dy > MathF.PI) dy -= 2 * MathF.PI;
        else if (dy < -MathF.PI) dy += 2 * MathF.PI;
        var v = Vector4.Lerp(s0, s1, a);
        v.W = s0.W + dy * a;
        return v;
    }
}

/// <summary>
/// An animation decoded to full poses: Frames[frame][bone] are parent-local transforms for
/// every bone of <see cref="Skeleton"/> (bones without a track hold the reference pose).
/// </summary>
public sealed class AnimationClip
{
    public string Name { get; set; }
    public Skeleton Skeleton { get; set; }
    public float FrameDuration { get; set; } = 1f / 30f;
    public BoneTransform[][] Frames { get; set; }
    public RootMotion RootMotion { get; set; } = new();

    /// <summary>Bones that had a track in the source file (others were filled from the reference pose).</summary>
    public bool[] AnimatedBones { get; set; }

    public int FrameCount => Frames.Length;
    public float Duration => Math.Max(0, FrameCount - 1) * FrameDuration;
    public float FramesPerSecond => 1f / FrameDuration;

    /// <summary>Loads a Havok 2016 animation and expands its tracks onto <paramref name="skeleton"/>.</summary>
    public static AnimationClip Load(string path, Skeleton skeleton, string compendiumPath = null)
    {
        var bytes = File.ReadAllBytes(path);
        if (Packfile.IsPackfile(bytes))
        {
            var pc = Packfile.Read(bytes).ReadAnimation(skeleton);
            pc.Name = Path.GetFileNameWithoutExtension(path);
            return pc;
        }
        var compendium = string.IsNullOrEmpty(compendiumPath) ? null : File.ReadAllBytes(compendiumPath);
        var root = HkFile.Load(bytes, compendium);
        var clip = FromRoot(root, skeleton);
        clip.Name = Path.GetFileNameWithoutExtension(path);
        return clip;
    }

    public static AnimationClip FromRoot(IHkObject root, Skeleton skeleton)
    {
        Normalize.ToVanillaLayout(root);
        var (anim, binding) = HkFile.FindAnimations(root).First();
        var spline = new SplineAnimation(anim);
        var tracks = spline.DecodeTracks();
        var trackToBone = HkFile.TrackToBone(binding, spline.Layout.NumTransformTracks, skeleton);

        float frameDuration = HkAccess.Float(anim.Field("frameDuration"));
        if (frameDuration <= 0)
        {
            float duration = HkAccess.Float(anim.Field("duration"));
            frameDuration = spline.Layout.NumFrames > 1 ? duration / (spline.Layout.NumFrames - 1) : 1f / 30f;
        }

        int numFrames = spline.Layout.NumFrames;
        var frames = new BoneTransform[numFrames][];
        var animated = new bool[skeleton.BoneCount];
        foreach (var b in trackToBone) if (b >= 0) animated[b] = true;
        for (int f = 0; f < numFrames; f++)
        {
            var pose = (BoneTransform[])skeleton.ReferencePose.Clone();
            for (int t = 0; t < tracks.Length; t++)
            {
                int bone = trackToBone[t];
                if (bone >= 0) pose[bone] = tracks[t][f];
            }
            frames[f] = pose;
        }

        return new AnimationClip
        {
            Skeleton = skeleton,
            FrameDuration = frameDuration,
            Frames = frames,
            AnimatedBones = animated,
            RootMotion = ReadRootMotion(anim),
        };
    }

    private static RootMotion ReadRootMotion(HkClass anim)
    {
        if (HkAccess.Deref(anim.Field("extractedMotion")) is not HkClass motion ||
            !HkAccess.IsOfType(motion.Type, "hkaDefaultAnimatedReferenceFrame"))
            return new RootMotion();

        static Vector4 V(IHkObject o)
        {
            var f = HkAccess.Floats(o);
            return new Vector4(f[0], f[1], f[2], f.Length > 3 ? f[3] : 0);
        }
        return new RootMotion
        {
            Up = V(motion.Field("up")),
            Forward = V(motion.Field("forward")),
            Samples = HkAccess.Items(motion.Field("referenceFrameSamples")).Select(V).ToArray(),
        };
    }

    /// <summary>Pose at a fractional frame (linear / slerp between neighbouring frames).</summary>
    public BoneTransform[] SamplePose(float frame)
    {
        if (FrameCount == 0) return (BoneTransform[])Skeleton.ReferencePose.Clone();
        frame = Math.Clamp(frame, 0, FrameCount - 1);
        int i = (int)frame;
        float a = frame - i;
        if (a <= 1e-5f || i >= FrameCount - 1) return (BoneTransform[])Frames[i].Clone();
        return Pose.Lerp(Frames[i], Frames[i + 1], a);
    }

    /// <summary>Root motion at a fractional frame, mapped onto the root-motion sample grid.</summary>
    public Vector4 SampleRootMotion(float frame)
    {
        if (RootMotion.IsEmpty) return Vector4.Zero;
        if (FrameCount <= 1) return RootMotion.Samples[0];
        float s = frame / (FrameCount - 1) * (RootMotion.Samples.Length - 1);
        return RootMotion.SampleAt(s);
    }
}

public static class Pose
{
    public static BoneTransform Lerp(BoneTransform a, BoneTransform b, float t) => new()
    {
        Translation = Vector3.Lerp(a.Translation, b.Translation, t),
        Rotation = Quaternion.Slerp(a.Rotation, b.Rotation, t),
        Scale = Vector3.Lerp(a.Scale, b.Scale, t),
    };

    public static BoneTransform[] Lerp(BoneTransform[] a, BoneTransform[] b, float t)
    {
        var r = new BoneTransform[a.Length];
        for (int i = 0; i < a.Length; i++) r[i] = Lerp(a[i], b[i], t);
        return r;
    }
}
