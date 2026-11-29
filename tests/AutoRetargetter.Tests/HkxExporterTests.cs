using System.Numerics;
using AutoRetargetter.Core;
using AutoRetargetter.Core.Havok;

namespace AutoRetargetter.Tests;

public static class Shared
{
    private static readonly Lazy<BoneMap> sMap = new(() => BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel));
    private static readonly Lazy<AnimationClip> sRetargeted = new(() =>
        Retargeter.Retarget(Data.GeniClip, Data.IsshinSkel, BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel),
            new RetargetOptions { BaseAnimation = Data.BaseClip }));

    /// <summary>Fresh auto map geni → isshin (safe to edit).</summary>
    public static BoneMap NewMap() => BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel);
    /// <summary>Shared read-only auto map.</summary>
    public static BoneMap Map => sMap.Value;
    /// <summary>geni a000_003026 retargeted to isshin with the default options (read-only).</summary>
    public static AnimationClip Retargeted => sRetargeted.Value;
}

public class HkxExporterTests
{
    private const float RotTolDeg = 0.05f;
    private const float PosTol = 2e-3f;

    private static (AnimationClip Reloaded, HkxExporter.Result Result, string Path) ExportAndReload(AnimationClip clip, bool withCompendium = true)
    {
        var path = Data.TempFile(".hkx");
        var result = HkxExporter.Export(clip, Data.IsshinBase, withCompendium ? Data.IsshinCompendium : null, path);
        var reloaded = AnimationClip.Load(path, Data.IsshinSkel, Data.IsshinCompendium);
        return (reloaded, result, path);
    }

    private static void AssertPosesMatch(AnimationClip expected, AnimationClip actual)
    {
        Assert.Equal(expected.FrameCount, actual.FrameCount);
        for (int f = 0; f < expected.FrameCount; f++)
            for (int b = 0; b < expected.Skeleton.BoneCount; b++)
            {
                var e = expected.Frames[f][b];
                var a = actual.Frames[f][b];
                float r = MathUtil.AngleDeg(e.Rotation, a.Rotation);
                Assert.True(r < RotTolDeg, $"frame {f} bone {expected.Skeleton.BoneNames[b]}: rotation off by {r}°");
                float d = Vector3.Distance(e.Translation, a.Translation);
                Assert.True(d < PosTol, $"frame {f} bone {expected.Skeleton.BoneNames[b]}: translation off by {d}");
                Assert.True(Vector3.Distance(e.Scale, a.Scale) < PosTol);
            }
    }

    private static void AssertRootMotionMatches(AnimationClip expected, AnimationClip actual)
    {
        Assert.Equal(expected.RootMotion.Samples.Length, actual.RootMotion.Samples.Length);
        for (int i = 0; i < expected.RootMotion.Samples.Length; i++)
            Assert.True(Vector4.Distance(expected.RootMotion.Samples[i], actual.RootMotion.Samples[i]) < 1e-5f, $"root motion sample {i}");
    }

    [DataFact]
    public void ExportRetargetedClipRoundTrips()
    {
        var clip = ClipProcessor.Process(Shared.Retargeted, new ExportOptions());
        var (re, result, path) = ExportAndReload(clip);

        Assert.Equal(clip.FrameCount, result.Frames);
        Assert.Equal(Data.IsshinSkel.BoneCount, result.Tracks);
        Assert.Equal(new FileInfo(path).Length, result.Bytes);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("compendium"));

        Assert.Equal(305, re.FrameCount);
        Assert.Equal(clip.FramesPerSecond, re.FramesPerSecond, 0.01f);
        Assert.Equal(clip.Duration, re.Duration, 1e-4f);
        Assert.All(re.AnimatedBones, Assert.True); // one track per bone
        AssertPosesMatch(clip, re);
        AssertRootMotionMatches(clip, re);
        Assert.Equal(Vector4.Zero, re.RootMotion.Samples[0]);
    }

    [DataFact]
    public void ExportKeepsTinyHideScaleExactly()
    {
        var clip = ClipProcessor.Process(Shared.Retargeted, new ExportOptions());
        var (re, _, _) = ExportAndReload(clip);
        foreach (var name in new[] { "L_Yari", "world_Yari", "Katana_Storage" })
        {
            int b = Data.IsshinSkel.IndexOf(name);
            var expected = Data.BaseClip.Frames[0][b].Scale;
            Assert.True(expected.X < 0.01f);
            Assert.All(re.Frames, f => Assert.True(Vector3.Distance(f[b].Scale, expected) < 1e-6f, $"{name} scale {f[b].Scale}, expected {expected}"));
        }
    }

    [DataFact]
    public void ExportedFileIsTag0Sdk2016AndReferencesCompendium()
    {
        var clip = ClipProcessor.Process(Shared.Retargeted, new ExportOptions { EndFrame = 30 });
        var (_, _, path) = ExportAndReload(clip);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("TAG0", System.Text.Encoding.ASCII.GetString(bytes, 4, 4));
        Assert.Equal("20160200", HavokIoTests.Sdk(path));
        var id = HkFile.ReadCompendiumReference(path);
        Assert.NotNull(id);
        Assert.Equal(HkFile.ReadCompendiumReference(Data.IsshinBase), id);
        // Loading without the compendium must therefore fail.
        Assert.ThrowsAny<Exception>(() => AnimationClip.Load(path, Data.IsshinSkel));
    }

    [DataFact]
    public void ExportedTrackLayoutIsOnePerBoneInSkeletonOrder()
    {
        var clip = ClipProcessor.Process(Shared.Retargeted, new ExportOptions { EndFrame = 10 });
        var (_, _, path) = ExportAndReload(clip);
        var root = HkFile.Load(path, Data.IsshinCompendium);
        Assert.Empty(Normalize.ToVanillaLayout(root));
        var (anim, binding) = HkFile.FindAnimations(root).Single();
        var map = HkFile.TrackToBone(binding, Data.IsshinSkel.BoneCount, Data.IsshinSkel);
        Assert.Equal(Enumerable.Range(0, Data.IsshinSkel.BoneCount).Select(i => (short)i), map);
        Assert.Equal(Data.IsshinSkel.BoneCount, HkAccess.Int(anim.Field("numberOfTransformTracks")));
        Assert.Equal(11, HkAccess.Int(anim.Field("numFrames")));
        Assert.Equal(1, HkAccess.Int(anim.Field("numBlocks")));
    }

    [DataFact]
    public void ExportWithDifferentFpsAndTrim()
    {
        var o = new ExportOptions { StartFrame = 20, EndFrame = 280, Fps = 30 };
        var clip = ClipProcessor.Process(Shared.Retargeted, o);
        Assert.Equal(131, clip.FrameCount); // 260 frames @60 = 4.333 s → 131 frames @30
        var (re, _, _) = ExportAndReload(clip);
        Assert.Equal(131, re.FrameCount);
        Assert.Equal(30f, re.FramesPerSecond, 0.01f);
        AssertPosesMatch(clip, re);
        AssertRootMotionMatches(clip, re);

        // Frame 0 of the export = frame 20 of the source; frame 10 @30 = source frame 40.
        Assert.True(MathUtil.LocalDiff(Shared.Retargeted.Frames[20], re.Frames[0]).Rot < RotTolDeg);
        Assert.True(MathUtil.LocalDiff(Shared.Retargeted.Frames[40], re.Frames[10]).Rot < RotTolDeg);
    }

    [DataFact]
    public void ExportUpsampledTo120CrossesBlockBoundaries()
    {
        var clip = ClipProcessor.Process(Data.BaseClip, new ExportOptions { Fps = 120 });
        Assert.True(clip.FrameCount > 256);
        var (re, _, _) = ExportAndReload(clip);
        Assert.Equal(120f, re.FramesPerSecond, 0.05f);
        AssertPosesMatch(clip, re);
    }

    [DataFact]
    public void ExportSingleFrameClip()
    {
        var clip = ClipProcessor.Process(Shared.Retargeted, new ExportOptions { StartFrame = 100, EndFrame = 100 });
        Assert.Equal(1, clip.FrameCount);
        var (re, result, _) = ExportAndReload(clip);
        // A spline needs two control points: the frame is written twice.
        Assert.Equal(2, re.FrameCount);
        Assert.Equal(2, result.Frames);
        for (int f = 0; f < 2; f++)
            Assert.True(MathUtil.LocalDiff(Shared.Retargeted.Frames[100], re.Frames[f]).Rot < RotTolDeg);
        Assert.Equal(2, re.RootMotion.Samples.Length);
        Assert.All(re.RootMotion.Samples, s => Assert.Equal(Vector4.Zero, s));
    }

    [DataFact]
    public void ExportVanillaClipOntoItsOwnTemplateKeepsIt()
    {
        var (re, _, _) = ExportAndReload(Data.BaseClip);
        Assert.Equal(Data.BaseClip.FrameCount, re.FrameCount);
        AssertPosesMatch(Data.BaseClip, re);
        AssertRootMotionMatches(Data.BaseClip, re);
    }

    [DataFact]
    public void ExportOfClipWithNonMatchingRootMotionLengthResamples()
    {
        var src = Data.BaseClip;
        var clip = new AnimationClip
        {
            Name = "x", Skeleton = src.Skeleton, FrameDuration = src.FrameDuration, Frames = src.Frames,
            AnimatedBones = src.AnimatedBones,
            RootMotion = new RootMotion { Samples = new[] { Vector4.Zero, new Vector4(0, 0, 2, 1) } },
        };
        var (re, _, _) = ExportAndReload(clip);
        Assert.Equal(src.FrameCount, re.RootMotion.Samples.Length);
        Assert.Equal(new Vector4(0, 0, 2, 1), re.RootMotion.Samples[^1]);
        Assert.True(Vector4.Distance(new Vector4(0, 0, 1, 0.5f), re.RootMotion.Samples[45]) < 1e-4f);
    }
}
