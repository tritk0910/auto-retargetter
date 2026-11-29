using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

public class ClipProcessorTests
{
    private static Vector3 Pos(Vector4 v) => new(v.X, v.Y, v.Z);

    /// <summary>Synthetic in-place clip whose Pelvis travels in model space (+Z 0.01/frame, +X 0.002/frame) and bobs in Y.</summary>
    private static AnimationClip Travelling(int frames = 31)
    {
        var skel = Synth.Chain();
        var c = Synth.Clip(skel, frames, 30, 0, speed: 0);
        for (int f = 0; f < frames; f++)
            c.Frames[f][1].Translation = skel.ReferencePose[1].Translation + new Vector3(0.002f * f, 0.05f * MathF.Sin(f * 0.3f), 0.01f * f);
        return c;
    }

    private static Vector3 ModelPos(AnimationClip c, int f, string bone) => ClipProcessor.ModelPos(c, f, c.Skeleton.IndexOf(bone));

    [Fact]
    public void ProcessDoesNotModifyInput()
    {
        var src = Synth.Clip(Synth.Chain(), 20, 30, 0, 0.01f, 0.02f);
        var before = src.Frames.Select(f => (BoneTransform[])f.Clone()).ToArray();
        var rmBefore = (Vector4[])src.RootMotion.Samples.Clone();
        ClipProcessor.Process(src, new ExportOptions
        {
            StartFrame = 2, RootMotion = RootMotionMode.BakeIntoRootBone, MoveToOrigin = true, Offset = Vector3.One, YawOffsetDegrees = 30,
        });
        ClipProcessor.Process(src, new ExportOptions { RootMotion = RootMotionMode.ExtractFromBone, RootMotionBone = "Pelvis" });
        for (int f = 0; f < 20; f++) Assert.Equal(before[f], src.Frames[f]);
        Assert.Equal(rmBefore, src.RootMotion.Samples);
    }

    [DataFact]
    public void Trim()
    {
        var src = Data.GeniClip;
        var t = ClipProcessor.Trim(src, 100, 199);
        Assert.Equal(100, t.FrameCount);
        Assert.Equal(src.FrameDuration, t.FrameDuration);
        Assert.Equal(src.Frames[100], t.Frames[0]);
        Assert.Equal(src.Frames[199], t.Frames[99]);
        Assert.NotSame(src.Frames[100], t.Frames[0]);
        Assert.Equal(src.RootMotion.Samples[100], t.RootMotion.Samples[0]);
        Assert.Equal(src.RootMotion.Samples[199], t.RootMotion.Samples[99]);

        // Out-of-range values are clamped.
        Assert.Equal(src.FrameCount, ClipProcessor.Trim(src, -5, 10000).FrameCount);
        Assert.Equal(1, ClipProcessor.Trim(src, 400, 3).FrameCount);

        var p = ClipProcessor.Process(src, new ExportOptions { StartFrame = 10, EndFrame = 20 });
        Assert.Equal(11, p.FrameCount);
    }

    [DataFact]
    public void Resample30To60KeepsDuration()
    {
        var src = Data.BaseClip; // 91 frames @30
        var r = ClipProcessor.Resample(src, 60);
        Assert.Equal(181, r.FrameCount);
        Assert.Equal(src.Duration, r.Duration, 1e-4f);
        Assert.Equal(60f, r.FramesPerSecond, 0.01f);
        Assert.Equal(r.FrameCount, r.RootMotion.Samples.Length);
        for (int f = 0; f < src.FrameCount; f++)
        {
            Assert.True(MathUtil.LocalDiff(src.Frames[f], r.Frames[2 * f]).Rot < 0.01f, $"frame {f}");
            Assert.True(Vector4.Distance(src.RootMotion.Samples[f], r.RootMotion.Samples[2 * f]) < 1e-4f);
        }
        // In-between frames are between their neighbours.
        var mid = Pose.Lerp(src.Frames[10], src.Frames[11], 0.5f);
        Assert.True(MathUtil.LocalDiff(mid, r.Frames[21]).Rot < 0.01f);
    }

    [DataFact]
    public void Resample60To30KeepsDuration()
    {
        var src = Data.GeniClip; // 305 frames @60
        var r = ClipProcessor.Process(src, new ExportOptions { Fps = 30, RebaseRootMotion = false });
        Assert.Equal(153, r.FrameCount);
        Assert.Equal(src.Duration, r.Duration, 1e-4f);
        for (int f = 0; f < r.FrameCount; f++)
            Assert.True(MathUtil.LocalDiff(src.Frames[2 * f], r.Frames[f]).Rot < 0.01f);
        Assert.True(Vector4.Distance(src.RootMotion.Samples[^1], r.RootMotion.Samples[^1]) < 1e-4f);
    }

    [Fact]
    public void RebaseRootMotion()
    {
        var src = Synth.Clip(Synth.Chain(), 30, 30, 0, 0.01f, 0.02f);
        var p = ClipProcessor.Process(src, new ExportOptions { StartFrame = 10 });
        Assert.Equal(Vector4.Zero, p.RootMotion.Samples[0]);
        // The rest is expressed relative to frame 10's position and heading: straight-line speed is preserved
        // and the first step points along local +Z.
        var step = Pos(p.RootMotion.Samples[1]);
        Assert.Equal(0.01f, step.Length(), 1e-5f);
        Assert.True(MathF.Abs(step.X) < 1e-6f && step.Z > 0);
        Assert.Equal(0.02f * 19, p.RootMotion.Samples[^1].W, 1e-5f);

        var keep = ClipProcessor.Process(src, new ExportOptions { StartFrame = 10, RebaseRootMotion = false });
        Assert.Equal(src.RootMotion.Samples[10], keep.RootMotion.Samples[0]);
    }

    [DataFact]
    public void RootMotionNone()
    {
        var p = ClipProcessor.Process(Data.GeniClip, new ExportOptions { RootMotion = RootMotionMode.None });
        Assert.All(p.RootMotion.Samples, s => Assert.Equal(Vector4.Zero, s));
        Assert.Equal(p.FrameCount, p.RootMotion.Samples.Length);
        Assert.Equal(Data.GeniClip.Frames[50], p.Frames[50]);
    }

    [Fact]
    public void ExtractFromBone()
    {
        var src = Travelling();
        var o = new ExportOptions { RootMotion = RootMotionMode.ExtractFromBone, RootMotionBone = "Pelvis" };
        var p = ClipProcessor.Process(src, o);
        var start = ModelPos(src, 0, "Pelvis");
        for (int f = 0; f < p.FrameCount; f++)
        {
            var before = ModelPos(src, f, "Pelvis");
            var after = ModelPos(p, f, "Pelvis");
            // Horizontal travel is gone from the pose, vertical motion stays.
            Assert.Equal(start.X, after.X, 1e-5f);
            Assert.Equal(start.Z, after.Z, 1e-5f);
            Assert.Equal(before.Y, after.Y, 1e-5f);
            // ... and moved into root motion (rebased; no yaw).
            var s = p.RootMotion.Samples[f];
            Assert.Equal(before.X - start.X, s.X, 1e-5f);
            Assert.Equal(0f, s.Y);
            Assert.Equal(before.Z - start.Z, s.Z, 1e-5f);
            // World position (root motion + pose) is preserved.
            Assert.True(Vector3.Distance(before, after + Pos(s)) < 1e-5f);
        }
        Assert.Throws<InvalidOperationException>(() => ClipProcessor.Process(src, new ExportOptions { RootMotion = RootMotionMode.ExtractFromBone, RootMotionBone = "Nope" }));
    }

    [Fact]
    public void ExtractFromBoneRespectsAxisMask()
    {
        var src = Travelling();
        var p = ClipProcessor.Process(src, new ExportOptions { RootMotion = RootMotionMode.ExtractFromBone, RootMotionBone = "Pelvis", RootMotionX = false });
        Assert.All(p.RootMotion.Samples, s => Assert.Equal(0f, s.X));
        Assert.Equal(ModelPos(src, 30, "Pelvis").X, ModelPos(p, 30, "Pelvis").X, 1e-5f); // X stays in the pose
        Assert.Equal(0.3f, p.RootMotion.Samples[30].Z, 1e-4f);
    }

    [DataFact]
    public void BakeIntoRootBonePreservesWorldMotion()
    {
        var src = Data.GeniClip;
        var keep = ClipProcessor.Process(src, new ExportOptions { RebaseRootMotion = false });
        var baked = ClipProcessor.Process(src, new ExportOptions { RootMotion = RootMotionMode.BakeIntoRootBone });
        Assert.All(baked.RootMotion.Samples, s => Assert.Equal(Vector4.Zero, s));
        Assert.True(src.RootMotion.Samples.Any(s => Pos(s).Length() > 1f), "test clip should travel");

        int pelvis = src.Skeleton.IndexOf("Pelvis");
        for (int f = 0; f < src.FrameCount; f += 4)
        {
            var s = keep.RootMotion.Samples[f];
            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, s.W);
            var (kr, kp) = src.Skeleton.ToModelSpaceRT(keep.Frames[f]);
            var (br, bp) = src.Skeleton.ToModelSpaceRT(baked.Frames[f]);
            var world = Vector3.Transform(kp[pelvis], yaw) + Pos(s);
            Assert.True(Vector3.Distance(world, bp[pelvis]) < 1e-4f, $"frame {f}: {world} vs {bp[pelvis]}");
            Assert.True(MathUtil.AngleDeg(yaw * kr[pelvis], br[pelvis]) < 0.01f);
        }
    }

    [Fact]
    public void BakeWithYawAndSynthetic()
    {
        var src = Synth.Clip(Synth.Chain(), 40, 30, 0, 0.05f, 0.05f);
        var keep = ClipProcessor.Process(src, new ExportOptions { RootMotionY = true });
        var baked = ClipProcessor.Process(src, new ExportOptions { RootMotion = RootMotionMode.BakeIntoRootBone, RootMotionY = true });
        for (int f = 0; f < 40; f++)
        {
            var s = keep.RootMotion.Samples[f];
            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, s.W);
            var (kr, kp) = src.Skeleton.ToModelSpaceRT(keep.Frames[f]);
            var (br, bp) = src.Skeleton.ToModelSpaceRT(baked.Frames[f]);
            for (int b = 0; b < src.Skeleton.BoneCount; b++)
            {
                Assert.True(Vector3.Distance(Vector3.Transform(kp[b], yaw) + Pos(s), bp[b]) < 1e-4f);
                Assert.True(MathUtil.AngleDeg(yaw * kr[b], br[b]) < 0.01f);
            }
        }
    }

    [Fact]
    public void AxisMasksAndScale()
    {
        var src = Synth.Clip(Synth.Chain(), 30, 30, 0, 0.01f, 0.02f);
        for (int f = 0; f < 30; f++) src.RootMotion.Samples[f].Y = 0.005f * f;

        var def = ClipProcessor.Process(src, new ExportOptions());
        Assert.All(def.RootMotion.Samples, s => Assert.Equal(0f, s.Y)); // Y masked by default

        var noX = ClipProcessor.Process(src, new ExportOptions { RootMotionX = false, RootMotionY = true });
        Assert.All(noX.RootMotion.Samples, s => Assert.Equal(0f, s.X));
        Assert.Equal(0.005f * 29, noX.RootMotion.Samples[^1].Y, 1e-5f);

        var noYaw = ClipProcessor.Process(src, new ExportOptions { RootMotionYaw = false });
        Assert.All(noYaw.RootMotion.Samples, s => Assert.Equal(0f, s.W));

        var noZ = ClipProcessor.Process(src, new ExportOptions { RootMotionZ = false });
        Assert.All(noZ.RootMotion.Samples, s => Assert.Equal(0f, s.Z));

        var scaled = ClipProcessor.Process(src, new ExportOptions { RootMotionScale = new Vector3(2, 1, 3) });
        for (int f = 0; f < 30; f++)
        {
            Assert.Equal(def.RootMotion.Samples[f].X * 2, scaled.RootMotion.Samples[f].X, 1e-5f);
            Assert.Equal(def.RootMotion.Samples[f].Z * 3, scaled.RootMotion.Samples[f].Z, 1e-5f);
            Assert.Equal(def.RootMotion.Samples[f].W, scaled.RootMotion.Samples[f].W, 1e-6f); // yaw is not scaled
        }
    }

    [DataFact]
    public void MoveToOrigin()
    {
        // Pelvis travels in model space (in-place style clip), so at frame 20 it is off the origin.
        var src = Travelling(41);
        var p = ClipProcessor.Process(src, new ExportOptions { StartFrame = 20, MoveToOrigin = true, OriginBone = "Pelvis" });
        var before = ModelPos(src, 20, "Pelvis");
        var after = ModelPos(p, 0, "Pelvis");
        Assert.True(new Vector2(before.X, before.Z).Length() > 1e-3f, "test needs an off-origin pelvis");
        Assert.Equal(0f, after.X, 1e-5f);
        Assert.Equal(0f, after.Z, 1e-5f);
        Assert.Equal(before.Y, after.Y, 1e-5f);

        var withY = ClipProcessor.Process(src, new ExportOptions { StartFrame = 20, MoveToOrigin = true, OriginY = true });
        Assert.True(ModelPos(withY, 0, "Pelvis").Length() < 1e-5f);

        // Every frame is shifted by the same amount.
        var shift = after - before;
        for (int f = 0; f < p.FrameCount; f += 5)
            Assert.True(Vector3.Distance(ModelPos(src, 20 + f, "L_Arm") + shift, ModelPos(p, f, "L_Arm")) < 1e-4f);

        // Combined with Offset: the origin bone starts at the offset.
        var withOffset = ClipProcessor.Process(src, new ExportOptions { StartFrame = 20, MoveToOrigin = true, Offset = new Vector3(1, 0, 2) });
        Assert.Equal(1f, ModelPos(withOffset, 0, "Pelvis").X, 1e-5f);
        Assert.Equal(2f, ModelPos(withOffset, 0, "Pelvis").Z, 1e-5f);

        // Unknown origin bone falls back to bone 0.
        var fallback = ClipProcessor.Process(Data.GeniClip, new ExportOptions { MoveToOrigin = true, OriginBone = "Nope" });
        var m = ClipProcessor.ModelPos(fallback, 0, 0);
        Assert.Equal(0f, m.X, 1e-5f);
        Assert.Equal(0f, m.Z, 1e-5f);
    }

    [DataFact]
    public void Offset()
    {
        var src = Data.BaseClip;
        var off = new Vector3(0.5f, -0.25f, 2f);
        var p = ClipProcessor.Process(src, new ExportOptions { Offset = off });
        for (int f = 0; f < src.FrameCount; f += 15)
        {
            var (_, a) = src.Skeleton.ToModelSpaceRT(src.Frames[f]);
            var (_, b) = src.Skeleton.ToModelSpaceRT(p.Frames[f]);
            for (int i = 0; i < a.Length; i++) Assert.True(Vector3.Distance(a[i] + off, b[i]) < 1e-4f);
        }
    }

    [DataFact]
    public void YawOffsetRotatesWholePose()
    {
        var src = Data.BaseClip;
        var p = ClipProcessor.Process(src, new ExportOptions { YawOffsetDegrees = 90 });
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        for (int f = 0; f < src.FrameCount; f += 15)
        {
            var (ar, ap) = src.Skeleton.ToModelSpaceRT(src.Frames[f]);
            var (br, bp) = src.Skeleton.ToModelSpaceRT(p.Frames[f]);
            for (int i = 0; i < ap.Length; i++)
            {
                Assert.True(Vector3.Distance(Vector3.Transform(ap[i], q), bp[i]) < 1e-4f);
                Assert.True(MathUtil.AngleDeg(q * ar[i], br[i]) < 0.01f);
            }
        }
        // +90° around Y turns +Z into +X.
        var v = Vector3.Transform(Vector3.UnitZ, q);
        Assert.Equal(1f, v.X, 1e-6f);
    }
}
