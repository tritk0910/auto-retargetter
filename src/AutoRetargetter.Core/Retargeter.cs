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

    /// <summary>Weapon bone for <see cref="WeaponScale"/> and <see cref="LeftHandGrip"/> (the katana by default).</summary>
    public string WeaponBone { get; set; } = WeaponFit.DefaultWeaponBone;

    /// <summary>Scale multiplied onto the weapon bone (and so its mesh and child bones) when visible. 1 = unchanged.</summary>
    public float WeaponScale { get; set; } = 1;

    /// <summary>
    /// Draw / sheathe follows the source: the target's weapon bone gets the source weapon bone's visibility (scale),
    /// and the target's sheathed-weapon bones (<see cref="WeaponFit.StorageBones"/>) the source's sheathed weapon
    /// (or the opposite of the weapon when the source has none). Off = visibility from the base animation.
    /// </summary>
    public bool WeaponVisibilityFromSource { get; set; }

    /// <summary>Put the left hand on the weapon handle (IK) where the source holds it with both hands.</summary>
    public bool LeftHandGrip { get; set; }

    /// <summary>Weapon mesh lengths (pommel to tip, m) of the source and target, when known. They scale where the left hand goes on the handle.</summary>
    public float? SourceWeaponLength { get; set; }
    public float? TargetWeaponLength { get; set; }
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

        // Bone lengths for TranslationMode.Target come from the base animation's first frame when there is one:
        // weapon bones (R_Katana…) have a meaningless reference-pose offset, the grip offset only exists in animations.
        var bindPose = BasePose(scaleClip, BasePoseMode.FirstFrame, 0) ?? target.ReferencePose;
        int weaponBone = string.IsNullOrEmpty(options.WeaponBone) ? -1 : target.IndexOf(options.WeaponBone);
        int srcWeapon = weaponBone >= 0 && options.WeaponVisibilityFromSource ? srcSkel.IndexOf(options.WeaponBone) : -1;
        int[] srcStorage = srcWeapon >= 0 ? WeaponFit.StorageBones(srcSkel, options.WeaponBone) : Array.Empty<int>();
        int[] dstStorage = srcWeapon >= 0 ? WeaponFit.StorageBones(target, options.WeaponBone) : Array.Empty<int>();
        float weaponScale = options.WeaponScale > 0 ? options.WeaponScale : 1;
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
                        _ => bindPose[t].Translation,
                    };
                }

                var scale = scalePose[t].Scale;
                if (s >= 0 && mode != RotationMode.Base && options.CopyScale)
                {
                    bool hidden = IsHidden(scale) || IsHidden(src[s].Scale);
                    if (!(options.KeepHiddenBones && hidden)) scale = src[s].Scale;
                }
                if (t == weaponBone && options.WeaponScale > 0 && options.WeaponScale != 1 && !IsHidden(scale))
                    scale *= options.WeaponScale;
                dst[t] = new BoneTransform { Translation = pos, Rotation = rot, Scale = scale };
                dstWorld[t] = Quaternion.Normalize(parentWorld * rot);
            }
            if (srcWeapon >= 0)
            {
                // Visibility of the drawn and the sheathed weapon from the source (scale 1 = shown, 0.001 = hidden;
                // in-between values on blend frames are kept so it fades like the source).
                float drawn = Math.Clamp(MathF.Abs(src[srcWeapon].Scale.X), 0, 1);
                float sheathed = srcStorage.Length > 0 ? Math.Clamp(MathF.Abs(src[srcStorage[0]].Scale.X), 0, 1)
                    : Math.Clamp(1.001f - drawn, 0.001f, 1);
                dst[weaponBone].Scale = new Vector3(drawn * weaponScale);
                foreach (int b in dstStorage) dst[b].Scale = new Vector3(sheathed * weaponScale);
            }
            frames[f] = dst;
        }

        if (options.LeftHandGrip && !string.IsNullOrEmpty(options.WeaponBone))
        {
            // Where the left hand goes on the handle scales with the weapon: by the measured lengths when known, else by body size.
            float handle = options.SourceWeaponLength > 0 && options.TargetWeaponLength > 0
                ? options.TargetWeaponLength.Value * options.WeaponScale / options.SourceWeaponLength.Value
                : heightScale;
            WeaponFit.ApplyLeftHandGrip(source, frames, target, options.WeaponBone, handle, heightScale, options.SourceWeaponLength ?? 0);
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
