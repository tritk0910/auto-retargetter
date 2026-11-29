using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

/// <summary>Export option "Follow rotation": Master yaw → root motion yaw, pose counter-rotated.</summary>
public class FollowRotationTests
{
    /// <summary>World-space bone positions/rotations: root motion (translation + yaw) applied to the model-space pose.</summary>
    private static (Quaternion[] Rot, Vector3[] Pos) World(AnimationClip c, int f)
    {
        var rm = c.RootMotion.Samples.Length > 0 ? c.SampleRootMotion(f) : Vector4.Zero;
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, rm.W);
        var (r, p) = c.Skeleton.ToModelSpaceRT(c.Frames[f]);
        return (r.Select(q => yaw * q).ToArray(), p.Select(v => Vector3.Transform(v, yaw) + new Vector3(rm.X, rm.Y, rm.Z)).ToArray());
    }

    private static void AssertSameWorld(AnimationClip a, AnimationClip b, float posTol = 1e-3f, float rotTolDeg = 0.05f)
    {
        Assert.Equal(a.FrameCount, b.FrameCount);
        for (int f = 0; f < a.FrameCount; f++)
        {
            var (ar, ap) = World(a, f);
            var (br, bp) = World(b, f);
            for (int i = 0; i < ap.Length; i++)
            {
                Assert.True(Vector3.Distance(ap[i], bp[i]) < posTol, $"frame {f} bone {a.Skeleton.BoneNames[i]}: {ap[i]} vs {bp[i]}");
                Assert.True(MathUtil.AngleDeg(ar[i], br[i]) < rotTolDeg, $"frame {f} bone {a.Skeleton.BoneNames[i]} rotation");
            }
        }
    }

    /// <summary>Genichiro clip with an extra spin of the Master bone: <paramref name="degPerFrame"/> around +Y.</summary>
    private static AnimationClip Spinning(float degPerFrame)
    {
        var src = Data.GeniClip;
        var c = ClipProcessor.Trim(src, 0, src.FrameCount - 1);   // deep copy
        int master = c.Skeleton.IndexOf("Master");
        for (int f = 0; f < c.FrameCount; f++)
        {
            var spin = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degPerFrame * f * MathF.PI / 180);
            ref var t = ref c.Frames[f][master];
            t.Rotation = Quaternion.Normalize(spin * t.Rotation);
            t.Translation = Vector3.Transform(t.Translation, spin);
        }
        return c;
    }

    [DataTheory]
    [InlineData(0.0f)]
    [InlineData(1.5f)]    // 305 frames × 1.5° = 457°: also checks unwrapping past ±180°
    [InlineData(-2.5f)]
    public void LooksIdenticalAndMovesTheTurnIntoRootMotion(float degPerFrame)
    {
        var clip = Spinning(degPerFrame);
        var plain = ClipProcessor.Process(clip, new ExportOptions());
        var follow = ClipProcessor.Process(clip, new ExportOptions { FollowRotation = true });

        AssertSameWorld(plain, follow);

        // Master no longer turns (relative to frame 0) ...
        var masterYaw = ClipProcessor.BoneYawCurve(follow, "Master");
        Assert.All(masterYaw, y => Assert.True(MathF.Abs(y) < 1e-3f, $"Master still turns: {y}"));
        // ... the root motion does, by the original Master yaw.
        var expected = ClipProcessor.BoneYawCurve(plain, "Master");
        for (int f = 0; f < follow.FrameCount; f++)
            Assert.Equal(expected[f], follow.RootMotion.Samples[f].W, 1e-3f);
        Assert.Equal(0f, follow.RootMotion.Samples[0].W, 1e-6f);
        // Root motion translation is untouched.
        for (int f = 0; f < follow.FrameCount; f++)
            Assert.True(Vector3.Distance(Pos(plain.RootMotion.Samples[f]), Pos(follow.RootMotion.Samples[f])) < 1e-5f);
        // a000_003026 is a spinning jump attack: Master itself turns ~1070° (3 spins); the extra spin adds on top.
        float own = ClipProcessor.BoneYawCurve(Data.GeniClip, "Master")[^1];
        Assert.InRange(own * 180 / MathF.PI, 1000f, 1100f);
        Assert.Equal(own + degPerFrame * (clip.FrameCount - 1) * MathF.PI / 180, follow.RootMotion.Samples[^1].W, 0.05f);
    }

    private static Vector3 Pos(Vector4 v) => new(v.X, v.Y, v.Z);

    [DataFact]
    public void WorksTogetherWithTrimFpsAndExtractFromBone()
    {
        var clip = Spinning(2f);
        var o = new ExportOptions { StartFrame = 40, EndFrame = 200, Fps = 30, RootMotion = RootMotionMode.ExtractFromBone, RootMotionBone = "Pelvis" };
        var plain = ClipProcessor.Process(clip, o);
        var o2 = o.Clone();
        o2.FollowRotation = true;
        var follow = ClipProcessor.Process(clip, o2);
        AssertSameWorld(plain, follow);
        Assert.True(MathF.Abs(follow.RootMotion.Samples[^1].W) > 1f);
    }

    [DataFact]
    public void IgnoredWhenRootMotionIsBakedOrRemoved()
    {
        var clip = Spinning(2f);
        foreach (var mode in new[] { RootMotionMode.None, RootMotionMode.BakeIntoRootBone })
        {
            var a = ClipProcessor.Process(clip, new ExportOptions { RootMotion = mode });
            var b = ClipProcessor.Process(clip, new ExportOptions { RootMotion = mode, FollowRotation = true });
            Assert.Equal(a.RootMotion.Samples, b.RootMotion.Samples);
            AssertSameWorld(a, b, 1e-6f, 1e-4f);
        }
    }

    [DataFact]
    public void UnknownBoneThrows()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ClipProcessor.Process(Data.GeniClip, new ExportOptions { FollowRotation = true, FollowRotationBone = "NoSuchBone" }));
    }

    [DataFact]
    public void ExportedFileKeepsTheRootMotionYaw()
    {
        var retargeted = Retargeter.Retarget(Spinning(1f), Data.IsshinSkel, BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel),
            new RetargetOptions { BaseAnimation = Data.BaseClip });
        var final = ClipProcessor.Process(retargeted, new ExportOptions { FollowRotation = true });
        var path = Data.TempFile(".hkx");
        HkxExporter.Export(final, Data.IsshinBase, Data.IsshinCompendium, path);
        var re = AnimationClip.Load(path, Data.IsshinSkel, Data.IsshinCompendium);
        Assert.Equal(final.RootMotion.Samples.Length, re.RootMotion.Samples.Length);
        for (int i = 0; i < re.RootMotion.Samples.Length; i++)
            Assert.True(Vector4.Distance(final.RootMotion.Samples[i], re.RootMotion.Samples[i]) < 1e-5f);
        Assert.True(re.RootMotion.Samples[^1].W > 20f);   // ~1070° own spin + 304°
        AssertSameWorld(final, re, 3e-3f, 0.1f);
    }

    [GameFact]
    public void RetargetedVanillaTurnAnimationFollowsRotation()
    {
        // c7110 a000_003008: vanilla turn/step animation; the turn is in Master, root motion yaw is 0.
        var p = new RetargetProject();
        p.LoadSource(Data.GeniAnibnd);
        p.LoadTarget(Data.IsshinAnibnd);
        p.Sequence.Add(new SequenceItem { Animation = "a000_003008" });
        p.BaseAnimation = "a000_003000";
        var src = p.GetSourceClip("a000_003008");
        Assert.All(src.RootMotion.Samples, s => Assert.Equal(0f, s.W));
        var srcYaw = ClipProcessor.BoneYawCurve(src, "Master");
        Assert.True(srcYaw.Max(MathF.Abs) > 1f, "test animation should turn");

        var plain = p.BuildFinal();
        // Retargeting keeps the turn (Master rotation copied, root motion cloned).
        var dstYaw = ClipProcessor.BoneYawCurve(plain, "Master");
        for (int f = 0; f < srcYaw.Length; f++) Assert.Equal(srcYaw[f], dstYaw[f], 0.01f);

        p.Export.FollowRotation = true;
        var follow = p.BuildFinal();
        AssertSameWorld(plain, follow);
        for (int f = 0; f < srcYaw.Length; f++) Assert.Equal(srcYaw[f], follow.RootMotion.Samples[f].W, 0.01f);
    }
}
