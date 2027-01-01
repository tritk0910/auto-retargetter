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
    /// Loads a target animation by name for bones with their own base animation (<see cref="BoneMapEntry.BaseAnimation"/>).
    /// Null, or a null result, falls back to <see cref="BaseAnimation"/>.
    /// </summary>
    public Func<string, AnimationClip> ResolveBaseAnimation { get; set; }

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
        if (srcWeapon >= 0 && !IsAnimated(source, srcWeapon)) srcWeapon = -1;   // no track: keep the base animation's visibility
        int[] srcStorage = srcWeapon >= 0 ? WeaponFit.StorageBones(srcSkel, options.WeaponBone) : Array.Empty<int>();
        int[] dstStorage = srcWeapon >= 0 ? WeaponFit.StorageBones(target, options.WeaponBone) : Array.Empty<int>();
        float weaponScale = options.WeaponScale > 0 ? options.WeaponScale : 1;

        var (ownBase, baseSources) = OwnBases(entries, target, options, basePoses);
        var ownPoses = new BoneTransform[baseSources.Count][];

        var frames = new BoneTransform[source.FrameCount][];
        var dstWorld = new Quaternion[target.BoneCount];
        for (int f = 0; f < source.FrameCount; f++)
        {
            var src = source.Frames[f];
            var (srcWorld, srcPos) = srcSkel.ToModelSpaceRT(src);
            var basePose = BasePose(basePoses, options.BaseMode, f * source.FrameDuration) ?? target.ReferencePose;
            // Visibility (scale) always follows the base animation, even when the pose comes from the reference pose.
            var scalePose = basePoses != null ? basePose
                : BasePose(scaleClip, BasePoseMode.FirstFrame, 0) ?? target.ReferencePose;
            var dst = new BoneTransform[target.BoneCount];
            for (int k = 0; k < baseSources.Count; k++)
                ownPoses[k] = BasePose(baseSources[k].Clip, baseSources[k].Mode, f * source.FrameDuration, baseSources[k].Start) ?? target.ReferencePose;

            for (int t = 0; t < target.BoneCount; t++)
            {
                int s = srcIndex[t];
                // A bone the source animation has no track for (partial animations: Elden Ring / Nightreign layer
                // upper-body, gesture… animations over others) would only give the source's reference pose (T-pose
                // fingers, helpers): it comes from the base animation instead, like an unmapped bone.
                if (s >= 0 && !IsAnimated(source, s)) s = -1;
                var e = entries[t];
                int parent = target.ParentIndices[t];
                Quaternion parentWorld = parent >= 0 ? dstWorld[parent] : Quaternion.Identity;
                var refT = target.ReferencePose[t];
                var bonePose = ownBase[t] >= 0 ? ownPoses[ownBase[t]] : basePose;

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
                        rot = bonePose[t].Rotation;
                        break;
                }
                rot = Quaternion.Normalize(rot);

                Vector3 pos;
                if (s < 0 || mode == RotationMode.Base)
                {
                    pos = bonePose[t].Translation;
                }
                else
                {
                    pos = e.Translation switch
                    {
                        TranslationMode.Source => SourceLocal(t, s),
                        TranslationMode.SourceScaled => SourceLocal(t, s) * heightScale,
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
            ApplyBoneScales(dst, entries);
            frames[f] = dst;

            // The source bone's offset from the source bone the target parent is mapped to, in that bone's frame:
            // its own local translation when the parents correspond; across the hierarchy otherwise (Elden Ring
            // Master → RootPos → RootRotY → RootRotXZ mapped onto Sekiro Master → Root).
            Vector3 SourceLocal(int t, int s)
            {
                int tp = target.ParentIndices[t], sp = srcSkel.ParentIndices[s];
                int mapped = tp >= 0 ? srcIndex[tp] : -1;
                if (sp < 0 || mapped < 0 || mapped == sp) return src[s].Translation;
                return Vector3.Transform(srcPos[s] - srcPos[mapped], Quaternion.Inverse(srcWorld[mapped]));
            }
        }

        // The grip IK moves the left hand, forearm and upper arm: not when the user made one of them follow a base pose.
        bool armFollowsBase = false;
        for (int t = target.IndexOf("L_Hand"), k = 0; t >= 0 && k < 3; t = target.ParentIndices[t], k++)
            armFollowsBase |= srcIndex[t] < 0 || entries[t].Rotation == RotationMode.Base;
        if (options.LeftHandGrip && !armFollowsBase && !string.IsNullOrEmpty(options.WeaponBone))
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

    /// <summary>
    /// Bones with their own base animation / mode (<see cref="BoneMapEntry.BaseAnimation"/>, <see cref="BoneMapEntry.BaseMode"/>):
    /// index into one pose source per distinct (clip, mode), -1 = the project's base.
    /// </summary>
    private static (int[] Index, List<(AnimationClip Clip, BasePoseMode Mode, float Start)> Sources) OwnBases(
        BoneMapEntry[] entries, Skeleton target, RetargetOptions options, AnimationClip projectBase)
    {
        var index = new int[target.BoneCount];
        var sources = new List<(AnimationClip Clip, BasePoseMode Mode, float Start)>();
        for (int t = 0; t < target.BoneCount; t++)
        {
            index[t] = -1;
            var e = entries[t];
            // A bone with a frame range follows its own base only there (ApplyBaseRanges, on the whole sequence).
            if (!e.HasOwnBase || e.HasBaseRange) continue;
            var (clip, mode, start) = ResolveOwnBase(e, target, options);
            if (clip == projectBase && mode == options.BaseMode && start == 0) continue;   // same as the project's
            int k = sources.IndexOf((clip, mode, start));
            if (k < 0) { k = sources.Count; sources.Add((clip, mode, start)); }
            index[t] = k;
        }
        return (index, sources);
    }

    /// <summary>The bone's own base animation, mode and start frame (falling back to the project's).</summary>
    private static (AnimationClip Clip, BasePoseMode Mode, float Start) ResolveOwnBase(BoneMapEntry e, Skeleton target, RetargetOptions options)
    {
        var clip = options.BaseAnimation;
        if (!string.IsNullOrEmpty(e.BaseAnimation))
        {
            AnimationClip c = null;
            try { c = options.ResolveBaseAnimation?.Invoke(e.BaseAnimation); } catch { }
            if (c != null && c.Skeleton.BoneCount == target.BoneCount) clip = c;
        }
        // A bone given its own animation (or frame) plays it even when the project uses the reference pose.
        var mode = e.BaseMode ?? (options.BaseMode == BasePoseMode.ReferencePose && (!string.IsNullOrEmpty(e.BaseAnimation) || e.BaseFrame > 0)
            ? BasePoseMode.FirstFrame : options.BaseMode);
        if (clip == null || clip.Skeleton.BoneCount != target.BoneCount) mode = BasePoseMode.ReferencePose;
        float start = mode == BasePoseMode.ReferencePose ? 0 : Math.Max(0, e.BaseFrame ?? 0);
        return (clip, mode, start);
    }

    /// <summary>
    /// Weight (0..1) of the base pose at output frame <paramref name="f"/> for a bone with a frame range:
    /// 1 inside [From, To], easing to 0 over <see cref="BoneMapEntry.BaseBlend"/> frames outside.
    /// </summary>
    public static float BaseRangeWeight(BoneMapEntry e, int f, int frameCount)
    {
        int from = Math.Max(0, e.BaseFrom ?? 0), to = Math.Min(frameCount - 1, e.BaseTo ?? frameCount - 1);
        if (to < from) return 0;
        if (f >= from && f <= to) return 1;
        int blend = Math.Max(0, e.BaseBlend ?? 0);
        if (blend == 0) return 0;
        float x = 1 - (f < from ? from - f : f - to) / (float)(blend + 1);
        if (x <= 0) return 0;
        return x * x * (3 - 2 * x);
    }

    /// <summary>
    /// Bones with a frame range (<see cref="BoneMapEntry.BaseFrom"/>/<see cref="BoneMapEntry.BaseTo"/>) follow their
    /// base pose (own animation, mode and start frame) on those output frames, blended over BaseBlend frames, and
    /// keep the retargeted motion elsewhere. Runs on the finished clip so the frames are the sequence's timeline.
    /// </summary>
    public static AnimationClip ApplyBaseRanges(AnimationClip clip, BoneMap map, RetargetOptions options)
    {
        if (clip == null || map == null || clip.FrameCount == 0) return clip;
        var target = clip.Skeleton;
        var bones = Enumerable.Range(0, target.BoneCount).Where(t => map[target.BoneNames[t]]?.HasBaseRange == true).ToArray();
        if (bones.Length == 0) return clip;
        options ??= new RetargetOptions();
        var frames = clip.Frames.Select(f => (BoneTransform[])f.Clone()).ToArray();
        foreach (int t in bones)
        {
            var e = map[target.BoneNames[t]];
            var (baseClip, mode, start) = ResolveOwnBase(e, target, options);
            int from = Math.Max(0, e.BaseFrom ?? 0);
            for (int f = 0; f < frames.Length; f++)
            {
                float w = BaseRangeWeight(e, f, frames.Length);
                if (w <= 0) continue;
                // The base animation's own time starts at the range start (before it: its start frame).
                float time = Math.Max(0, f - from) * clip.FrameDuration;
                var pose = (BasePose(baseClip, mode, time, start) ?? target.ReferencePose)[t];
                var cur = frames[f][t];
                frames[f][t] = new BoneTransform
                {
                    Rotation = Quaternion.Normalize(Quaternion.Slerp(cur.Rotation, pose.Rotation, w)),
                    Translation = Vector3.Lerp(cur.Translation, pose.Translation, w),
                    Scale = cur.Scale,
                };
            }
        }
        var animated = clip.AnimatedBones == null ? null : (bool[])clip.AnimatedBones.Clone();
        if (animated != null) foreach (int t in bones) if (t < animated.Length) animated[t] = true;
        return new AnimationClip
        {
            Name = clip.Name, Skeleton = target, FrameDuration = clip.FrameDuration, Frames = frames,
            AnimatedBones = animated, RootMotion = clip.RootMotion.Clone(),
        };
    }

    /// <summary>Per-bone size multipliers (<see cref="BoneMapEntry.Scale"/>), on visible bones only.</summary>
    private static void ApplyBoneScales(BoneTransform[] pose, BoneMapEntry[] entries)
    {
        for (int t = 0; t < pose.Length; t++)
            if (entries[t].HasScale && !IsHidden(pose[t].Scale))
                pose[t].Scale *= entries[t].Scale.Value;
    }

    /// <summary>
    /// Same skeleton on both sides: the source animation unchanged, except bones set to <see cref="RotationMode.Base"/>
    /// in the map, which take rotation and translation from their base pose (own or the project's), and bone sizes
    /// (<see cref="BoneMapEntry.Scale"/>, the weapon scale).
    /// </summary>
    public static AnimationClip PassThrough(AnimationClip source, Skeleton target, BoneMap map, RetargetOptions options = null)
    {
        options ??= new RetargetOptions();
        var entries = target.BoneNames.Select(n => map?[n] ?? new BoneMapEntry { TargetBone = n }).ToArray();
        var baseBones = Enumerable.Range(0, target.BoneCount).Where(t => entries[t].Rotation == RotationMode.Base).ToArray();
        int weaponBone = string.IsNullOrEmpty(options.WeaponBone) ? -1 : target.IndexOf(options.WeaponBone);
        bool scaleWeapon = weaponBone >= 0 && options.WeaponScale > 0 && MathF.Abs(options.WeaponScale - 1) > 1e-6f;
        bool anyScale = scaleWeapon || entries.Any(e => e.HasScale);
        var clip = new AnimationClip
        {
            Name = source.Name, Skeleton = target, FrameDuration = source.FrameDuration,
            Frames = source.Frames, AnimatedBones = source.AnimatedBones, RootMotion = source.RootMotion.Clone(),
        };
        if (baseBones.Length == 0 && !anyScale || source.Skeleton.BoneCount != target.BoneCount) return clip;

        var basePoses = options.BaseMode == BasePoseMode.ReferencePose ? null : options.BaseAnimation;
        if (basePoses != null && basePoses.Skeleton.BoneCount != target.BoneCount) basePoses = null;
        var (ownBase, sources) = OwnBases(entries, target, options, basePoses);
        var own = new BoneTransform[sources.Count][];
        clip.Frames = new BoneTransform[source.FrameCount][];
        for (int f = 0; f < source.FrameCount; f++)
        {
            float time = f * source.FrameDuration;
            var basePose = BasePose(basePoses, options.BaseMode, time) ?? target.ReferencePose;
            for (int k = 0; k < sources.Count; k++) own[k] = BasePose(sources[k].Clip, sources[k].Mode, time, sources[k].Start) ?? target.ReferencePose;
            var dst = (BoneTransform[])source.Frames[f].Clone();
            foreach (int t in baseBones)
            {
                var pose = ownBase[t] >= 0 ? own[ownBase[t]] : basePose;
                dst[t] = new BoneTransform { Rotation = pose[t].Rotation, Translation = pose[t].Translation, Scale = dst[t].Scale };
            }
            if (scaleWeapon && !IsHidden(dst[weaponBone].Scale)) dst[weaponBone].Scale *= options.WeaponScale;
            ApplyBoneScales(dst, entries);
            clip.Frames[f] = dst;
        }
        if (clip.AnimatedBones != null)
        {
            clip.AnimatedBones = (bool[])clip.AnimatedBones.Clone();
            foreach (int t in baseBones) if (t < clip.AnimatedBones.Length) clip.AnimatedBones[t] = true;
        }
        return clip;
    }

    /// <summary>True when the clip has a track for the bone (clips without track info animate every bone).</summary>
    public static bool IsAnimated(AnimationClip clip, int bone) =>
        clip.AnimatedBones == null || bone >= clip.AnimatedBones.Length || clip.AnimatedBones[bone];

    public static bool IsHidden(Vector3 scale) =>
        MathF.Abs(scale.X) < RetargetOptions.HiddenScale || MathF.Abs(scale.Y) < RetargetOptions.HiddenScale || MathF.Abs(scale.Z) < RetargetOptions.HiddenScale;

    /// <summary>Names of the bones hidden (near-zero scale) in any frame of a clip, e.g. sheathed/stored weapons.</summary>
    public static List<string> HiddenBones(AnimationClip clip) =>
        Enumerable.Range(0, clip.Skeleton.BoneCount)
            .Where(b => clip.Frames.Any(f => IsHidden(f[b].Scale)))
            .Select(b => clip.Skeleton.BoneNames[b]).ToList();

    /// <param name="start">Frame of the base animation the bone starts at (held for FirstFrame).</param>
    private static BoneTransform[] BasePose(AnimationClip baseClip, BasePoseMode mode, float time, float start = 0)
    {
        if (baseClip == null || baseClip.FrameCount == 0) return null;
        switch (mode)
        {
            case BasePoseMode.FirstFrame:
                return start > 0 ? baseClip.SamplePose(start) : baseClip.Frames[0];
            case BasePoseMode.Loop:
                float len = baseClip.Duration;
                float t0 = start * baseClip.FrameDuration + time;
                float tl = len > 0 ? (t0 % len + len) % len : 0;
                return baseClip.SamplePose(tl / baseClip.FrameDuration);
            case BasePoseMode.FollowTime:
                return baseClip.SamplePose(start + time / baseClip.FrameDuration);
            default:
                return null;
        }
    }
}
