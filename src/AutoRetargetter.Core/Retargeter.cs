using System.Numerics;

namespace AutoRetargetter.Core;

/// <summary>How the base animation of the target character feeds bones that aren't retargeted.</summary>
public enum BasePoseMode
{
    /// <summary>Hold the base animation's first frame for the whole clip.</summary>
    FirstFrame,
    /// <summary>Play the base animation alongside (same time, clamped at its end).</summary>
    FollowTime,
    /// <summary>Play the base animation alongside and loop it.</summary>
    Loop,
    /// <summary>Ignore the base animation; use the target's reference pose.</summary>
    ReferencePose,
}

public sealed class RetargetOptions
{
    /// <summary>
    /// Scale for <see cref="TranslationMode.SourceScaled"/> bones. Null = automatic
    /// (target hip height / source hip height).
    /// </summary>
    public float? HeightScale { get; set; }

    /// <summary>Animation of the target character providing un-retargeted bones (weapons, wires, storage…).</summary>
    public AnimationClip BaseAnimation { get; set; }

    public BasePoseMode BaseMode { get; set; } = BasePoseMode.FirstFrame;

    /// <summary>
    /// Copy source bone scale. Off (default): scale comes from the target's base animation, which is
    /// how FromSoftware hides weapons/props (scale 0.001 / 0.0001 on e.g. L_Yari, Katana_Storage).
    /// </summary>
    public bool CopyScale { get; set; }

    /// <summary>
    /// Bones hidden in the base animation (scale below <see cref="HiddenScale"/>) keep the base
    /// animation's scale even when mapped and <see cref="CopyScale"/> is on; likewise a hidden
    /// source bone never hides a target bone that is visible in the base animation.
    /// </summary>
    public bool KeepHiddenBones { get; set; } = true;

    public const float HiddenScale = 0.01f;
}

public static class Retargeter
{
    /// <summary>Hip height ratio target/source (model-space height of the first "Pelvis"-like bone).</summary>
    public static float AutoHeightScale(Skeleton source, Skeleton target)
    {
        float H(Skeleton s)
        {
            int i = FindHip(s);
            if (i < 0) return 0;
            var (_, pos) = s.ToModelSpaceRT(s.ReferencePose);
            return MathF.Abs(pos[i].Y);
        }
        float hs = H(source), ht = H(target);
        return hs > 1e-3f && ht > 1e-3f ? ht / hs : 1f;
    }

    private static int FindHip(Skeleton s)
    {
        foreach (var name in new[] { "Pelvis", "Hips", "Hip", "Root" })
        {
            int i = Array.FindIndex(s.BoneNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return i;
        }
        return -1;
    }

    public static AnimationClip Retarget(AnimationClip source, Skeleton target, BoneMap map, RetargetOptions options = null)
    {
        options ??= new RetargetOptions();
        var srcSkel = source.Skeleton;
        int[] srcIndex = map.Resolve(srcSkel, target);
        var entries = target.BoneNames.Select(n => map[n] ?? new BoneMapEntry { TargetBone = n, Rotation = RotationMode.Base }).ToArray();
        float heightScale = options.HeightScale ?? AutoHeightScale(srcSkel, target);

        var (srcRefWorld, _) = srcSkel.ToModelSpaceRT(srcSkel.ReferencePose);
        var (dstRefWorld, _) = target.ToModelSpaceRT(target.ReferencePose);
        var basePoses = options.BaseMode == BasePoseMode.ReferencePose ? null : options.BaseAnimation;
        var scaleClip = options.BaseAnimation != null && options.BaseAnimation.Skeleton.BoneCount == target.BoneCount ? options.BaseAnimation : null;
        if (basePoses != null && basePoses.Skeleton.BoneCount != target.BoneCount)
            throw new InvalidOperationException("The base animation was loaded with a different skeleton than the target.");

        var frames = new BoneTransform[source.FrameCount][];
        var dstWorld = new Quaternion[target.BoneCount];
        for (int f = 0; f < source.FrameCount; f++)
        {
            var src = source.Frames[f];
            var (srcWorld, _) = srcSkel.ToModelSpaceRT(src);
            var basePose = BasePose(basePoses, options.BaseMode, f * source.FrameDuration) ?? target.ReferencePose;
            // Visibility (scale) always follows the base animation, even when the pose comes from the reference pose.
            var scalePose = basePoses != null ? basePose
                : BasePose(scaleClip, BasePoseMode.FirstFrame, 0) ?? target.ReferencePose;
            var dst = new BoneTransform[target.BoneCount];

            for (int t = 0; t < target.BoneCount; t++)
            {
                int s = srcIndex[t];
                var e = entries[t];
                int parent = target.ParentIndices[t];
                Quaternion parentWorld = parent >= 0 ? dstWorld[parent] : Quaternion.Identity;
                var refT = target.ReferencePose[t];

                Quaternion rot;
                var mode = s < 0 ? RotationMode.Base : e.Rotation;
                switch (mode)
                {
                    case RotationMode.Local:
                        rot = src[s].Rotation;
                        break;
                    case RotationMode.World:
                        rot = Quaternion.Inverse(parentWorld) * srcWorld[s];
                        break;
                    case RotationMode.WorldDelta:
                        var delta = srcWorld[s] * Quaternion.Inverse(srcRefWorld[s]);
                        rot = Quaternion.Inverse(parentWorld) * (delta * dstRefWorld[t]);
                        break;
                    default:
                        rot = basePose[t].Rotation;
                        break;
                }
                rot = Quaternion.Normalize(rot);

                Vector3 pos;
                if (s < 0 || mode == RotationMode.Base)
                {
                    pos = basePose[t].Translation;
                }
                else
                {
                    pos = e.Translation switch
                    {
                        TranslationMode.Source => src[s].Translation,
                        TranslationMode.SourceScaled => src[s].Translation * heightScale,
                        TranslationMode.SourceDelta => refT.Translation + (src[s].Translation - srcSkel.ReferencePose[s].Translation) * heightScale,
                        _ => refT.Translation,
                    };
                }

                var scale = scalePose[t].Scale;
                if (s >= 0 && mode != RotationMode.Base && options.CopyScale)
                {
                    bool hidden = IsHidden(scale) || IsHidden(src[s].Scale);
                    if (!(options.KeepHiddenBones && hidden)) scale = src[s].Scale;
                }
                dst[t] = new BoneTransform { Translation = pos, Rotation = rot, Scale = scale };
                dstWorld[t] = Quaternion.Normalize(parentWorld * rot);
            }
            frames[f] = dst;
        }

        return new AnimationClip
        {
            Name = source.Name,
            Skeleton = target,
            FrameDuration = source.FrameDuration,
            Frames = frames,
            AnimatedBones = Enumerable.Range(0, target.BoneCount).Select(_ => true).ToArray(),
            RootMotion = source.RootMotion.Clone(),
        };
    }

    public static bool IsHidden(Vector3 scale) =>
        MathF.Abs(scale.X) < RetargetOptions.HiddenScale || MathF.Abs(scale.Y) < RetargetOptions.HiddenScale || MathF.Abs(scale.Z) < RetargetOptions.HiddenScale;

    /// <summary>Names of the bones hidden (near-zero scale) in any frame of a clip, e.g. sheathed/stored weapons.</summary>
    public static List<string> HiddenBones(AnimationClip clip) =>
        Enumerable.Range(0, clip.Skeleton.BoneCount)
            .Where(b => clip.Frames.Any(f => IsHidden(f[b].Scale)))
            .Select(b => clip.Skeleton.BoneNames[b]).ToList();

    private static BoneTransform[] BasePose(AnimationClip baseClip, BasePoseMode mode, float time)
    {
        if (baseClip == null || baseClip.FrameCount == 0) return null;
        switch (mode)
        {
            case BasePoseMode.FirstFrame:
                return baseClip.Frames[0];
            case BasePoseMode.Loop:
                float len = baseClip.Duration;
                float tl = len > 0 ? time % len : 0;
                return baseClip.SamplePose(tl / baseClip.FrameDuration);
            case BasePoseMode.FollowTime:
                return baseClip.SamplePose(time / baseClip.FrameDuration);
            default:
                return null;
        }
    }
}
