using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

/// <summary>Elden Ring / Nightreign players: skeleton in cXXXX.anibnd, animations in cXXXX_aXx.anibnd with their own compendium.</summary>
public class SplitAnibndTests
{
    public const string NightreignChr = @"C:\Program Files (x86)\Steam\steamapps\common\ELDEN RING NIGHTREIGN\Game\chr";
    public static string C0000 => Path.Combine(NightreignChr, "c0000.anibnd.dcx");

    [Theory]
    [InlineData("a020_030000", "a020")]
    [InlineData("a000_003026", "a000")]
    [InlineData("a9xx_1", "a9xx")]
    [InlineData("skeleton", "")]
    [InlineData("", "")]
    public void CategoryIsTheTaePrefix(string name, string category) =>
        Assert.Equal(category, AnimationSourceFile.CategoryOf(name));

    [NightreignFact]
    public void NightreignPlayerLoadsAnimationsFromTheSplitFiles()
    {
        var chr = CharacterAssets.Load(C0000);
        Assert.True(chr.Animations.Count > 1000, $"{chr.Animations.Count} animations");
        Assert.Equal(chr.Animations.Count, chr.Animations.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(chr.Categories, c => c.Category == "a020");
        // One animation from a split package, decoded with that package's compendium.
        var a = chr.FindAnimation("a020_030000");
        Assert.NotNull(a);
        Assert.NotNull(a.Compendium);
        var clip = chr.LoadAnimation(a);
        Assert.True(clip.FrameCount > 1);
        Assert.Equal(chr.Skeleton.BoneCount, clip.Frames[0].Length);

        // A split file given directly loads the whole character.
        var viaPart = CharacterAssets.Load(Path.Combine(NightreignChr, "c0000_a2x.anibnd.dcx"));
        Assert.Equal(chr.Animations.Count, viaPart.Animations.Count);
    }
}

/// <summary>Nightreign player (Elden Ring rig: Master → RootPos → RootRotY → RootRotXZ → Spine) onto Sekiro c7400.</summary>
public class NightreignToSekiroTests
{
    private static string C7400 => Path.Combine(Data.GameChr, "c7400.anibnd.dcx");

    private static RetargetProject Project(string anim)
    {
        var p = new RetargetProject();
        p.LoadSource(SplitAnibndTests.C0000);
        p.LoadTarget(C7400);
        p.BaseAnimation = "a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = anim });
        return p;
    }

    [NightreignFact]
    public void HipCarrierIsMappedAcrossRigs()
    {
        if (!File.Exists(C7400)) return;
        var p = Project("a000_027060");
        var root = p.BoneMap["Root"];
        Assert.Equal("RootRotXZ", root.SourceBone);                 // the bone the spine hangs off
        Assert.Equal(RotationMode.WorldDelta, root.Rotation);       // its axes differ at rest (120°)
        Assert.Equal(TranslationMode.SourceScaled, root.Translation);
        Assert.Equal(RotationMode.World, p.BoneMap["Spine"].Rotation);
    }

    [NightreignTheory]
    [InlineData("a000_027060")]
    [InlineData("a000_027070")]
    public void CrouchKeepsFeetOnTheGroundAndTheBodyInPlace(string anim)
    {
        if (!File.Exists(C7400)) return;
        var p = Project(anim);
        var src = p.BuildSourceClip();
        var dst = p.BuildRetargetedRaw();
        var (ss, ts) = (src.Skeleton, dst.Skeleton);
        float hs = p.GetHeightScale(0) ?? Retargeter.AutoHeightScale(ss, ts);
        for (int f = 0; f < dst.FrameCount; f++)
        {
            var (_, sp) = ss.ToModelSpaceRT(src.Frames[f]);
            var (_, tp) = ts.ToModelSpaceRT(dst.Frames[f]);
            // Hips go down with the source (scaled) and the feet stay on the ground.
            Assert.InRange(tp[ts.IndexOf("Pelvis")].Y - sp[ss.IndexOf("Pelvis")].Y * hs, -0.03f, 0.03f);
            float foot = new[] { "L_Foot", "R_Foot", "L_Toe0", "R_Toe0" }.Min(n => tp[ts.IndexOf(n)].Y);
            Assert.InRange(foot, -0.05f, 0.05f);
            // The neck sits over the same spot (horizontally) as the source's.
            var dn = tp[ts.IndexOf("Neck")] - sp[ss.IndexOf("Neck")];
            Assert.True(MathF.Sqrt(dn.X * dn.X + dn.Z * dn.Z) < 0.04f, $"frame {f}: neck {dn}");
        }
    }

    [NightreignFact]
    public void BonesWithoutTracksComeFromTheBaseAnimation()
    {
        if (!File.Exists(C7400)) return;
        var p = Project("a000_027060");   // partial: no finger tracks
        var dst = p.BuildRetargetedRaw();
        var baseClip = p.GetTargetClip("a000_003000");
        int finger = dst.Skeleton.IndexOf("R_Finger11");
        Assert.All(dst.Frames, f => Assert.True(MathUtil.AngleDeg(f[finger].Rotation, baseClip.Frames[0][finger].Rotation) < 0.01f));
    }

    [NightreignFact]
    public void RootMotionIsWrittenWhenTheBaseAnimationHasNone()
    {
        if (!File.Exists(C7400)) return;
        var p = Project("a000_027060");
        p.BaseAnimation = "a000_000000";   // no hkaDefaultAnimatedReferenceFrame in this file
        Assert.False(RetargetProject.HasRootMotionFrame(p.Target, p.Target.FindAnimation("a000_000000")));
        var path = Path.Combine(Path.GetTempPath(), $"ar_rm_{Guid.NewGuid():N}.hkx");
        try
        {
            var r = p.ExportTo(path);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("root motion was not written"));
            var fin = p.BuildFinal();
            var back = AnimationClip.Load(path, p.Target.Skeleton, p.Target.CompendiumPathFor(p.Target.FindAnimation("a000_003000")));
            var end = back.SampleRootMotion(back.FrameCount - 1);
            Assert.True(end.Length() > 0.5f);
            Assert.True((end - fin.SampleRootMotion(fin.FrameCount - 1)).Length() < 1e-3f);
        }
        finally { File.Delete(path); }
    }
}

/// <summary>A theory that is skipped when Elden Ring Nightreign (unpacked) is not installed.</summary>
public sealed class NightreignTheoryAttribute : TheoryAttribute
{
    public NightreignTheoryAttribute()
    {
        if (!File.Exists(SplitAnibndTests.C0000)) Skip = $"Elden Ring Nightreign c0000 not found in {SplitAnibndTests.NightreignChr}";
    }
}

/// <summary>A fact that is skipped when Elden Ring Nightreign (unpacked) is not installed.</summary>
public sealed class NightreignFactAttribute : FactAttribute
{
    public NightreignFactAttribute()
    {
        if (!File.Exists(SplitAnibndTests.C0000)) Skip = $"Elden Ring Nightreign c0000 not found in {SplitAnibndTests.NightreignChr}";
    }
}
