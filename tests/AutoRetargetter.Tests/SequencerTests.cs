using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

public class SequencerTests
{
    private static readonly Skeleton Skel = Synth.Chain();
    // A: walks forward 0.01/frame while turning 0.01 rad/frame. B: walks 0.02/frame straight.
    private static readonly AnimationClip A = Synth.Clip(Skel, 61, 30, phase: 0, speed: 0.01f, yawRate: 0.01f, name: "A");
    private static readonly AnimationClip B = Synth.Clip(Skel, 41, 30, phase: 3, speed: 0.02f, yawRate: 0, name: "B");

    private static AnimationClip Build(float blend, float weight = 1, BlendCurve curve = BlendCurve.SmoothStep, float? fps = null) =>
        Sequencer.Build(new[]
        {
            new SequenceEntry { Clip = A, StartFrame = 0, EndFrame = 40 },
            new SequenceEntry { Clip = B, StartFrame = 5, BlendFrames = blend, Weight = weight },
        }, fps, curve);

    private static Vector3 Pos(Vector4 v) => new(v.X, v.Y, v.Z);

    [Fact]
    public void LengthIsSumOfPlayedFrames()
    {
        var s = Build(0);
        Assert.Equal(40 + 35 + 1, s.FrameCount);
        Assert.Equal(75f / 30f, s.Duration, 1e-4f);
        Assert.Equal(s.FrameCount, s.RootMotion.Samples.Length);
        Assert.Equal("A+B", s.Name);
        Assert.Same(Skel, s.Skeleton);

        var s60 = Build(8, fps: 60);
        Assert.Equal(151, s60.FrameCount);
        Assert.Equal(75f / 30f, s60.Duration, 1e-4f);

        var single = Sequencer.Build(new[] { new SequenceEntry { Clip = A, StartFrame = 10, EndFrame = 20.25f } });
        Assert.Equal(11, single.FrameCount); // 10.25 frames → round + 1
    }

    [Fact]
    public void NoBlendCutsToNextClipStart()
    {
        var s = Build(0);
        Assert.True(MathUtil.LocalDiff(A.Frames[0], s.Frames[0]).Rot < 1e-4f);
        Assert.True(MathUtil.LocalDiff(A.Frames[39], s.Frames[39]).Rot < 1e-4f);
        Assert.True(MathUtil.LocalDiff(B.Frames[5], s.Frames[40]).Rot < 1e-4f);
        Assert.True(MathUtil.LocalDiff(B.Frames[6], s.Frames[41]).Rot < 1e-4f);
        Assert.True(MathUtil.LocalDiff(B.Frames[40], s.Frames[^1]).Rot < 1e-4f);
    }

    private static float MaxStep(AnimationClip c, int from, int to)
    {
        float m = 0;
        for (int f = from; f <= to; f++) m = Math.Max(m, MathUtil.PoseDiff(c.Skeleton, c.Frames[f - 1], c.Frames[f]).Rot);
        return m;
    }

    [Theory]
    [InlineData(BlendCurve.Linear)]
    [InlineData(BlendCurve.SmoothStep)]
    public void BlendSmoothsTheBoundary(BlendCurve curve)
    {
        var hard = Build(0, curve: curve);
        var soft = Build(8, curve: curve);
        float hardStep = MaxStep(hard, 36, 52);
        float softStep = MaxStep(soft, 36, 52);
        Assert.True(softStep < hardStep * 0.5f, $"blend: {softStep}° vs cut: {hardStep}°");
        // Blend starts from the previous clip: at the boundary frame the pose is still A (continuing past its end frame).
        Assert.True(MathUtil.LocalDiff(A.Frames[40], soft.Frames[40]).Rot < 1e-4f);
        // After the blend window the pose is B.
        Assert.True(MathUtil.LocalDiff(B.Frames[5 + 9], soft.Frames[49]).Rot < 1e-4f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(8f)]
    public void RootMotionIsContinuous(float blend)
    {
        var s = Build(blend);
        var rm = s.RootMotion.Samples;
        Assert.Equal(Vector4.Zero, rm[0]);
        for (int f = 1; f < rm.Length; f++)
        {
            float step = Vector3.Distance(Pos(rm[f]), Pos(rm[f - 1]));
            // A moves 0.01/frame, B 0.02/frame: every step must lie in between (no jump, no stall).
            Assert.True(step > 0.0099f && step < 0.0201f, $"blend {blend}: frame {f} root motion step {step}");
            float dyaw = rm[f].W - rm[f - 1].W;
            Assert.True(dyaw > -1e-5f && dyaw < 0.0101f, $"frame {f} yaw step {dyaw}");
        }
    }

    [Fact]
    public void RootMotionAccumulatesWithoutBlend()
    {
        var s = Build(0);
        var a = A.RootMotion.Samples[40];
        var bTravel = Pos(B.RootMotion.Samples[40]) - Pos(B.RootMotion.Samples[5]);
        var expected = Pos(a) + Vector3.Transform(bTravel, Quaternion.CreateFromAxisAngle(Vector3.UnitY, a.W));
        var end = s.RootMotion.Samples[^1];
        Assert.True(Vector3.Distance(expected, Pos(end)) < 1e-4f, $"expected {expected}, got {Pos(end)}");
        Assert.Equal(a.W, end.W, 1e-5f);
    }

    [Fact]
    public void LoopWraps()
    {
        var s = Sequencer.Build(new[] { new SequenceEntry { Clip = B, StartFrame = 0, EndFrame = 100, IsLoop = true } });
        Assert.Equal(101, s.FrameCount);
        Assert.True(MathUtil.LocalDiff(B.Frames[10], s.Frames[50]).Rot < 1e-4f);
        Assert.True(MathUtil.LocalDiff(B.Frames[20], s.Frames[100]).Rot < 1e-4f);
        // Root motion keeps accumulating across the loop point: 100 frames × 0.02.
        var end = s.RootMotion.Samples[^1];
        Assert.True(Vector3.Distance(new Vector3(0, 0, 2f), Pos(end)) < 1e-4f, $"end {end}");

        // Without IsLoop the clip clamps at its last frame and root motion stops.
        var clamped = Sequencer.Build(new[] { new SequenceEntry { Clip = B, StartFrame = 0, EndFrame = 100 } });
        Assert.True(MathUtil.LocalDiff(B.Frames[40], clamped.Frames[100]).Rot < 1e-4f);
        Assert.Equal(0.8f, clamped.RootMotion.Samples[^1].Z, 1e-4f);
    }

    [Fact]
    public void WeightBelowOneKeepsPartOfPreviousPose()
    {
        var s = Build(0, weight: 0.5f);
        // Output frame 50 = 10 frames into B (B frame 15); A keeps playing past its end (frame 50).
        var expected = Pose.Lerp(A.SamplePose(50), B.SamplePose(15), 0.5f);
        Assert.True(MathUtil.LocalDiff(expected, s.Frames[50]).Rot < 1e-3f);
        Assert.True(MathUtil.LocalDiff(B.Frames[15], s.Frames[50]).Rot > 1f);

        // Root motion is weighted too: the step is between A's 0.01 and B's 0.02.
        float step = Vector3.Distance(Pos(s.RootMotion.Samples[50]), Pos(s.RootMotion.Samples[49]));
        Assert.InRange(step, 0.0149f, 0.0151f);
    }

    [DataFact]
    public void InvalidSequencesThrow()
    {
        Assert.Throws<ArgumentException>(() => Sequencer.Build(Array.Empty<SequenceEntry>()));
        var other = Synth.Clip(Data.IsshinSkel, 5, 30, 0);
        Assert.Throws<InvalidOperationException>(() => Sequencer.Build(new[]
        {
            new SequenceEntry { Clip = A }, new SequenceEntry { Clip = other },
        }));
    }

    [DataFact]
    public void RealClipsSequence()
    {
        var c = Data.BaseClip;
        var s = Sequencer.Build(new[]
        {
            new SequenceEntry { Clip = c, StartFrame = 0, EndFrame = 40 },
            new SequenceEntry { Clip = c, StartFrame = 10, BlendFrames = 8 },
        });
        Assert.Equal(40 + 80 + 1, s.FrameCount);
        Assert.All(s.Frames, f => Assert.Equal(c.Skeleton.BoneCount, f.Length));
        Assert.Equal(Vector4.Zero, s.RootMotion.Samples[0]);
    }
}
