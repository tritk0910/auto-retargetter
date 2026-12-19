using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

/// <summary>Two-hand grip IK and weapon size.</summary>
public class WeaponFitTests
{
    [Theory]
    [InlineData(0.5f, -0.3f, 0.1f)]
    [InlineData(0.2f, 0.4f, -0.2f)]
    [InlineData(0.6f, 0.0f, 0.0f)]
    public void TwoBoneIkReachesAGoalInRange(float x, float y, float z)
    {
        var a = Vector3.Zero;
        var b = new Vector3(0.3f, 0, -0.05f);
        var c = new Vector3(0.6f, 0, 0);
        var goal = new Vector3(x, y, z);
        Assert.True(WeaponFit.TwoBoneIk(a, b, c, goal, out var qa, out var qb));

        var b2 = a + Vector3.Transform(b - a, qa);
        var c2 = b2 + Vector3.Transform(Vector3.Transform(c - b, qa), qb);
        Assert.Equal((b - a).Length(), (b2 - a).Length(), 4);
        Assert.Equal((c - b).Length(), (c2 - b2).Length(), 4);
        if (goal.Length() < 0.6f)
            Assert.True((c2 - goal).Length() < 1e-3f, $"end {c2} goal {goal}");
        // The elbow stays on the side it bent to (-Z here) unless the arm is straight.
        if (goal.Length() < 0.59f && MathF.Abs(goal.Z) < 1e-4f) Assert.True(b2.Z < 0);
    }

    [Fact]
    public void FromToRotatesOneDirectionOntoTheOther()
    {
        var u = Vector3.Normalize(new Vector3(1, 2, 3));
        var v = Vector3.Normalize(new Vector3(-2, 0.5f, 1));
        var r = Vector3.Transform(u, WeaponFit.FromTo(u, v));
        Assert.True((r - v).Length() < 1e-5f);
        var opposite = Vector3.Transform(u, WeaponFit.FromTo(u, -u));
        Assert.True((opposite + u).Length() < 1e-5f);
    }

    private static RetargetProject GameProject(string anim)
    {
        OodleLocator.EnsureLoaded(Data.GameChr);
        var p = new RetargetProject();
        p.LoadSource(Data.IsshinAnibnd);
        p.LoadTarget(Data.GeniAnibnd);
        p.BaseAnimation = "a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = anim });
        return p;
    }

    [GameFact]
    public void KatanaLengthsAreMeasuredOnTheModels()
    {
        var p = GameProject("a000_003009");
        var (src, dst) = p.WeaponLengths(0);
        Assert.InRange(src ?? 0, 1.1f, 1.5f);   // Isshin
        Assert.InRange(dst ?? 0, 1.6f, 2.1f);   // Genichiro (Way of Tomoe)
        p.Retarget.WeaponSize = WeaponSizeMode.MatchSource;
        Assert.Equal(src.Value / dst.Value, p.WeaponScale(0), 4);
    }

    [GameFact]
    public void MatchSourceScalesTheTargetKatana()
    {
        var p = GameProject("a000_003009");
        p.Retarget.WeaponSize = WeaponSizeMode.MatchSource;
        var clip = p.BuildRetargetedRaw();
        int k = clip.Skeleton.IndexOf("R_Katana");
        float expected = p.WeaponScale(0);
        Assert.Contains(clip.Frames, f => MathF.Abs(f[k].Scale.X - expected) < 1e-4f);
        // Hidden stays hidden.
        Assert.All(clip.Frames, f => Assert.True(Retargeter.IsHidden(f[k].Scale) || MathF.Abs(f[k].Scale.X - expected) < 1e-4f));
    }

    [GameFact]
    public void LeftHandFollowsTheHandleWhereTheSourceHoldsItWithBothHands()
    {
        var p = GameProject("a000_003009");
        p.Retarget.WeaponSize = WeaponSizeMode.MatchSource;   // same blade length: the hand goes to the same place along it
        var src = p.BuildSourceClip();
        float Error(AnimationClip clip, int f)
        {
            var (ss, ts) = (src.Skeleton, clip.Skeleton);
            var (sr, sp) = ss.ToModelSpaceRT(src.Frames[f]);
            var (tr, tp) = ts.ToModelSpaceRT(clip.Frames[f]);
            var a = Vector3.Transform(sp[ss.IndexOf("L_Hand")] - sp[ss.IndexOf("R_Katana")], Quaternion.Inverse(sr[ss.IndexOf("R_Katana")]));
            var b = Vector3.Transform(tp[ts.IndexOf("L_Hand")] - tp[ts.IndexOf("R_Katana")], Quaternion.Inverse(tr[ts.IndexOf("R_Katana")]));
            float hs = p.GetHeightScale(0) ?? Retargeter.AutoHeightScale(ss, ts);
            return (a * new Vector3(1, hs, hs) - b).Length();
        }
        p.Retarget.LeftHandGrip = false;
        var off = p.BuildRetargetedRaw();
        p.Retarget.LeftHandGrip = true;
        var on = p.BuildRetargetedRaw();
        // Frames 40–100: the source holds the handle with both hands.
        for (int f = 40; f <= 100; f += 5)
        {
            Assert.True(Error(on, f) < 0.03f, $"frame {f}: {Error(on, f):0.000} m off the grip");
            Assert.True(Error(on, f) <= Error(off, f) + 1e-4f);
        }
        Assert.True(Enumerable.Range(40, 61).Max(f => Error(off, f)) > 0.05f, "without IK the hand should be off the grip");
        // The right arm is untouched.
        int r = on.Skeleton.IndexOf("R_Hand");
        Assert.All(Enumerable.Range(0, on.FrameCount), f => Assert.Equal(off.Frames[f][r].Rotation, on.Frames[f][r].Rotation));
    }

    [GameFact]
    public void DrawAndSheatheFollowTheSource()
    {
        var p = GameProject("a000_003006");   // Isshin sheathes at frame 34 and draws at 94
        p.Retarget.WeaponSize = WeaponSizeMode.MatchSource;
        var src = p.BuildSourceClip();
        var clip = p.BuildRetargetedRaw();
        int sK = src.Skeleton.IndexOf("R_Katana"), sS = src.Skeleton.IndexOf("Katana_Storage");
        int tK = clip.Skeleton.IndexOf("R_Katana"), tS = clip.Skeleton.IndexOf("Sheath_Katana");
        Assert.Equal(new[] { tS }, WeaponFit.StorageBones(clip.Skeleton, "R_Katana"));
        Assert.Equal(new[] { sS }, WeaponFit.StorageBones(src.Skeleton, "R_Katana"));
        float k = p.WeaponScale(0);
        for (int f = 0; f < clip.FrameCount; f++)
        {
            Assert.Equal(Retargeter.IsHidden(src.Frames[f][sK].Scale), Retargeter.IsHidden(clip.Frames[f][tK].Scale));
            Assert.Equal(Retargeter.IsHidden(src.Frames[f][sS].Scale), Retargeter.IsHidden(clip.Frames[f][tS].Scale));
        }
        Assert.True(Retargeter.IsHidden(clip.Frames[60][tK].Scale) && MathF.Abs(clip.Frames[60][tS].Scale.X - k) < 1e-4f, "sheathed at 60");
        Assert.True(MathF.Abs(clip.Frames[120][tK].Scale.X - k) < 1e-4f && Retargeter.IsHidden(clip.Frames[120][tS].Scale), "drawn at 120");

        p.Retarget.WeaponVisibilityFromSource = false;   // base animation: always drawn
        var off = p.BuildRetargetedRaw();
        Assert.False(Retargeter.IsHidden(off.Frames[60][tK].Scale));
    }
}
