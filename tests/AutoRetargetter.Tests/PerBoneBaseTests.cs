using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

/// <summary>Bones that take their pose from their own base animation (Bone Mapping → Base pose).</summary>
public class PerBoneBaseTests
{
    private static RetargetProject Project()
    {
        OodleLocator.EnsureLoaded(Data.GameChr);
        var p = new RetargetProject();
        p.LoadSource(Data.IsshinAnibnd);
        p.LoadTarget(Data.GeniAnibnd);
        p.BaseAnimation = "a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003009" });
        return p;
    }

    private static readonly string[] Arm = { "L_UpperArm", "L_Forearm", "L_Hand" };

    [GameFact]
    public void SelectedBonesFollowTheirOwnBaseAnimation()
    {
        var p = Project();
        const string other = "a000_003006";
        foreach (var b in Arm)
        {
            var e = p.BoneMap[b];
            e.Rotation = RotationMode.Base;
            e.BaseAnimation = other;
            e.BaseMode = BasePoseMode.FollowTime;
        }
        var clip = p.BuildRetargetedRaw();
        var own = p.GetTargetClip(other);
        var projectBase = p.GetTargetClip("a000_003000");
        foreach (var b in Arm)
        {
            int i = clip.Skeleton.IndexOf(b);
            for (int f = 0; f < clip.FrameCount; f++)
            {
                var expected = own.SamplePose(f * clip.FrameDuration / own.FrameDuration)[i];
                Assert.True(MathUtil.AngleDeg(clip.Frames[f][i].Rotation, expected.Rotation) < 0.01f, $"{b} frame {f}");
            }
        }
        // The other arm is still retargeted, and the project base is untouched for unmapped bones.
        int r = clip.Skeleton.IndexOf("R_Forearm");
        Assert.Contains(clip.Frames, f => MathUtil.AngleDeg(f[r].Rotation, projectBase.Frames[0][r].Rotation) > 5);
    }

    [GameFact]
    public void OwnModeAloneUsesTheProjectBaseAnimation()
    {
        var p = Project();
        var e = p.BoneMap["L_Hand"];
        e.Rotation = RotationMode.Base;
        e.BaseMode = BasePoseMode.Loop;      // project mode stays FirstFrame
        var clip = p.BuildRetargetedRaw();
        var baseClip = p.GetTargetClip("a000_003000");
        int i = clip.Skeleton.IndexOf("L_Hand");
        int f = Math.Min(clip.FrameCount, baseClip.FrameCount) - 1;
        var expected = baseClip.SamplePose(f * clip.FrameDuration % baseClip.Duration / baseClip.FrameDuration)[i];
        Assert.True(MathUtil.AngleDeg(clip.Frames[f][i].Rotation, expected.Rotation) < 0.01f);
    }

    [GameFact]
    public void SameSkeletonPassThroughStillAppliesBaseBones()
    {
        OodleLocator.EnsureLoaded(Data.GameChr);
        var p = new RetargetProject();
        p.LoadSource(Data.IsshinAnibnd);
        p.LoadTarget(Data.IsshinAnibnd);
        p.BaseAnimation = "a000_003006";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003009" });
        Assert.True(p.SameSkeleton && p.Retarget.PassThroughSameSkeleton);
        Assert.DoesNotContain(p.BoneMap.Entries, e => e.Rotation == RotationMode.Base);
        foreach (var b in Arm)
        {
            var e = p.BoneMap[b];
            e.Rotation = RotationMode.Base;
            e.BaseAnimation = "a000_003000";
            e.BaseMode = BasePoseMode.FirstFrame;
        }
        var clip = p.BuildRetargetedRaw();
        var src = p.GetSourceClip("a000_003009");
        var own = p.GetTargetClip("a000_003000");
        var skel = clip.Skeleton;
        for (int f = 0; f < clip.FrameCount; f++)
            for (int i = 0; i < skel.BoneCount; i++)
            {
                var want = Arm.Contains(skel.BoneNames[i]) ? own.Frames[0][i] : src.Frames[f][i];
                Assert.True(MathUtil.AngleDeg(clip.Frames[f][i].Rotation, want.Rotation) < 0.01f, $"{skel.BoneNames[i]} frame {f}");
            }
    }

    [GameTheory]
    [InlineData(true)]    // same skeleton (pass-through)
    [InlineData(false)]   // retargeted
    public void BoneScaleResizesVisibleBonesOnly(bool sameSkeleton)
    {
        OodleLocator.EnsureLoaded(Data.GameChr);
        var p = new RetargetProject();
        p.LoadSource(Data.IsshinAnibnd);
        p.LoadTarget(sameSkeleton ? Data.IsshinAnibnd : Data.GeniAnibnd);
        p.BaseAnimation = "a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003009" });
        var before = p.BuildRetargetedRaw();
        var skel = before.Skeleton;
        // A visible bone and one that is hidden in some frame.
        int vis = skel.IndexOf("L_Hand");
        int hid = Enumerable.Range(0, skel.BoneCount).First(b => before.Frames.Any(f => Retargeter.IsHidden(f[b].Scale)));
        p.BoneMap["L_Hand"].Scale = 0.5f;
        p.BoneMap[skel.BoneNames[hid]].Scale = 50f;
        var after = p.BuildRetargetedRaw();
        for (int f = 0; f < after.FrameCount; f++)
        {
            Assert.Equal(before.Frames[f][vis].Scale.X * 0.5f, after.Frames[f][vis].Scale.X, 4);
            Assert.Equal(Retargeter.IsHidden(before.Frames[f][hid].Scale), Retargeter.IsHidden(after.Frames[f][hid].Scale));
        }
    }

    [GameTheory]
    [InlineData(BasePoseMode.FirstFrame)]
    [InlineData(BasePoseMode.FollowTime)]
    [InlineData(BasePoseMode.Loop)]
    public void BaseStartsAtTheChosenFrame(BasePoseMode mode)
    {
        var p = Project();
        const string other = "a000_003006";
        const float start = 12;
        foreach (var b in Arm)
        {
            var e = p.BoneMap[b];
            e.Rotation = RotationMode.Base;
            e.BaseAnimation = other;
            e.BaseMode = mode;
            e.BaseFrame = start;
        }
        var clip = p.BuildRetargetedRaw();
        var own = p.GetTargetClip(other);
        int i = clip.Skeleton.IndexOf("L_Forearm");
        for (int f = 0; f < clip.FrameCount; f++)
        {
            float t = f * clip.FrameDuration / own.FrameDuration;   // in frames of the base animation
            float at = mode switch
            {
                BasePoseMode.FirstFrame => start,
                BasePoseMode.FollowTime => start + t,
                _ => (start * own.FrameDuration + f * clip.FrameDuration) % own.Duration / own.FrameDuration,
            };
            var expected = own.SamplePose(at)[i];
            Assert.True(MathUtil.AngleDeg(clip.Frames[f][i].Rotation, expected.Rotation) < 0.01f, $"frame {f}");
        }
        Assert.True(MathUtil.AngleDeg(own.SamplePose(start)[i].Rotation, own.Frames[0][i].Rotation) > 0.5f, "start frame differs from frame 0");
    }

    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]    // same skeleton (pass-through)
    public void BaseRangeFollowsTheBaseOnlyOnThoseFrames(bool sameSkeleton)
    {
        OodleLocator.EnsureLoaded(Data.GameChr);
        var p = new RetargetProject();
        p.LoadSource(Data.IsshinAnibnd);
        p.LoadTarget(sameSkeleton ? Data.IsshinAnibnd : Data.GeniAnibnd);
        p.BaseAnimation = "a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003009" });
        p.Retarget.LeftHandGrip = false;
        var plain = p.BuildRetargetedRaw();
        const int from = 20, to = 40, blend = 5;
        const string other = "a000_003006";
        foreach (var b in Arm)
        {
            var e = p.BoneMap[b];
            e.BaseAnimation = other; e.BaseMode = BasePoseMode.FollowTime;
            e.BaseFrom = from; e.BaseTo = to; e.BaseBlend = blend;
        }
        var clip = p.BuildRetargetedRaw();
        var own = p.GetTargetClip(other);
        int i = clip.Skeleton.IndexOf("L_Forearm");
        Assert.True(clip.FrameCount > to + blend + 2);
        for (int f = 0; f < clip.FrameCount; f++)
        {
            var got = clip.Frames[f][i].Rotation;
            var basePose = own.SamplePose(Math.Max(0, f - from) * clip.FrameDuration / own.FrameDuration)[i].Rotation;
            if (f >= from && f <= to)
                Assert.True(MathUtil.AngleDeg(got, basePose) < 0.01f, $"inside, frame {f}");
            else if (f < from - blend || f > to + blend)
                Assert.True(MathUtil.AngleDeg(got, plain.Frames[f][i].Rotation) < 0.01f, $"outside, frame {f}");
        }
        // Blend frames are in between: neither the plain motion nor the base (where they differ).
        int mid = to + blend / 2 + 1;
        float a = MathUtil.AngleDeg(plain.Frames[mid][i].Rotation, own.SamplePose((mid - from) * clip.FrameDuration / own.FrameDuration)[i].Rotation);
        if (a > 2)
        {
            Assert.True(MathUtil.AngleDeg(clip.Frames[mid][i].Rotation, plain.Frames[mid][i].Rotation) > 0.1f);
            Assert.True(MathUtil.AngleDeg(clip.Frames[mid][i].Rotation, own.SamplePose((mid - from) * clip.FrameDuration / own.FrameDuration)[i].Rotation) > 0.1f);
        }
    }

    [Fact]
    public void RangeWeightEasesInAndOut()
    {
        var e = new BoneMapEntry { BaseFrom = 10, BaseTo = 20, BaseBlend = 4 };
        Assert.Equal(0, Retargeter.BaseRangeWeight(e, 5, 100));
        Assert.Equal(1, Retargeter.BaseRangeWeight(e, 10, 100));
        Assert.Equal(1, Retargeter.BaseRangeWeight(e, 20, 100));
        Assert.Equal(0, Retargeter.BaseRangeWeight(e, 25, 100));
        float w8 = Retargeter.BaseRangeWeight(e, 8, 100), w9 = Retargeter.BaseRangeWeight(e, 9, 100);
        Assert.True(w8 > 0 && w8 < w9 && w9 < 1);
        Assert.Equal(1, Retargeter.BaseRangeWeight(new BoneMapEntry { BaseTo = 3 }, 0, 100));     // from the start
        Assert.Equal(1, Retargeter.BaseRangeWeight(new BoneMapEntry { BaseFrom = 90 }, 99, 100));  // to the end
    }

    [Fact]
    public void PresetKeepsTheBaseOverride()
    {
        var map = new BoneMap { Entries = { new BoneMapEntry { TargetBone = "A", BaseAnimation = "a000_003006", BaseMode = BasePoseMode.Loop } } };
        var path = Path.Combine(Path.GetTempPath(), $"ar_preset_{Guid.NewGuid():N}.json");
        try
        {
            map.Save(path);
            var back = BoneMap.Load(path);
            Assert.Equal("a000_003006", back["A"].BaseAnimation);
            Assert.Equal(BasePoseMode.Loop, back["A"].BaseMode);
        }
        finally { File.Delete(path); }
    }
}
