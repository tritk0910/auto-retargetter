using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

public class PoseAdjusterTests
{
    private static AnimationClip Clip => Shared.Retargeted;

    private static Quaternion Euler(float x, float y, float z) => new PoseAdjustment { EulerDegrees = new(x, y, z) }.Rotation;

    [DataFact]
    public void NoAdjustmentsReturnsSameClip()
    {
        Assert.Same(Clip, PoseAdjuster.Apply(Clip, new List<PoseAdjustment>()));
        Assert.Same(Clip, PoseAdjuster.Apply(Clip, new List<PoseAdjustment> { new() { Bone = "R_UpperArm" } }));          // zero
        Assert.Same(Clip, PoseAdjuster.Apply(Clip, new List<PoseAdjustment> { new() { Bone = "Nope", EulerDegrees = Vector3.One } }));
        Assert.Same(Clip, PoseAdjuster.Apply(Clip, new List<PoseAdjustment> { new() { Bone = "R_UpperArm", Frame = 99999, EulerDegrees = Vector3.One } }));
    }

    [DataFact]
    public void AbsoluteAppliesToEveryFrameInLocalSpace()
    {
        var adj = new PoseAdjustment { Bone = "R_UpperArm", EulerDegrees = new(10, 20, -5) };
        var r = PoseAdjuster.Apply(Clip, new[] { adj });
        int b = Clip.Skeleton.IndexOf("R_UpperArm");
        var q = Euler(10, 20, -5);
        for (int f = 0; f < Clip.FrameCount; f++)
        {
            Assert.True(MathUtil.AngleDeg(Clip.Frames[f][b].Rotation * q, r.Frames[f][b].Rotation) < 1e-3f);
            Assert.Equal(Clip.Frames[f][b].Translation, r.Frames[f][b].Translation);
            // other bones untouched
            int other = Clip.Skeleton.IndexOf("L_UpperArm");
            Assert.Equal(Clip.Frames[f][other], r.Frames[f][other]);
        }
        Assert.NotSame(Clip.Frames[0], r.Frames[0]);   // input not modified
    }

    [DataFact]
    public void FrameAdjustmentOnlyTouchesThatFrameAndStacksOnAbsolute()
    {
        var list = new[]
        {
            new PoseAdjustment { Bone = "Neck", EulerDegrees = new(0, 15, 0) },
            new PoseAdjustment { Bone = "Neck", Frame = 100, EulerDegrees = new(8, 0, 0) },
        };
        var r = PoseAdjuster.Apply(Clip, list);
        int b = Clip.Skeleton.IndexOf("Neck");
        for (int f = 0; f < Clip.FrameCount; f++)
        {
            var expected = Clip.Frames[f][b].Rotation * Euler(0, 15, 0);
            if (f == 100) expected *= Euler(8, 0, 0);
            Assert.True(MathUtil.AngleDeg(expected, r.Frames[f][b].Rotation) < 1e-3f, $"frame {f}");
        }
        // Only the frame key, without an absolute adjustment: the other frames keep their original arrays.
        var r2 = PoseAdjuster.Apply(Clip, new[] { list[1] });
        Assert.Same(Clip.Frames[99], r2.Frames[99]);
        Assert.NotSame(Clip.Frames[100], r2.Frames[100]);
    }

    [DataFact]
    public void WorldSpaceRotatesAroundModelAxesAndCarriesChildren()
    {
        var adj = new PoseAdjustment { Bone = "R_UpperArm", EulerDegrees = new(0, 30, 0), Space = AdjustSpace.World };
        var r = PoseAdjuster.Apply(Clip, new[] { adj });
        var skel = Clip.Skeleton;
        int arm = skel.IndexOf("R_UpperArm"), hand = skel.IndexOf("R_Hand");
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 30 * MathF.PI / 180);
        foreach (int f in new[] { 0, 50, 150, 300 })
        {
            var (aw, ap) = skel.ToModelSpaceRT(Clip.Frames[f]);
            var (bw, bp) = skel.ToModelSpaceRT(r.Frames[f]);
            Assert.True(MathUtil.AngleDeg(q * aw[arm], bw[arm]) < 1e-3f);
            Assert.True(Vector3.Distance(ap[arm], bp[arm]) < 1e-5f);                               // pivot stays
            var expectedHand = ap[arm] + Vector3.Transform(ap[hand] - ap[arm], q);               // child swings around the pivot
            Assert.True(Vector3.Distance(expectedHand, bp[hand]) < 1e-4f);
        }
    }

    [Fact]
    public void ProjectSavesAdjustmentsAndExportUsesThem()
    {
        var p = new RetargetProject();
        p.Adjustments.Add(new PoseAdjustment { Bone = "Head", EulerDegrees = new(5, -10, 2.5f), Space = AdjustSpace.World });
        p.Adjustments.Add(new PoseAdjustment { Bone = "Head", Frame = 12, EulerDegrees = new(0, 0, 7) });
        var path = Data.TempFile(".arproj");
        p.Save(path);
        var q = RetargetProject.Load(path);
        Assert.Equal(2, q.Adjustments.Count);
        Assert.Equal(p.Adjustments[0].ToString(), q.Adjustments[0].ToString());
        Assert.Equal(p.Adjustments[1].ToString(), q.Adjustments[1].ToString());
        Assert.Null(q.Adjustments[0].Frame);
        Assert.Equal(12, q.Adjustments[1].Frame);
    }

    [GameFact(NeedsTestData = true)]
    public void BuildFinalAppliesAdjustmentsAndRawDoesNot()
    {
        var p = new RetargetProject();
        p.LoadSource(Data.GeniAnibnd);
        p.LoadTarget(Data.IsshinAnibnd);
        p.Sequence.Add(new SequenceItem { Animation = "a000_003026" });
        p.BaseAnimation = "a000_003000";
        var raw = p.BuildRetargetedRaw();
        p.Adjustments.Add(new PoseAdjustment { Bone = "Head", EulerDegrees = new(0, 25, 0) });
        var adjusted = p.BuildRetargeted();
        int head = raw.Skeleton.IndexOf("Head");
        Assert.True(MathUtil.AngleDeg(raw.Frames[30][head].Rotation, adjusted.Frames[30][head].Rotation) > 24.9f);
        var final = p.BuildFinal();
        Assert.True(MathUtil.AngleDeg(raw.Frames[30][head].Rotation, final.Frames[30][head].Rotation) > 24.9f);
    }
}

public class EulerTests
{
    [Fact]
    public void QuaternionToEulerRoundTrips()
    {
        var rng = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            var q = MathUtil.RandomRotation(rng);
            var e = PoseAdjustment.ToEulerDegrees(q);
            var back = new PoseAdjustment { EulerDegrees = e }.Rotation;
            Assert.True(MathUtil.AngleDeg(q, back) < 0.05f, $"{q} -> {e}");
        }
    }

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(0, -35, 0)]
    [InlineData(0, 0, 170)]
    [InlineData(20, 30, -40)]
    [InlineData(0, 90, 0)]
    [InlineData(15, -90, 0)]
    public void KnownAnglesComeBack(float x, float y, float z)
    {
        var q = new PoseAdjustment { EulerDegrees = new(x, y, z) }.Rotation;
        var e = PoseAdjustment.ToEulerDegrees(q);
        Assert.True(MathUtil.AngleDeg(q, new PoseAdjustment { EulerDegrees = e }.Rotation) < 0.05f);
        if (MathF.Abs(y) < 89) Assert.True(Vector3.Distance(new Vector3(x, y, z), e) < 0.05f, $"{e}");
    }
}
