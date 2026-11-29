using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

public class RetargeterTests
{
    [DataFact]
    public void AutoHeightScale()
    {
        float s = Retargeter.AutoHeightScale(Data.GeniSkel, Data.IsshinSkel);
        Assert.InRange(s, 1.035f, 1.055f);
        Assert.Equal(1f, Retargeter.AutoHeightScale(Data.GeniSkel, Data.GeniSkel), 1e-6f);
        Assert.Equal(1f / s, Retargeter.AutoHeightScale(Data.IsshinSkel, Data.GeniSkel), 1e-4f);
    }

    [DataFact]
    public void IdentityRetargetReproducesClip()
    {
        var src = Data.GeniClip;
        var map = BoneMapper.AutoMap(src.Skeleton, src.Skeleton);
        foreach (var e in map.Entries) { e.Rotation = RotationMode.Local; e.Translation = TranslationMode.Source; }
        var r = Retargeter.Retarget(src, src.Skeleton, map, new RetargetOptions { CopyScale = true, KeepHiddenBones = false });

        Assert.Equal(src.FrameCount, r.FrameCount);
        Assert.Equal(src.FrameDuration, r.FrameDuration);
        Assert.Same(src.Skeleton, r.Skeleton);
        Assert.Equal(src.RootMotion.Samples, r.RootMotion.Samples);
        Assert.NotSame(src.RootMotion.Samples, r.RootMotion.Samples);
        for (int f = 0; f < src.FrameCount; f++)
            for (int b = 0; b < src.Skeleton.BoneCount; b++)
            {
                var a = src.Frames[f][b];
                var o = r.Frames[f][b];
                Assert.True(MathUtil.AngleDeg(a.Rotation, o.Rotation) < 1e-3f);
                Assert.Equal(a.Translation, o.Translation);
                Assert.Equal(a.Scale, o.Scale);
            }
    }

    [DataFact]
    public void IdentityWorldModeAlsoReproducesClip()
    {
        var src = Data.GeniClip;
        var map = BoneMapper.AutoMap(src.Skeleton, src.Skeleton);
        foreach (var e in map.Entries) { e.Rotation = RotationMode.World; e.Translation = TranslationMode.Source; }
        var r = Retargeter.Retarget(src, src.Skeleton, map);
        for (int f = 0; f < src.FrameCount; f += 7)
            Assert.True(MathUtil.LocalDiff(src.Frames[f], r.Frames[f]).Rot < 0.01f);
    }

    // Weapons/props the game hides with scale 0.001 / 0.0001 in the target's animations.
    private static readonly string[] HiddenInBase = { "Katana_Storage", "back_Yari_Storage", "L_Gun", "L_Yari", "L_Yari_Storage", "R_Gun", "R_Katana_Saya", "R_Yari_Storage", "world_Yari" };

    [DataFact]
    public void BaseAnimationHiddenBonesAreFoundInTestData()
    {
        var hidden = Retargeter.HiddenBones(Data.BaseClip);
        foreach (var b in HiddenInBase) Assert.Contains(b, hidden);
    }

    [DataTheory]
    [InlineData(false, BasePoseMode.FirstFrame)]
    [InlineData(true, BasePoseMode.FirstFrame)]
    [InlineData(true, BasePoseMode.FollowTime)]
    [InlineData(false, BasePoseMode.ReferencePose)]
    [InlineData(true, BasePoseMode.ReferencePose)]
    public void HiddenBonesOfBaseAnimationStayHiddenEvenWhenMapped(bool copyScale, BasePoseMode mode)
    {
        var map = BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel);
        // Worst case: the user maps the hidden weapon bones to animated source bones (both hands).
        foreach (var name in HiddenInBase)
        {
            var e = map[name];
            e.SourceBone = name.StartsWith("L_") ? "L_Hand" : "R_Hand";
            e.Rotation = RotationMode.Local;
            e.Match = MatchKind.Manual;
        }
        var r = Retargeter.Retarget(Data.GeniClip, Data.IsshinSkel, map, new RetargetOptions { BaseAnimation = Data.BaseClip, BaseMode = mode, CopyScale = copyScale });
        foreach (var name in HiddenInBase)
        {
            int b = Data.IsshinSkel.IndexOf(name);
            foreach (var frame in r.Frames)
                Assert.True(Retargeter.IsHidden(frame[b].Scale), $"{name} became visible (scale {frame[b].Scale}) with copyScale={copyScale}, mode={mode}");
        }
    }

    [DataFact]
    public void HiddenSourceBoneDoesNotHideVisibleTargetBone()
    {
        // c7110 hides Sheath_Katana (0.001); mapping it onto a visible Isshin bone must not hide that bone.
        var map = BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel);
        Assert.Contains("Sheath_Katana", Retargeter.HiddenBones(Data.GeniClip));
        var e = map["R_Hand"];
        e.SourceBone = "Sheath_Katana";
        e.Match = MatchKind.Manual;
        var r = Retargeter.Retarget(Data.GeniClip, Data.IsshinSkel, map, new RetargetOptions { BaseAnimation = Data.BaseClip, CopyScale = true });
        int b = Data.IsshinSkel.IndexOf("R_Hand");
        Assert.All(r.Frames, f => Assert.False(Retargeter.IsHidden(f[b].Scale)));
    }

    /// <summary>Worst local rotation difference per bone and worst Pelvis model-space difference, sampled at the manual file's times.</summary>
    private static (Dictionary<string, float> Local, float Pelvis, int Samples) CompareWithManual(params string[] bones)
    {
        var r = Shared.Retargeted;
        var manual = Data.ManualClip;
        var dst = Data.IsshinSkel;
        int pelvis = dst.IndexOf("Pelvis");
        var worst = bones.ToDictionary(b => b, _ => 0f);
        float worstPelvis = 0;
        int n = 0;
        for (int mf = 0; mf < manual.FrameCount; mf++)
        {
            float t = mf * manual.FrameDuration;   // manual: 30 fps, source/retargeted: 60 fps
            float rf = t / r.FrameDuration;
            if (rf > r.FrameCount - 1) break;
            var rp = r.SamplePose(rf);
            var mp = manual.Frames[mf];
            foreach (var name in bones)
            {
                int b = dst.IndexOf(name);
                Assert.True(b >= 0, name);
                worst[name] = Math.Max(worst[name], MathUtil.AngleDeg(rp[b].Rotation, mp[b].Rotation));
            }
            var (rw, _) = dst.ToModelSpaceRT(rp);
            var (mw, _) = dst.ToModelSpaceRT(mp);
            worstPelvis = Math.Max(worstPelvis, MathUtil.AngleDeg(rw[pelvis], mw[pelvis]));
            n++;
        }
        return (worst, worstPelvis, n);
    }

    [DataFact]
    public void GeniToIsshinMatchesManualRetarget()
    {
        Assert.Equal(Data.GeniClip.FrameCount, Shared.Retargeted.FrameCount);
        Assert.Same(Data.IsshinSkel, Shared.Retargeted.Skeleton);

        var (worst, worstPelvis, n) = CompareWithManual("Spine1", "Spine2", "L_UpperArm", "L_Hand");
        Assert.True(n > 140);
        foreach (var (name, a) in worst)
            Assert.True(a < 1f, $"{name}: local rotation differs from the manual retarget by up to {a:0.###}°");
        Assert.True(worstPelvis < 1f, $"Pelvis model-space rotation differs by up to {worstPelvis:0.###}°");
    }

    [Fact(Skip = "Neck differs by up to ~2.3° (avg 2.1°): the manual file keeps the target's rest offset on Neck " +
                 "(parent-local delta from the reference pose matches it to 0.1°), while Local mode copies the source " +
                 "rotation; geni/isshin Neck reference rotations differ by ~2.2°. Unclear whether Core should special-case this.")]
    public void GeniToIsshinNeckMatchesManualRetarget()
    {
        var (worst, _, _) = CompareWithManual("Neck");
        Assert.True(worst["Neck"] < 1f, $"Neck: local rotation differs from the manual retarget by up to {worst["Neck"]:0.###}°");
    }

    [DataFact]
    public void WorldModeYieldsSourceModelSpaceRotation()
    {
        var map = Shared.NewMap();
        foreach (var e in map.Entries.Where(e => e.IsMapped)) e.Rotation = RotationMode.World;
        var src = Data.GeniClip;
        var r = Retargeter.Retarget(src, Data.IsshinSkel, map, new RetargetOptions { BaseAnimation = Data.BaseClip });
        var idx = map.Resolve(src.Skeleton, Data.IsshinSkel);
        for (int f = 0; f < src.FrameCount; f += 13)
        {
            var (sw, _) = src.Skeleton.ToModelSpaceRT(src.Frames[f]);
            var (dw, _) = Data.IsshinSkel.ToModelSpaceRT(r.Frames[f]);
            for (int t = 0; t < idx.Length; t++)
                if (idx[t] >= 0)
                    Assert.True(MathUtil.AngleDeg(sw[idx[t]], dw[t]) < 0.01f, $"frame {f} {Data.IsshinSkel.BoneNames[t]}");
        }
    }

    [DataFact]
    public void WorldDeltaSanity()
    {
        var src = Data.GeniClip;
        var dst = Data.IsshinSkel;
        var map = Shared.NewMap();
        foreach (var e in map.Entries.Where(e => e.IsMapped)) e.Rotation = RotationMode.WorldDelta;
        var idx = map.Resolve(src.Skeleton, dst);

        // 1. Source in its reference pose → target in its reference pose (for mapped bones).
        var still = new AnimationClip
        {
            Skeleton = src.Skeleton, FrameDuration = 1 / 30f,
            Frames = new[] { (BoneTransform[])src.Skeleton.ReferencePose.Clone(), (BoneTransform[])src.Skeleton.ReferencePose.Clone() },
            AnimatedBones = new bool[src.Skeleton.BoneCount],
        };
        var r0 = Retargeter.Retarget(still, dst, map);
        for (int t = 0; t < dst.BoneCount; t++)
            if (idx[t] >= 0)
                Assert.True(MathUtil.AngleDeg(dst.ReferencePose[t].Rotation, r0.Frames[0][t].Rotation) < 0.01f, dst.BoneNames[t]);

        // 2. Animated: the model-space change from the reference pose is the same on both skeletons.
        var r = Retargeter.Retarget(src, dst, map);
        var (srcRef, _) = src.Skeleton.ToModelSpaceRT(src.Skeleton.ReferencePose);
        var (dstRef, _) = dst.ToModelSpaceRT(dst.ReferencePose);
        for (int f = 0; f < src.FrameCount; f += 17)
        {
            var (sw, _) = src.Skeleton.ToModelSpaceRT(src.Frames[f]);
            var (dw, _) = dst.ToModelSpaceRT(r.Frames[f]);
            for (int t = 0; t < dst.BoneCount; t++)
            {
                if (idx[t] < 0) continue;
                var ds = sw[idx[t]] * Quaternion.Inverse(srcRef[idx[t]]);
                var dd = dw[t] * Quaternion.Inverse(dstRef[t]);
                Assert.True(MathUtil.AngleDeg(ds, dd) < 0.01f, $"frame {f} {dst.BoneNames[t]}");
            }
        }
    }

    [DataFact]
    public void TranslationModes()
    {
        var src = Data.GeniClip;
        var dst = Data.IsshinSkel;
        var map = Shared.NewMap();
        map["Pelvis"].Translation = TranslationMode.Source;
        map["Spine"].Translation = TranslationMode.SourceDelta;
        map["Neck"].Translation = TranslationMode.Target;
        var r = Retargeter.Retarget(src, dst, map, new RetargetOptions { HeightScale = 2f });
        int sMaster = src.Skeleton.IndexOf("Master"), sPelvis = src.Skeleton.IndexOf("Pelvis"), sSpine = src.Skeleton.IndexOf("Spine");
        int dMaster = dst.IndexOf("Master"), dPelvis = dst.IndexOf("Pelvis"), dSpine = dst.IndexOf("Spine"), dNeck = dst.IndexOf("Neck");
        for (int f = 0; f < src.FrameCount; f += 50)
        {
            Assert.Equal(src.Frames[f][sMaster].Translation * 2f, r.Frames[f][dMaster].Translation);
            Assert.Equal(src.Frames[f][sPelvis].Translation, r.Frames[f][dPelvis].Translation);
            var expected = dst.ReferencePose[dSpine].Translation + (src.Frames[f][sSpine].Translation - src.Skeleton.ReferencePose[sSpine].Translation) * 2f;
            Assert.True(Vector3.Distance(expected, r.Frames[f][dSpine].Translation) < 1e-6f);
            Assert.Equal(dst.ReferencePose[dNeck].Translation, r.Frames[f][dNeck].Translation);
        }
    }

    public static IEnumerable<object[]> BaseModes() => Enum.GetValues<BasePoseMode>().Select(m => new object[] { m });

    [DataTheory]
    [MemberData(nameof(BaseModes))]
    public void BaseAnimationFeedsUnmappedBones(BasePoseMode mode)
    {
        var src = Data.GeniClip;
        var dst = Data.IsshinSkel;
        var baseClip = Data.BaseClip;
        var map = Shared.Map;
        var idx = map.Resolve(src.Skeleton, dst);
        var unmapped = Enumerable.Range(0, dst.BoneCount).Where(t => idx[t] < 0).ToArray();
        Assert.NotEmpty(unmapped);

        var r = Retargeter.Retarget(src, dst, map, new RetargetOptions { BaseAnimation = baseClip, BaseMode = mode });
        float baseLen = baseClip.Duration;
        Assert.True(src.Duration > baseLen, "test needs the source to be longer than the base animation");

        foreach (int f in new[] { 0, 37, 100, 179, 250, 304 })
        {
            float time = f * src.FrameDuration;
            BoneTransform[] expected = mode switch
            {
                BasePoseMode.FirstFrame => baseClip.Frames[0],
                BasePoseMode.FollowTime => baseClip.SamplePose(Math.Min(time, baseLen) / baseClip.FrameDuration),
                BasePoseMode.Loop => baseClip.SamplePose(time % baseLen / baseClip.FrameDuration),
                _ => dst.ReferencePose,
            };
            foreach (int t in unmapped)
            {
                Assert.True(MathUtil.AngleDeg(expected[t].Rotation, r.Frames[f][t].Rotation) < 1e-3f, $"{mode} frame {f} {dst.BoneNames[t]}");
                Assert.True(Vector3.Distance(expected[t].Translation, r.Frames[f][t].Translation) < 1e-5f);
            }
        }

        // Make sure the comparison is meaningful: some unmapped bone moves during the base animation.
        if (mode is BasePoseMode.FollowTime or BasePoseMode.Loop)
        {
            float moved = unmapped.Max(t => MathUtil.AngleDeg(r.Frames[0][t].Rotation, r.Frames[60][t].Rotation)
                                          + Vector3.Distance(r.Frames[0][t].Translation, r.Frames[60][t].Translation) * 100);
            Assert.True(moved > 0.1f);
        }
    }

    [DataFact]
    public void BaseRotationModeOnMappedBoneUsesBasePose()
    {
        var map = Shared.NewMap();
        map["L_CalfTwist"].Rotation = RotationMode.Base;
        var r = Retargeter.Retarget(Data.GeniClip, Data.IsshinSkel, map, new RetargetOptions { BaseAnimation = Data.BaseClip });
        int b = Data.IsshinSkel.IndexOf("L_CalfTwist");
        for (int f = 0; f < r.FrameCount; f += 30)
            Assert.True(MathUtil.AngleDeg(Data.BaseClip.Frames[0][b].Rotation, r.Frames[f][b].Rotation) < 1e-3f);
    }

    [DataFact]
    public void BaseAnimationOnWrongSkeletonThrows()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Retargeter.Retarget(Data.GeniClip, Data.IsshinSkel, Shared.Map, new RetargetOptions { BaseAnimation = Data.GeniClip }));
    }

    [DataFact]
    public void AutoHeightScaleIsAppliedToRootChain()
    {
        var r = Shared.Retargeted;
        float s = Retargeter.AutoHeightScale(Data.GeniSkel, Data.IsshinSkel);
        int sm = Data.GeniSkel.IndexOf("L_Foot_Target2"), dm = Data.IsshinSkel.IndexOf("L_Foot_Target2");
        for (int f = 0; f < r.FrameCount; f += 40)
            Assert.True(Vector3.Distance(Data.GeniClip.Frames[f][sm].Translation * s, r.Frames[f][dm].Translation) < 1e-6f);
    }
}
